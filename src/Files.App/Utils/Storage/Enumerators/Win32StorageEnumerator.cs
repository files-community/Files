// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Services.SizeProvider;
using Files.Shared.Helpers;
using System.IO;
using Windows.Storage;
using FileAttributes = System.IO.FileAttributes;

namespace Files.App.Utils.Storage
{
	public static class Win32StorageEnumerator
	{
		// About a screen of rows in the default Details size
		private const int FirstBatchSize = 100;

		private static readonly ISizeProvider folderSizeProvider = Ioc.Default.GetRequiredService<ISizeProvider>();
		private static readonly IStorageCacheService fileListCache = Ioc.Default.GetRequiredService<IStorageCacheService>();

		private static readonly string folderTypeTextLocalized = Strings.Folder.GetLocalizedResource();

		private static readonly IIconCacheService iconCacheService = Ioc.Default.GetRequiredService<IIconCacheService>();

		public static async Task<List<ListedItem>> ListEntries(
			string path,
			Win32PInvoke.SafeFindHandle hFile,
			Win32PInvoke.WIN32_FIND_DATA findData,
			CancellationToken cancellationToken,
			int countLimit,
			uint iconSize,
			Func<List<ListedItem>, Task> intermediateAction,
			CancellationToken folderSizesToken = default
		)
		{
			var sampler = new IntervalSampler(500);
			// Intermediate flushes merge in sorted, so an early first paint costs no reshuffle later.
			// The first one waits for about a screen of rows, or 50 ms in slow folders.
			var firstBatchSampler = new IntervalSampler(50);
			var hasFlushedFirstBatch = false;
			var tempList = new List<ListedItem>();
			var pendingIcons = new List<Task>();
			var count = 0;

			IUserSettingsService userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
			bool CalculateFolderSizes = userSettingsService.FoldersSettingsService.CalculateFolderSizes;
			bool showHiddenItems = userSettingsService.FoldersSettingsService.ShowHiddenItems;
			bool showProtectedSystemFiles = userSettingsService.FoldersSettingsService.ShowProtectedSystemFiles;
			bool showDotFiles = userSettingsService.FoldersSettingsService.ShowDotFiles;
			bool areAlternateStreamsVisible = userSettingsService.FoldersSettingsService.AreAlternateStreamsVisible;

			var isGitRepo = GitHelpers.IsRepositoryEx(path, out var repoPath) && !string.IsNullOrEmpty(await GitHelpers.GetRepositoryHeadName(repoPath));
			var rawHandle = hFile.DangerousGetHandle();

			try
			{
				do
				{
					var isSystem = ((FileAttributes)findData.dwFileAttributes & FileAttributes.System) == FileAttributes.System;
					var isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden;
					var startWithDot = findData.cFileName.StartsWith('.');
					if ((!isHidden ||
						(showHiddenItems &&
							(!isSystem || showProtectedSystemFiles))) &&
						(!startWithDot || showDotFiles))
					{
						if (((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) != FileAttributes.Directory)
						{
							var file = await GetFile(findData, path, isGitRepo, cancellationToken);
							if (file is not null)
							{
								var filePath = file.ItemPath!;
								SetPreloadedIcon(file, iconCacheService.GetIconAsync(file.ItemPath, file.FileExtension, false, iconSize), pendingIcons);
								tempList.Add(file);
								++count;

								if (areAlternateStreamsVisible)
									tempList.AddRange(EnumAdsForPath(filePath, file));
							}
						}
						else if (((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) == FileAttributes.Directory)
						{
							if (findData.cFileName != "." && findData.cFileName != "..")
							{
								var folder = await GetFolder(findData, path, isGitRepo, cancellationToken);
								if (folder is not null)
								{
									var folderPath = folder.ItemPath!;
									SetPreloadedIcon(folder, iconCacheService.GetIconAsync(folder.ItemPath, null, true, iconSize), pendingIcons);
									tempList.Add(folder);
									++count;

									if (areAlternateStreamsVisible)
										tempList.AddRange(EnumAdsForPath(folderPath, folder));

									if (CalculateFolderSizes)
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
						}
					}

					if (cancellationToken.IsCancellationRequested || count == countLimit)
						break;

					if (intermediateAction is not null &&
						(hasFlushedFirstBatch
							? sampler.CheckNow()
							: tempList.Count >= FirstBatchSize || (tempList.Count > 0 && firstBatchSampler.CheckNow())))
					{
						if (!hasFlushedFirstBatch)
							sampler.Reset();

						hasFlushedFirstBatch = true;
						await WhenIconsSetAsync(pendingIcons, cancellationToken);
						await intermediateAction(tempList);

						// clear the temporary list every time we do an intermediate action
						tempList.Clear();
					}
				} while (Win32PInvoke.FindNextFile(rawHandle, out findData));
			}
			finally
			{
				hFile.Dispose();
			}

			await WhenIconsSetAsync(pendingIcons, cancellationToken);

			return tempList;
		}

		// A type's first icon comes from the server; fetching misses while the listing continues keeps them off the enumeration path
		private static void SetPreloadedIcon(ListedItem item, Task<byte[]?> iconTask, List<Task> pendingIcons)
		{
			if (iconTask.IsCompletedSuccessfully)
				item.PreloadedIconData = iconTask.Result;
			else
				pendingIcons.Add(SetWhenFetchedAsync(item, iconTask));

			static async Task SetWhenFetchedAsync(ListedItem item, Task<byte[]?> iconTask)
				=> item.PreloadedIconData = await iconTask;
		}

		// Every row in a batch has its icon before the batch is shown, unless the server is too slow to answer or the listing is cancelled;
		// a late icon still lands on its row, and the row's own icon load follows as usual
		private static async Task WhenIconsSetAsync(List<Task> pendingIcons, CancellationToken cancellationToken)
		{
			if (pendingIcons.Count is 0)
				return;

			try
			{
				await Task.WhenAll(pendingIcons).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
			}
			catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
			{
			}

			pendingIcons.Clear();
		}

		private static IEnumerable<ListedItem> EnumAdsForPath(string itemPath, ListedItem main)
		{
			foreach (var ads in Win32Helper.GetAlternateStreams(itemPath))
				yield return GetAlternateStream(ads, main);
		}

		public static ListedItem GetAlternateStream((string Name, long Size) ads, ListedItem main)
		{
			string itemType = Strings.File.GetLocalizedResource();
			string? itemFileExtension = null;

			if (ads.Name.Contains('.'))
			{
				itemFileExtension = Path.GetExtension(ads.Name);
				itemType = itemFileExtension!.Trim('.') + " " + itemType;
			}

			string adsName = ads.Name.Substring(1, ads.Name.Length - 7); // Remove ":" and ":$DATA"

			return new AlternateStreamItem()
			{
				PrimaryItemAttribute = StorageItemTypes.File,
				FileExtension = itemFileExtension,
				FileImage = null,
				LoadFileIcon = false,
				ItemNameRaw = adsName,
				IsHiddenItem = false,
				Opacity = Constants.UI.DimItemOpacity,
				ItemDateModifiedReal = main.ItemDateModifiedReal,
				ItemDateAccessedReal = main.ItemDateAccessedReal,
				ItemDateCreatedReal = main.ItemDateCreatedReal,
				ItemType = itemType,
				ItemPath = $"{main.ItemPath}:{adsName}",
				FileSize = ads.Size.ToSizeString(),
				FileSizeBytes = ads.Size
			};
		}

		public static async Task<ListedItem?> GetFolder(
			Win32PInvoke.WIN32_FIND_DATA findData,
			string pathRoot,
			bool isGitRepo,
			CancellationToken cancellationToken
		)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			DateTime itemModifiedDate;
			DateTime itemCreatedDate;

			try
			{
				Win32PInvoke.FileTimeToSystemTime(in findData.ftLastWriteTime, out Win32PInvoke.SYSTEMTIME systemModifiedTimeOutput);
				itemModifiedDate = systemModifiedTimeOutput.ToDateTime();

				Win32PInvoke.FileTimeToSystemTime(in findData.ftCreationTime, out Win32PInvoke.SYSTEMTIME systemCreatedTimeOutput);
				itemCreatedDate = systemCreatedTimeOutput.ToDateTime();
			}
			catch (ArgumentException)
			{
				// Invalid date means invalid findData, do not add to list
				return null;
			}

			var itemPath = Path.Combine(pathRoot, findData.cFileName);

			string itemName = await fileListCache.GetDisplayName(itemPath, cancellationToken);
			if (string.IsNullOrEmpty(itemName))
			{
				itemName = findData.cFileName;

				// The shell only reads desktop.ini for folders marked ReadOnly or System, and keeps the raw name for junctions
				const FileAttributes desktopIniFlags = FileAttributes.ReadOnly | FileAttributes.System;
				var attributes = (FileAttributes)findData.dwFileAttributes;
				if ((attributes & desktopIniFlags) != 0 && (attributes & FileAttributes.ReparsePoint) == 0)
					itemName = Win32Helper.GetLocalizedName(itemPath) ?? itemName;
			}

			bool isHidden = (((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden);
			double opacity = 1;

			if (isHidden)
				opacity = Constants.UI.DimItemOpacity;

			if (isGitRepo)
			{
				return new GitItem()
				{
					PrimaryItemAttribute = StorageItemTypes.Folder,
					ItemNameRaw = itemName,
					ItemDateModifiedReal = itemModifiedDate,
					ItemDateCreatedReal = itemCreatedDate,
					ItemType = folderTypeTextLocalized,
					FileImage = null,
					IsHiddenItem = isHidden,
					Opacity = opacity,
					LoadFileIcon = false,
					ItemPath = itemPath,
					FileSize = null,
					FileSizeBytes = 0,
				};
			}
			else
			{
				return new ListedItem(null)
				{
					PrimaryItemAttribute = StorageItemTypes.Folder,
					ItemNameRaw = itemName,
					ItemDateModifiedReal = itemModifiedDate,
					ItemDateCreatedReal = itemCreatedDate,
					ItemType = folderTypeTextLocalized,
					FileImage = null,
					IsHiddenItem = isHidden,
					Opacity = opacity,
					LoadFileIcon = false,
					ItemPath = itemPath,
					FileSize = null,
					FileSizeBytes = 0,
				};
			}
		}

		public static async Task<ListedItem?> GetFile(
			Win32PInvoke.WIN32_FIND_DATA findData,
			string pathRoot,
			bool isGitRepo,
			CancellationToken cancellationToken
		)
		{
			var itemPath = Path.Combine(pathRoot, findData.cFileName);
			var itemName = findData.cFileName;

			DateTime itemModifiedDate, itemCreatedDate, itemLastAccessDate;

			try
			{
				Win32PInvoke.FileTimeToSystemTime(in findData.ftLastWriteTime, out Win32PInvoke.SYSTEMTIME systemModifiedDateOutput);
				itemModifiedDate = systemModifiedDateOutput.ToDateTime();

				Win32PInvoke.FileTimeToSystemTime(in findData.ftCreationTime, out Win32PInvoke.SYSTEMTIME systemCreatedDateOutput);
				itemCreatedDate = systemCreatedDateOutput.ToDateTime();

				Win32PInvoke.FileTimeToSystemTime(in findData.ftLastAccessTime, out Win32PInvoke.SYSTEMTIME systemLastAccessOutput);
				itemLastAccessDate = systemLastAccessOutput.ToDateTime();
			}
			catch (ArgumentException)
			{
				// Invalid date means invalid findData, do not add to list
				return null;
			}

			long itemSizeBytes = findData.GetSize();
			var itemSize = itemSizeBytes.ToSizeString();
			string itemType = Strings.File.GetLocalizedResource();
			string? itemFileExtension = null;

			if (findData.cFileName.Contains('.'))
			{
				itemFileExtension = Path.GetExtension(itemPath);

				// Resolve the localized type here (cached by extension) so it's correct from the first paint and sorts right
				var localizedType = FileTypesHelper.GetLocalizedTypeName(itemFileExtension);
				itemType = !string.IsNullOrEmpty(localizedType)
					? localizedType
					: itemFileExtension!.Trim('.') + " " + itemType;
			}

			bool itemThumbnailImgVis = false;

			if (cancellationToken.IsCancellationRequested)
				return null;

			bool isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden;
			double opacity = isHidden ? Constants.UI.DimItemOpacity : 1;

			// https://learn.microsoft.com/openspecs/windows_protocols/ms-fscc/c8e77b37-3909-4fe6-a4ea-2b9d423b1ee4
			bool isReparsePoint = ((FileAttributes)findData.dwFileAttributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
			bool isSymlink = isReparsePoint && findData.dwReserved0 == Win32PInvoke.IO_REPARSE_TAG_SYMLINK;

			if (isSymlink)
			{
				var targetPath = Win32Helper.ParseSymLink(itemPath);
				if (isGitRepo)
				{
					return new GitShortcutItem()
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = Strings.Shortcut.GetLocalizedResource(),
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes,
						TargetPath = targetPath,
						IsSymLink = true,
					};
				}
				else
				{
					return new ShortcutItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = Strings.Shortcut.GetLocalizedResource(),
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes,
						TargetPath = targetPath,
						IsSymLink = true
					};
				}
			}
			else if (FileExtensionHelpers.IsShortcutOrUrlFile(findData.cFileName))
			{
				var isUrl = FileExtensionHelpers.IsWebLinkFile(findData.cFileName);

				// Listing only needs the data stored in the link file; resolving the target
				// can block on moved or unreachable targets and is done when the item is opened
				var shInfo = await FileOperationsHelpers.ParseLinkAsync(itemPath, resolveTarget: false) ?? new ShellLinkItem() { TargetPath = string.Empty };

				if (isGitRepo)
				{
					return new GitShortcutItem()
					{
						PrimaryItemAttribute = shInfo.IsFolder ? StorageItemTypes.Folder : StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						FileImage = null,
						LoadFileIcon = !shInfo.IsFolder && itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = isUrl ? Strings.ShortcutWebLinkFileType.GetLocalizedResource() : Strings.Shortcut.GetLocalizedResource(),
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes,
						TargetPath = shInfo.TargetPath,
						Arguments = shInfo.Arguments,
						WorkingDirectory = shInfo.WorkingDirectory,
						RunAsAdmin = shInfo.RunAsAdmin,
						ShowWindowCommand = shInfo.ShowWindowCommand,
						IsUrl = isUrl,
					};
				}
				else
				{
					return new ShortcutItem(null)
					{
						PrimaryItemAttribute = shInfo.IsFolder ? StorageItemTypes.Folder : StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						FileImage = null,
						LoadFileIcon = !shInfo.IsFolder && itemThumbnailImgVis,
						ItemNameRaw = itemName,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = isUrl ? Strings.ShortcutWebLinkFileType.GetLocalizedResource() : Strings.Shortcut.GetLocalizedResource(),
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes,
						TargetPath = shInfo.TargetPath,
						Arguments = shInfo.Arguments,
						WorkingDirectory = shInfo.WorkingDirectory,
						RunAsAdmin = shInfo.RunAsAdmin,
						ShowWindowCommand = shInfo.ShowWindowCommand,
						IsUrl = isUrl,
					};
				}
			}
			else if (App.LibraryManager.TryGetLibrary(itemPath, out var library))
			{
				return new LibraryItem(library)
				{
					Opacity = opacity,
					ItemDateModifiedReal = itemModifiedDate,
					ItemDateCreatedReal = itemCreatedDate,
				};
			}
			else
			{
				if (FileExtensionHelpers.IsBrowsableZipFile(itemName, out _) && await ZipStorageFolder.CheckDefaultZipApp(itemPath))
				{
					return new ZipItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder, // Treat zip files as folders
						FileExtension = itemFileExtension,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes
					};
				}
				else if (isGitRepo)
				{
					return new GitItem()
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes
					};
				}
				else
				{
					return new ListedItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						FileImage = null,
						LoadFileIcon = itemThumbnailImgVis,
						ItemNameRaw = itemName,
						IsHiddenItem = isHidden,
						Opacity = opacity,
						ItemDateModifiedReal = itemModifiedDate,
						ItemDateAccessedReal = itemLastAccessDate,
						ItemDateCreatedReal = itemCreatedDate,
						ItemType = itemType,
						ItemPath = itemPath,
						FileSize = itemSize,
						FileSizeBytes = itemSizeBytes
					};
				}
			}
		}
	}
}
