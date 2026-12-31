// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Files.Shared.Helpers;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Core;
using ICSharpCode.SharpZipLib.Zip;
using Microsoft.Extensions.Logging;
using SevenZip;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using UtfUnknown;
using Windows.Storage;
using Windows.Win32;

namespace Files.App.Services
{
	/// <inheritdoc cref="IStorageArchiveService"/>
	public class StorageArchiveService : IStorageArchiveService
	{
		private StatusCenterViewModel StatusCenterViewModel { get; } = Ioc.Default.GetRequiredService<StatusCenterViewModel>();

		// Archive paths currently being written. ConcurrentDictionary used as a set; the byte value
		// is unused. Lookups are case-insensitive to match Windows path semantics.
		private readonly ConcurrentDictionary<string, byte> inProgressArchives =
			new(StringComparer.OrdinalIgnoreCase);

		/// <inheritdoc/>
		public event EventHandler<string>? CompressionCompleted;

		/// <inheritdoc/>
		public bool IsCompressionInProgress(string archivePath)
			=> inProgressArchives.ContainsKey(archivePath);

		/// <inheritdoc/>
		public bool CanCompress(IReadOnlyList<ListedItem> items)
		{
			return
				CanDecompress(items) is false ||
				items.Count > 1;
		}

		/// <inheritdoc/>
		public bool CanDecompress(IReadOnlyList<ListedItem> items)
		{
			return
				items.Any() &&
				(items.All(x => x.IsArchive) ||
				items.All(x =>
					x.PrimaryItemAttribute == StorageItemTypes.File &&
					FileExtensionHelpers.IsZipFile(x.FileExtension)));
		}

		/// <inheritdoc/>
		public async Task<bool> CompressAsync(ICompressArchiveModel compressionModel)
		{
			var archivePath = compressionModel.GetArchivePath();

			int index = 1;

			while (SystemIO.File.Exists(archivePath) || SystemIO.Directory.Exists(archivePath))
				archivePath = compressionModel.GetArchivePath($" ({++index})");

			compressionModel.ArchivePath = archivePath;

			var banner = StatusCenterHelper.AddCard_Compress(
				compressionModel.Sources,
				archivePath.CreateEnumerable(),
				ReturnResult.InProgress,
				compressionModel.Sources.Count());

			compressionModel.Progress = banner.ProgressEventSource;
			compressionModel.CancellationToken = banner.CancellationToken;

			inProgressArchives.TryAdd(archivePath, 0);

			bool isSuccess;
			try
			{
				isSuccess = await compressionModel.RunCreationAsync();
			}
			finally
			{
				inProgressArchives.TryRemove(archivePath, out _);
			}

			StatusCenterViewModel.RemoveItem(banner);

			if (isSuccess)
			{
				StatusCenterHelper.AddCard_Compress(
					compressionModel.Sources,
					archivePath.CreateEnumerable(),
					ReturnResult.Success,
					compressionModel.Sources.Count());

				CompressionCompleted?.Invoke(this, archivePath);
			}
			else
			{
				PInvoke.DeleteFileFromApp(archivePath);

				StatusCenterHelper.AddCard_Compress(
					compressionModel.Sources,
					archivePath.CreateEnumerable(),
					compressionModel.CancellationToken.IsCancellationRequested || compressionModel.IsCancelled
						? ReturnResult.Cancelled
						: ReturnResult.Failed,
					compressionModel.Sources.Count());
			}

			return isSuccess;
		}

		/// <inheritdoc/>
		public Task<bool> DecompressAsync(string archiveFilePath, string destinationFolderPath, string password = "", Encoding? encoding = null)
		{
			if (encoding == null)
			{
				return DecompressAsyncWithSevenZip(archiveFilePath, destinationFolderPath, password);
			}
			else
			{
				return DecompressAsyncWithSharpZipLib(archiveFilePath, destinationFolderPath, password, encoding);
			}
		}
		async Task<bool> DecompressAsyncWithSevenZip(string archiveFilePath, string destinationFolderPath, string password = "")
		{
			if (string.IsNullOrEmpty(archiveFilePath) ||
				string.IsNullOrEmpty(destinationFolderPath))
				return false;

			using var zipFile = await GetSevenZipExtractorAsync(archiveFilePath, password);
			if (zipFile is null)
				return false;

			// Initialize a new in-progress status card
			var statusCard = StatusCenterHelper.AddCard_Decompress(
				archiveFilePath.CreateEnumerable(),
				destinationFolderPath.CreateEnumerable(),
				ReturnResult.InProgress);

			// Check if the decompress operation canceled
			if (statusCard.CancellationToken.IsCancellationRequested)
				return false;

			StatusCenterItemProgressModel fsProgress = new(
				statusCard.ProgressEventSource,
				enumerationCompleted: true,
				FileSystemStatusCode.InProgress,
				zipFile.ArchiveFileData.Count(x => !x.IsDirectory));

			fsProgress.TotalSize = zipFile.ArchiveFileData.Select(x => (long)x.Size).Sum();
			fsProgress.Report();

			zipFile.Extracting += (s, e) =>
			{
				if (fsProgress.TotalSize > 0)
					fsProgress.Report(e.BytesProcessed / (double)fsProgress.TotalSize * 100);
			};

			zipFile.FileExtractionStarted += (s, e) =>
			{
				if (statusCard.CancellationToken.IsCancellationRequested)
					e.Cancel = true;

				if (!e.FileInfo.IsDirectory)
				{
					fsProgress.FileName = ArchiveEntryHelpers.GetEntryName(e.FileInfo, archiveFilePath);
					fsProgress.Report();
				}
			};

			zipFile.FileExtractionFinished += (s, e) =>
			{
				if (!e.FileInfo.IsDirectory)
				{
					fsProgress.AddProcessedItemsCount(1);
					fsProgress.Report();
				}
			};

			bool isSuccess = false;

			// The extracted files keep the archive's origin, e.g. that it was downloaded from the internet
			var zoneIdentifier = Win32Helper.GetZoneIdentifier(archiveFilePath);
			var extractedPaths = new List<string>();
			var markTasks = new List<Task>();

			try
			{
				var files = zipFile.ArchiveFileData.Where(x => !x.IsDirectory).ToList();
				var resolvedName = files.Count is 1 ? ArchiveEntryHelpers.GetEntryName(files[0], archiveFilePath) : null;

				if (resolvedName is not null && resolvedName != files[0].FileName)
				{
					// ExtractArchive would write the entry's "[no name]" placeholder to disk
					var destinationPath = ValidateAndGetSafeExtractionPath(destinationFolderPath, resolvedName);
					Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
					await using var destinationStream = File.Create(destinationPath);
					extractedPaths.Add(destinationPath);
					await zipFile.ExtractFileAsync(files[0].Index, destinationStream);
				}
				else
				{
					// 7-Zip replaces the characters that aren't valid in Windows file names, so an entry can get the path of another entry
					var replacedChars = Path.GetInvalidFileNameChars().Where(c => c is not '\\').ToArray();
					string GetValidPath(string name) => Path.GetFullPath(Path.Combine(destinationFolderPath, string.Concat(name.Select(c => replacedChars.Contains(c) ? '_' : c))));
					var replacedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

					// Checking each entry's path touches the disk, so it runs off the UI thread
					await Task.Run(() =>
					{
						var checkedFolders = new HashSet<string>();
						foreach (var archiveEntry in zipFile.ArchiveFileData)
						{
							_ = ValidateAndGetSafeExtractionPath(destinationFolderPath, archiveEntry.FileName, archiveEntry.IsDirectory, checkedFolders);

							if (!archiveEntry.IsDirectory && archiveEntry.FileName.IndexOfAny(replacedChars) >= 0)
								replacedPaths.Add(GetValidPath(archiveEntry.FileName));
						}
					});

					if (replacedPaths.Count > 0)
					{
						var entryPaths = zipFile.ArchiveFileData.Select(x => GetValidPath(x.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
						var writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
						var nextSuffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

						// The folders of all the entries are taken, also the ones without an entry of their own
						foreach (var entryPath in entryPaths.ToList())
						{
							for (var folder = Path.GetDirectoryName(entryPath); folder is not null; folder = Path.GetDirectoryName(folder))
							{
								if (!entryPaths.Add(folder))
									break;
							}
						}

						zipFile.FileExtractionStarted += (s, e) => writtenPaths.Add(GetValidPath(e.FileInfo.FileName));

						zipFile.FileExists += (s, e) =>
						{
							var path = Path.GetFullPath(e.FileName);
							if (!replacedPaths.Contains(path) || !writtenPaths.Contains(path))
								return;

							// A number is added when another entry was already written to this path
							var basePath = path;
							var i = nextSuffixes.GetValueOrDefault(basePath, 2);
							for (; !entryPaths.Add(path); i++)
							{
								if (statusCard.CancellationToken.IsCancellationRequested)
								{
									e.Cancel = true;
									return;
								}

								path = Path.Combine(Path.GetDirectoryName(e.FileName)!, $"{Path.GetFileNameWithoutExtension(e.FileName)} ({i}){Path.GetExtension(e.FileName)}");
							}

							nextSuffixes[basePath] = i;
							e.FileName = path;
						};
					}

					if (zoneIdentifier is not null)
					{
						// FileExists (raised when the file is already there, and it may rename the file) comes before FileExtractionStarted on the extraction thread,
						// while FileExtractionFinished is raised later on the UI thread and not for a damaged file
						string? renamedPath = null;
						zipFile.FileExists += (s, e) => renamedPath = e.Cancel || string.IsNullOrEmpty(e.FileName) ? null : Path.GetFullPath(e.FileName);
						zipFile.FileExtractionStarted += (s, e) =>
						{
							var path = renamedPath ?? GetValidPath(e.FileInfo.FileName);
							renamedPath = null;
							if (!e.Cancel && !e.FileInfo.IsDirectory)
							{
								// The file before this one is complete, so it's marked while the extraction goes on
								if (extractedPaths.Count > 0)
								{
									var previousPath = extractedPaths[^1];
									markTasks.Add(Task.Run(() => Win32Helper.SetZoneIdentifier(previousPath, zoneIdentifier)));
								}

								extractedPaths.Add(path);
							}
						};
					}

					// TODO: Get this method return result
					await zipFile.ExtractArchiveAsync(destinationFolderPath);
				}

				if (!statusCard.CancellationToken.IsCancellationRequested)
					isSuccess = true;
			}
			catch (Exception ex)
			{
				isSuccess = false;
				App.Logger.LogError(ex, "SevenZipLib error extracting archive file.");
			}
			finally
			{
				if (zoneIdentifier is not null)
				{
					await Task.WhenAll(markTasks);
					if (extractedPaths.Count > 0)
						await Task.Run(() => Win32Helper.SetZoneIdentifier(extractedPaths[^1], zoneIdentifier));
				}

				// Remove the in-progress status card
				StatusCenterViewModel.RemoveItem(statusCard);

				if (isSuccess)
				{
					// Successful
					StatusCenterHelper.AddCard_Decompress(
						archiveFilePath.CreateEnumerable(),
						destinationFolderPath.CreateEnumerable(),
						ReturnResult.Success);
				}
				else
				{
					// Error
					StatusCenterHelper.AddCard_Decompress(
						archiveFilePath.CreateEnumerable(),
						destinationFolderPath.CreateEnumerable(),
						statusCard.CancellationToken.IsCancellationRequested
							? ReturnResult.Cancelled
							: ReturnResult.Failed);
				}
			}

			return isSuccess;
		}

		async Task<bool> DecompressAsyncWithSharpZipLib(string archiveFilePath, string destinationFolderPath, string password, Encoding encoding)
		{
			if (string.IsNullOrEmpty(archiveFilePath) ||
				string.IsNullOrEmpty(destinationFolderPath))
				return false;
			using var zipFile = new ZipFile(archiveFilePath, StringCodec.FromEncoding(encoding));
			if (zipFile is null)
				return false;

			if (!string.IsNullOrEmpty(password))
				zipFile.Password = password;

			// Initialize a new in-progress status card
			var statusCard = StatusCenterHelper.AddCard_Decompress(
				archiveFilePath.CreateEnumerable(),
				destinationFolderPath.CreateEnumerable(),
				ReturnResult.InProgress);

			// Check if the decompress operation canceled
			if (statusCard.CancellationToken.IsCancellationRequested)
				return false;

			StatusCenterItemProgressModel fsProgress = new(
				statusCard.ProgressEventSource,
				enumerationCompleted: true,
				FileSystemStatusCode.InProgress,
				zipFile.Cast<ZipEntry>().Count<ZipEntry>(x => !x.IsDirectory));
			fsProgress.TotalSize = zipFile.Cast<ZipEntry>().Select(x => (long)x.Size).Sum();
			fsProgress.Report();

			bool isSuccess = false;

			// The extracted files keep the archive's origin, e.g. that it was downloaded from the internet
			var zoneIdentifier = Win32Helper.GetZoneIdentifier(archiveFilePath);
			var markTasks = new List<Task>();
			string? pathBeingWritten = null;

			try
			{
				long processedBytes = 0;
				int processedFiles = 0;
				await Task.Run(() =>
				{
					var invalidNameChars = Path.GetInvalidFileNameChars();

					// Replaces the characters that aren't valid in Windows file names
					string GetValidName(string name) => string.Concat(name.Select(c => c is '/' or '\\' || !invalidNameChars.Contains(c) ? c : '_'));

					// Names are compared by the path they are extracted to
					string GetPath(string name) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(destinationFolderPath, name.Replace('/', Path.DirectorySeparatorChar))));

					// The paths of the entries that keep their name and the folders of all the entries are taken
					var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					var nextSuffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
					foreach (ZipEntry entry in zipFile)
					{
						var name = GetValidName(entry.Name);
						var path = GetPath(name);
						if (name == entry.Name)
							usedPaths.Add(path);

						for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
						{
							if (!usedPaths.Add(folder))
								break;
						}
					}

					foreach (ZipEntry zipEntry in zipFile)
					{
						if (statusCard.CancellationToken.IsCancellationRequested)
						{
							isSuccess = false;
							break;
						}

						if (!zipEntry.IsFile)
						{
							continue; // Ignore directories
						}

						string validName = GetValidName(zipEntry.Name);
						string entryFileName = validName;

						// A number is added when the new name is already the name of another entry
						var basePath = GetPath(validName);
						var i = nextSuffixes.GetValueOrDefault(basePath, 2);
						for (; entryFileName != zipEntry.Name && !usedPaths.Add(GetPath(entryFileName)) && !statusCard.CancellationToken.IsCancellationRequested; i++)
							entryFileName = $"{validName[..^Path.GetExtension(validName).Length]} ({i}){Path.GetExtension(validName)}";

						nextSuffixes[basePath] = i;
						if (statusCard.CancellationToken.IsCancellationRequested)
						{
							isSuccess = false;
							break;
						}

						string fullZipToPath = ValidateAndGetSafeExtractionPath(destinationFolderPath, entryFileName);
						string? directoryName = Path.GetDirectoryName(fullZipToPath);

						if (directoryName is not null && !Directory.Exists(directoryName))
						{
							Directory.CreateDirectory(directoryName);
						}

						byte[] buffer = new byte[4096]; // 4K is a good default
						using (Stream zipStream = zipFile.GetInputStream(zipEntry))
						using (FileStream streamWriter = File.Create(fullZipToPath))
						{
							pathBeingWritten = fullZipToPath;
							fsProgress.FileName = entryFileName;
							fsProgress.Report();

							StreamUtils.Copy(zipStream, streamWriter, buffer);
						}

						// The file is marked while the extraction goes on
						if (zoneIdentifier is not null)
							markTasks.Add(Task.Run(() => Win32Helper.SetZoneIdentifier(fullZipToPath, zoneIdentifier)));
						pathBeingWritten = null;
						processedBytes += zipEntry.Size;
						if (fsProgress.TotalSize > 0)
						{
							fsProgress.Report(processedBytes / (double)fsProgress.TotalSize * 100);
						}
						processedFiles++;
						fsProgress.AddProcessedItemsCount(1);
						fsProgress.Report();
					}
				});
				if (!statusCard.CancellationToken.IsCancellationRequested)
				{
					isSuccess = true;
				}
			}
			catch (Exception ex)
			{
				isSuccess = false;
				App.Logger.LogError(ex, "SharpZipLib error during decompression.");
			}
			finally
			{
				if (zoneIdentifier is not null)
				{
					await Task.WhenAll(markTasks);

					// A file that failed partway is marked too
					if (pathBeingWritten is not null)
						await Task.Run(() => Win32Helper.SetZoneIdentifier(pathBeingWritten, zoneIdentifier));
				}

				// Remove the in-progress status card
				StatusCenterViewModel.RemoveItem(statusCard);

				if (isSuccess)
				{
					// Successful
					StatusCenterHelper.AddCard_Decompress(
						archiveFilePath.CreateEnumerable(),
						destinationFolderPath.CreateEnumerable(),
						ReturnResult.Success);
				}
				else
				{
					// Error
					StatusCenterHelper.AddCard_Decompress(
						archiveFilePath.CreateEnumerable(),
						destinationFolderPath.CreateEnumerable(),
						statusCard.CancellationToken.IsCancellationRequested
							? ReturnResult.Cancelled
							: ReturnResult.Failed);
				}

				if (zipFile != null)
				{
					zipFile.IsStreamOwner = true; // Makes close also close the underlying stream
					zipFile.Close();
				}
			}
			return isSuccess;
		}

		private static string ValidateAndGetSafeExtractionPath(string destinationFolderPath, string entryName, bool allowDestinationRoot = false, HashSet<string>? checkedFolders = null)
		{
			var destinationRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationFolderPath));
			var destinationPrefix = Path.EndsInDirectorySeparator(destinationRoot)
				? destinationRoot
				: destinationRoot + Path.DirectorySeparatorChar;
			var normalizedEntryName = entryName.Replace('/', Path.DirectorySeparatorChar);
			var destinationPath = Path.GetFullPath(Path.Combine(destinationPrefix, normalizedEntryName));

			if (string.Equals(destinationPath, destinationRoot, StringComparison.Ordinal))
			{
				return allowDestinationRoot
					? destinationPath
					: throw new InvalidDataException($"Archive entry '{entryName}' resolves to the destination folder instead of a file path.");
			}

			if (!destinationPath.StartsWith(destinationPrefix, StringComparison.Ordinal))
				throw new InvalidDataException($"Archive entry '{entryName}' resolves outside the destination folder.");

			var currentPath = destinationRoot;
			var relativePath = Path.GetRelativePath(destinationRoot, destinationPath);
			foreach (var pathSegment in relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
			{
				if (pathSegment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
				{
					// The name is replaced by a valid one on extraction, so nothing in this folder may redirect it
					if (checkedFolders?.Add(currentPath) is not false && Directory.Exists(currentPath) && new DirectoryInfo(currentPath).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }).Any(x => x.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)))
						throw new InvalidDataException($"Archive entry '{entryName}' could traverse a reparse point.");

					break;
				}

				currentPath = Path.Combine(currentPath, pathSegment);

				// Unlike File.GetAttributes, this gives -1 for a missing path instead of throwing for each entry
				var attributes = new FileInfo(currentPath).Attributes;
				if ((int)attributes is -1)
					break;

				if (attributes.HasFlag(System.IO.FileAttributes.ReparsePoint))
					throw new InvalidDataException($"Archive entry '{entryName}' traverses a reparse point.");
			}

			return destinationPath;
		}


		/// <inheritdoc/>
		public string GenerateArchiveNameFromItems(IReadOnlyList<ListedItem> items)
		{
			if (!items.Any())
				return string.Empty;

			return
				SystemIO.Path.GetFileName(
					items.Count is 1
						? items[0].ItemPath
						: SystemIO.Path.GetDirectoryName(items[0].ItemPath))
					?? string.Empty;
		}

		/// <inheritdoc/>
		public async Task<bool> IsEncryptedAsync(string archiveFilePath)
		{
			using SevenZipExtractor? zipFile = await GetSevenZipExtractorAsync(archiveFilePath);
			if (zipFile is null)
				return true;

			return zipFile.ArchiveFileData.Any(file => file.Encrypted || file.Method.Contains("Crypto") || file.Method.Contains("AES"));
		}

		private static readonly string[] FailFastMethods = ["LZMA", "Deflate", "BZip2", "PPMd"];

		/// <inheritdoc/>
		public Task<bool> IsPasswordCorrectAsync(string archiveFilePath, string password, Encoding? encoding = null, CancellationToken cancellationToken = default, IProgress<double>? progress = null)
		{
			// Opening an archive with encrypted names decrypts its file list, which takes long for large archives
			return Task.Run(() => encoding is null
				? CheckPasswordAsync(archiveFilePath, password, cancellationToken, progress)
				: Task.FromResult(CheckPasswordWithSharpZipLib(archiveFilePath, password, encoding, cancellationToken, progress)));
		}

		// An archive is extracted with SharpZipLib when an encoding is chosen, which turns the password into bytes in its own way
		private static bool CheckPasswordWithSharpZipLib(string archiveFilePath, string password, Encoding encoding, CancellationToken cancellationToken, IProgress<double>? progress)
		{
			try
			{
				using var zipFile = new ZipFile(archiveFilePath, StringCodec.FromEncoding(encoding));
				if (!string.IsNullOrEmpty(password))
					zipFile.Password = password;

				// An empty file is only read when all the encrypted files are empty
				if (zipFile.Cast<ZipEntry>().Where(entry => entry.IsFile && entry.IsCrypted).MinBy(entry => (entry.Size == 0, entry.Size)) is not { } encryptedEntry)
					return true;

				// The check at the start of a ZipCrypto file lets 1 in 256 wrong passwords through, so the smallest nonempty encrypted file is read to its end
				try
				{
					using var stream = zipFile.GetInputStream(encryptedEntry);
					var crc = new Crc32();
					var buffer = new byte[81920];
					long length = 0;
					long reportedPercent = 0;
					int count;
					while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
					{
						cancellationToken.ThrowIfCancellationRequested();
						crc.Update(new ArraySegment<byte>(buffer, 0, count));
						length += count;

						if (progress is not null && encryptedEntry.Size > 1024 * 1024)
						{
							var percent = Math.Min(length * 100 / encryptedEntry.Size, 100);
							if (percent > reportedPercent)
								progress.Report(reportedPercent = percent);
						}
					}

					// An AES file is checked by its authentication code at the end of the stream
					return encryptedEntry.AESKeySize > 0 || crc.Value == encryptedEntry.Crc;
				}
				catch (Exception ex) when (ex is SharpZipBaseException or InvalidDataException)
				{
					return false;
				}
			}
			catch (Exception)
			{
				// An archive that can't be read for another reason is left to the extraction to report
				return true;
			}
		}

		private static async Task<bool> CheckPasswordAsync(string archiveFilePath, string password, CancellationToken cancellationToken, IProgress<double>? progress)
		{
			PasswordCheckStream? stream = null;
			try
			{
				// An archive with encrypted names can't be opened with a wrong password
				using var zipFile = string.IsNullOrEmpty(password) ? new SevenZipExtractor(archiveFilePath) : new SevenZipExtractor(archiveFilePath, password);

				// Otherwise the password is only needed for the content, so the cheapest encrypted file to read is read (the first one in a solid archive, as later files need the ones before them)
				var encryptedFiles = zipFile.ArchiveFileData.Where(file => !file.IsDirectory && (file.Encrypted || file.Method.Contains("Crypto") || file.Method.Contains("AES"))).ToList();
				if (encryptedFiles.Count == 0)
					return true;

				// An empty file is only read when all the encrypted files are empty
				if (encryptedFiles.Any(file => file.Size > 0))
					encryptedFiles.RemoveAll(file => file.Size == 0);

				// A wrong password fails at the first bytes only with a password check (zip AES) or a compression method that rejects bad data, otherwise the file is read to its end
				static bool IsReadToEnd(ArchiveFileInfo file) => !file.Method.Contains("AES-") && (file.Method.Contains("Copy") || file.Method.Contains("Store") || !FailFastMethods.Any(method => file.Method.Contains(method, StringComparison.OrdinalIgnoreCase)));

				const long ProbeLimit = 1024 * 1024;
				var encryptedFile = zipFile.IsSolid ? encryptedFiles.First() : encryptedFiles.OrderBy(file => IsReadToEnd(file) ? file.Size : Math.Min(file.Size, ProbeLimit)).ThenBy(file => file.Size).First();
				var readToEnd = IsReadToEnd(encryptedFile);
				stream = new(cancellationToken, readToEnd ? long.MaxValue : ProbeLimit, readToEnd && encryptedFile.Size > ProbeLimit ? progress : null, (long)encryptedFile.Size);

				await zipFile.ExtractFileAsync(encryptedFile.Index, stream);
				return true;
			}
			catch (Exception) when (stream is { IsLimitReached: true })
			{
				return true;
			}
			catch (SevenZipOpenFailedException ex)
			{
				return ex.Result is not OperationResult.WrongPassword;
			}
			catch (ExtractionFailedException ex)
			{
				return ex.Result is not (OperationResult.WrongPassword or OperationResult.DataError or OperationResult.CrcError);
			}
			catch (Exception)
			{
				// An archive that can't be read for another reason is left to the extraction to report
				return true;
			}
		}

		/// <inheritdoc/>
		public async Task<bool> IsEncodingUndeterminedAsync(string archiveFilePath)
		{
			if (archiveFilePath is null) return false;
			if (Path.GetExtension(archiveFilePath) != ".zip") return false;
			try
			{
				using (ZipFile zipFile = new ZipFile(archiveFilePath))
				{
					return !zipFile.Cast<ZipEntry>().All(
						entry => entry.IsUnicodeText || entry.Name.All(c => char.IsAscii(c))
					);
				}
			}
			catch (Exception ex)
			{
				App.Logger.Log(ex is IOException or ZipException ? LogLevel.Information : LogLevel.Error, ex, "SharpZipLib error.");
				return false;
			}
		}

		public async Task<Encoding?> DetectEncodingAsync(string archiveFilePath)
		{
			//Temporarily using cp437 to decode zip file
			//because SharpZipLib requires an encoding when decoding
			//and cp437 contains all bytes as character
			//which means that we can store any byte array as cp437 string losslessly
			var cp437 = Encoding.GetEncoding(437);
			try
			{
				using (ZipFile zipFile = new ZipFile(archiveFilePath, StringCodec.FromEncoding(cp437)))
				{
					var fileNameBytes = cp437.GetBytes(
						String.Join("\n",
							zipFile.Cast<ZipEntry>()
								.Where(e => !e.IsUnicodeText)
								.Select(e => e.Name)
						)
					);
					var detectionResult = CharsetDetector.DetectFromBytes(fileNameBytes);
					if (detectionResult.Detected != null && detectionResult.Detected.Confidence > 0.5)
					{
						return detectionResult.Detected.Encoding;
					}
					else
					{
						return null;
					}
				}
			}
			catch (Exception ex)
			{
				App.Logger.Log(ex is IOException or ZipException ? LogLevel.Information : LogLevel.Error, ex, "SharpZipLib error detecting encoding.");
				return null;
			}
		}

		/// <inheritdoc/>
		public async Task<SevenZipExtractor?> GetSevenZipExtractorAsync(string archiveFilePath, string password = "")
		{
			return await FilesystemTasks.WrapNullable(async () =>
			{
				BaseStorageFile? archive = await StorageHelpers.ToStorageItem<BaseStorageFile>(archiveFilePath);
				if (archive is null)
					return null;

				var extractor = string.IsNullOrEmpty(password)
					? new SevenZipExtractor(archive.Path)
					: new SevenZipExtractor(archive.Path, password);

				try
				{
					// Force to load archive (1665013614u)
					return extractor.ArchiveFileData is null ? null : extractor;
				}
				catch
				{
					// An archive that can't be opened would stay locked
					extractor.Dispose();
					throw;
				}
			});
		}
	}

	// Discards what is written and stops the extraction at the limit or when it is canceled
	internal sealed partial class PasswordCheckStream(CancellationToken cancellationToken, long limit, IProgress<double>? progress = null, long totalLength = 0) : MemoryStream
	{
		private long length;
		private long reportedPercent;

		public bool IsLimitReached { get; private set; }

		public override void Write(byte[] buffer, int offset, int count)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (progress is not null && totalLength > 0)
			{
				var percent = Math.Min((length + count) * 100 / totalLength, 100);
				if (percent > reportedPercent)
					progress.Report(reportedPercent = percent);
			}

			if ((length += count) >= limit)
			{
				IsLimitReached = true;
				throw new OperationCanceledException();
			}
		}
	}
}
