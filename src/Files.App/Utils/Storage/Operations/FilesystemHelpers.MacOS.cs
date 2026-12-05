// Copyright (c) Files Community
// Licensed under the MIT License.

#if !WINDOWS
using Files.App.Controls.DragDrop;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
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

		/// <summary>
		/// Inbound drag/drop on macOS arrives through Uno's storage-items transport (there is no XDND
		/// uri-list flavour), so only <see cref="StandardDataFormats.StorageItems"/> is inspected.
		/// </summary>
		public static bool HasDraggedStorageItems(DataPackageView packageView)
			=> packageView is not null && packageView.Contains(StandardDataFormats.StorageItems);

		public static async Task<IEnumerable<IStorageItemWithPath>> GetDraggedStorageItems(DataPackageView packageView)
		{
			try
			{
				if (packageView is null || !packageView.Contains(StandardDataFormats.StorageItems))
					return [];

				var items = await packageView.GetStorageItemsAsync();
				return items
					.Select(item => item.Path)
					.Where(Path.IsPathFullyQualified)
					.Distinct(StringComparer.Ordinal)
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
#endif
