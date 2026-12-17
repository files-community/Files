// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Storage;

namespace Files.App.Server;

internal static class FolderUpdateCatalog
{
	// The shell notifications are delivered to a window, so they are received on the server dispatcher
	internal static Task StartAsync() => ServerHost.InvokeAsync(() =>
	{
		WindowsItemUpdateManager.Default.ItemUpdated += OnItemUpdated;
		WindowsItemUpdateManager.Default.Start();
	});

	// Lets every Files window reload a folder's icon, e.g. after its custom icon was changed in File Explorer
	private static void OnItemUpdated(object? sender, string path)
	{
		// Network paths are skipped and folders are checked off the dispatcher, since a drive can be slow to answer
		if (path.StartsWith(@"\\", StringComparison.Ordinal))
			return;

		_ = Task.Run(() =>
		{
			if (Directory.Exists(path))
				ServerEvents.Notify(ServerChangeNames.FolderUpdated(path));
		});
	}

	internal static void Stop()
	{
		WindowsItemUpdateManager.Default.ItemUpdated -= OnItemUpdated;
		WindowsItemUpdateManager.Default.Dispose();
	}
}
