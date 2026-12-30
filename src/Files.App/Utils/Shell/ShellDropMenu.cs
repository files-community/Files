// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using System.IO;
using System.Runtime.InteropServices.Marshalling;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Ole;
using Windows.Win32.System.SystemServices;
using Windows.Win32.UI.Shell;

namespace Files.App.Utils.Shell
{
	/// <summary>
	/// Hands right-button drops on file system folders to the shell, which shows File Explorer's drop menu.
	/// </summary>
	internal static class ShellDropMenu
	{
		private const DROPEFFECT AllEffects = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE | DROPEFFECT.DROPEFFECT_LINK;
		// MODIFIERKEYS_FLAGS has no Alt member
		private const MODIFIERKEYS_FLAGS MK_ALT = (MODIFIERKEYS_FLAGS)0x20;

		private static readonly IStorageTrashBinService TrashBinService = Ioc.Default.GetRequiredService<IStorageTrashBinService>();

		// Modifiers seen in the last DragOver, since the button is already released when Drop is raised
		private static DragDropModifiers lastModifiers;

		public static void TrackDragOver(DragEventArgs e)
			=> lastModifiers = e.Modifiers;

		public static async Task<bool> TryShowAsync(DragEventArgs e, string? destination)
		{
			var modifiers = lastModifiers | e.Modifiers;
			lastModifiers = DragDropModifiers.None;

			string[] paths;
			DROPEFFECT allowedEffects;
			try
			{
				// Other destinations, such as zip, FTP and Shell: paths, fail these or the Directory.Exists check below
				if (!modifiers.HasFlag(DragDropModifiers.RightButton) ||
					destination is null ||
					!Path.IsPathFullyQualified(destination) ||
					TrashBinService.IsUnderTrashBin(destination) ||
					e.DataView is not { } dataView ||
					(dataView.Properties.TryGetValue("Files_ActionBinder", out var actionBinder) && actionBinder is "Files_ShelfBinder") ||
					!FilesystemHelpers.HasDraggedStorageItems(dataView))
					return false;

				// DataPackageOperation and DROPEFFECT share the same values
				allowedEffects = (DROPEFFECT)(uint)e.AllowedOperations & AllEffects;
				if (allowedEffects == DROPEFFECT.DROPEFFECT_NONE)
					return false;

				var (items, isComplete) = await FilesystemHelpers.GetDraggedStorageItemsAsync(dataView);
				paths = items.Select(x => x.Path).ToArray();
				if (!isComplete ||
					paths.Length == 0 ||
					!await Task.Run(() => Directory.Exists(destination) && paths.All(x => Path.Exists(x) && !TrashBinService.IsUnderTrashBin(x))))
					return false;
			}
			catch (Exception ex)
			{
				// The drag source can revoke its data object at any time
				App.Logger.LogDebug(ex, "Failed to read the dropped items.");
				return false;
			}

			PInvoke.GetCursorPos(out var cursor);

			var keyState = MODIFIERKEYS_FLAGS.MK_RBUTTON;
			if (modifiers.HasFlag(DragDropModifiers.Shift))
				keyState |= MODIFIERKEYS_FLAGS.MK_SHIFT;
			if (modifiers.HasFlag(DragDropModifiers.Control))
				keyState |= MODIFIERKEYS_FLAGS.MK_CONTROL;
			if (modifiers.HasFlag(DragDropModifiers.Alt))
				keyState |= MK_ALT;

			var point = new POINTL() { x = cursor.X, y = cursor.Y };
			var hwnd = new HWND(MainWindow.Instance.WindowHandle);

			if (Enter(paths, destination, hwnd, keyState, point, allowedEffects) is not { } target)
				return false;

			// The shell performs the chosen operation, so the drag source must not move or delete anything
			e.AcceptedOperation = DataPackageOperation.None;

			// Leave the drop event before the shell's modal menu opens; the caller's deferral keeps the source waiting
			await Task.Yield();
			Win32Helper.BringToForegroundEx(hwnd);
			Drop(target.DropTarget, target.DataObject, keyState, point, allowedEffects);

			return true;
		}

		private static unsafe (IDropTarget DropTarget, IDataObject DataObject)? Enter(string[] paths, string destination, HWND hwnd, MODIFIERKEYS_FLAGS keyState, POINTL point, DROPEFFECT allowedEffects)
		{
			var items = new List<ShellItem>(paths.Length);

			try
			{
				foreach (var path in paths)
					items.Add(new ShellItem(path));

				var dataObject = ShellDataObject.Create(items);

				// Lets the shell run the operation on a background thread instead of inside Drop
				if (dataObject is IDataObjectAsyncCapability asyncCapability)
					asyncCapability.SetAsyncMode(true);

				using var folderItem = new ShellItem(destination);
				if (folderItem.IShellItem.BindToHandler(null, PInvoke.BHID_SFObject, out IShellFolder? folder).Failed || folder is null)
					return null;

				var dropTargetId = typeof(IDropTarget).GUID;
				if (folder.CreateViewObject(hwnd, &dropTargetId, out void* dropTargetPointer).Failed)
					return null;

				IDropTarget? dropTarget;
				try
				{
					dropTarget = ComInterfaceMarshaller<IDropTarget>.ConvertToManaged(dropTargetPointer);
				}
				finally
				{
					ComInterfaceMarshaller<IDropTarget>.Free(dropTargetPointer);
				}

				if (dropTarget is null)
					return null;

				var effect = allowedEffects;
				if (dropTarget.DragEnter(dataObject, keyState, point, ref effect).Failed)
					return null;

				if (effect == DROPEFFECT.DROPEFFECT_NONE)
				{
					dropTarget.DragLeave();
					return null;
				}

				return (dropTarget, dataObject);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to prepare the shell drop menu.");
				return null;
			}
			finally
			{
				foreach (var item in items)
					item.Dispose();
			}
		}

		private static void Drop(IDropTarget dropTarget, IDataObject dataObject, MODIFIERKEYS_FLAGS keyState, POINTL point, DROPEFFECT allowedEffects)
		{
			try
			{
				var effect = allowedEffects;
				if (dropTarget.DragOver(keyState, point, ref effect).Failed || effect == DROPEFFECT.DROPEFFECT_NONE)
				{
					dropTarget.DragLeave();
					return;
				}

				effect = allowedEffects;
				var hr = dropTarget.Drop(dataObject, keyState, point, ref effect);
				if (hr.Failed)
					App.Logger.LogDebug("The shell drop failed with {Result}.", hr);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to show the shell drop menu.");
			}
		}
	}
}
