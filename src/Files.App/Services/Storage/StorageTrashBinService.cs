// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;

namespace Files.App.Services
{
	/// <inheritdoc cref="IStorageTrashBinService"/>
	public class StorageTrashBinService : IStorageTrashBinService
	{
		/// <inheritdoc/>
		public Files.Storage.ITrashWatcher Watcher => watcher;
		private readonly ServerTrashWatcher watcher = new();

		public event EventHandler? StateChanged;

		/// <inheritdoc/>
		public event EventHandler? HasItemsChanged;

		private bool hasItems;
		private int refreshVersion;

		public StorageTrashBinService()
		{
			watcher.BatchReceived += (_, _) => QueueRefresh();
			QueueRefresh();
		}

		private void QueueRefresh()
		{
			App.UiDispatcher?.TryEnqueue(() =>
			{
				_ = SafetyExtensions.IgnoreExceptions(async () =>
				{
					var version = ++refreshVersion;
					var value = await Server.RecycleBinService.HasRecycleBinItemsAsync();
					if (version != refreshVersion)
						return;
					var hasItemsChanged = value != hasItems;
					hasItems = value;
					// Size consumers also need notification when availability stays the same.
					StateChanged?.Invoke(this, EventArgs.Empty);
					if (hasItemsChanged)
						HasItemsChanged?.Invoke(this, EventArgs.Empty);
				}, App.Logger);
			});
		}

		/// <inheritdoc/>
		public async Task<List<ShellFileItem>> GetAllRecycleBinFoldersAsync()
		{
			return (await Win32Helper.GetShellFolderAsync(Constants.UserEnvironmentPaths.RecycleBinPath, false, true, 0, int.MaxValue)).Enumerate;
		}

		/// <inheritdoc/>
		public async Task<(bool HasRecycleBin, long NumItems, long BinSize)> QueryRecycleBinAsync(string drive = "")
		{
			var info = await Server.RecycleBinService.QueryRecycleBinAsync(drive);
			return (info.Available, info.Count, info.Size);
		}

		/// <inheritdoc/>
		public async Task<ulong> GetSizeAsync()
		{
			return (ulong)(await QueryRecycleBinAsync()).BinSize;
		}

		/// <inheritdoc/>
		public bool HasItems() => hasItems;

		/// <inheritdoc/>
		public bool IsUnderTrashBin(string? path)
		{
			return
				!string.IsNullOrWhiteSpace(path) &&
				RegexHelpers.RecycleBinPath().IsMatch(path);
		}

		/// <inheritdoc/>
		public async Task<bool> CanGoTrashBin(string? path)
		{
			if (string.IsNullOrEmpty(path) ||
				path.StartsWith(@"\\?\", StringComparison.Ordinal))
				return false;

			var result = await FileOperationsHelpers.TestRecycleAsync(path.Split('|'));

			return
				result.Item1 &= result.Item2 is not null &&
				result.Item2.Items.All(x => x.Succeeded);
		}

		/// <inheritdoc/>
		public bool EmptyTrashBin()
		{
			IShellView? recycleBinView = null;
			try
			{
				PInvoke.SHGetKnownFolderItem(FOLDERID.FOLDERID_RecycleBinFolder, KNOWN_FOLDER_FLAG.KF_FLAG_DEFAULT, null, out IShellItem recycleBinFolder).ThrowOnFailure();
				recycleBinFolder.BindToHandler(null, PInvoke.BHID_SFViewObject, out recycleBinView).ThrowOnFailure();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to create the Recycle Bin shell view.");
			}

			// TODO: Use IFileOperation instead of its wrapper for the operation status to be reported.
			var fRes = PInvoke.SHEmptyRecycleBin(
				new(),
				string.Empty,
				0x00000001 | 0x00000002 /* SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI */)
			.Succeeded;

			if (fRes)
			{
				PInvoke.SHUpdateRecycleBinIcon();

				if (recycleBinView is not null)
				{
					HRESULT hr = recycleBinView.Refresh();
					if (hr.Failed)
						App.Logger.LogWarning("Failed to refresh the Recycle Bin shell view. HRESULT: 0x{HResult:X8}", hr.Value);
				}
			}

			return fRes;
		}

		/// <inheritdoc/>
		public async Task<bool> RestoreAllTrashesAsync()
		{
			return await STATask.Run(() =>
			{
				try
				{
					RestoreAllTrashesInternal();

					return true;
				}
				catch
				{
					return false;
				}
			}, App.Logger);
		}

		private unsafe bool RestoreAllTrashesInternal()
		{
			// Get IShellItem for Recycle Bin folder
			HRESULT hr = PInvoke.SHGetKnownFolderItem(FOLDERID.FOLDERID_RecycleBinFolder, KNOWN_FOLDER_FLAG.KF_FLAG_DEFAULT, null, out IShellItem pRecycleBinFolderShellItem);
			if (hr.ThrowIfFailedOnDebug().Failed)
				return false;

			// Get IEnumShellItems for Recycle Bin folder
			hr = pRecycleBinFolderShellItem.BindToHandler(null, PInvoke.BHID_EnumItems, out IEnumShellItems? pEnumShellItems);
			if (hr.ThrowIfFailedOnDebug().Failed || pEnumShellItems is null)
				return false;

			// Initialize how to perform the operation
			hr = PInvoke.CoCreateInstance(typeof(FileOperation).GUID, null, CLSCTX.CLSCTX_LOCAL_SERVER, out IFileOperation? pFileOperation);
			if (hr.ThrowIfFailedOnDebug().Failed || pFileOperation is null)
				return false;

			hr = pFileOperation.SetOperationFlags(FILEOPERATION_FLAGS.FOF_NO_UI);
			if (hr.ThrowIfFailedOnDebug().Failed)
				return false;

			hr = pFileOperation.SetOwnerWindow(new(MainWindow.Instance.WindowHandle));
			if (hr.ThrowIfFailedOnDebug().Failed)
				return false;

			IShellItem[] shellItems = new IShellItem[1];
			while (pEnumShellItems.Next(1, shellItems, null) == HRESULT.S_OK)
			{
				IShellItem shellItem = shellItems[0];

				if (shellItem is not IShellItem2 shellItem2)
					continue;

				hr = PInvoke.PSGetPropertyKeyFromName("System.Recycle.DeletedFrom", out var originalPathPropertyKey);
				if (hr.Failed)
					continue;

				hr = shellItem2.GetString(originalPathPropertyKey, out var szOriginalPath);
				if (hr.Failed)
					continue;

				try
				{
					// Get IShellItem of the original path
					hr = PInvoke.SHCreateItemFromParsingName(szOriginalPath.ToString(), null, out IShellItem originalPathShellItem);
					if (hr.Failed)
						continue;

					// Define the shell item to restore
					hr = pFileOperation.MoveItem(shellItem, originalPathShellItem, null!, null!);
				}
				finally
				{
					PInvoke.CoTaskMemFree(szOriginalPath);
				}
			}

			// Perform
			hr = pFileOperation.PerformOperations();
			if (hr.ThrowIfFailedOnDebug().Failed)
				return false;

			// Reset the icon
			PInvoke.SHUpdateRecycleBinIcon();

			return true;
		}
	}
}
