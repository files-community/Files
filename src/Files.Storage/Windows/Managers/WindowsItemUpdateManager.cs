// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace Files.Storage
{
	/// <summary>
	/// Raises <see cref="ItemUpdated"/> when the shell reports that an item was updated, e.g. when a folder's custom icon changed in any app.
	/// </summary>
	public sealed class WindowsItemUpdateManager : IDisposable
	{
		private readonly WindowsFolderChangeWatcher _folderChangeWatcher;

		public event EventHandler<string>? ItemUpdated;

		public static WindowsItemUpdateManager Default { get; } = new();

		private WindowsItemUpdateManager()
		{
			_folderChangeWatcher = new(PInvoke.FOLDERID_Desktop, SHCNE_ID.SHCNE_UPDATEITEM, recursive: true);
			_folderChangeWatcher.FolderChanged += FolderChangeWatcher_FolderChanged;
		}

		public void Start() => _folderChangeWatcher.Start();

		public void Stop() => _folderChangeWatcher.Stop();

		private void FolderChangeWatcher_FolderChanged(object? sender, WindowsFolderChangeEventArgs e)
		{
			if (!string.IsNullOrEmpty(e.Path))
				ItemUpdated?.Invoke(this, e.Path);
		}

		public void Dispose()
		{
			_folderChangeWatcher.FolderChanged -= FolderChangeWatcher_FolderChanged;
			_folderChangeWatcher.Dispose();
		}
	}
}
