// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Files.App.UserControls.Widgets
{
	/// <summary>
	/// Represents a control that displays a list of recent files with <see cref="WidgetFolderCardItem"/>.
	/// </summary>
	public sealed partial class RecentFilesWidget : UserControl
	{
		public RecentFilesWidgetViewModel ViewModel { get; set; } = Ioc.Default.GetRequiredService<RecentFilesWidgetViewModel>();

		public RecentFilesWidget()
		{
			InitializeComponent();
		}

		private void RecentFilesListView_ItemClick(object sender, ItemClickEventArgs e)
		{
			if (e.ClickedItem is not RecentItem { Path: { Length: > 0 } path })
				return;

			ViewModel.NavigateToPath(path);
		}

		private void RecentFilesListView_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			ViewModel.BuildItemContextMenu(e.OriginalSource, e);
		}

		private async void RecentFilesListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
		{
			var item = e.Items.OfType<RecentItem>().First();
			var storageItems = new List<IStorageItem>();

			try
			{
				var file = await StorageFile.GetFileFromPathAsync(item.Path);
				if (file != null)
					storageItems.Add(file);
			}
			catch
			{
				e.Cancel = true;
			}

			if (storageItems.Count > 0)
			{
				// Create a new data package and set the storage items
				DataPackage dataPackage = new DataPackage();
				dataPackage.SetStorageItems(storageItems);
				e.Data.SetDataProvider(StandardDataFormats.StorageItems, request => request.SetData(storageItems));

				e.Data.Properties[FileDragActions.InternalDragProperty] = true;
				e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy | DataPackageOperation.Link;
			}
		}
	}
}
