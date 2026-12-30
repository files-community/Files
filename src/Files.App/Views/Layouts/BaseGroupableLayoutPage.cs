// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.ViewModels.Layouts;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Foundation.Collections;
using Windows.System;
using Windows.UI.Core;
using Windows.Win32;
using WinRT;

namespace Files.App.Views.Layouts
{
	/// <summary>
	/// Represents layout page that can be grouped by.
	/// </summary>
	public abstract class BaseGroupableLayoutPage : BaseLayoutPage
	{
		// Constants

		private const int KEY_DOWN_MASK = 0x8000;

		// Fields

		protected int NextRenameIndex = 0;
		protected TextBox? renameTextBox;
		private bool isListResetBeforeRenameRestart;

		// Properties

		protected abstract ListViewBase ListViewBase { get; }
		protected abstract SemanticZoom RootZoom { get; }

		protected override ItemsControl ItemsControl => ListViewBase;

		// Constructor

		public BaseGroupableLayoutPage() : base()
		{
		}

		// Abstract methods

		protected abstract void ItemManipulationModel_AddSelectedItemInvoked(object? sender, ListedItem e);
		protected abstract void ItemManipulationModel_RemoveSelectedItemInvoked(object? sender, ListedItem e);
		protected abstract void ItemManipulationModel_FocusSelectedItemsInvoked(object? sender, EventArgs e);
		protected abstract void ItemManipulationModel_ScrollIntoViewInvoked(object? sender, ListedItem e);
		protected abstract void ItemManipulationModel_ScrollToTopInvoked(object? sender, EventArgs e);
		protected abstract void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e);
		protected abstract void EndRename(TextBox textBox);

		// Overridden methods

		protected override void InitializeCommandsViewModel()
		{
			var parentShellPage = ParentShellPageInstance
				?? throw new InvalidOperationException("The layout page must be associated with a shell page before its commands are initialized.");

			CommandsViewModel = new BaseLayoutViewModel(parentShellPage, ItemManipulationModel);
		}

		protected override void HookEvents()
		{
			UnhookEvents();

			ItemManipulationModel.FocusFileListInvoked += ItemManipulationModel_FocusFileListInvoked;
			ItemManipulationModel.SelectAllItemsInvoked += ItemManipulationModel_SelectAllItemsInvoked;
			ItemManipulationModel.ClearSelectionInvoked += ItemManipulationModel_ClearSelectionInvoked;
			ItemManipulationModel.InvertSelectionInvoked += ItemManipulationModel_InvertSelectionInvoked;
			ItemManipulationModel.AddSelectedItemInvoked += ItemManipulationModel_AddSelectedItemInvoked;
			ItemManipulationModel.TryKeepSelection = TryKeepSelection;
			ItemManipulationModel.AddSelectedItemsInvoked += ItemManipulationModel_AddSelectedItemsInvoked;
			ItemManipulationModel.AddSelectedItemsCompleted += ItemManipulationModel_AddSelectedItemsCompleted;
			ItemManipulationModel.RemoveSelectedItemInvoked += ItemManipulationModel_RemoveSelectedItemInvoked;
			ItemManipulationModel.FocusSelectedItemsInvoked += ItemManipulationModel_FocusSelectedItemsInvoked;
			ItemManipulationModel.StartRenameItemInvoked += ItemManipulationModel_StartRenameItemInvoked;
			ItemManipulationModel.ScrollIntoViewInvoked += ItemManipulationModel_ScrollIntoViewInvoked;
			ItemManipulationModel.ScrollToTopInvoked += ItemManipulationModel_ScrollToTopInvoked;
			ItemManipulationModel.RefreshItemThumbnailInvoked += ItemManipulationModel_RefreshItemThumbnail;
			ItemManipulationModel.RefreshItemsThumbnailInvoked += ItemManipulationModel_RefreshItemsThumbnail;
		}

		protected override void UnhookEvents()
		{
			if (ItemManipulationModel is null)
				return;

			ItemManipulationModel.FocusFileListInvoked -= ItemManipulationModel_FocusFileListInvoked;
			ItemManipulationModel.SelectAllItemsInvoked -= ItemManipulationModel_SelectAllItemsInvoked;
			ItemManipulationModel.ClearSelectionInvoked -= ItemManipulationModel_ClearSelectionInvoked;
			ItemManipulationModel.InvertSelectionInvoked -= ItemManipulationModel_InvertSelectionInvoked;
			ItemManipulationModel.AddSelectedItemInvoked -= ItemManipulationModel_AddSelectedItemInvoked;
			ItemManipulationModel.TryKeepSelection = null;
			ItemManipulationModel.AddSelectedItemsInvoked -= ItemManipulationModel_AddSelectedItemsInvoked;
			ItemManipulationModel.AddSelectedItemsCompleted -= ItemManipulationModel_AddSelectedItemsCompleted;
			ItemManipulationModel.RemoveSelectedItemInvoked -= ItemManipulationModel_RemoveSelectedItemInvoked;
			ItemManipulationModel.FocusSelectedItemsInvoked -= ItemManipulationModel_FocusSelectedItemsInvoked;
			ItemManipulationModel.StartRenameItemInvoked -= ItemManipulationModel_StartRenameItemInvoked;
			ItemManipulationModel.ScrollIntoViewInvoked -= ItemManipulationModel_ScrollIntoViewInvoked;
			ItemManipulationModel.ScrollToTopInvoked -= ItemManipulationModel_ScrollToTopInvoked;
			ItemManipulationModel.RefreshItemThumbnailInvoked -= ItemManipulationModel_RefreshItemThumbnail;
			ItemManipulationModel.RefreshItemsThumbnailInvoked -= ItemManipulationModel_RefreshItemsThumbnail;
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		[DynamicWindowsRuntimeCast(typeof(Button))]
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		[DynamicWindowsRuntimeCast(typeof(PasswordBox))]
		protected override void Page_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
		{
			if (ParentShellPageInstance is null ||
				ParentShellPageInstance.CurrentPageType != this.GetType() ||
				IsRenamingItem)
				return;

			// Don't block the various uses of enter key (key 13)
			var focusedElement = (FrameworkElement)FocusManager.GetFocusedElement(XamlRoot);
			var isHeaderFocused = DependencyObjectHelpers.FindParent<DataGridHeader>(focusedElement) is not null;
			if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Enter) == CoreVirtualKeyStates.Down ||
				(focusedElement is Button && !isHeaderFocused) || // Allow jumpstring when header is focused
				focusedElement is TextBox ||
				focusedElement is PasswordBox ||
				DependencyObjectHelpers.FindParent<ContentDialog>(focusedElement) is not null)
				return;

			base.Page_CharacterReceived(sender, args);
		}

		// Virtual methods

		protected virtual async void ItemManipulationModel_RefreshItemsThumbnail(object? sender, EventArgs e)
		{
			await ReloadSelectedItemsIconAsync();
		}

		protected virtual async void ItemManipulationModel_RefreshItemThumbnail(object? sender, EventArgs args)
		{
			await ReloadSelectedItemIconAsync();
		}

		protected virtual async Task ReloadSelectedItemIconAsync()
		{
			var parentShellPage = ParentShellPageInstance;
			var selectedItem = parentShellPage?.SlimContentPage?.SelectedItem;
			if (selectedItem is null)
				return;
			var shellViewModel = parentShellPage.GetRequiredShellViewModel();

			shellViewModel.CancelExtendedPropertiesLoading();
			selectedItem.ItemPropertiesInitialized = false;

			await shellViewModel.LoadExtendedItemPropertiesAsync(selectedItem);

			if (shellViewModel.EnabledGitProperties is not GitProperties.None &&
				selectedItem is IGitItem gitItem)
			{
				await shellViewModel.LoadGitPropertiesAsync(gitItem);
			}
		}

		protected virtual async Task ReloadSelectedItemsIconAsync()
		{
			var parentShellPage = ParentShellPageInstance;
			var selectedItems = parentShellPage?.SlimContentPage?.SelectedItems;
			if (selectedItems is null)
				return;
			var shellViewModel = parentShellPage.GetRequiredShellViewModel();

			shellViewModel.CancelExtendedPropertiesLoading();

			foreach (var selectedItem in selectedItems)
			{
				selectedItem.ItemPropertiesInitialized = false;
				await shellViewModel.LoadExtendedItemPropertiesAsync(selectedItem);
			}

			if (shellViewModel.EnabledGitProperties is not GitProperties.None)
			{
				await Task.WhenAll(selectedItems.Select(item =>
				{
					if (item is IGitItem gitItem)
						return shellViewModel.LoadGitPropertiesAsync(gitItem);

					return Task.CompletedTask;
				}));
			}
		}

		// Makes the arrow keys start from the first item instead of the position focused in the previous folder
		[DynamicWindowsRuntimeCast(typeof(SelectorItem))]
		protected void ResetKeyboardFocusPosition()
		{
			if (XamlRoot is null)
				return;

			var focusedElement = FocusManager.GetFocusedElement(XamlRoot);
			var isFileListFocused = ReferenceEquals(focusedElement, ListViewBase) || focusedElement is SelectorItem focusedItem && ListViewBase.IndexFromContainer(focusedItem) >= 0;
			if (!isFileListFocused || ListViewBase.SelectedItems.Count > 0 || ListViewBase.ContainerFromIndex(0) is not SelectorItem firstItem)
				return;

			// The list only updates its position when the focus actually moves
			if (ReferenceEquals(focusedElement, firstItem))
				(ListViewBase.ContainerFromIndex(1) as SelectorItem)?.Focus(FocusState.Programmatic);

			firstItem.Focus(FocusState.Programmatic);
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		protected virtual void ItemManipulationModel_FocusFileListInvoked(object? sender, EventArgs e)
		{
			try
			{
				if (App.AppModel.IsMainWindowClosed)
					return;

				var focusedElement = (FrameworkElement)FocusManager.GetFocusedElement(MainWindow.Instance.Content.XamlRoot);
				var isFileListFocused = DependencyObjectHelpers.FindParent<ListViewBase>(focusedElement) == ItemsControl;
				if (!isFileListFocused)
					ListViewBase.Focus(FocusState.Programmatic);
			}
			catch
			{
				// Handle exception in case the window is closed during the operation
			}
		}

		protected virtual void ItemManipulationModel_SelectAllItemsInvoked(object? sender, EventArgs e)
		{
			ListViewBase.SelectAll();
		}

		protected virtual void ItemManipulationModel_ClearSelectionInvoked(object? sender, EventArgs e)
		{
			ListViewBase.SelectedItems.Clear();
		}

		protected virtual void ItemManipulationModel_InvertSelectionInvoked(object? sender, EventArgs e)
		{
			if (SelectedItems.Count < GetAllItems().Count() / 2)
			{
				var oldSelectedItems = SelectedItems.ToList();
				ItemManipulationModel.SelectAllItems();
				ItemManipulationModel.RemoveSelectedItems(oldSelectedItems);
				return;
			}

			List<ListedItem> newSelectedItems = GetAllItems()
				.Cast<ListedItem>()
				.Except(SelectedItems)
				.ToList();

			ItemManipulationModel.SetSelectedItems(newSelectedItems);
		}

		protected virtual void ItemManipulationModel_StartRenameItemInvoked(object? sender, EventArgs e)
		{
			StartRenameItem();
		}

		protected override void ZoomIn()
		{
			RootZoom.IsZoomedInViewActive = true;
		}

		// Cached pages still have their selection when switching back to their layout
		private bool TryKeepSelection(List<ListedItem> items)
		{
			if (items.Count <= 1 || ListViewBase.SelectedItems.Count != items.Count)
				return false;

			var selectedItems = ListViewBase.SelectedItems.Cast<ListedItem>().ToList();
			if (!selectedItems.ToHashSet().SetEquals(items))
				return false;

			SelectedItems = selectedItems;
			return true;
		}

		private void ItemManipulationModel_AddSelectedItemsInvoked(object? sender, List<ListedItem> items)
		{
			if (items.Count <= 1 || NextRenameIndex != 0)
			{
				items.ForEach(ItemManipulationModel.AddSelectedItem);
				return;
			}

			// The list rebuilds its whole selection on every change, so adjacent items are selected together
			var itemsToSelect = items.ToHashSet<object>();
			var ranges = new List<ItemIndexRange>();
			var allItems = ListViewBase.Items.ToList();
			for (int index = 0; index < allItems.Count; index++)
			{
				var firstIndex = index;
				while (index < allItems.Count && itemsToSelect.Contains(allItems[index]))
					index++;

				if (index > firstIndex)
					ranges.Add(new(firstIndex, (uint)(index - firstIndex)));
			}

			ranges.ForEach(ListViewBase.SelectRange);
		}

		private readonly List<SelectionChangedEventArgs> pendingSelectionChanges = [];

		// Handles the items added by AddSelectedItems once instead of once per item
		private void ItemManipulationModel_AddSelectedItemsCompleted(object? sender, EventArgs e)
		{
			if (pendingSelectionChanges.Count == 0)
				return;

			var changes = pendingSelectionChanges.ToList();
			pendingSelectionChanges.Clear();

			var selectedItems = ListViewBase.SelectedItems.Cast<ListedItem>().Where(x => x is not null).ToList();
			if (!SelectedItems.SequenceEqual(selectedItems))
				SelectedItems = selectedItems;

			changes.ForEach(OnSelectionChanged);
		}

		protected virtual void FileList_SelectionChanged(object sender, SelectionChangedEventArgs? e)
		{
			// The first item is handled right away so the change from no selection is reported
			if (e is not null && ItemManipulationModel.IsAddingSelectedItems && IsItemSelected)
			{
				pendingSelectionChanges.Add(e);
				return;
			}

			if (e is null && SelectedItems?.Count == 0)
				return;

			if (e is not null && e.AddedItems.Count == 0 && e.RemovedItems.Count == 0)
				return;

			var selectedItems = ListViewBase.SelectedItems.Cast<ListedItem>().Where(x => x is not null).ToList();

			if (SelectedItems is not null && SelectedItems.SequenceEqual(selectedItems))
				return;

			SelectedItems = selectedItems;

			if (e is null)
				return;

			OnSelectionChanged(e);
		}

		protected abstract void OnSelectionChanged(SelectionChangedEventArgs e);

		protected virtual void SelectionRectangle_SelectionStarted(object? sender, EventArgs e)
		{
			isDraggingSelectionRectangle = true;
		}

		protected virtual void SelectionRectangle_SelectionEnded(object? sender, EventArgs e)
		{
			isDraggingSelectionRectangle = false;
			FlushSelectionToToolbar();
			ListViewBase.Focus(FocusState.Programmatic);
		}

		protected static bool ShouldShowExtensionInRename(ListedItem item) =>
			(!item.IsFolder || item.IsArchive) && !item.IsShortcut && item is not AlternateStreamItem;

		/// <summary>
		/// Gets whether the rows are shorter than the default rename text box
		/// </summary>
		protected virtual bool IsRenameTextBoxCompact => false;

		protected void SetRenameTextBoxSize(TextBox textBox)
		{
			if (IsRenameTextBoxCompact)
			{
				textBox.MinHeight = 20;
				textBox.Padding = new Thickness(10, 0, 6, 0);
			}
			else
			{
				textBox.ClearValue(FrameworkElement.MinHeightProperty);
				textBox.ClearValue(Control.PaddingProperty);
			}
		}

		/// <summary>
		/// Shrinks the selection checkbox to fit compact rows
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(ScaleTransform))]
		protected static void SetSelectionCheckboxSize(CheckBox? checkbox, bool isCompact)
		{
			if (checkbox is null || isCompact == (checkbox.RenderTransform is ScaleTransform))
				return;

			checkbox.RenderTransform = isCompact ? new ScaleTransform() { ScaleX = 0.8, ScaleY = 0.8 } : null;
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		[DynamicWindowsRuntimeCast(typeof(TextBlock))]
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		protected virtual void StartRenameItem(string itemNameTextBox)
		{
			RenamingItem = SelectedItem;
			var renamingItem = RenamingItem;
			if (renamingItem is null)
				return;

			int extensionLength = renamingItem.FileExtension?.Length ?? 0;

			ListViewItem? listViewItem = ListViewBase.ContainerFromItem(renamingItem) as ListViewItem;
			if (listViewItem is null)
				return;

			TextBlock? textBlock = listViewItem.FindDescendant("ItemName") as TextBlock;
			TextBox? textBox = listViewItem.FindDescendant(itemNameTextBox) as TextBox;
			if (textBlock is null || textBox is null)
				throw new InvalidOperationException("The rename controls are not available for the selected item.");

			string editText = ShouldShowExtensionInRename(renamingItem) ? renamingItem.ItemNameRaw! : textBlock.Text;
			textBox.Text = editText;
			OldItemName = editText;
			SetRenameTextBoxSize(textBox);
			textBlock.Visibility = Visibility.Collapsed;
			textBox.Visibility = Visibility.Visible;

			var parentGrid = textBox.FindParent<Grid>();
			if (parentGrid is null)
			{
				textBlock.Visibility = Visibility.Visible;
				textBox.Visibility = Visibility.Collapsed;
				return;
			}

			Grid.SetColumnSpan(parentGrid, 8);

			textBox.Focus(FocusState.Pointer);
			textBox.LostFocus += RenameTextBox_LostFocus;
			textBox.KeyDown += RenameTextBox_KeyDown;

			int selectedTextLength = editText.Length;

			if (!renamingItem.IsShortcut && (ShouldShowExtensionInRename(renamingItem) || UserSettingsService.FoldersSettingsService.ShowFileExtensions))
				selectedTextLength -= extensionLength;

			textBox.Select(0, selectedTextLength);
			IsRenamingItem = true;

			renameTextBox = textBox;
			WatchRenameContainer();
			if (guardRenameFromDoubleClick)
				DeferRenameTextBoxHitTesting(textBox);
		}

		protected async void DeferRenameTextBoxHitTesting(TextBox textBox)
		{
			// Lets a double click pass through to the list so it opens the item instead of landing in the text box
			textBox.IsHitTestVisible = false;
			await Task.Delay(RenameDoubleClickGuardDuration);
			textBox.IsHitTestVisible = true;
		}

		protected void CancelRenameOnDoubleClick(ListedItem? item)
		{
			if (item is null || item != RenamingItem || renameTextBox is null || !IsRenameDoubleClickGuardActive)
				return;

			renameTextBox.LostFocus -= RenameTextBox_LostFocus;
			renameTextBox.Text = OldItemName;
			EndRename(renameTextBox);
		}

		// Finds the row hosting the rename text box when the renamed item no longer has one
		[DynamicWindowsRuntimeCast(typeof(SelectorItem))]
		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		protected static SelectorItem? FindRenameContainer(TextBox? textBox)
		{
			DependencyObject? element = textBox;
			while (element is not null and not SelectorItem)
				element = (element as FrameworkElement)?.Parent ?? VisualTreeHelper.GetParent(element);

			return element as SelectorItem;
		}

		protected void WatchRenameContainer()
		{
			ListViewBase.ContainerContentChanging -= ListViewBase_RenameContainerContentChanging;
			ListViewBase.ContainerContentChanging += ListViewBase_RenameContainerContentChanging;
		}

		// Cancels the rename when its row is recycled or reused for another item, e.g. after the renamed item is deleted
		private void ListViewBase_RenameContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
		{
			if (!IsRenamingItem ||
				renameTextBox is null ||
				(!args.InRecycleQueue && args.Item == RenamingItem) ||
				FindRenameContainer(renameTextBox) != args.ItemContainer)
				return;

			var renamingItem = RenamingItem;
			var keepRename = args.InRecycleQueue &&
				renamingItem is not null &&
				ListViewBase.IsLoaded &&
				(ParentShellPageInstance?.ShellViewModel?.FilesAndFolders.Contains(renamingItem) ?? false);

			// A list reset (e.g. a burst of external changes) recycles every row; keep the rename going on the item's new row
			var text = renameTextBox.Text;
			var selectionStart = renameTextBox.SelectionStart;
			var selectionLength = renameTextBox.SelectionLength;

			// Keeps watcher selection requests from moving the selection while the rename is restarted
			IsRenameRestartPending = keepRename;

			renameTextBox.LostFocus -= RenameTextBox_LostFocus;
			renameTextBox.Text = OldItemName;
			EndRename(renameTextBox);

			if (!keepRename)
				return;

			isListResetBeforeRenameRestart = false;
			ListViewBase.Items.VectorChanged += Items_VectorChangedBeforeRenameRestart;
			DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RestartRename(renamingItem!, text, selectionStart, selectionLength));
		}

		private void Items_VectorChangedBeforeRenameRestart(IObservableVector<object> sender, IVectorChangedEventArgs args)
		{
			if (args.CollectionChange == CollectionChange.Reset)
				isListResetBeforeRenameRestart = true;
		}

		[DynamicWindowsRuntimeCast(typeof(ScrollViewer))]
		private bool IsInViewport(SelectorItem container)
		{
			if (ListViewBase.FindDescendant<ScrollViewer>() is not { } scrollViewer)
				return true;

			var bounds = container.TransformToVisual(scrollViewer).TransformBounds(new(0, 0, container.ActualWidth, container.ActualHeight));
			return bounds.Bottom > 0 && bounds.Top < scrollViewer.ViewportHeight && bounds.Right > 0 && bounds.Left < scrollViewer.ViewportWidth;
		}

		[DynamicWindowsRuntimeCast(typeof(SelectorItem))]
		private void RestartRename(ListedItem item, string text, int selectionStart, int selectionLength)
		{
			IsRenameRestartPending = false;
			ListViewBase.Items.VectorChanged -= Items_VectorChangedBeforeRenameRestart;

			if (!ListViewBase.IsLoaded || IsRenamingItem || !(ParentShellPageInstance?.ShellViewModel?.FilesAndFolders.Contains(item) ?? false))
				return;

			// A row the user scrolled out of view ends the rename as before; selecting it again would scroll the list back
			ListViewBase.UpdateLayout();
			if (!isListResetBeforeRenameRestart && (ListViewBase.ContainerFromItem(item) is not SelectorItem container || !IsInViewport(container)))
				return;

			ItemManipulationModel.SetSelectedItem(item);
			if (isListResetBeforeRenameRestart)
				ListViewBase.ScrollIntoView(item);

			ListViewBase.UpdateLayout();
			StartRenameItem();

			if (!IsRenamingItem || RenamingItem != item || renameTextBox is null)
				return;

			renameTextBox.Text = text;
			renameTextBox.Select(selectionStart, selectionLength);
		}

		protected virtual async Task CommitRenameAsync(TextBox textBox)
		{
			var renamingItem = RenamingItem;
			var parentShellPage = ParentShellPageInstance;
			EndRename(textBox);
			if (renamingItem is null || parentShellPage is null)
				throw new InvalidOperationException("The rename operation does not have an item and shell page.");

			string newItemName = textBox.Text.Trim().TrimEnd('.');

			await UIFilesystemHelpers.RenameFileItemAsync(renamingItem, newItemName, parentShellPage, nameIsComplete: ShouldShowExtensionInRename(renamingItem));
		}

		[DynamicWindowsRuntimeCast(typeof(AppBarButton))]
		[DynamicWindowsRuntimeCast(typeof(Popup))]
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		protected virtual async void RenameTextBox_LostFocus(object sender, RoutedEventArgs e)
		{
			try
			{
				// This check allows the user to use the text box context menu without ending the rename
				if (!(FocusManager.GetFocusedElement(MainWindow.Instance.Content.XamlRoot) is AppBarButton or Popup))
				{
					TextBox textBox = (TextBox)e.OriginalSource;
					await CommitRenameAsync(textBox);
				}
			}
			catch (COMException)
			{

			}
		}

		// Methods

		// Ctrl+Tab would insert a tab character, which a name can't contain
		protected void RenameTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			e.Handled = e.Key is VirtualKey.Tab && (PInvoke.GetKeyState((int)VirtualKey.Control) & KEY_DOWN_MASK) != 0;
		}

		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		protected async void RenameTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
		{
			var textBox = (TextBox)sender;
			var isShiftPressed = (PInvoke.GetKeyState((int)VirtualKey.Shift) & KEY_DOWN_MASK) != 0;

			switch (e.Key)
			{
				case VirtualKey.Escape:
					textBox.LostFocus -= RenameTextBox_LostFocus;
					textBox.Text = OldItemName;
					EndRename(textBox);
					e.Handled = true;
					break;
				case VirtualKey.Enter:
					textBox.LostFocus -= RenameTextBox_LostFocus;
					await CommitRenameAsync(textBox);
					e.Handled = true;
					break;
				case VirtualKey.Home:
					textBox.SelectionStart = 0;
					textBox.SelectionLength = 0;
					e.Handled = true;
					break;
				case VirtualKey.Up:
					if (!isShiftPressed)
						textBox.SelectionStart = 0;
					e.Handled = true;
					break;
				case VirtualKey.Down:
					if (!isShiftPressed)
						textBox.SelectionStart = textBox.Text.Length;
					e.Handled = true;
					break;
				case VirtualKey.Left:
					e.Handled = textBox.SelectionStart == 0;
					break;
				case VirtualKey.Right:
					e.Handled = (textBox.SelectionStart + textBox.SelectionLength) == textBox.Text.Length;
					break;
				case VirtualKey.Tab:
					textBox.LostFocus -= RenameTextBox_LostFocus;

					NextRenameIndex = isShiftPressed ? -1 : 1;

					if (textBox.Text != OldItemName)
					{
						await CommitRenameAsync(textBox);
					}
					else
					{
						var newIndex = ListViewBase.SelectedIndex + NextRenameIndex;
						NextRenameIndex = 0;
						EndRename(textBox);

						if (newIndex >= 0 &&
							newIndex < ListViewBase.Items.Count)
						{
							ListViewBase.SelectedIndex = newIndex;
							StartRenameItem();
						}
					}

					e.Handled = true;
					break;
			}
		}

		protected bool TryStartRenameNextItem(ListedItem item)
		{
			var nextItemIndex = ListViewBase.Items.IndexOf(item) + NextRenameIndex;
			NextRenameIndex = 0;

			if (nextItemIndex >= 0 &&
				nextItemIndex < ListViewBase.Items.Count)
			{
				ListViewBase.SelectedIndex = nextItemIndex;
				StartRenameItem();

				return true;
			}

			return false;
		}

		protected void SelectionCheckbox_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
		{
			e.Handled = true;
		}

		// Disposer

		public override void Dispose()
		{
			base.Dispose();
			UnhookEvents();

			if (ListViewBase.ItemsPanelRoot is Panel itemsPanel)
			{
				foreach (var container in itemsPanel.Children.OfType<SelectorItem>())
				{
					UninitializeDrag(container);
					ToolTipService.SetToolTip(container, null);
					container.DataContext = null;
					container.Content = null;
				}
			}

			ListViewBase.ItemsSource = null;
			CollectionViewSource = new();
			CommandsViewModel?.Dispose();
		}
	}
}
