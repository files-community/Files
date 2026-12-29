// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using ICSharpCode.SharpZipLib.Zip;
using SevenZip;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using Windows.Win32;
using IO = System.IO;

namespace Files.App.Utils.Storage
{
	public sealed partial class ZipStorageFolder : BaseStorageFolder, ICreateFileWithStream, IPasswordProtectedItem
	{
		private readonly string containerPath;
		private BaseStorageFile? backingFile;
		private IReadOnlyList<IStorageItem>? pagedItems;
		private ArchiveFileInfo? listedEntry;

		private Encoding? _currentEncoding;

		// Maps container paths to their configured encoding.
		// - Key missing: encoding not yet set; detection required.
		// - Value null: archive opened with system default encoding.
		// - Value set: archive opened with the specified encoding.
		private static readonly ConcurrentDictionary<string, Encoding?> _encodingByContainerPath = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// Gets or sets the encoding to use when browsing this ZIP file.
		/// When set, SharpZipLib is used instead of SevenZipSharp.
		/// </summary>
		internal Encoding? CurrentEncoding
		{
			get => _currentEncoding;
			set
			{
				_currentEncoding = value;
				_encodingByContainerPath[containerPath] = value;
			}
		}

		internal static bool TryGetEncodingForContainerPath(string containerPath, out Encoding? encoding)
			=> _encodingByContainerPath.TryGetValue(containerPath, out encoding);

		internal static void SetEncodingForContainerPath(string containerPath, Encoding? encoding)
		{
			_encodingByContainerPath[containerPath] = encoding;
		}

		public override string Path { get; }
		public override string Name { get; }
		public override string DisplayName => Name;
		public override string DisplayType => Strings.Folder.GetLocalizedResource();
		public override string FolderRelativeId => $"0\\{Name}";

		public override DateTimeOffset DateCreated { get; }
		public override Windows.Storage.FileAttributes Attributes => Windows.Storage.FileAttributes.Directory;
		public override IStorageItemExtraProperties Properties => new BaseBasicStorageItemExtraProperties(this);

		public StorageCredential? Credentials { get; set; } = new();
		private string Password => Credentials?.Password
			?? throw new InvalidOperationException("Archive credentials are not available.");

		public Func<IPasswordProtectedItem, Task<StorageCredential>>? PasswordRequestedCallback { get; set; }

		public ZipStorageFolder(string path, string containerPath)
		{
			Name = IO.Path.GetFileName(path.TrimEnd('\\', '/'));
			Path = path;
			this.containerPath = containerPath;
			_encodingByContainerPath.TryGetValue(containerPath, out _currentEncoding);
		}
		public ZipStorageFolder(string path, string containerPath, BaseStorageFile? backingFile) : this(path, containerPath)
			=> this.backingFile = backingFile;
		public ZipStorageFolder(string path, string containerPath, ArchiveFileInfo entry) : this(path, containerPath)
			=> DateCreated = entry.CreationTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.CreationTime;
		public ZipStorageFolder(BaseStorageFile backingFile)
		{
			ArgumentException.ThrowIfNullOrEmpty(backingFile.Path);
			Name = IO.Path.GetFileName(backingFile.Path.TrimEnd('\\', '/'));
			Path = backingFile.Path;
			this.containerPath = backingFile.Path;
			this.backingFile = backingFile;
			_encodingByContainerPath.TryGetValue(containerPath, out _currentEncoding);
		}
		public ZipStorageFolder(string path, string containerPath, ArchiveFileInfo entry, BaseStorageFile? backingFile) : this(path, containerPath, entry)
			=> this.backingFile = backingFile;

		public static string? GetContainerPath(string path)
		{
			// The archive is the first part of the path that has an archive extension and isn't a folder
			for (var end = path.IndexOf('\\'); ; end = path.IndexOf('\\', end + 1))
			{
				var part = end is -1 ? path : path[..end];
				if (FileExtensionHelpers.IsBrowsableZipFile(part, out _) && !IO.Directory.Exists(part))
					return part;

				if (end is -1)
					return null;
			}
		}

		public static bool IsZipPath([NotNullWhen(true)] string? path, bool includeRoot = true)
			=> path is not null && GetContainerPath(path) is { } containerPath && (includeRoot || containerPath.Length < path.Length);

		public async Task<long> GetUncompressedSize()
		{
			long uncompressedSize = 0;
			using SevenZipExtractor? zipFile = await FilesystemTasks.WrapNullable(async () =>
			{
				var arch = await OpenZipFileAsync();
				return arch?.ArchiveFileData is null ? null : arch; // Force load archive (1665013614u)
			});

			if (zipFile is not null)
			{
				foreach (var info in zipFile.ArchiveFileData.Where(x => !x.IsDirectory))
				{
					uncompressedSize += (long)info.Size;
				}
			}

			return uncompressedSize;
		}

		private static ConcurrentDictionary<string, Task<bool>> defaultAppDict = new();
		public static async Task<bool> CheckDefaultZipApp(string filePath)
		{
			Func<Task<bool>> queryFileAssoc = async () =>
			{
				var assoc = await Win32Helper.GetDefaultFileAssociationAsync(filePath);
				if (assoc is not null)
				{
					return Constants.Distributions.KnownAppNames.Any(x => assoc.StartsWith(x, StringComparison.OrdinalIgnoreCase))
						|| assoc == Package.Current.Id.FamilyName
						|| assoc.EndsWith("Files.exe", StringComparison.OrdinalIgnoreCase)
						|| assoc.Equals(IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase);
				}
				return true;
			};
			var ext = IO.Path.GetExtension(filePath)?.ToLowerInvariant();
			return await defaultAppDict.GetAsync(ext ?? "", queryFileAssoc);
		}

		public static IAsyncOperation<BaseStorageFolder?> FromPathAsync(string path)
		{
			var containerPath = GetContainerPath(path);
			if (containerPath is not null && CheckAccess(containerPath))
			{
				return Task.FromResult<BaseStorageFolder?>(new ZipStorageFolder(path, containerPath)).AsAsyncOperation();
			}
			return Task.FromResult<BaseStorageFolder?>(null).AsAsyncOperation();
		}

		public static IAsyncOperation<BaseStorageFolder?> FromStorageFileAsync(BaseStorageFile file)
			=> AsyncInfo.Run<BaseStorageFolder?>(async (cancellationToken) => await CheckAccess(file) ? new ZipStorageFolder(file) : null);

		public override IAsyncOperation<StorageFolder> ToStorageFolderAsync() => throw new NotSupportedException();

		public override bool IsEqual(IStorageItem item) => item?.Path == Path;
		public override bool IsOfType(StorageItemTypes type) => type == StorageItemTypes.Folder;

		public override IAsyncOperation<IndexedState> GetIndexedStateAsync() => Task.FromResult(IndexedState.NotIndexed).AsAsyncOperation();

		public override IAsyncOperation<BaseStorageFolder?> GetParentAsync() => throw new NotSupportedException();

		private async Task<BaseBasicProperties> GetBasicProperties()
		{
			// A folder that was listed already knows its own entry, which is empty if the archive has none
			if (listedEntry is { } ownEntry)
				return ownEntry.FileName is null ? new BaseBasicProperties() : new ZipFolderBasicProperties(ownEntry);

			using SevenZipExtractor? zipFile = await OpenZipFileAsync();
			if (zipFile is null || zipFile.ArchiveFileData is null)
			{
				return new BaseBasicProperties();
			}
			//zipFile.IsStreamOwner = true;
			var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
			return entry.FileName is null
				? new BaseBasicProperties()
				: new ZipFolderBasicProperties(entry);
		}
		private Task<BaseBasicProperties> GetBasicPropertiesWithEncodingAsync()
		{
			return Task.Run(() =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var normalizedTarget = Path.TrimEnd('\\', '/');

				foreach (ZipEntry entry in zipFile)
				{
					var entryPath = System.IO.Path.Combine(System.IO.Path.GetFullPath(containerPath), entry.Name.Replace("/", "\\"));
					var normalizedEntry = entryPath.TrimEnd('\\', '/');

					if (normalizedEntry.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
						return new ZipFolderBasicPropertiesWithEncoding(entry);
				}

				return new BaseBasicProperties();
			});
		}

		public override IAsyncOperation<BaseBasicProperties> GetBasicPropertiesAsync()
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				if (Path == containerPath)
				{
					var zipFile = new SystemStorageFile(await StorageFile.GetFileFromPathAsync(Path));
					return await zipFile.GetBasicPropertiesAsync();
				}

				if (CurrentEncoding is not null)
					return await GetBasicPropertiesWithEncodingAsync();

				return await GetBasicProperties();
			});
		}

		public override IAsyncOperation<IStorageItem?> GetItemAsync(string name)
		{
			if (CurrentEncoding is not null)
				return GetItemWithEncodingAsync(name);

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IStorageItem?>(async () =>
			{
				using SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}
				//zipFile.IsStreamOwner = true;

				var filePath = System.IO.Path.Combine(Path, name);

				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == filePath);
				if (entry.FileName is null)
				{
					return null;
				}

				if (entry.IsDirectory)
				{
					var folder = new ZipStorageFolder(filePath, containerPath, entry, backingFile);
					((IPasswordProtectedItem)folder).CopyFrom(this);
					return folder;
				}

				var file = new ZipStorageFile(filePath, containerPath, entry, backingFile);
				((IPasswordProtectedItem)file).CopyFrom(this);
				file.CurrentEncoding = CurrentEncoding;
				return file;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncOperation<IStorageItem?> GetItemWithEncodingAsync(string name)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IStorageItem?>(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetPath = System.IO.Path.Combine(Path, name);
				var normalizedTarget = targetPath.TrimEnd('\\', '/');
				bool foundChild = false;

				foreach (ZipEntry entry in zipFile)
				{
					var entryPath = System.IO.Path.Combine(System.IO.Path.GetFullPath(containerPath), entry.Name.Replace("/", "\\"));
					var normalizedEntry = entryPath.TrimEnd('\\', '/');

					if (normalizedEntry.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
					{
						if (entry.IsDirectory)
						{
							var folder = new ZipStorageFolder(targetPath, containerPath, backingFile);
							((IPasswordProtectedItem)folder).CopyFrom(this);
							return folder;
						}
						else
						{
							var file = new ZipStorageFile(targetPath, containerPath, backingFile);
							((IPasswordProtectedItem)file).CopyFrom(this);
							file.CurrentEncoding = CurrentEncoding;
							return file;
						}
					}

					if (!foundChild && normalizedEntry.StartsWith(normalizedTarget + "\\", StringComparison.OrdinalIgnoreCase))
						foundChild = true;
				}

				// No exact match found; check if target is an implicit directory
				if (foundChild)
				{
					var folder = new ZipStorageFolder(targetPath, containerPath, backingFile);
					((IPasswordProtectedItem)folder).CopyFrom(this);
					return folder;
				}

				return null;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncOperation<IStorageItem?> TryGetItemAsync(string name)
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				try
				{
					return await GetItemAsync(name);
				}
				catch
				{
					return null;
				}
			});
		}
		public override IAsyncOperation<IReadOnlyList<IStorageItem>?> GetItemsAsync()
			=> AsyncInfo.Run((cancellationToken) => ReadItemsAsync(cancellationToken));

		private Task<IReadOnlyList<IStorageItem>?> ReadItemsAsync(CancellationToken cancellationToken)
		{
			if (CurrentEncoding is not null)
				return ReadItemsWithEncodingAsync(cancellationToken);

			return SafetyExtensions.Wrap<IReadOnlyList<IStorageItem>?>(async () =>
			{
				using SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}
				//zipFile.IsStreamOwner = true;
				var items = new List<IStorageItem>();
				var itemsByPath = new Dictionary<string, IStorageItem>();
				foreach (var entry in zipFile.GetArchiveFileData(containerPath)) // Returns all items recursively
				{
					cancellationToken.ThrowIfCancellationRequested();

					string winPath = System.IO.Path.Combine(System.IO.Path.GetFullPath(containerPath), entry.FileName);
					if (winPath.StartsWith(Path.WithEnding("\\"), StringComparison.Ordinal)) // Child of self
					{
						var split = winPath.Substring(Path.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
						if (split.Length > 0)
						{
							if (entry.IsDirectory || split.Length > 1) // Not all folders have a ZipEntry
							{
								var itemPath = System.IO.Path.Combine(Path, split[0]);
								if (!itemsByPath.TryGetValue(itemPath, out var item))
								{
									var folder = new ZipStorageFolder(itemPath, containerPath, entry, backingFile) { listedEntry = default(ArchiveFileInfo) };
									((IPasswordProtectedItem)folder).CopyFrom(this);
									itemsByPath.Add(itemPath, item = folder);
									items.Add(folder);
								}

								// Folders without an entry of their own keep the empty one
								if (item is ZipStorageFolder { listedEntry.FileName: null } listedFolder && System.IO.Path.Combine(containerPath, entry.FileName) == itemPath)
									listedFolder.listedEntry = entry;
							}
							else
							{
								var file = new ZipStorageFile(winPath, containerPath, entry, backingFile);
								((IPasswordProtectedItem)file).CopyFrom(this);
								file.CurrentEncoding = CurrentEncoding;
								itemsByPath.TryAdd(winPath, file);
								items.Add(file);
							}
						}
					}
				}
				return items;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync);
		}

		private Task<IReadOnlyList<IStorageItem>?> ReadItemsWithEncodingAsync(CancellationToken cancellationToken)
		{
			return SafetyExtensions.Wrap<IReadOnlyList<IStorageItem>?>(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var items = new List<IStorageItem>();
				var itemPaths = new HashSet<string>();
				var dirPrefix = Path.WithEnding("\\");

				foreach (ZipEntry entry in zipFile)
				{
					cancellationToken.ThrowIfCancellationRequested();

					string winPath = System.IO.Path.Combine(System.IO.Path.GetFullPath(containerPath), entry.Name.Replace("/", "\\"));
					if (!winPath.StartsWith(dirPrefix, StringComparison.Ordinal) || ArchiveEntryHelpers.HasParentSegment(entry.Name))
						continue;

					var split = winPath.Substring(Path.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
					if (split.Length <= 0)
						continue;

					if (entry.IsDirectory || split.Length > 1) // Not all folders have a ZipEntry
					{
						var itemPath = System.IO.Path.Combine(Path, split[0]);
						if (itemPaths.Add(itemPath))
						{
							var folder = new ZipStorageFolder(itemPath, containerPath, backingFile);
							((IPasswordProtectedItem)folder).CopyFrom(this);
							items.Add(folder);
						}
					}
					else
					{
						var file = new ZipStorageFile(winPath, containerPath, backingFile);
						((IPasswordProtectedItem)file).CopyFrom(this);
						file.CurrentEncoding = CurrentEncoding;
						itemPaths.Add(winPath);
						items.Add(file);
					}

				}
				return items;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync);
		}

		public override IAsyncOperation<IReadOnlyList<IStorageItem>?> GetItemsAsync(uint startIndex, uint maxItemsToRetrieve)
			=> AsyncInfo.Run<IReadOnlyList<IStorageItem>?>(async (cancellationToken) =>
			{
				// Later pages are taken from the list that was read for the first page
				// Opening an archive blocks the thread, so another one is used to let the caller leave
				if (startIndex == 0 || pagedItems is null)
					pagedItems = await Task.Run(() => ReadItemsAsync(cancellationToken), cancellationToken)
						?? throw new InvalidDataException($"The archive '{containerPath}' could not be read.");
				var page = pagedItems.Skip((int)startIndex).Take((int)maxItemsToRetrieve).ToList();
				if (page.Count == 0)
					pagedItems = null;

				return page;
			});

		public override IAsyncOperation<BaseStorageFile?> GetFileAsync(string name)
			=> AsyncInfo.Run<BaseStorageFile?>(async (cancellationToken) => await GetItemAsync(name) as ZipStorageFile);
		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync()
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFile>?>(async (cancellationToken) =>
			{
				var items = await GetItemsAsync();
				return items?.OfType<ZipStorageFile>().ToList();
			});
		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync(CommonFileQuery query)
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFile>?>(async (cancellationToken) => await GetFilesAsync());
		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync(CommonFileQuery query, uint startIndex, uint maxItemsToRetrieve)
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFile>?>(async (cancellationToken) =>
			{
				var files = await GetFilesAsync()
					?? throw new InvalidDataException($"The archive '{containerPath}' could not be read.");
				return files.Skip((int)startIndex).Take((int)maxItemsToRetrieve).ToList();
			});

		public override IAsyncOperation<BaseStorageFolder?> GetFolderAsync(string name)
			=> AsyncInfo.Run<BaseStorageFolder?>(async (cancellationToken) => await GetItemAsync(name) as ZipStorageFolder);
		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync()
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFolder>?>(async (cancellationToken) =>
			{
				var items = await GetItemsAsync();
				return items?.OfType<ZipStorageFolder>().ToList();
			});
		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync(CommonFolderQuery query)
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFolder>?>(async (cancellationToken) => await GetFoldersAsync());
		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync(CommonFolderQuery query, uint startIndex, uint maxItemsToRetrieve)
		{
			return AsyncInfo.Run<IReadOnlyList<BaseStorageFolder>?>(async (cancellationToken) =>
			{
				var items = await GetFoldersAsync()
					?? throw new InvalidDataException($"The archive '{containerPath}' could not be read.");
				return items.Skip((int)startIndex).Take((int)maxItemsToRetrieve).ToList();
			});
		}

		public override IAsyncOperation<BaseStorageFile?> CreateFileAsync(string desiredName)
			=> CreateFileAsync(desiredName, CreationCollisionOption.FailIfExists);
		public override IAsyncOperation<BaseStorageFile?> CreateFileAsync(string desiredName, CreationCollisionOption options)
			=> CreateFileAsync(new MemoryStream(), desiredName, options);

		public override IAsyncOperation<BaseStorageFolder?> CreateFolderAsync(string desiredName)
			=> CreateFolderAsync(desiredName, CreationCollisionOption.FailIfExists);
		public override IAsyncOperation<BaseStorageFolder?> CreateFolderAsync(string desiredName, CreationCollisionOption options)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<BaseStorageFolder?>(async () =>
			{
				var zipDesiredName = System.IO.Path.Combine(Path, desiredName);
				var item = await GetItemAsync(desiredName);
				if (item is not null)
				{
					if (options != CreationCollisionOption.ReplaceExisting)
					{
						return null;
					}
					await item.DeleteAsync();
				}

				using (var ms = new MemoryStream())
				{
					await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.Read)
						?? throw new IOException($"The archive '{containerPath}' could not be opened for reading."))
					{
						SevenZipCompressor compressor = new SevenZipCompressor() { CompressionMode = CompressionMode.Append };
						compressor.CustomParameters.Add("cu", "on");
						compressor.SetFormatFromExistingArchive(archiveStream);
						var fileName = IO.Path.GetRelativePath(containerPath, zipDesiredName);
						await compressor.CompressStreamDictionaryAsync(archiveStream, new Dictionary<string, Stream?>() { { fileName, null } }, Password, ms);
					}
					await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.ReadWrite)
						?? throw new IOException($"The archive '{containerPath}' could not be opened for writing."))
					{
						ms.Position = 0;
						await ms.CopyToAsync(archiveStream);
						await ms.FlushAsync();
						archiveStream.SetLength(archiveStream.Position);
					}
				}

				var folder = new ZipStorageFolder(zipDesiredName, containerPath, backingFile);
				((IPasswordProtectedItem)folder).CopyFrom(this);
				return folder;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncOperation<BaseStorageFolder?> MoveAsync(IStorageFolder destinationFolder) => throw new NotSupportedException();
		public override IAsyncOperation<BaseStorageFolder?> MoveAsync(IStorageFolder destinationFolder, NameCollisionOption option) => throw new NotSupportedException();

		public override IAsyncAction RenameAsync(string desiredName) => RenameAsync(desiredName, NameCollisionOption.FailIfExists);
		public override IAsyncAction RenameAsync(string desiredName, NameCollisionOption option)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.WrapAsync(async () =>
			{
				if (Path == containerPath)
				{
					if (backingFile is not null)
					{
						await backingFile.RenameAsync(desiredName, option);
					}
					else
					{
						var parentPath = IO.Path.GetDirectoryName(Path) ?? throw new InvalidOperationException("The archive path has no parent.");
						var fileName = IO.Path.Combine(parentPath, desiredName);
						PInvoke.MoveFileFromApp(Path, fileName);
					}
				}
				else
				{
					var index = await FetchZipIndex()
						?? throw new InvalidDataException($"The archive '{containerPath}' could not be read.");
					if (index.IsEmpty())
					{
						return;
					}
					using (var ms = new MemoryStream())
					{
						await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.Read)
							?? throw new IOException($"The archive '{containerPath}' could not be opened for reading."))
						{
							SevenZipCompressor compressor = new SevenZipCompressor() { CompressionMode = CompressionMode.Append };
							compressor.CustomParameters.Add("cu", "on");
							compressor.SetFormatFromExistingArchive(archiveStream);
							var folderKey = IO.Path.GetRelativePath(containerPath, Path);
							var parentPath = IO.Path.GetDirectoryName(folderKey)
								?? throw new InvalidOperationException("The archive entry has no parent.");
							var folderDes = IO.Path.Combine(parentPath, desiredName);
							var entriesMap = new Dictionary<int, string>(index.Select(x => new KeyValuePair<int, string>(x.Index,
								IO.Path.Combine(folderDes, IO.Path.GetRelativePath(folderKey, x.Key)))));
							await compressor.ModifyArchiveAsync(archiveStream, entriesMap, Password, ms);
						}
						await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.ReadWrite)
							?? throw new IOException($"The archive '{containerPath}' could not be opened for writing."))
						{
							ms.Position = 0;
							await ms.CopyToAsync(archiveStream);
							await ms.FlushAsync();
							archiveStream.SetLength(archiveStream.Position);
						}
					}
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncAction DeleteAsync() => DeleteAsync(StorageDeleteOption.Default);
		public override IAsyncAction DeleteAsync(StorageDeleteOption option)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.WrapAsync(async () =>
			{
				if (Path == containerPath)
				{
					if (backingFile is not null)
					{
						await backingFile.DeleteAsync();
					}
					else if (option == StorageDeleteOption.PermanentDelete)
					{
						PInvoke.DeleteFileFromApp(Path);
					}
					else
					{
						throw new NotSupportedException("Moving to recycle bin is not supported.");
					}
				}
				else
				{
					var index = await FetchZipIndex()
						?? throw new InvalidDataException($"The archive '{containerPath}' could not be read.");
					if (index.IsEmpty())
					{
						return;
					}
					using (var ms = new MemoryStream())
					{
						await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.Read)
							?? throw new IOException($"The archive '{containerPath}' could not be opened for reading."))
						{
							SevenZipCompressor compressor = new SevenZipCompressor() { CompressionMode = CompressionMode.Append };
							compressor.CustomParameters.Add("cu", "on");
							compressor.SetFormatFromExistingArchive(archiveStream);
							var entriesMap = new Dictionary<int, string?>(index.Select(x => new KeyValuePair<int, string?>(x.Index, null)));
							await compressor.ModifyArchiveAsync(archiveStream, entriesMap, Password, ms);
						}
						await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.ReadWrite)
							?? throw new IOException($"The archive '{containerPath}' could not be opened for writing."))
						{
							ms.Position = 0;
							await ms.CopyToAsync(archiveStream);
							await ms.FlushAsync();
							archiveStream.SetLength(archiveStream.Position);
						}
					}
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override bool AreQueryOptionsSupported(QueryOptions queryOptions) => false;
		public override bool IsCommonFileQuerySupported(CommonFileQuery query) => false;
		public override bool IsCommonFolderQuerySupported(CommonFolderQuery query) => false;

		public override StorageItemQueryResult CreateItemQuery() => throw new NotSupportedException();
		public override BaseStorageItemQueryResult CreateItemQueryWithOptions(QueryOptions queryOptions) => new(this, queryOptions);

		public override StorageFileQueryResult CreateFileQuery() => throw new NotSupportedException();
		public override StorageFileQueryResult CreateFileQuery(CommonFileQuery query) => throw new NotSupportedException();
		public override BaseStorageFileQueryResult CreateFileQueryWithOptions(QueryOptions queryOptions) => new(this, queryOptions);

		public override StorageFolderQueryResult CreateFolderQuery() => throw new NotSupportedException();
		public override StorageFolderQueryResult CreateFolderQuery(CommonFolderQuery query) => throw new NotSupportedException();
		public override BaseStorageFolderQueryResult CreateFolderQueryWithOptions(QueryOptions queryOptions) => new(this, queryOptions);

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode)
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				if (Path != containerPath)
				{
					return null;
				}
				var zipFile = await StorageFile.GetFileFromPathAsync(Path);
				return await zipFile.GetThumbnailAsync(mode);
			});
		}
		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize)
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				if (Path != containerPath)
				{
					return null;
				}
				var zipFile = await StorageFile.GetFileFromPathAsync(Path);
				return await zipFile.GetThumbnailAsync(mode, requestedSize);
			});
		}
		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize, ThumbnailOptions options)
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				if (Path != containerPath)
				{
					return null;
				}
				var zipFile = await StorageFile.GetFileFromPathAsync(Path);
				return await zipFile.GetThumbnailAsync(mode, requestedSize, options);
			});
		}

		private static bool CheckAccess(string path)
		{
			return SafetyExtensions.IgnoreExceptions(() =>
			{
				var hFile = Win32Helper.OpenFileForRead(path);
				if (hFile.IsInvalid)
				{
					return false;
				}
				using var stream = new FileStream(hFile, FileAccess.Read);
				return CheckAccess(stream);
			});
		}
		private static bool CheckAccess(Stream stream)
		{
			try
			{
				using (SevenZipExtractor zipFile = new SevenZipExtractor(stream))
				{
					//zipFile.IsStreamOwner = false;
					return zipFile.ArchiveFileData is not null;
				}
			}
			catch (SevenZipOpenFailedException ex)
			{
				return ex.Result == OperationResult.WrongPassword;
			}
			catch
			{
				return false;
			}
		}
		private static async Task<bool> CheckAccess(BaseStorageFile file)
		{
			return await SafetyExtensions.IgnoreExceptions(async () =>
			{
				using var stream = await file.OpenReadAsync()
					?? throw new IOException("The archive could not be opened for reading.");
				return CheckAccess(stream.AsStream());
			});
		}

		public static Task<bool> InitArchive(string path, OutArchiveFormat format)
		{
			return SafetyExtensions.IgnoreExceptions(() =>
			{
				var hFile = Win32Helper.OpenFileForRead(path, true);
				if (hFile.IsInvalid)
				{
					return Task.FromResult(false);
				}
				using var stream = new FileStream(hFile, FileAccess.ReadWrite);
				return InitArchive(stream, format);
			});
		}
		public static Task<bool> InitArchive(IStorageFile file, OutArchiveFormat format)
		{
			return SafetyExtensions.IgnoreExceptions(async () =>
			{
				using var fileStream = await file.OpenAsync(FileAccessMode.ReadWrite);
				await using var stream = fileStream.AsStream();
				return await InitArchive(stream, format);
			});
		}
		private static async Task<bool> InitArchive(Stream stream, OutArchiveFormat format)
		{
			stream.SetLength(0);
			var compressor = new SevenZipCompressor()
			{
				CompressionMode = CompressionMode.Create,
				ArchiveFormat = format
			};
			compressor.CustomParameters.Add("cu", "on");
			await compressor.CompressStreamDictionaryAsync(stream, new Dictionary<string, Stream>());
			await stream.FlushAsync();
			return true;
		}

		public async Task<bool> ValidateCredentialsAsync()
		{
			try
			{
				using SevenZipExtractor? zipFile = await OpenZipFileAsync();
				return zipFile?.ArchiveFileData is not null;
			}
			catch (Exception) // SevenZipOpenFailedException(WrongPassword) for bad credentials; IO exceptions (e.g. archive deleted meanwhile) equally mean the credentials can't be verified
			{
				return false;
			}
		}

		private IAsyncOperation<SevenZipExtractor?> OpenZipFileAsync()
		{
			return AsyncInfo.Run<SevenZipExtractor?>(async (cancellationToken) =>
			{
				var zipFile = await OpenZipFileAsync(FileAccessMode.Read);
				return zipFile is not null ? new SevenZipExtractor(zipFile, Password) : null;
			});
		}

		private IAsyncOperation<Stream?> OpenZipFileAsync(FileAccessMode accessMode)
		{
			return AsyncInfo.Run<Stream?>(async (cancellationToken) =>
			{
				bool readWrite = accessMode is FileAccessMode.ReadWrite;
				if (backingFile is not null)
				{
					var stream = await backingFile.OpenAsync(accessMode);
					return stream?.AsStream();
				}
				else
				{
					var hFile = Win32Helper.OpenFileForRead(containerPath, readWrite);
					return hFile.IsInvalid ? null : new FileStream(hFile, readWrite ? FileAccess.ReadWrite : FileAccess.Read);
				}
			});
		}

		private async Task<IEnumerable<(int Index, string Key)>?> FetchZipIndex()
		{
			using (SevenZipExtractor? zipFile = await OpenZipFileAsync())
			{
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}
				//zipFile.IsStreamOwner = true;
				return zipFile.GetArchiveFileData(containerPath).Where(x => System.IO.Path.Combine(containerPath, x.FileName).IsSubPathOf(Path)).Select(e => (e.Index, e.FileName));
			}
		}

		public IAsyncOperation<BaseStorageFile?> CreateFileAsync(Stream contents, string desiredName)
			=> CreateFileAsync(new MemoryStream(), desiredName, CreationCollisionOption.FailIfExists);

		public IAsyncOperation<BaseStorageFile?> CreateFileAsync(Stream contents, string desiredName, CreationCollisionOption options)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<BaseStorageFile?>(async () =>
			{
				var zipDesiredName = System.IO.Path.Combine(Path, desiredName);
				var item = await GetItemAsync(desiredName);
				if (item is not null)
				{
					if (options != CreationCollisionOption.ReplaceExisting)
					{
						return null;
					}
					await item.DeleteAsync();
				}

				using (var ms = new MemoryStream())
				{
					await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.Read)
						?? throw new IOException($"The archive '{containerPath}' could not be opened for reading."))
					{
						SevenZipCompressor compressor = new SevenZipCompressor() { CompressionMode = CompressionMode.Append };
						compressor.CustomParameters.Add("cu", "on");
						compressor.SetFormatFromExistingArchive(archiveStream);
						var fileName = IO.Path.GetRelativePath(containerPath, zipDesiredName);
						await compressor.CompressStreamDictionaryAsync(archiveStream, new Dictionary<string, Stream>() { { fileName, contents } }, Password, ms);
					}
					await using (var archiveStream = await OpenZipFileAsync(FileAccessMode.ReadWrite)
						?? throw new IOException($"The archive '{containerPath}' could not be opened for writing."))
					{
						ms.Position = 0;
						await ms.CopyToAsync(archiveStream);
						await ms.FlushAsync();
						archiveStream.SetLength(archiveStream.Position);
					}
				}

				var file = new ZipStorageFile(zipDesiredName, containerPath, backingFile);
				((IPasswordProtectedItem)file).CopyFrom(this);
				file.CurrentEncoding = CurrentEncoding;
				return file;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private sealed partial class ZipFolderBasicProperties : BaseBasicProperties
		{
			private ArchiveFileInfo entry;

			public ZipFolderBasicProperties(ArchiveFileInfo entry) => this.entry = entry;

			public override DateTimeOffset DateModified => entry.LastWriteTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.LastWriteTime;

			public override DateTimeOffset DateCreated => entry.CreationTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.CreationTime;

			public override ulong Size => entry.Size;
		}

		private sealed partial class ZipFolderBasicPropertiesWithEncoding : BaseBasicProperties
		{
			private ZipEntry entry;

			public ZipFolderBasicPropertiesWithEncoding(ZipEntry entry) => this.entry = entry;

			public override DateTimeOffset DateModified => entry.DateTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.DateTime;

			public override DateTimeOffset DateCreated => DateTimeOffset.MinValue;

			public override ulong Size => (ulong)entry.Size;
		}
	}
}
