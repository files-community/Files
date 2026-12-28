// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Services;

public sealed class WindowsJumpListService : IWindowsJumpListService
{
	public async Task InitializeAsync()
	{
		App.QuickAccessManager.UpdateQuickAccessWidget -= OnQuickAccessChanged;
		App.QuickAccessManager.UpdateQuickAccessWidget += OnQuickAccessChanged;
		await RefreshPinnedFoldersAsync();
	}

	public async Task AddFolderAsync(string path)
		=> await SafetyExtensions.IgnoreExceptions(async () => await Server.JumpListService.AddJumpListFolderAsync(path), App.Logger);

	public async Task RemoveFolderAsync(string path)
		=> await SafetyExtensions.IgnoreExceptions(async () => await Server.JumpListService.RemoveJumpListFolderAsync(path), App.Logger);

	public async Task RemoveFoldersAsync(IEnumerable<string> paths)
		=> await SafetyExtensions.IgnoreExceptions(async () =>
		{
			var folders = (await Server.JumpListService.GetJumpListFoldersAsync()).ToHashSet();
			await Task.WhenAll(paths.Where(path => folders.Contains(path) || folders.Contains(path + '?')).Select(RemoveFolderAsync));
		}, App.Logger);

	public async Task<IEnumerable<string>> GetFoldersAsync()
		=> (await Server.JumpListService.GetJumpListFoldersAsync()).ToArray();

	public async Task RefreshPinnedFoldersAsync()
		=> await SafetyExtensions.IgnoreExceptions(async () => await Server.JumpListService.RefreshJumpListAsync(), App.Logger);

	private async void OnQuickAccessChanged(object? sender, ModifyQuickAccessEventArgs e)
		=> await RefreshPinnedFoldersAsync();
}
