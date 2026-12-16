// Copyright (c) Files Community
// Licensed under the MIT License.

using Windows.Storage;

namespace Files.App.Utils.Storage
{
	public static class SortingHelper
	{
		private static object? OrderByNameFunc(ListedItem item)
			=> item.Name;

		public static Func<ListedItem, object?> GetSortFunc(SortOption directorySortOption)
		{
			return directorySortOption switch
			{
				SortOption.Name => item => item.Name,
				SortOption.DateModified => item => item.ItemDateModifiedReal,
				SortOption.DateCreated => item => item.ItemDateCreatedReal,
				SortOption.FileType => item => item.ItemType,
				SortOption.Size => item => item.FileSizeBytes,
				SortOption.SyncStatus => item => item.SyncStatusString,
				SortOption.FileTag => item => item.FileTags?.FirstOrDefault(),
				SortOption.Path => item => item.ItemPath,
				SortOption.OriginalFolder => item => (item as RecycleBinItem)?.ItemOriginalFolder,
				SortOption.DateDeleted => item => (item as RecycleBinItem)?.ItemDateDeletedReal,
				_ => item => item.Name,
			};
		}

		public static IEnumerable<ListedItem> OrderFileList(IList<ListedItem> filesAndFolders, SortOption directorySortOption, SortDirection directorySortDirection,
			bool sortDirectoriesAlongsideFiles, bool sortFilesFirst, string? sortPropertyId = null)
		{
			var orderFunc = GetSortFunc(directorySortOption);
			if (directorySortOption == SortOption.FileTag)
			{
				// Order by the position of the first shown tag in the user's tag list
				var tagOrder = new Dictionary<string, int>();
				foreach (var tag in Ioc.Default.GetRequiredService<IFileTagsSettingsService>().FileTagList)
					tagOrder.TryAdd(tag.Uid ?? string.Empty, tagOrder.Count);

				orderFunc = item => item.FileTags is { Length: > 0 } uids ? uids.Min(uid => tagOrder.GetValueOrDefault(uid, int.MaxValue)) : null;
			}
			var naturalStringComparer = NaturalStringComparer.GetForProcessor();

			// Function to prioritize folders (if sortFilesFirst is false) or files (if sortFilesFirst is true)
			bool PrioritizeFilesOrFolders(ListedItem listedItem)
				=> (listedItem.PrimaryItemAttribute == StorageItemTypes.File || listedItem.IsShortcut || listedItem.IsArchive) ^ sortFilesFirst;

			IOrderedEnumerable<ListedItem> ordered;

			if (directorySortOption == SortOption.Property && !string.IsNullOrEmpty(sortPropertyId))
			{
				var columnComparer = new ColumnValueComparer(naturalStringComparer);
				object? GetColumnValue(ListedItem item) => ColumnValueHelper.GetValue(item, sortPropertyId);
				bool IsColumnValueEmpty(ListedItem item) => ColumnValueHelper.IsEmpty(GetColumnValue(item));

				ordered = sortDirectoriesAlongsideFiles
					? filesAndFolders.OrderBy(IsColumnValueEmpty)
					: filesAndFolders.OrderBy(PrioritizeFilesOrFolders).ThenBy(IsColumnValueEmpty);

				ordered = directorySortDirection == SortDirection.Ascending
					? ordered.ThenBy(GetColumnValue, columnComparer)
					: ordered.ThenByDescending(GetColumnValue, columnComparer);
			}
			else if (directorySortDirection == SortDirection.Ascending)
			{
				ordered = directorySortOption switch
				{
					SortOption.Name or SortOption.FileType => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderBy(orderFunc, naturalStringComparer)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders).ThenBy(orderFunc, naturalStringComparer),

					SortOption.FileTag => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderBy(x => orderFunc(x) is null).ThenBy(orderFunc)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders)
							.ThenBy(x => orderFunc(x) is null)
							.ThenBy(orderFunc),

					_ => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderBy(orderFunc)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders).ThenBy(orderFunc)
				};
			}
			else
			{
				ordered = directorySortOption switch
				{
					SortOption.Name or SortOption.FileType => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderByDescending(orderFunc, naturalStringComparer)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders)
							.ThenByDescending(orderFunc, naturalStringComparer),

					SortOption.FileTag => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderBy(x => orderFunc(x) is null)
							.ThenByDescending(orderFunc)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders)
							.ThenBy(x => orderFunc(x) is null)
							.ThenByDescending(orderFunc),

					_ => sortDirectoriesAlongsideFiles
						? filesAndFolders.OrderByDescending(orderFunc)
						: filesAndFolders.OrderBy(PrioritizeFilesOrFolders).ThenByDescending(orderFunc)
				};
			}

			// Further order by name if applicable
			if (directorySortOption != SortOption.Name)
			{
				ordered = directorySortDirection == SortDirection.Ascending
					? ordered.ThenBy(OrderByNameFunc, naturalStringComparer)
					: ordered.ThenByDescending(OrderByNameFunc, naturalStringComparer);
			}

			// Displayed names can match when extensions are hidden, so the full names decide the order
			ordered = directorySortDirection == SortDirection.Ascending
				? ordered.ThenBy(item => (object?)item.ItemNameRaw, naturalStringComparer)
				: ordered.ThenByDescending(item => (object?)item.ItemNameRaw, naturalStringComparer);

			return ordered;
		}
	}
}
