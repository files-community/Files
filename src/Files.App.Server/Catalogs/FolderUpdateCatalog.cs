// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Storage;

namespace Files.App.Server;

internal static class FolderUpdateCatalog
{
	private const int UpdateDelay = 500;

	private static readonly Lock gate = new();
	private static readonly Dictionary<string, long> pending = new(StringComparer.OrdinalIgnoreCase);
	private static readonly Timer timer = new(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);

	// The shell notifications are delivered to a window, so they are received on the server dispatcher
	private static readonly Lazy<Task> initialization = new(() => ServerHost.InvokeAsync(() =>
	{
		WindowsItemUpdateManager.Default.ItemUpdated += OnItemUpdated;
		WindowsItemUpdateManager.Default.Start();
	}));

	internal static Task StartAsync() => initialization.Value;

	// Lets every Files window reload an item's icon, e.g. after a folder's custom icon was changed in File Explorer
	private static void OnItemUpdated(object? sender, string path)
	{
		// The shell reports every change inside a folder, so wait until each item settles
		lock (gate)
		{
			pending[path] = Environment.TickCount64;
			if (pending.Count is 1)
				timer.Change(UpdateDelay, Timeout.Infinite);
		}
	}

	private static void Flush()
	{
		string[] settled;
		lock (gate)
		{
			var now = Environment.TickCount64;
			settled = pending.Where(update => now - update.Value >= UpdateDelay).Select(update => update.Key).ToArray();
			foreach (var path in settled)
				pending.Remove(path);
			if (pending.Count > 0)
				timer.Change(UpdateDelay, Timeout.Infinite);
		}

		if (settled.Length is 0)
			return;

		// A drive can be slow to answer
		_ = Task.Run(() =>
		{
			foreach (var path in settled)
			{
				if (Path.Exists(path))
					ServerEvents.Notify(ServerChangeNames.FolderUpdated(path));
			}
		});
	}

	internal static void Stop()
	{
		WindowsItemUpdateManager.Default.ItemUpdated -= OnItemUpdated;
		WindowsItemUpdateManager.Default.Dispose();
	}
}
