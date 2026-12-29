// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using FileAttributes = System.IO.FileAttributes;

namespace Files.App.Utils.Storage
{
	public sealed class FolderSearch
	{
		private IUserSettingsService UserSettingsService { get; } = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private DrivesViewModel drivesViewModel = Ioc.Default.GetRequiredService<DrivesViewModel>();
		private readonly IStorageTrashBinService StorageTrashBinService = Ioc.Default.GetRequiredService<IStorageTrashBinService>();
		private readonly IFileTagsSettingsService fileTagsSettingsService = Ioc.Default.GetRequiredService<IFileTagsSettingsService>();
		private readonly ILogger logger = Ioc.Default.GetRequiredService<ILogger<FolderSearch>>();

		private readonly bool showHiddenItems;
		private readonly bool showProtectedSystemFiles;
		private readonly bool showDotFiles;

		private static readonly string folderTypeTextLocalized = Strings.Folder.GetLocalizedResource();

		private const uint defaultStepSize = 500;

		private const int folderReaderCount = 8;

		public string? Query { get; set; }

		public string? Folder { get; set; }

		public uint MaxItemCount { get; set; } = 0; // 0: no limit

		private uint UsedMaxItemCount => MaxItemCount > 0 ? MaxItemCount : uint.MaxValue;

		public DispatcherQueue DispatcherQueue { get; set; } = MainWindow.Instance.DispatcherQueue;

		/// <summary>
		/// Raised on a throttle with the results found since the previous tick, on a background thread during Win32 walks.
		/// </summary>
		public event EventHandler<IReadOnlyList<ListedItem>>? SearchTick;

		// Several folders are read at the same time
		private readonly Lock resultsLock = new();
		private readonly IntervalSampler tickSampler = new(500);

		// The first results are shown together, instead of the first one alone
		private readonly IntervalSampler firstTickSampler = new(100);
		private readonly HashSet<string> indexedResultPaths = new(StringComparer.OrdinalIgnoreCase);
		private readonly List<ShortcutItem> shortcutResults = [];
		private List<ListedItem> pendingResults = [];
		private bool hasRaisedTick;

		public FolderSearch()
		{
			var settings = UserSettingsService.FoldersSettingsService;
			(showHiddenItems, showProtectedSystemFiles, showDotFiles) = (settings.ShowHiddenItems, settings.ShowProtectedSystemFiles, settings.ShowDotFiles);
		}

		private bool IsAQSQuery => Query is not null && (Query.StartsWith('$') || Query.Contains(':', StringComparison.Ordinal));

		private string QueryWithWildcard
		{
			get
			{
				if (!string.IsNullOrEmpty(Query) && Query.Contains('.')) // ".docx" -> "*.docx"
				{
					var split = Query.Split('.');
					var leading = string.Join('.', split.SkipLast(1));
					var query = $"{leading}*.{split.Last()}";
					return $"{query}*";
				}
				return $"{Query}*";
			}
		}

		public string AQSQuery
		{
			get
			{
				// if the query starts with a $, assume the query is in aqs format, otherwise assume the user is searching for the file name
				if (Query is not null && Query.StartsWith('$'))
				{
					return Query.Substring(1);
				}
				else if (Query is not null && Query.Contains(':', StringComparison.Ordinal))
				{
					return Query;
				}
				else
				{
					var escaped = QueryWithWildcard.Replace("\"", "\\\"");
					return QueryWithWildcard.Contains(' ') ? $"System.FileName:\"{escaped}\"" : $"System.FileName:{QueryWithWildcard}";
				}
			}
		}

		public async Task SearchAsync(IList<ListedItem> results, CancellationToken token)
		{
			try
			{
				if (App.LibraryManager.TryGetLibrary(Folder, out var library))
				{
					await AddItemsForLibraryAsync(library, results, token);
				}
				else if (Folder == "Home")
				{
					await AddItemsForHomeAsync(results, token);
				}
				else if (Folder is not null)
				{
					await AddItemsAsync(Folder, results, token);
				}
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception e)
			{
				App.Logger.LogWarning(e, "Search failure");
			}

			try
			{
				if (MaxItemCount > 0)
					await LoadSuggestionIconsAsync(results, token);
				else
					await ResolveShortcutTargetsAsync(token);
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception e)
			{
				App.Logger.LogWarning(e, "Failed to finalize search results");
			}
		}

		private async Task AddItemsForHomeAsync(IList<ListedItem> results, CancellationToken token)
		{
			if (IsTagQuery(AQSQuery))
			{
				await SearchTagsAsync("", results, token); // Search tags everywhere, not only local drives
			}
			else
			{
				foreach (var drive in drivesViewModel.Drives.ToList().Cast<DriveItem>().Where(x => !x.IsNetwork))
				{
					await AddItemsAsync(drive.Path!, results, token);
				}
			}
		}

		public async Task<ObservableCollection<ListedItem>> SearchAsync()
		{
			ObservableCollection<ListedItem> results = [];
			try
			{
				var token = CancellationToken.None;
				if (App.LibraryManager.TryGetLibrary(Folder, out var library))
				{
					await AddItemsForLibraryAsync(library, results, token);
				}
				else if (Folder == "Home")
				{
					await AddItemsForHomeAsync(results, token);
				}
				else if (Folder is not null)
				{
					await AddItemsAsync(Folder, results, token);
				}
			}
			catch (Exception e)
			{
				App.Logger.LogWarning(e, "Search failure");
			}

			return results;
		}

		private void AddResult(IList<ListedItem> results, ListedItem item, CancellationToken token)
		{
			if (token.IsCancellationRequested)
				return;

			lock (resultsLock)
			{
				results.Add(item);
				pendingResults.Add(item);
				if (item is ShortcutItem shortcutItem)
					shortcutResults.Add(shortcutItem);
			}

			RaiseSearchTickIfDue(token);
		}

		private void RaiseSearchTickIfDue(CancellationToken token)
		{
			List<ListedItem> batch;
			lock (resultsLock)
			{
				if (pendingResults.Count == 0 || token.IsCancellationRequested || !(hasRaisedTick ? tickSampler : firstTickSampler).CheckNow())
					return;

				batch = pendingResults;
				pendingResults = [];
				hasRaisedTick = true;
			}

			SearchTick?.Invoke(this, batch);
		}

		private uint GetRemainingItemCount(IList<ListedItem> results)
			=> results.Count >= UsedMaxItemCount ? 0 : UsedMaxItemCount - (uint)results.Count;

		private async Task SearchAsync(BaseStorageFolder folder, IList<ListedItem> results, CancellationToken token)
		{
			uint index = 0;
			var stepSize = Math.Min(defaultStepSize, GetRemainingItemCount(results));
			if (stepSize == 0)
				return;

			var options = ToQueryOptions();

			var queryResult = folder.CreateItemQueryWithOptions(options);
			var items = await queryResult.GetItemsAsync(0, stepSize).AsTask(token);

			while (items.Count > 0)
			{
				foreach (IStorageItem item in items)
				{
					if (token.IsCancellationRequested)
					{
						return;
					}

					try
					{
						if (!item.Name.StartsWith('.') || UserSettingsService.FoldersSettingsService.ShowDotFiles)
						{
							var listedItem = await GetListedItemAsync(item);
							AddResult(results, listedItem, token);
							if (listedItem.ItemPath is not null)
								indexedResultPaths.Add(listedItem.ItemPath);
						}
					}
					catch (Exception ex)
					{
						App.Logger.LogWarning(ex, "Error creating ListedItem from StorageItem");
					}
				}

				index += (uint)items.Count;
				stepSize = Math.Min(defaultStepSize, GetRemainingItemCount(results));
				if (stepSize == 0)
					return;

				items = await queryResult.GetItemsAsync(index, stepSize).AsTask(token);
			}
		}

		// Awaited so the final sort treats folder shortcuts as folders
		private async Task ResolveShortcutTargetsAsync(CancellationToken token)
		{
			if (shortcutResults.Count == 0)
				return;

			var links = new ShellLinkItem?[shortcutResults.Count];
			await Parallel.ForEachAsync(
				Enumerable.Range(0, links.Length),
				new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 },
				async (i, _) => links[i] = await FileOperationsHelpers.ParseLinkAsync(shortcutResults[i].GetRequiredPath(), resolveTarget: false));

			await DispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				for (var i = 0; i < links.Length; i++)
				{
					if (links[i] is not { } link)
						continue;

					var shortcutItem = shortcutResults[i];
					shortcutItem.TargetPath = link.TargetPath;
					shortcutItem.Arguments = link.Arguments;
					shortcutItem.WorkingDirectory = link.WorkingDirectory;
					shortcutItem.RunAsAdmin = link.RunAsAdmin;
					shortcutItem.ShowWindowCommand = link.ShowWindowCommand;
					shortcutItem.PrimaryItemAttribute = link.IsFolder ? StorageItemTypes.Folder : StorageItemTypes.File;
				}
			});
		}

		private Task LoadSuggestionIconsAsync(IList<ListedItem> results, CancellationToken token)
		{
			return Task.WhenAll(results.Where(x => x.FileImage is null).Select(async item =>
			{
				var iconResult = await FileThumbnailHelper.GetIconAsync(
					item.GetRequiredPath(),
					Constants.ShellIconSizes.Small,
					item.PrimaryItemAttribute == StorageItemTypes.Folder,
					IconOptions.ReturnIconOnly);

				if (iconResult is null || token.IsCancellationRequested)
					return;

				await DispatcherQueue.EnqueueOrInvokeAsync(async () =>
				{
					if (await iconResult.ToBitmapAsync() is { } bitmapImage)
						item.FileImage = bitmapImage;
				});
			}));
		}

		private async Task AddItemsForLibraryAsync(LibraryLocationItem library, IList<ListedItem> results, CancellationToken token)
		{
			foreach (var folder in library.Folders)
			{
				await AddItemsAsync(folder, results, token);
			}
		}

		private bool IsTagQuery(string query)
		{
			return query?.Contains("tag:", StringComparison.OrdinalIgnoreCase) == true;
		}

		public static string FormatTagQuery(string tagName)
		{
			if (tagName.Contains(' ') || tagName.Contains('"') || tagName.Contains(','))
			{
				return $"tag:\"{tagName.Replace("\"", "\"\"")}\"";
			}
			return $"tag:{tagName}";
		}

		private TagQueryExpression ParseTagQuery(string query)
		{
			var expression = new TagQueryExpression();
			var orParts = Regex.Split(query, @"\s+OR\s+", RegexOptions.IgnoreCase);

			foreach (var orPart in orParts)
			{
				var andGroup = new List<TagTerm>();
				var andParts = Regex.Split(orPart, @"\s+AND\s+", RegexOptions.IgnoreCase);

				foreach (var andPart in andParts)
				{
					var matches = Regex.Matches(andPart.Trim(), @"(NOT\s+)?tag:(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase);
					foreach (Match match in matches)
					{
						var isExclude = !string.IsNullOrEmpty(match.Groups[1].Value);
						var tagValue = match.Groups[2].Value;
						if (string.IsNullOrEmpty(tagValue))
							tagValue = match.Groups[3].Value;

						if (string.IsNullOrEmpty(tagValue))
						{
							logger.LogWarning("Failed to parse tag query.");
							continue;
						}

						var tagValues = tagValue.Split(',', StringSplitOptions.RemoveEmptyEntries);
						var tagUids = new HashSet<string>();

						foreach (var tagName in tagValues)
						{
							var uids = fileTagsSettingsService.GetTagsByName(tagName).Select(t => t.Uid);
							foreach (var uid in uids)
							{
								tagUids.Add(uid);
							}
						}

						andGroup.Add(new TagTerm { TagUids = tagUids, IsExclude = isExclude });
					}
				}

				if (andGroup.Count > 0)
				{
					expression.OrGroups.Add(andGroup);
				}
			}

			return expression;
		}

		private bool MatchesTagExpression(IEnumerable<string>? fileTags, TagQueryExpression expression)
		{
			// Imported/synced tag entries can deserialize with a null Tags array, which would NRE on fileTags.Contains below.
			fileTags ??= [];

			foreach (var orGroup in expression.OrGroups)
			{
				bool groupMatches = true;
				foreach (var term in orGroup)
				{
					if (term.IsExclude)
					{
						if (term.TagUids.Count > 0 && term.TagUids.Any(fileTags.Contains))
						{
							groupMatches = false;
							break;
						}
					}
					else
					{
						if (term.TagUids.Count == 0 || !term.TagUids.Any(fileTags.Contains))
						{
							groupMatches = false;
							break;
						}
					}
				}

				if (groupMatches)
				{
					return true;
				}
			}

			return false;
		}

		private async Task SearchTagsAsync(string folder, IList<ListedItem> results, CancellationToken token)
		{
			var expression = ParseTagQuery(AQSQuery);

			if (expression.OrGroups.Count == 0)
			{
				return;
			}

			var dbInstance = FileTagsHelper.GetDbInstance();
			var matches = (await dbInstance.GetAllUnderPathAsync(folder))
				.Where(x => MatchesTagExpression(x.Tags, expression));
			if (string.IsNullOrEmpty(folder))
				matches = matches.Where(x => !StorageTrashBinService.IsUnderTrashBin(x.FilePath));

			var paths = matches.Select(x => x.FilePath).ToList();
			var notFoundPaths = await Task.Factory.StartNew(
				() => AddTaggedItems(paths, results, token),
				token,
				TaskCreationOptions.LongRunning,
				TaskScheduler.Default)
				.WaitAsync(token);

			foreach (var path in notFoundPaths)
			{
				if (token.IsCancellationRequested)
					return;

				try
				{
					IStorageItem? item = (await GetStorageFileAsync(path)).Result;
					item ??= (await GetStorageFolderAsync(path)).Result;
					if (item is not null && (!item.Name.StartsWith('.') || UserSettingsService.FoldersSettingsService.ShowDotFiles))
					{
						AddResult(results, await GetListedItemAsync(item), token);
					}
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "Error creating ListedItem from StorageItem");
				}
			}
		}

		// Returns the paths that Win32 couldn't find, which are left to the StorageFile API
		private List<string> AddTaggedItems(List<string> paths, IList<ListedItem> results, CancellationToken token)
		{
			var requiresFindTimeout = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			var notFoundPaths = new List<string>();

			foreach (var path in paths)
			{
				if (token.IsCancellationRequested)
					break;

				var root = Path.GetPathRoot(path) ?? path;
				if (!requiresFindTimeout.TryGetValue(root, out var useTimeout))
					requiresFindTimeout[root] = useTimeout = RequiresFindTimeout(root);

				using var findHandle = FindFirstFile(path, useTimeout, out var findData, token, matchAll: false);
				if (findHandle is null || findHandle.IsInvalid)
				{
					notFoundPaths.Add(path);
					continue;
				}

				var fileName = findData.cFileName.ToString();
				var attributes = (FileAttributes)findData.dwFileAttributes;
				var isSystem = attributes.HasFlag(FileAttributes.System);
				var isHidden = attributes.HasFlag(FileAttributes.Hidden);

				bool shouldBeListed = (!isHidden || (showHiddenItems && (!isSystem || showProtectedSystemFiles))) &&
					(!fileName.StartsWith('.') || showDotFiles);

				if (shouldBeListed && GetListedItemAsync(path, findData) is { } item)
					AddResult(results, item, token);
			}

			RaiseSearchTickIfDue(token);

			return notFoundPaths;
		}

		private async Task AddItemsAsync(string folder, IList<ListedItem> results, CancellationToken token)
		{
			if (IsTagQuery(AQSQuery))
			{
				await SearchTagsAsync(folder, results, token);
			}
			else
			{
				var workingFolder = await GetStorageFolderAsync(folder);
				var storageFolder = workingFolder ? workingFolder.Result : null;

				if (IsAQSQuery)
				{
					if (storageFolder is not null)
						await SearchAsync(storageFolder, results, token);

					return;
				}

				if (storageFolder is SystemStorageFolder && !DriveHelpers.IsMtpPath(folder))
				{
					await SearchNamesAsync(folder, await IsFullyIndexedAsync(storageFolder), results, token);
					return;
				}

				var hiddenOnlyFromWin32 = false;
				if (storageFolder is not null)
				{
					var countBefore = results.Count;
					await SearchAsync(storageFolder, results, token);
					hiddenOnlyFromWin32 = results.Count != countBefore;
				}

				await SearchWithWin32Async(folder, hiddenOnlyFromWin32, results, token);
			}
		}

		private static async Task<bool> IsFullyIndexedAsync(BaseStorageFolder folder)
		{
			try
			{
				return await folder.GetIndexedStateAsync() == IndexedState.FullyIndexed;
			}
			catch (Exception)
			{
				return false;
			}
		}

		// The results of the index are missing the hidden items and the shortcuts
		private Task SearchWithWin32Async(string folder, bool hiddenOnly, IList<ListedItem> results, CancellationToken token)
		{
			return Task.Factory.StartNew(
				() => SearchWithWin32([(folder, RequiresFindTimeout(folder), hiddenOnly)], CreateNameMatcher(false), true, false, results, token),
				token,
				TaskCreationOptions.LongRunning,
				TaskScheduler.Default)
				.WaitAsync(token);
		}

		private async Task SearchNamesAsync(string folder, bool isFullyIndexed, IList<ListedItem> results, CancellationToken token)
		{
			// Like with the index of Windows, everything is searched if there are no results
			var countBefore = results.Count;
			if (isFullyIndexed)
				await SearchNamesCoreAsync(folder, true, results, token);

			if (results.Count == countBefore)
				await SearchNamesCoreAsync(folder, false, results, token);
		}

		/// <param name="isLimited">Finds the same items as the index of Windows: only the start of the words, and only the shortcuts in the hidden folders.</param>
		private async Task SearchNamesCoreAsync(string folder, bool isLimited, IList<ListedItem> results, CancellationToken token)
		{
			var matcher = CreateNameMatcher(isLimited);
			var matches = matcher.Literal.Length > 0 ? await SearchIndexAsync(folder, isLimited, token) : null;
			await Task.Factory.StartNew(
				() =>
				{
					if (matches is not (var paths, var flags))
						SearchWithWin32([(folder, RequiresFindTimeout(folder), false)], matcher, true, isLimited, results, token);
					else if (MaxItemCount > 0)
						AddItems(paths, results, token);
					else
						SearchWithWin32(paths.Zip(flags, (path, flag) => (path, (flag & NameSearchFlags.Cloud) != 0, isLimited && (flag & NameSearchFlags.Hidden) != 0)), matcher, false, false, results, token);
				},
				token,
				TaskCreationOptions.LongRunning,
				TaskScheduler.Default)
				.WaitAsync(token);
		}

		/// <returns>The folders to read, or the best items for the suggestions. Null if there is no index, in which case the disk is read.</returns>
		private async Task<(string[] Paths, byte[] Flags)?> SearchIndexAsync(string folder, bool isLimited, CancellationToken token)
		{
			if (!UserSettingsService.GeneralSettingsService.UseSearchIndex)
				return null;

			try
			{
				return await Task.Run<(string[], byte[])?>(async () =>
				{
					// More suggestions are asked for, since some of them can be left out
					var operation = MaxItemCount > 0 ?
						Server.SearchService.FindBestItemsAsync(folder, Query ?? string.Empty, NamePattern, isLimited, (int)MaxItemCount * 5) :
						Server.SearchService.FindFoldersAsync(folder, Query ?? string.Empty, NamePattern, isLimited);

					return await operation.AsTask(token) is { } result ? (result.Paths, result.Flags) : null;
				}, token);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				App.Logger.LogWarning(ex, "Failed to search in the name index");
				return null;
			}
		}

		/// <summary>
		/// Loads the name index of the drive before the first search, or builds it if it's missing.
		/// </summary>
		public static Task PrepareIndexAsync(string folder)
			=> Task.Run(() => SafetyExtensions.IgnoreExceptions(() => Server.SearchService.PrepareIndex(folder), App.Logger));

		private void AddItems(string[] paths, IList<ListedItem> results, CancellationToken token)
		{
			foreach (var path in paths)
			{
				if (token.IsCancellationRequested || results.Count >= UsedMaxItemCount)
					break;

				using var findHandle = FindFirstFile(path, useTimeout: false, out var findData, token, matchAll: false);
				if (findHandle is { IsInvalid: false })
					AddWin32Result(path, findData, false, results, token);
			}

			RaiseSearchTickIfDue(token);
		}

		private string NamePattern => $"*{QueryWithWildcard}";

		private FileNameMatcher CreateNameMatcher(bool matchWordStarts)
			=> new(Query ?? string.Empty, NamePattern, matchWordStarts);

		private void SearchWithWin32(IEnumerable<(string Path, bool UseFindTimeout, bool HiddenOnly)> folders, FileNameMatcher matcher, bool includeSubfolders, bool skipHiddenFolders, IList<ListedItem> results, CancellationToken token)
		{
			using var pendingFolders = new BlockingCollection<(string Path, bool UseFindTimeout, bool HiddenOnly)>(new ConcurrentQueue<(string, bool, bool)>(folders));
			var pendingFolderCount = pendingFolders.Count;
			if (pendingFolderCount == 0)
				return;

			// Only the folders found by the name index are read at the same time, since there are few of them
			var readers = new Task[includeSubfolders ? 1 : folderReaderCount];
			for (var i = 0; i < readers.Length; i++)
				readers[i] = Task.Factory.StartNew(SearchPendingFolders, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

			Task.WaitAll(readers);

			void SearchPendingFolders()
			{
				foreach (var (folder, useFindTimeout, hiddenOnly) in pendingFolders.GetConsumingEnumerable())
				{
					try
					{
						if (!token.IsCancellationRequested && results.Count < UsedMaxItemCount)
							SearchFolder(folder, useFindTimeout, hiddenOnly);
					}
					finally
					{
						if (Interlocked.Decrement(ref pendingFolderCount) == 0)
							pendingFolders.CompleteAdding();
					}
				}
			}

			void SearchFolder(string folder, bool useFindTimeout, bool hiddenOnly)
			{
				using (var findHandle = FindFirstFile(folder, useFindTimeout, out var findData, token))
				{
					if (findHandle is null || findHandle.IsInvalid)
						return;

					do
					{
						var fileName = findData.cFileName.ToString();
						if (fileName is "." or "..")
							continue;

						var attributes = (FileAttributes)findData.dwFileAttributes;
						var isDirectory = attributes.HasFlag(FileAttributes.Directory);
						var reparseTag = attributes.HasFlag(FileAttributes.ReparsePoint) ? findData.dwReserved0 : 0;

						if (includeSubfolders && isDirectory && !IsNameSurrogateReparseTag(reparseTag))
						{
							Interlocked.Increment(ref pendingFolderCount);
							pendingFolders.Add((Path.Combine(folder, fileName), useFindTimeout || IsCloudFilesReparseTag(reparseTag), hiddenOnly || (skipHiddenFolders && attributes.HasFlag(FileAttributes.Hidden))));
						}

						if (matcher.IsMatch(fileName))
							AddWin32Result(Path.Combine(folder, fileName), findData, hiddenOnly, results, token);
					}
					while (!token.IsCancellationRequested && results.Count < UsedMaxItemCount && PInvoke.FindNextFile(findHandle, out findData));
				}

				RaiseSearchTickIfDue(token);
			}
		}

		private void AddWin32Result(string itemPath, in WIN32_FIND_DATAW findData, bool hiddenOnly, IList<ListedItem> results, CancellationToken token)
		{
			var fileName = findData.cFileName.ToString();
			var attributes = (FileAttributes)findData.dwFileAttributes;
			var isHidden = attributes.HasFlag(FileAttributes.Hidden);
			var isShortcut = !attributes.HasFlag(FileAttributes.Directory) && FileExtensionHelpers.IsShortcutOrUrlFile(fileName);

			var shouldBeListed = isHidden ?
				showHiddenItems && (!attributes.HasFlag(FileAttributes.System) || showProtectedSystemFiles) :
				!hiddenOnly || isShortcut;
			if (!shouldBeListed || (fileName.StartsWith('.') && !showDotFiles) || indexedResultPaths.Contains(itemPath))
				return;

			try
			{
				if ((isShortcut ? GetShortcutItem(itemPath, findData) : GetListedItemAsync(itemPath, findData)) is { } item)
					AddResult(results, item, token);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Error creating ListedItem from Win32 find data");
			}
		}

		private static FindCloseSafeHandle? FindFirstFile(string folder, bool useTimeout, out WIN32_FIND_DATAW findData, CancellationToken token, bool matchAll = true)
		{
			var pattern = matchAll ? Path.Join(folder, "*") : folder;
			if (!useTimeout)
				return FindFirstFile(pattern, out findData);

			var findTask = Task.Run(() => (Handle: FindFirstFile(pattern, out var data), Data: data));
			try
			{
				if (findTask.Wait(TimeSpan.FromSeconds(5), token))
				{
					(var handle, findData) = findTask.Result;
					return handle;
				}
			}
			catch (OperationCanceledException)
			{
			}

			_ = findTask.ContinueWith(t => t.Result.Handle.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
			findData = default;
			return null;
		}

		private static unsafe FindCloseSafeHandle FindFirstFile(string pattern, out WIN32_FIND_DATAW findData)
		{
			WIN32_FIND_DATAW data = default;
			var handle = PInvoke.FindFirstFileEx(pattern, FINDEX_INFO_LEVELS.FindExInfoBasic,
				&data, FINDEX_SEARCH_OPS.FindExSearchNameMatch, FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);
			findData = data;
			return handle;
		}

		private static bool RequiresFindTimeout(string root)
		{
			if (DriveHelpers.IsNetworkPath(root))
				return true;

			try
			{
				// Virtual cloud drives such as Google Drive report Fixed but aren't NTFS
				var drive = new DriveInfo(root);
				return drive.DriveType is not System.IO.DriveType.Fixed
					|| drive.DriveFormat is not ("NTFS" or "ReFS")
					|| File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint);
			}
			catch (Exception)
			{
				return true;
			}
		}

		// Junctions, symlinks and mount points
		private static bool IsNameSurrogateReparseTag(uint reparseTag)
			=> (reparseTag & 0x20000000) != 0;

		// IO_REPARSE_TAG_CLOUD and IO_REPARSE_TAG_CLOUD_1 to _F
		private static bool IsCloudFilesReparseTag(uint reparseTag)
			=> (reparseTag & 0xFFFF0FFF) == 0x9000001A;

		private static ShortcutItem GetShortcutItem(string itemPath, WIN32_FIND_DATAW findData)
		{
			string fileName = findData.cFileName.ToString();
			var isUrl = FileExtensionHelpers.IsWebLinkFile(fileName);
			var isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden;
			PInvoke.FileTimeToSystemTime(findData.ftLastWriteTime, out SYSTEMTIME modifiedTime);
			PInvoke.FileTimeToSystemTime(findData.ftCreationTime, out SYSTEMTIME createdTime);
			var fileSize = Win32FindDataExtensions.GetSize(findData);

			return new ShortcutItem(null)
			{
				PrimaryItemAttribute = StorageItemTypes.File,
				FileExtension = fileName.Contains('.', StringComparison.Ordinal) ? Path.GetExtension(itemPath)! : string.Empty,
				IsHiddenItem = isHidden,
				Opacity = isHidden ? Constants.UI.DimItemOpacity : 1,
				FileImage = null,
				LoadFileIcon = false,
				ItemNameRaw = fileName,
				ItemDateModifiedReal = modifiedTime.ToDateTime(),
				ItemDateCreatedReal = createdTime.ToDateTime(),
				ItemType = isUrl ? Strings.ShortcutWebLinkFileType.GetLocalizedResource() : Strings.Shortcut.GetLocalizedResource(),
				ItemPath = itemPath,
				FileSize = fileSize.ToSizeString(),
				FileSizeBytes = fileSize,
				IsUrl = isUrl,
			};
		}

		private ListedItem? GetListedItemAsync(string itemPath, WIN32_FIND_DATAW findData)
		{
			string fileName = findData.cFileName.ToString();
			ListedItem? listedItem = null;
			var isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden;
			var isFolder = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) == FileAttributes.Directory;
			PInvoke.FileTimeToSystemTime(findData.ftLastWriteTime, out SYSTEMTIME systemModifiedTimeOutput);
			PInvoke.FileTimeToSystemTime(findData.ftCreationTime, out SYSTEMTIME systemCreatedTimeOutput);

			if (!isFolder)
			{
				string? itemFileExtension = null;
				string? itemType = null;
				long fileSize = Win32FindDataExtensions.GetSize(findData);
				if (fileName.Contains('.', StringComparison.Ordinal))
				{
					itemFileExtension = Path.GetExtension(itemPath);
					itemType = itemFileExtension!.Trim('.') + " " + itemType;
				}

				listedItem = new ListedItem(null)
				{
					PrimaryItemAttribute = StorageItemTypes.File,
					ItemNameRaw = fileName,
					ItemPath = itemPath,
					ItemDateModifiedReal = systemModifiedTimeOutput.ToDateTime(),
					ItemDateCreatedReal = systemCreatedTimeOutput.ToDateTime(),
					IsHiddenItem = isHidden,
					LoadFileIcon = false,
					FileExtension = itemFileExtension,
					ItemType = itemType,
					Opacity = isHidden ? Constants.UI.DimItemOpacity : 1,
					FileSize = fileSize.ToSizeString(),
					FileSizeBytes = fileSize,
				};
			}
			else
			{
				if (fileName != "." && fileName != "..")
				{
					listedItem = new ListedItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						ItemNameRaw = fileName,
						ItemPath = itemPath,
						ItemDateModifiedReal = systemModifiedTimeOutput.ToDateTime(),
						ItemDateCreatedReal = systemCreatedTimeOutput.ToDateTime(),
						IsHiddenItem = isHidden,
						LoadFileIcon = false,
						ItemType = folderTypeTextLocalized,
						Opacity = isHidden ? Constants.UI.DimItemOpacity : 1
					};
				}
			}

			return listedItem;
		}

		private async Task<ListedItem> GetListedItemAsync(IStorageItem item)
		{
			ListedItem? listedItem = null;
			if (item.IsOfType(StorageItemTypes.Folder))
			{
				var folder = item.AsBaseStorageFolder()
					?? throw new InvalidOperationException($"The search result '{item.Path}' could not be opened as a folder.");

				var props = await folder.GetBasicPropertiesAsync();
				if (folder is BinStorageFolder binFolder)
				{
					listedItem = new RecycleBinItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						ItemNameRaw = folder.DisplayName,
						ItemPath = folder.Path,
						ItemDateModifiedReal = props.DateModified,
						ItemDateCreatedReal = folder.DateCreated,
						ItemType = folderTypeTextLocalized,
						Opacity = 1,
						FileSize = props.Size.ToSizeString(),
						FileSizeBytes = (long)props.Size,
						ItemDateDeletedReal = binFolder.DateDeleted,
						ItemOriginalPath = binFolder.OriginalPath
					};
				}
				else
				{
					listedItem = new ListedItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.Folder,
						ItemNameRaw = folder.DisplayName,
						ItemPath = folder.Path,
						ItemDateModifiedReal = props.DateModified,
						ItemDateCreatedReal = folder.DateCreated,
						ItemType = folderTypeTextLocalized,
						Opacity = 1
					};
				}
			}
			else if (item.IsOfType(StorageItemTypes.File))
			{
				var file = item.AsBaseStorageFile()
					?? throw new InvalidOperationException($"The search result '{item.Path}' could not be opened as a file.");

				var props = await file.GetBasicPropertiesAsync();
				string? itemFileExtension = null;
				string? itemType = null;
				if (file.Name.Contains('.', StringComparison.Ordinal))
				{
					itemFileExtension = Path.GetExtension(file.Path);
					itemType = itemFileExtension!.Trim('.') + " " + itemType;
				}

				var itemSize = props.Size.ToSizeString();

				if (file is BinStorageFile binFile)
				{
					listedItem = new RecycleBinItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						ItemNameRaw = file.Name,
						ItemPath = file.Path,
						LoadFileIcon = false,
						FileExtension = itemFileExtension,
						FileSizeBytes = (long)props.Size,
						FileSize = itemSize,
						ItemDateModifiedReal = props.DateModified,
						ItemDateCreatedReal = file.DateCreated,
						ItemType = itemType,
						Opacity = 1,
						ItemDateDeletedReal = binFile.DateDeleted,
						ItemOriginalPath = binFile.OriginalPath
					};
				}
				else if (FileExtensionHelpers.IsShortcutOrUrlFile(file.Path))
				{
					var isUrl = FileExtensionHelpers.IsWebLinkFile(file.Path);
					var shortcutItem = new ShortcutItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						FileExtension = itemFileExtension,
						IsHiddenItem = false,
						Opacity = 1,
						FileImage = null,
						LoadFileIcon = false,
						ItemNameRaw = file.Name,
						ItemDateModifiedReal = props.DateModified,
						ItemDateCreatedReal = file.DateCreated,
						ItemType = isUrl ? Strings.ShortcutWebLinkFileType.GetLocalizedResource() : Strings.Shortcut.GetLocalizedResource(),
						ItemPath = file.Path,
						FileSize = itemSize,
						FileSizeBytes = (long)props.Size,
						IsUrl = isUrl,
					};
					listedItem = shortcutItem;
				}
				else
				{
					listedItem = new ListedItem(null)
					{
						PrimaryItemAttribute = StorageItemTypes.File,
						ItemNameRaw = file.Name,
						ItemPath = file.Path,
						LoadFileIcon = false,
						FileExtension = itemFileExtension,
						FileSizeBytes = (long)props.Size,
						FileSize = itemSize,
						ItemDateModifiedReal = props.DateModified,
						ItemDateCreatedReal = file.DateCreated,
						ItemType = itemType,
						Opacity = 1
					};
				}
			}
			return listedItem
				?? throw new InvalidOperationException($"The search result '{item.Path}' is neither a file nor a folder.");
		}

		private QueryOptions ToQueryOptions()
		{
			var query = new QueryOptions
			{
				FolderDepth = FolderDepth.Deep,
				UserSearchFilter = AQSQuery ?? string.Empty,
			};

			query.IndexerOption = IndexerOption.UseIndexerWhenAvailable;

			query.SortOrder.Clear();
			query.SortOrder.Add(new SortEntry { PropertyName = "System.Search.Rank", AscendingOrder = false });

			query.SetPropertyPrefetch(PropertyPrefetchOptions.BasicProperties, null);

			return query;
		}

		private static Task<FilesystemResult<BaseStorageFolder>> GetStorageFolderAsync(string path)
			=> FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFolderFromPathAsync(path));

		private static Task<FilesystemResult<BaseStorageFile>> GetStorageFileAsync(string path)
			=> FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFileFromPathAsync(path));
	}
}
