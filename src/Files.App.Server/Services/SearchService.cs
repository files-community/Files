// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Windows.Foundation;

namespace Files.App.Server;

public sealed partial class SearchService
{
	// Reading the drive isn't slower when so many folders have to be read
	private const int maxFolderCount = 50_000;

	private SearchService() { }

	public static void PrepareIndex(string folder) => NameIndexCatalog.Prepare(folder);

	// These methods return null when there is no index for the folder
	public static IAsyncOperation<NameSearchInfo?> FindFoldersAsync(string folder, string query, string pattern, bool matchWordStarts) => ServerAsync.Run(token => Task.Run(() =>
	{
		var matcher = new FileNameMatcher(query, pattern, matchWordStarts);
		return NameIndexCatalog.Search(folder, index => index.FindFolders(folder, matcher, maxFolderCount, token), token);
	}, token));

	public static IAsyncOperation<NameSearchInfo?> FindBestItemsAsync(string folder, string query, string pattern, bool matchWordStarts, int maxCount) => ServerAsync.Run(token => Task.Run(() =>
	{
		var matcher = new FileNameMatcher(query, pattern, matchWordStarts);
		return NameIndexCatalog.Search(folder, index => index.FindBestItems(folder, matcher, maxCount, token), token);
	}, token));
}
