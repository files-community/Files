// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace Files.Storage
{
	/// <summary>
	/// Raises <see cref="FolderUpdated"/> when the shell reports that a folder was updated, e.g. when its custom icon changed in any app.
	/// </summary>
	public sealed class WindowsFolderUpdateManager : IDisposable
	{
		private readonly WindowsFolderChangeWatcher _folderChangeWatcher;

		public event EventHandler<string>? FolderUpdated;

		public static WindowsFolderUpdateManager Default { get; } = new();

		private WindowsFolderUpdateManager()
		{
			_folderChangeWatcher = new(PInvoke.FOLDERID_Desktop, SHCNE_ID.SHCNE_UPDATEITEM, recursive: true);
			_folderChangeWatcher.FolderChanged += FolderChangeWatcher_FolderChanged;
		}

		public void Start() => _folderChangeWatcher.Start();

		public void Stop() => _folderChangeWatcher.Stop();

		private void FolderChangeWatcher_FolderChanged(object? sender, WindowsFolderChangeEventArgs e)
		{
			// Network paths are skipped since checking them can block
			if (string.IsNullOrEmpty(e.Path) || e.Path.StartsWith(@"\\", StringComparison.Ordinal) || !SystemIO.Directory.Exists(e.Path))
				return;

			FolderUpdated?.Invoke(this, e.Path);
		}

		public void Dispose()
		{
			_folderChangeWatcher.FolderChanged -= FolderChangeWatcher_FolderChanged;
			_folderChangeWatcher.Dispose();
		}
	}
}
