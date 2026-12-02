// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Files.Platform.Linux.Clipboard;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.Logging;
using System.IO;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Utils.Storage
{
	public sealed partial class FilesystemHelpers
	{
		internal static void SetFolderDropOperation(DragEventArgs e, string folderName, bool defaultToMove, bool copyFromArchive = false, bool supportsLink = true)
		{
			var isInternal = e.DataView.Properties.TryGetValue(FileDragActions.InternalDragProperty, out var value) && value is true;
			var operation = FileDragActions.ChooseFolderOperation(e.DataView.RequestedOperation, e.AllowedOperations, e.Modifiers,
				isInternal, defaultToMove, copyFromArchive, supportsLink);
			e.AcceptedOperation = operation;
			e.DragUIOverride.IsCaptionVisible = operation != DataPackageOperation.None;
			if (operation == DataPackageOperation.None)
				return;

			var caption = operation switch
			{
				DataPackageOperation.Copy => Strings.CopyToFolderCaptionText,
				DataPackageOperation.Link => Strings.LinkToFolderCaptionText,
				_ => Strings.MoveToFolderCaptionText,
			};
			e.DragUIOverride.Caption = string.Format(caption.GetLocalizedResource(), folderName);
		}

		public static bool HasDraggedStorageItems(DataPackageView packageView)
			=> packageView is not null && (packageView.Contains(StandardDataFormats.StorageItems) || packageView.Contains(ClipboardFormats.UriList));

		public static async Task<IEnumerable<IStorageItemWithPath>> GetDraggedStorageItems(DataPackageView packageView)
		{
			try
			{
				IEnumerable<string> paths;
				if (packageView.Contains(ClipboardFormats.UriList))
				{
					// Uno's X11 host exposes the list as text, the Wayland host as the raw bytes it received.
					paths = await packageView.GetDataAsync(ClipboardFormats.UriList) switch
					{
						string text => ClipboardFormats.ParseUriList(text),
						byte[] bytes => ClipboardFormats.ParseUriList(System.Text.Encoding.UTF8.GetString(bytes)),
						_ => [],
					};
				}
				else if (packageView.Contains(StandardDataFormats.StorageItems))
				{
					// Uno exposes inbound XDND paths through this transport; keep only the paths.
					paths = (await packageView.GetStorageItemsAsync()).Select(item => item.Path);
				}
				else
				{
					return [];
				}

				return paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal)
					.Select(path => new StorableWithPath(path, Directory.Exists(path) ? FilesystemItemType.Directory : FilesystemItemType.File))
					.ToList();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Could not read dragged file paths.");
				return [];
			}
		}
	}
}
