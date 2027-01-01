// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using System.Buffers.Binary;
using System.IO;
using System.IO.Enumeration;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using Windows.Storage;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Lists the Recycle Bin from its own files, because the Shell needs a lot of time to read the properties of each item.
	/// </summary>
	/// <remarks>
	/// Windows moves a deleted item to a "$R" file or folder, and writes its original path, its size and the date it was deleted to a "$I" file.
	/// </remarks>
	public static class RecycleBinEnumerator
	{
		private const string DataPrefix = "$R";
		private const string InfoPrefix = "$I";

		private const int MaxParallelReads = 8;

		// About a screen of rows, then more at once to keep the reads parallel
		private const int FirstBatchSize = 100;
		private const int BatchSize = 2000;

		// The header and the longest path that Windows supports
		private const int MaxInfoLength = 28 + 32768 * sizeof(char);

		private static readonly IIconCacheService iconCacheService = Ioc.Default.GetRequiredService<IIconCacheService>();

		private sealed record DataEntry(string Path, bool IsFolder, DateTimeOffset DateModified, DateTimeOffset DateCreated);

		private sealed record InfoEntry(string OriginalPath, long Size, DateTimeOffset DateDeleted);

		/// <summary>
		/// Gets whether all the items are on the drives of this PC. User folders redirected to a server have their own Recycle Bin there.
		/// </summary>
		public static bool IsSupported()
		{
			return !Enum.GetValues<Environment.SpecialFolder>()
				.Select(Environment.GetFolderPath)
				.Append(Constants.UserEnvironmentPaths.DownloadsPath)
				.Any(path => IsNetworkPath(path.Replace('/', '\\')));

			static bool IsNetworkPath(string path)
				=> path.StartsWith(@"\\", StringComparison.Ordinal) ||
				(Path.IsPathFullyQualified(path) && new DriveInfo(path).DriveType is System.IO.DriveType.Network);
		}

		public static async Task<List<ListedItem>> ListEntriesAsync(uint iconSize, Func<List<ListedItem>, Task> intermediateAction, CancellationToken cancellationToken)
		{
			using var identity = WindowsIdentity.GetCurrent();
			var items = new List<ListedItem>();
			if (identity.User?.Value is not { } sid)
				return items;

			var batches = Channel.CreateUnbounded<List<ListedItem>>();
			_ = ReadDrivesAsync();

			try
			{
				// A small Recycle Bin is read before the first update, so its items appear in one go
				var nextUpdate = Task.Delay(100, cancellationToken);
				while (true)
				{
					var hasBatch = batches.Reader.WaitToReadAsync(cancellationToken).AsTask();
					if (items.Count > 0 && await Task.WhenAny(nextUpdate, hasBatch) == nextUpdate && !batches.Reader.Completion.IsCompleted)
					{
						cancellationToken.ThrowIfCancellationRequested();
						await intermediateAction(items);
						items.Clear();

						// Each update resets the list, so the next one only comes when a drive is slow
						nextUpdate = Task.Delay(2000, cancellationToken);
					}

					if (!await hasBatch)
						break;

					while (batches.Reader.TryRead(out var batch))
						items.AddRange(batch);
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) // The folder was left
			{
			}

			return items;

			async Task ReadDrivesAsync()
			{
				try
				{
					await Task.WhenAll(DriveInfo.GetDrives().Select(drive => Task.Run(() => ListDriveAsync(drive, sid, iconSize, batches.Writer, cancellationToken))));
					batches.Writer.Complete();
				}
				catch (Exception ex)
				{
					batches.Writer.Complete(ex);
				}
			}
		}

		/// <summary>
		/// Gets an item that was deleted while the Recycle Bin is open.
		/// </summary>
		public static async Task<ListedItem?> GetItemAsync(string path, CancellationToken cancellationToken)
		{
			var name = Path.GetFileName(path);
			FileSystemInfo data = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

			try
			{
				if (data.Exists && name.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase) &&
					ReadInfo(Path.Combine(Path.GetDirectoryName(path)!, InfoPrefix + name[DataPrefix.Length..])) is { } info)
					return CreateItem(new(path, data is DirectoryInfo, new DateTimeOffset(data.LastWriteTimeUtc).ToLocalTime(), new DateTimeOffset(data.CreationTimeUtc).ToLocalTime()), info);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
			{
			}

			return await GetItemFromShellAsync(path, cancellationToken);
		}

		/// <summary>
		/// Gets the name that an item had before it was deleted, or null if it isn't directly in the Recycle Bin.
		/// </summary>
		public static async Task<string?> GetOriginalNameAsync(string path)
			=> RegexHelpers.RecycleBinItemPath().IsMatch(path)
				? (await Task.Run(() => GetItemAsync(path, CancellationToken.None)))?.ItemNameRaw
				: null;

		private static async Task ListDriveAsync(DriveInfo drive, string sid, uint iconSize, ChannelWriter<List<ListedItem>> batches, CancellationToken cancellationToken)
		{
			if (drive.DriveType is System.IO.DriveType.Network || !drive.IsReady)
				return;

			// Drives without permissions, like exFAT, can keep the items next to the folders of the users
			var root = Path.Combine(drive.Name, "$Recycle.Bin");
			foreach (var folder in (string[])[Path.Combine(root, sid), root])
			{
				try
				{
					if (Directory.Exists(folder))
						await ListFolderAsync(folder, iconSize, batches, cancellationToken);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// For example, the drive was unplugged
					App.Logger.LogWarning(ex, "Failed to read the Recycle Bin of a drive.");
				}
			}
		}

		private static async Task ListFolderAsync(string folder, uint iconSize, ChannelWriter<List<ListedItem>> batches, CancellationToken cancellationToken)
		{
			var infoNames = new List<string>();
			var dataEntries = new Dictionary<string, DataEntry>(StringComparer.OrdinalIgnoreCase);

			var entries = new FileSystemEnumerable<DataEntry>(
				folder,
				(ref FileSystemEntry entry) => GetDataEntry(ref entry),
				new EnumerationOptions() { AttributesToSkip = 0 });

			foreach (var entry in entries)
			{
				if (cancellationToken.IsCancellationRequested)
					return;

				var name = Path.GetFileName(entry.Path);
				if (name.StartsWith(InfoPrefix, StringComparison.OrdinalIgnoreCase))
					infoNames.Add(name[InfoPrefix.Length..]);
				else if (name.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
					dataEntries[name[DataPrefix.Length..]] = entry;
			}

			// A "$I" file can remain after its item was deleted
			infoNames.RemoveAll(name => !dataEntries.ContainsKey(name));

			var showDotFiles = Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService.ShowDotFiles;
			foreach (var names in infoNames.Take(FirstBatchSize).Chunk(FirstBatchSize).Concat(infoNames.Skip(FirstBatchSize).Chunk(BatchSize)))
			{
				var infoEntries = new InfoEntry?[names.Length];
				Parallel.For(0, names.Length, new() { MaxDegreeOfParallelism = MaxParallelReads }, (index, state) =>
				{
					if (cancellationToken.IsCancellationRequested)
						state.Stop();
					else
						infoEntries[index] = ReadInfo(Path.Combine(folder, InfoPrefix + names[index]));
				});

				var items = new List<ListedItem>(names.Length);
				for (var index = 0; index < names.Length; index++)
				{
					if (cancellationToken.IsCancellationRequested)
						return;

					var data = dataEntries[names[index]];
					var item = infoEntries[index] is { } info ? CreateItem(data, info) : await GetItemFromShellAsync(data.Path, cancellationToken);
					if (item?.ItemNameRaw is null || (item.ItemNameRaw.StartsWith('.') && !showDotFiles))
						continue;

					item.PreloadedIconData = await iconCacheService.GetIconAsync(item.ItemPath, data.IsFolder ? null : item.FileExtension, data.IsFolder, iconSize);
					items.Add(item);
				}

				batches.TryWrite(items);
			}
		}

		private static DataEntry GetDataEntry(ref FileSystemEntry entry)
		{
			try
			{
				return new(entry.ToFullPath(), entry.IsDirectory, entry.LastWriteTimeUtc.ToLocalTime(), entry.CreationTimeUtc.ToLocalTime());
			}
			catch (ArgumentOutOfRangeException) // An invalid date must not hide the other items
			{
				return new(entry.ToFullPath(), entry.IsDirectory, DateTimeOffset.MinValue, DateTimeOffset.MinValue);
			}
		}

		private static InfoEntry? ReadInfo(string path)
		{
			try
			{
				using var file = File.OpenHandle(path, options: FileOptions.SequentialScan, share: FileShare.ReadWrite | FileShare.Delete);
				var length = RandomAccess.GetLength(file);
				if (length > MaxInfoLength)
					return null;

				var content = new byte[length];
				return ParseInfo(content.AsSpan(0, RandomAccess.Read(file, content, 0)));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}
		}

		private static InfoEntry? ParseInfo(ReadOnlySpan<byte> content)
		{
			if (content.Length < 28)
				return null;

			// Windows 10 and later write the length of the path, older versions always use 260 characters
			var (pathStart, pathLength) = BinaryPrimitives.ReadInt64LittleEndian(content) switch
			{
				1 => (24, 260),
				2 => (28, BinaryPrimitives.ReadInt32LittleEndian(content[24..])),
				_ => (0, 0),
			};
			var size = BinaryPrimitives.ReadInt64LittleEndian(content[8..]);
			var dateDeleted = BinaryPrimitives.ReadInt64LittleEndian(content[16..]);
			if (pathLength <= 0 || pathLength > (content.Length - pathStart) / sizeof(char) || size < 0 || dateDeleted < 0 || dateDeleted > DateTime.MaxValue.ToFileTimeUtc())
				return null;

			var path = Encoding.Unicode.GetString(content.Slice(pathStart, pathLength * sizeof(char)));
			var pathEnd = path.IndexOf('\0', StringComparison.Ordinal);
			if (pathEnd >= 0)
				path = path[..pathEnd];

			return string.IsNullOrEmpty(Path.GetFileName(path)) ? null : new(path, size, DateTimeOffset.FromFileTime(dateDeleted));
		}

		private static RecycleBinItem CreateItem(DataEntry data, InfoEntry info)
		{
			var name = Path.GetFileName(info.OriginalPath);
			var extension = data.IsFolder ? null : Path.GetExtension(name);
			var type = data.IsFolder ? Strings.Folder.GetLocalizedResource() : FileTypesHelper.GetLocalizedTypeName(extension);

			return new(null)
			{
				PrimaryItemAttribute = data.IsFolder ? StorageItemTypes.Folder : StorageItemTypes.File,
				FileExtension = extension,
				IsHiddenItem = false,
				Opacity = 1,
				FileImage = null,
				LoadFileIcon = false,
				ItemNameRaw = name,
				ItemDateModifiedReal = data.DateModified,
				ItemDateCreatedReal = data.DateCreated,
				ItemType = string.IsNullOrEmpty(type) ? Strings.File.GetLocalizedResource() : type,
				ItemPath = data.Path,
				FileSize = info.Size.ToSizeString(),
				FileSizeBytes = info.Size,
				ItemDateDeletedReal = info.DateDeleted,
				ItemOriginalPath = info.OriginalPath,
			};
		}

		/// <summary>
		/// Reads an item with the Shell when its "$I" file can't be read, for example if a new version of Windows changes the format.
		/// </summary>
		private static async Task<ListedItem?> GetItemFromShellAsync(string path, CancellationToken cancellationToken)
		{
			var shellFileItem = await STATask.Run(() => SafetyExtensions.IgnoreExceptions(() =>
			{
				using var shellItem = new ShellItem(ShellPath.GetRecycleBinParsingName(path));
				return ShellFolderExtensions.GetShellFileItem(shellItem);
			}), App.Logger);

			if (shellFileItem is null)
				return null;

			return shellFileItem.IsFolder
				? await UniversalStorageEnumerator.AddFolderAsync(ShellStorageFolder.FromShellItem(shellFileItem), null, cancellationToken)
				: await UniversalStorageEnumerator.AddFileAsync(ShellStorageFile.FromShellItem(shellFileItem), null, cancellationToken);
		}
	}
}
