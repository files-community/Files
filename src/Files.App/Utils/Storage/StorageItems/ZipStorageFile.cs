// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using ICSharpCode.SharpZipLib.Zip;
using SevenZip;
using System.IO;
using System.Text;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Windows.Win32;
using IO = System.IO;

namespace Files.App.Utils.Storage
{
	public sealed partial class ZipStorageFile : BaseStorageFile, IPasswordProtectedItem
	{
		private readonly string containerPath;
		private readonly BaseStorageFile? backingFile;
		private readonly ArchiveFileInfo? entry;

		public override string Path { get; }
		public override string Name { get; }
		public override string DisplayName => Name;
		public override string ContentType => "application/octet-stream";
		public override string FileType => IO.Path.GetExtension(Name);
		public override string FolderRelativeId => $"0\\{Name}";

		public override string DisplayType
		{
			get
			{
				var itemType = Strings.File.GetLocalizedResource();
				if (Name.Contains('.', StringComparison.Ordinal))
				{
					itemType = FileType.Trim('.') + " " + itemType;
				}
				return itemType;
			}
		}

		public override DateTimeOffset DateCreated { get; }
		public override Windows.Storage.FileAttributes Attributes => Windows.Storage.FileAttributes.Normal | Windows.Storage.FileAttributes.ReadOnly;

		private IStorageItemExtraProperties? properties;
		public override IStorageItemExtraProperties Properties => properties ??= new BaseBasicStorageItemExtraProperties(this);

		public StorageCredential? Credentials { get; set; } = new();
		private string Password => Credentials?.Password
			?? throw new InvalidOperationException("Archive credentials are not available.");

		internal Encoding? CurrentEncoding { get; set; }

		public Func<IPasswordProtectedItem, Task<StorageCredential>>? PasswordRequestedCallback { get; set; }

		public ZipStorageFile(string path, string containerPath)
		{
			Name = IO.Path.GetFileName(path.TrimEnd('\\', '/'));
			Path = path;
			this.containerPath = containerPath;
		}
		public ZipStorageFile(string path, string containerPath, BaseStorageFile? backingFile) : this(path, containerPath)
			=> this.backingFile = backingFile;
		public ZipStorageFile(string path, string containerPath, ArchiveFileInfo entry) : this(path, containerPath)
		{
			this.entry = entry;
			DateCreated = entry.CreationTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.CreationTime;
		}
		public ZipStorageFile(string path, string containerPath, ArchiveFileInfo entry, BaseStorageFile? backingFile) : this(path, containerPath, entry)
			=> this.backingFile = backingFile;

		public override IAsyncOperation<StorageFile> ToStorageFileAsync()
			=> StorageFile.CreateStreamedFileAsync(
				Name,
				CurrentEncoding is not null && Path != containerPath
					? ZipDataStreamingHandlerWithEncoding(Path)
					: ZipDataStreamingHandler(Path),
				null
			);

		public static IAsyncOperation<BaseStorageFile?> FromPathAsync(string path)
		{
			var containerPath = ZipStorageFolder.GetContainerPath(path);
			if (containerPath is null)
				return Task.FromResult<BaseStorageFile?>(null).AsAsyncOperation();

			if (path == containerPath)
				return Task.FromResult<BaseStorageFile?>(null).AsAsyncOperation(); // Root

			if (CheckAccess(containerPath))
			{
				var file = new ZipStorageFile(path, containerPath);
				if (ZipStorageFolder.TryGetEncodingForContainerPath(containerPath, out var encoding))
					file.CurrentEncoding = encoding;
				return Task.FromResult<BaseStorageFile?>(file).AsAsyncOperation();
			}
			return Task.FromResult<BaseStorageFile?>(null).AsAsyncOperation();
		}

		public override bool IsEqual(IStorageItem item) => item?.Path == Path;
		public override bool IsOfType(StorageItemTypes type) => type is StorageItemTypes.File;

		public override IAsyncOperation<BaseStorageFolder?> GetParentAsync() => throw new NotSupportedException();
		public override IAsyncOperation<BaseBasicProperties> GetBasicPropertiesAsync()
		{
			return AsyncInfo.Run(async (cancellationToken) =>
			{
				if (CurrentEncoding is not null && Path != containerPath)
					return await GetBasicPropertiesWithEncodingAsync();

				return await GetBasicProperties();
			});
		}

		public override IAsyncOperation<IRandomAccessStream?> OpenAsync(FileAccessMode accessMode)
		{
			if (CurrentEncoding is not null && Path != containerPath)
				return OpenWithEncodingAsync(accessMode);

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IRandomAccessStream?>(async () =>
			{
				bool rw = accessMode is FileAccessMode.ReadWrite;
				if (Path == containerPath)
				{
					if (backingFile is not null)
					{
						return await backingFile.OpenAsync(accessMode);
					}

					var file = Win32Helper.OpenFileForRead(containerPath, rw);
					return file.IsInvalid ? null : new FileStream(file, rw ? FileAccess.ReadWrite : FileAccess.Read).AsRandomAccessStream();
				}

				if (!rw)
				{
					SevenZipExtractor? zipFile = await OpenZipFileAsync();
					if (zipFile is null || zipFile.ArchiveFileData is null)
					{
						return null;
					}

					//zipFile.IsStreamOwner = true;
					var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);

					if (entry.FileName is not null)
					{
						var ms = new MemoryStream();
						await zipFile.ExtractFileAsync(entry.Index, ms);
						ms.Position = 0;
						return new NonSeekableRandomAccessStreamForRead(ms, entry.Size)
						{
							DisposeCallback = () => zipFile.Dispose()
						};
					}
					return null;
				}

				throw new NotSupportedException("Can't open zip file as RW");
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncOperation<IRandomAccessStream?> OpenWithEncodingAsync(FileAccessMode accessMode)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IRandomAccessStream?>(async () =>
			{
				bool rw = accessMode is FileAccessMode.ReadWrite;
				if (rw)
					throw new NotSupportedException("Can't open zip file as RW");

				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetName = GetEntryRelativePath();

				foreach (ZipEntry entry in zipFile)
				{
					if (!entry.IsFile)
						continue;

					if (string.Equals(entry.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase))
					{
						var ms = new MemoryStream();
						using (var zipStream = zipFile.GetInputStream(entry))
						{
							zipStream.CopyTo(ms);
						}
						ms.Position = 0;
						return new NonSeekableRandomAccessStreamForRead(ms, (ulong)entry.Size);
					}
				}

				return null;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncOperation<IRandomAccessStream?> OpenAsync(FileAccessMode accessMode, StorageOpenOptions options)
			=> OpenAsync(accessMode);

		public override IAsyncOperation<IRandomAccessStreamWithContentType?> OpenReadAsync()
		{
			if (CurrentEncoding is not null && Path != containerPath)
				return OpenReadWithEncodingAsync();

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IRandomAccessStreamWithContentType?>(async () =>
			{
				if (Path == containerPath)
				{
					if (backingFile is not null)
					{
						return await backingFile.OpenReadAsync();
					}

					var hFile = Win32Helper.OpenFileForRead(containerPath);
					return hFile.IsInvalid ? null : new StreamWithContentType(new FileStream(hFile, FileAccess.Read).AsRandomAccessStream());
				}

				SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}

				//zipFile.IsStreamOwner = true;
				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
				if (entry.FileName is null)
				{
					return null;
				}

				var ms = new MemoryStream();
				await zipFile.ExtractFileAsync(entry.Index, ms);
				ms.Position = 0;
				var nsStream = new NonSeekableRandomAccessStreamForRead(ms, entry.Size)
				{
					DisposeCallback = () => zipFile.Dispose()
				};
				return new StreamWithContentType(nsStream);
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncOperation<IRandomAccessStreamWithContentType?> OpenReadWithEncodingAsync()
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IRandomAccessStreamWithContentType?>(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetName = GetEntryRelativePath();

				foreach (ZipEntry entry in zipFile)
				{
					if (!entry.IsFile)
						continue;

					if (string.Equals(entry.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase))
					{
						var ms = new MemoryStream();
						using (var zipStream = zipFile.GetInputStream(entry))
						{
							zipStream.CopyTo(ms);
						}
						ms.Position = 0;
						var nsStream = new NonSeekableRandomAccessStreamForRead(ms, (ulong)entry.Size);
						return new StreamWithContentType(nsStream);
					}
				}
				return null;

			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncOperation<IInputStream?> OpenSequentialReadAsync()
		{
			if (CurrentEncoding is not null && Path != containerPath)
				return OpenSequentialReadWithEncodingAsync();

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IInputStream?>(async () =>
			{
				if (Path == containerPath)
				{
					if (backingFile is not null)
					{
						return await backingFile.OpenSequentialReadAsync();
					}

					var hFile = Win32Helper.OpenFileForRead(containerPath);
					return hFile.IsInvalid ? null : new FileStream(hFile, FileAccess.Read).AsInputStream();
				}

				SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}
				//zipFile.IsStreamOwner = true;
				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
				if (entry.FileName is null)
				{
					return null;
				}

				var ms = new MemoryStream();
				await zipFile.ExtractFileAsync(entry.Index, ms);
				ms.Position = 0;
				return new NonSeekableRandomAccessStreamForRead(ms, entry.Size)
				{
					DisposeCallback = () => zipFile.Dispose()
				};
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncOperation<IInputStream?> OpenSequentialReadWithEncodingAsync()
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<IInputStream?>(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetName = GetEntryRelativePath();

				foreach (ZipEntry entry in zipFile)
				{
					if (!entry.IsFile)
						continue;

					if (string.Equals(entry.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase))
					{
						var ms = new MemoryStream();
						using (var zipStream = zipFile.GetInputStream(entry))
						{
							zipStream.CopyTo(ms);
						}
						ms.Position = 0;
						return new NonSeekableRandomAccessStreamForRead(ms, (ulong)entry.Size);
					}
				}

				return null;
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncOperation<StorageStreamTransaction> OpenTransactedWriteAsync()
			=> throw new NotSupportedException();
		public override IAsyncOperation<StorageStreamTransaction> OpenTransactedWriteAsync(StorageOpenOptions options)
			=> throw new NotSupportedException();

		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder)
			=> CopyAsync(destinationFolder, Name, NameCollisionOption.FailIfExists);
		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder, string desiredNewName)
			=> CopyAsync(destinationFolder, desiredNewName, NameCollisionOption.FailIfExists);
		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder, string desiredNewName, NameCollisionOption option)
		{
			if (CurrentEncoding is not null && Path != containerPath)
				return CopyWithEncodingAsync(destinationFolder, desiredNewName, option);

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<BaseStorageFile?>(async () =>
			{
				using SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return null;
				}

				//zipFile.IsStreamOwner = true;
				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
				if (entry.FileName is null)
				{
					return null;
				}

				var destFolder = destinationFolder.AsBaseStorageFolder()
					?? throw new NotSupportedException("The destination folder type is not supported.");

				if (destFolder is ICreateFileWithStream cwsf)
				{
					var ms = new MemoryStream();
					await zipFile.ExtractFileAsync(entry.Index, ms);
					ms.Position = 0;
					using var inStream = new NonSeekableRandomAccessStreamForRead(ms, entry.Size);
					var copiedFile = await cwsf.CreateFileAsync(inStream.AsStreamForRead(), desiredNewName, option.Convert());
					CopyZoneIdentifierTo(copiedFile?.Path);
					return copiedFile;
				}
				else
				{
					var destFile = await destFolder.CreateFileAsync(desiredNewName, option.Convert())
						?? throw new IOException($"Failed to create destination file '{desiredNewName}'.");

					await using (var outStream = await destFile.OpenStreamForWriteAsync())
					{
						await SafetyExtensions.WrapAsync(() => zipFile.ExtractFileAsync(entry.Index, outStream), async (_, exception) =>
						{
							await destFile.DeleteAsync();
							throw exception;
						});
					}
					CopyZoneIdentifierTo(destFile.Path);
					return destFile;
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncOperation<BaseStorageFile?> CopyWithEncodingAsync(IStorageFolder destinationFolder, string desiredNewName, NameCollisionOption option)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.Wrap<BaseStorageFile?>(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetName = GetEntryRelativePath();

				var entry = zipFile.Cast<ZipEntry>().FirstOrDefault(x => x.IsFile && string.Equals(x.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase));
				if (entry is null)
				{
					return null;
				}

				var destFolder = destinationFolder.AsBaseStorageFolder()
					?? throw new NotSupportedException("The destination folder type is not supported.");
				if (destFolder is ICreateFileWithStream cwsf)
				{
					var ms = new MemoryStream();
					using var zipStream = zipFile.GetInputStream(entry);
					zipStream.CopyTo(ms);
					ms.Position = 0;
					using var inStream = new NonSeekableRandomAccessStreamForRead(ms, (ulong)entry.Size);
					var copiedFile = await cwsf.CreateFileAsync(inStream.AsStreamForRead(), desiredNewName, option.Convert());
					CopyZoneIdentifierTo(copiedFile?.Path);
					return copiedFile;
				}
				else
				{
					var destFile = await destFolder.CreateFileAsync(desiredNewName, option.Convert())
						?? throw new IOException($"Failed to create destination file '{desiredNewName}'.");
					try
					{
						await using (var outStream = await destFile.OpenStreamForWriteAsync())
						using (var zipStream = zipFile.GetInputStream(entry))
						{
							zipStream.CopyTo(outStream);
						}
					}
					finally
					{
						// A file left partly written is marked too
						CopyZoneIdentifierTo(destFile.Path);
					}
					return destFile;
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}
		public override IAsyncAction CopyAndReplaceAsync(IStorageFile fileToReplace)
		{
			if (CurrentEncoding is not null && Path != containerPath)
				return CopyAndReplaceWithEncodingAsync(fileToReplace);

			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.WrapAsync(async () =>
			{
				using SevenZipExtractor? zipFile = await OpenZipFileAsync();
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return;
				}
				//zipFile.IsStreamOwner = true;
				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
				if (entry.FileName is null)
				{
					return;
				}

				using var hDestFile = fileToReplace.CreateSafeFileHandle(FileAccess.ReadWrite);
				try
				{
					await using (var outStream = new FileStream(hDestFile, FileAccess.Write))
					{
						await zipFile.ExtractFileAsync(entry.Index, outStream);
					}
				}
				finally
				{
					// A file left partly written is marked too
					CopyZoneIdentifierTo(fileToReplace.Path);
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		private IAsyncAction CopyAndReplaceWithEncodingAsync(IStorageFile fileToReplace)
		{
			return AsyncInfo.Run((cancellationToken) => SafetyExtensions.WrapAsync(async () =>
			{
				var encoding = CurrentEncoding
					?? throw new InvalidOperationException("The archive encoding has not been initialized.");
				using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

				if (!string.IsNullOrEmpty(Password))
					zipFile.Password = Password;

				var targetName = GetEntryRelativePath();

				foreach (ZipEntry entry in zipFile)
				{
					if (!entry.IsFile)
						continue;

					if (string.Equals(entry.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase))
					{
						using var hDestFile = fileToReplace.CreateSafeFileHandle(FileAccess.ReadWrite);
						try
						{
							await using (var outStream = new FileStream(hDestFile, FileAccess.Write))
							using (var zipStream = zipFile.GetInputStream(entry))
							{
								zipStream.CopyTo(outStream);
							}
						}
						finally
						{
							// A file left partly written is marked too
							CopyZoneIdentifierTo(fileToReplace.Path);
						}
						return;
					}
				}
			}, ((IPasswordProtectedItem)this).RetryWithCredentialsAsync));
		}

		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder)
			=> throw new NotSupportedException();
		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder, string desiredNewName)
			=> throw new NotSupportedException();
		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder, string desiredNewName, NameCollisionOption option)
			=> throw new NotSupportedException();
		public override IAsyncAction MoveAndReplaceAsync(IStorageFile fileToReplace)
			=> throw new NotSupportedException();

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
					var index = await FetchZipIndex();
					if (index < 0)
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
							var parentPath = IO.Path.GetDirectoryName(Path) ?? throw new InvalidOperationException("The archive entry has no parent.");
							var fileName = IO.Path.GetRelativePath(containerPath, IO.Path.Combine(parentPath, desiredName));
							await compressor.ModifyArchiveAsync(archiveStream, new Dictionary<int, string>() { { index, fileName } }, Password, ms);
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
					var index = await FetchZipIndex();
					if (index < 0)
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
							await compressor.ModifyArchiveAsync(archiveStream, new Dictionary<int, string?>() { { index, null } }, Password, ms);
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

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();
		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();
		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize, ThumbnailOptions options)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		// A file copied out of the archive keeps the archive's origin, e.g. that it was downloaded from the internet
		private void CopyZoneIdentifierTo(string? path)
		{
			if (!string.IsNullOrEmpty(path))
				Win32Helper.SetZoneIdentifier(path, Win32Helper.GetZoneIdentifier(containerPath));
		}

		private string GetEntryRelativePath()
		{
			var relative = Path.Substring(containerPath.Length).Trim('\\', '/');
			return relative.Replace('\\', '/');
		}

		private static bool CheckAccess(string path)
		{
			try
			{
				var hFile = Win32Helper.OpenFileForRead(path);
				if (hFile.IsInvalid)
				{
					return false;
				}
				using (SevenZipExtractor zipFile = new SevenZipExtractor(new FileStream(hFile, FileAccess.Read)))
				{
					//zipFile.IsStreamOwner = true;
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

		private async Task<int> FetchZipIndex()
		{
			using (SevenZipExtractor? zipFile = await OpenZipFileAsync())
			{
				if (zipFile is null || zipFile.ArchiveFileData is null)
				{
					return -1;
				}
				//zipFile.IsStreamOwner = true;
				var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);
				if (entry.FileName is not null)
				{
					return entry.Index;
				}
				return -1;
			}
		}

		private async Task<BaseBasicProperties> GetBasicProperties()
		{
			// The entry the file was listed from already has its properties
			if (this.entry is { } listedEntry)
				return new ZipFileBasicProperties(listedEntry);

			using SevenZipExtractor? zipFile = await OpenZipFileAsync();
			if (zipFile is null || zipFile.ArchiveFileData is null)
			{
				return new BaseBasicProperties();
			}

			//zipFile.IsStreamOwner = true;
			var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == Path);

			return entry.FileName is null
				? new BaseBasicProperties()
				: new ZipFileBasicProperties(entry);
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

				var targetName = GetEntryRelativePath();

				foreach (ZipEntry entry in zipFile)
				{
					if (!entry.IsFile)
						continue;

					if (string.Equals(entry.Name.Replace('\\', '/'), targetName, StringComparison.OrdinalIgnoreCase))
						return new ZipFileBasicPropertiesWithEncoding(entry);
				}

				return new BaseBasicProperties();
			});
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
				bool readWrite = accessMode == FileAccessMode.ReadWrite;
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

		private StreamedFileDataRequestedHandler ZipDataStreamingHandler(string name)
		{
			return async request =>
			{
				try
				{
					using SevenZipExtractor? zipFile = await OpenZipFileAsync();
					if (zipFile is null || zipFile.ArchiveFileData is null)
					{
						request.FailAndClose(StreamedFileFailureMode.CurrentlyUnavailable);
						return;
					}
					//zipFile.IsStreamOwner = true;
					var entry = zipFile.GetArchiveFileData(containerPath).FirstOrDefault(x => System.IO.Path.Combine(containerPath, x.FileName) == name);
					if (entry.FileName is null)
					{
						request.FailAndClose(StreamedFileFailureMode.CurrentlyUnavailable);
					}
					else
					{
						await using (var outStream = request.AsStreamForWrite())
						{
							await zipFile.ExtractFileAsync(entry.Index, outStream);
						}
						request.Dispose();
					}
				}
				catch
				{
					request.FailAndClose(StreamedFileFailureMode.Failed);
				}
			};
		}

		private StreamedFileDataRequestedHandler ZipDataStreamingHandlerWithEncoding(string name)
		{
			return async request =>
			{
				try
				{
					var encoding = CurrentEncoding
						?? throw new InvalidOperationException("The archive encoding has not been initialized.");
					using var zipFile = new ZipFile(containerPath, StringCodec.FromEncoding(encoding));

					if (!string.IsNullOrEmpty(Password))
						zipFile.Password = Password;

					var entry = zipFile.Cast<ZipEntry>().FirstOrDefault(
						x => x.IsFile
						&& string.Equals(
							System.IO.Path.Combine(
								containerPath, x.Name.Replace('/', '\\')
							),
							name,
							StringComparison.OrdinalIgnoreCase
						)
					);
					if (entry is not null && entry.IsFile)
					{
						using var zipStream = zipFile.GetInputStream(entry);
						await using (var outStream = request.AsStreamForWrite())
						{
							await zipStream.CopyToAsync(outStream);
						}
						request.Dispose();
					}
					else
					{
						request.FailAndClose(StreamedFileFailureMode.CurrentlyUnavailable);
					}
				}
				catch
				{
					request.FailAndClose(StreamedFileFailureMode.Failed);
				}
			};
		}

		private sealed partial class ZipFileBasicProperties : BaseBasicProperties
		{
			private ArchiveFileInfo entry;

			public ZipFileBasicProperties(ArchiveFileInfo entry) => this.entry = entry;

			public override DateTimeOffset DateModified => entry.LastWriteTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.LastWriteTime;

			public override DateTimeOffset DateCreated => entry.CreationTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.CreationTime;

			public override ulong Size => entry.Size;
		}

		private sealed partial class ZipFileBasicPropertiesWithEncoding : BaseBasicProperties
		{
			private ZipEntry entry;

			public ZipFileBasicPropertiesWithEncoding(ZipEntry entry) => this.entry = entry;

			public override DateTimeOffset DateModified => entry.DateTime == DateTime.MinValue ? DateTimeOffset.MinValue : entry.DateTime;

			public override DateTimeOffset DateCreated => DateTimeOffset.MinValue;

			public override ulong Size => (ulong)entry.Size;
		}
	}
}
