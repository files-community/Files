// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Services.SizeProvider;
using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using Windows.Storage;

namespace Files.App.Utils.Storage
{
	public static class UniversalStorageEnumerator
	{
		private static readonly ISizeProvider folderSizeProvider = Ioc.Default.GetRequiredService<ISizeProvider>();

		private static readonly IIconCacheService iconCacheService = Ioc.Default.GetRequiredService<IIconCacheService>();

		public static async Task<List<ListedItem>> ListEntries(
			BaseStorageFolder rootFolder,
			StorageFolderWithPath currentStorageFolder,
			CancellationToken cancellationToken,
			int countLimit,
			uint iconSize,
			Func<List<ListedItem>, Task> intermediateAction,
			Dictionary<string, BitmapImage>? defaultIconPairs = null,
			CancellationToken folderSizesToken = default)
		{
			var sampler = new IntervalSampler(500);
			var hasFlushedFirstBatch = false;
			var tempList = new List<ListedItem>();
			uint count = 0;
			var firstRound = true;

			IUserSettingsService userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
			bool calculateFolderSizes = userSettingsService.FoldersSettingsService.CalculateFolderSizes;

			// These folders list from the start on every call
			var batchesGrow = rootFolder is ShellStorageFolder or FtpStorageFolder;

			while (true)
			{
				IReadOnlyList<IStorageItem>? items;

				uint maxItemsToRetrieve = batchesGrow ? Math.Max(300, count) : 300;

				if (intermediateAction is null)
				{
					// without intermediate action increase batches significantly
					maxItemsToRetrieve = 1000;
				}
				else if (firstRound)
				{
					// A small first fetch gets content on screen quickly; later rounds use full batches
					maxItemsToRetrieve = 8;
					firstRound = false;
				}

				uint advance;

				try
				{
					items = await rootFolder.GetItemsAsync(count, maxItemsToRetrieve).AsCancelableTask(cancellationToken);
					if (items is null || items.Count == 0)
					{
						break;
					}

					advance = (uint)items.Count;
				}
				catch (NotImplementedException)
				{
					break;
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) // The folder was left
				{
					break;
				}
				catch (OperationCanceledException) // Password dialog dismissed - let the caller handle it
				{
					throw;
				}
				catch (Exception ex) when (
					ex is UnauthorizedAccessException ||
					ex is FileNotFoundException ||
					(uint)ex.HResult == 0x80070490) // ERROR_NOT_FOUND
				{
					// If some unexpected exception is thrown - enumerate this folder file by file - just to be sure
					advance = Math.Min(maxItemsToRetrieve, 300);
					items = await EnumerateFileByFile(rootFolder, count, advance);
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "Error enumerating directory contents.");

					break;
				}

				foreach (var item in items)
				{
					var startWithDot = item.Name.StartsWith('.');
					if (!startWithDot || userSettingsService.FoldersSettingsService.ShowDotFiles)
					{
						if (item.IsOfType(StorageItemTypes.Folder))
						{
							var folder = await AddFolderAsync(item.AsBaseStorageFolder()!, currentStorageFolder, cancellationToken);
							if (folder is not null)
							{
								var folderPath = folder.ItemPath!;
								folder.PreloadedIconData = await iconCacheService.GetIconAsync(folder.ItemPath, null, true, iconSize);

								if (defaultIconPairs?.ContainsKey(string.Empty) ?? false)
									folder.FileImage = defaultIconPairs[string.Empty];

								tempList.Add(folder);

								// The size provider enumerates with Win32, which reports size 0 for
								// virtual paths (ftp, archives) it cannot traverse; skip those
								if (calculateFolderSizes && FolderHelpers.CheckFolderAccessWithWin32(folderPath))
								{
									if (folderSizeProvider.TryGetSize(folderPath, out var size))
									{
										folder.FileSizeBytes = (long)size;
										folder.FileSize = size.ToSizeString();
									}

									_ = folderSizeProvider.UpdateAsync(folderPath, folderSizesToken);
								}
							}
						}
						else
						{
							var fileEntry = await AddFileAsync(item.AsBaseStorageFile()!, currentStorageFolder, cancellationToken);
							if (fileEntry is not null)
							{
								fileEntry.PreloadedIconData = await iconCacheService.GetIconAsync(fileEntry.ItemPath, fileEntry.FileExtension, false, iconSize);

								if (defaultIconPairs is not null)
								{
									if (!string.IsNullOrEmpty(fileEntry.FileExtension))
									{
										var lowercaseExtension = fileEntry.FileExtension.ToLowerInvariant();

										if (defaultIconPairs.TryGetValue(lowercaseExtension, out BitmapImage? image))
											fileEntry.FileImage = image;
									}
								}

								tempList.Add(fileEntry);
							}
						}
					}

					if (cancellationToken.IsCancellationRequested)
						return tempList;

					if (intermediateAction is not null && hasFlushedFirstBatch && tempList.Count > 0 && sampler.CheckNow())
					{
						await intermediateAction(tempList);
						tempList.Clear();
					}
				}

				count += advance;

				if (countLimit > -1 && count >= countLimit)
					break;

				if (intermediateAction is not null && (hasFlushedFirstBatch ? sampler.CheckNow() : tempList.Count > 0))
				{
					hasFlushedFirstBatch = true;
					await intermediateAction(tempList);

					// clear the temporary list every time we do an intermediate action
					tempList.Clear();
				}
			}

			return tempList;
		}

		private static async Task<IReadOnlyList<IStorageItem>> EnumerateFileByFile(BaseStorageFolder rootFolder, uint startFrom, uint itemsToIterate)
		{
			var tempList = new List<IStorageItem>();

			for (var i = startFrom; i < startFrom + itemsToIterate; i++)
			{
				IStorageItem? item;
				try
				{
					var results = await rootFolder.GetItemsAsync(i, 1);

					item = results?.FirstOrDefault();
					if (item is null)
						break;
				}
				catch (NotImplementedException)
				{
					break;
				}
				catch (Exception ex) when (
					ex is UnauthorizedAccessException ||
					ex is FileNotFoundException ||
					(uint)ex.HResult == 0x80070490) // ERROR_NOT_FOUND
				{
					continue;
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "Error enumerating directory contents.");
					break;
				}

				tempList.Add(item);
			}

			return tempList;
		}

		public static async Task<ListedItem?> AddFolderAsync(
			BaseStorageFolder folder,
			StorageFolderWithPath? currentStorageFolder,
			CancellationToken cancellationToken)
		{
			var basicProperties = await folder.GetBasicPropertiesAsync();
			if (!cancellationToken.IsCancellationRequested)
			{
				if (folder is ShortcutStorageFolder linkFolder)
				{
					return new ShortcutItem(folder.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = false,
						ItemNameRaw = folder.DisplayName,
						ItemDateModifiedReal = basicProperties.DateModified,
						ItemDateCreatedReal = folder.DateCreated,
						ItemType = folder.DisplayType,
						ItemPath = folder.Path,
						FileSize = null,
						FileSizeBytes = 0,
						TargetPath = linkFolder.TargetPath,
						Arguments = linkFolder.Arguments,
						WorkingDirectory = linkFolder.WorkingDirectory,
						RunAsAdmin = linkFolder.RunAsAdmin,
						ShowWindowCommand = linkFolder.ShowWindowCommand
					};
				}
				else if (folder is BinStorageFolder binFolder)
				{
					return new RecycleBinItem(folder.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						ItemNameRaw = folder.DisplayName,
						ItemDateModifiedReal = basicProperties.DateModified,
						ItemDateCreatedReal = folder.DateCreated,
						ItemType = folder.DisplayType,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = false,
						ItemPath = string.IsNullOrEmpty(folder.Path) ? PathNormalization.Combine(currentStorageFolder!.Path, folder.Name) : folder.Path,
						FileSize = basicProperties.Size.ToSizeString(),
						FileSizeBytes = (long)basicProperties.Size,
						ItemDateDeletedReal = binFolder.DateDeleted,
						ItemOriginalPath = binFolder.OriginalPath,
					};
				}
				else
				{
					return new ListedItem(folder.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						ItemNameRaw = folder.DisplayName,
						ItemDateModifiedReal = basicProperties.DateModified,
						ItemDateCreatedReal = folder.DateCreated,
						ItemType = folder.DisplayType,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = false,
						ItemPath = string.IsNullOrEmpty(folder.Path) ? PathNormalization.Combine(currentStorageFolder!.Path, folder.Name) : folder.Path,
						FileSize = null,
						FileSizeBytes = 0
					};
				}
			}

			return null;
		}

		public static async Task<ListedItem?> AddFileAsync(
			BaseStorageFile file,
			StorageFolderWithPath? currentStorageFolder,
			CancellationToken cancellationToken)
		{
			var basicProperties = await file.GetBasicPropertiesAsync();
			// Display name does not include extension
			var itemName = file.Name;
			var itemModifiedDate = basicProperties.DateModified;
			var itemCreatedDate = file.DateCreated;
			var itemPath = string.IsNullOrEmpty(file.Path) ? PathNormalization.Combine(currentStorageFolder!.Path, file.Name) : file.Path;
			var itemSize = basicProperties.Size.ToSizeString();
			var itemSizeBytes = basicProperties.Size;
			var itemType = file.DisplayType;
			var itemFileExtension = file.FileType;
			var itemThumbnailImgVis = false;

			if (cancellationToken.IsCancellationRequested)
				return null;

			// TODO: is this needed to be handled here?
			if (App.LibraryManager.TryGetLibrary(file.Path, out var library))
			{
				return new LibraryItem(library)
				{
					Opacity = 1,
					ItemDateModifiedReal = itemModifiedDate,
					ItemDateCreatedReal = itemCreatedDate,
				};
			}
			else
			{
				if (file is ShortcutStorageFile linkFile)
				{
					var isUrl = FileExtensionHelpers.IsWebLinkFile(linkFile.Name);
					return new ShortcutItem(file.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = (long)itemSizeBytes,
						TargetPath = linkFile.TargetPath,
						Arguments = linkFile.Arguments,
						WorkingDirectory = linkFile.WorkingDirectory,
						RunAsAdmin = linkFile.RunAsAdmin,
						ShowWindowCommand = linkFile.ShowWindowCommand,
						IsUrl = isUrl,
					};
				}
				else if (file is BinStorageFile binFile)
				{
					return new RecycleBinItem(file.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = (long)itemSizeBytes,
						ItemDateDeletedReal = binFile.DateDeleted,
						ItemOriginalPath = binFile.OriginalPath
					};
				}
				else
				{
					return new ListedItem(file.FolderRelativeId)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = (long)itemSizeBytes,
					};
				}
			}
		}
	}
}
