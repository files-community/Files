// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Storage;

namespace Files.App.Server;

internal static class FolderUpdateCatalog
{
	// The shell notifications are delivered to a window, so they are received on the server dispatcher
	internal static Task StartAsync() => ServerHost.InvokeAsync(() =>
	{
		WindowsFolderUpdateManager.Default.FolderUpdated += OnFolderUpdated;
		WindowsFolderUpdateManager.Default.Start();
	});

	// Lets every Files window reload a folder's icon, e.g. after its custom icon was changed in File Explorer
	private static void OnFolderUpdated(object? sender, string path)
		=> ServerEvents.Notify(ServerChangeNames.FolderUpdated(path));

	internal static void Stop()
	{
		WindowsFolderUpdateManager.Default.FolderUpdated -= OnFolderUpdated;
		WindowsFolderUpdateManager.Default.Dispose();
	}
}
