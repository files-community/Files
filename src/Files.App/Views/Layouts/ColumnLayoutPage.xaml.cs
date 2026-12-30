// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.UserControls.Selection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using System.IO;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using WinRT;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Files.App.Views.Layouts
{
	/// <summary>
	/// Represents the base page of Column View
	/// </summary>
	[WinRT.GeneratedBindableCustomProperty([nameof(RowHeight), nameof(IconBoxSize)], [])]
	public sealed partial class ColumnLayoutPage : BaseGroupableLayoutPage
	{
		// Fields

		private readonly DispatcherQueueTimer doubleClickTimer;
		private readonly DispatcherQueueTimer keyboardOpenTimer;

		// True while the selection is being moved with the keyboard, until the next pointer press
		private bool isSelectingWithKeyboard;

		// True once the next column was closed for the keys that are following each other quickly
		private bool isNextColumnClosedForKeys;

		private const int KeyboardOpenDelayMs = 150;

		private ColumnsLayoutPage? columnsOwner;

		/// <summary>
		/// The item that was selected when the focus moved to the previous column, selected again when it comes back.
		/// </summary>
		public ListedItem? ItemToSelectOnReturn { get; set; }

		private ListViewItem? openedFolderPresenter;
		private ListedItem? openedFolderItem;

		// Tracks the most recent pointer device that interacted with the FileList,
		// so SelectionChanged (which has no PointerDeviceType of its own) can honor input-method-aware single-click settings.
		private PointerDeviceType? lastPointerDeviceType;

		// True if the most recent PointerPressed had the right button down, so SelectionChanged
		// (which has no pointer info) can skip auto-opening folders on right-click.
		private bool isRightButtonPressed;

		// The names the column was last sized for while shown, so a tab switch only sizes it again when they change
		private string[]? fittedNames;

		public event EventHandler? ItemInvoked;
		public event EventHandler? ItemTapped;

		// Properties

		protected override ListViewBase ListViewBase => FileList;
		protected override SemanticZoom RootZoom => RootGridZoom;
		public ScrollViewer? ContentScroller { get; private set; }

		[DynamicWindowsRuntimeCast(typeof(ItemsStackPanel))]
		protected override (int First, int Last) GetVisibleIndexRange()
			=> FileList.ItemsPanelRoot is ItemsStackPanel panel ? (panel.FirstVisibleIndex, panel.LastVisibleIndex) : (-1, -1);

		/// <summary>
		/// Row height in the Columns View
		/// </summary>
		public int RowHeight
		{
			get => LayoutSizeKindHelper.GetColumnsViewRowHeight(UserSettingsService.LayoutSettingsService.ColumnsViewSize);
		}

		/// <summary>
		/// Icon Box size layout. The value is increased by 4px to account for icon overlays.
		/// </summary>
		public int IconBoxSize
		{
			get => (int)(LayoutSizeKindHelper.GetIconSize(FolderLayoutModes.ColumnView) + 4);
		}

		/// <summary>
		/// This reference is used to prevent unnecessary icon reloading by only reloading icons when their
		/// size changes, even if the layout size changes (since some layout sizes share the same icon size).
		/// </summary>
		private uint currentIconSize;
		private ColumnsViewSizeKind? itemContainerSize;

		private readonly IStorageArchiveService storageArchiveService = Ioc.Default.GetRequiredService<IStorageArchiveService>();

		// Constructor

		public ColumnLayoutPage() : base()
		{
			InitializeComponent();
			var selectionRectangle = RectangleSelection.Create(FileList, SelectionRectangle, FileList_SelectionChanged);
			selectionRectangle.SelectionStarted += SelectionRectangle_SelectionStarted;
			selectionRectangle.SelectionEnded += SelectionRectangle_SelectionEnded;
			ItemInvoked += ColumnViewBase_ItemInvoked;
			GotFocus += ColumnViewBase_GotFocus;

			storageArchiveService.CompressionCompleted += StorageArchiveService_CompressionCompleted;

			doubleClickTimer = DispatcherQueue.CreateTimer();
			keyboardOpenTimer = DispatcherQueue.CreateTimer();

			// Also for presses the items handle themselves, so a click right after a key opens its folder at once
			FileList.AddHandler(PointerPressedEvent, new PointerEventHandler(FileList_PointerPressedAlways), true);
		}

		[DynamicWindowsRuntimeCast(typeof(Style))]
		private void SetOpenedFolder(ListViewItem? lvi)
		{
			SetRowStyle(openedFolderPresenter, null);
			openedFolderPresenter = lvi;
			SetRowStyle(openedFolderPresenter, this.Resources["PathTracedRowStyle"] as Style);

			// A folder opened any other way needs closing again if the keys move on from it
			if (lvi is not null)
				isNextColumnClosedForKeys = false;

			if (openedFolderItem is not null)
				openedFolderItem.PropertyChanged -= OpenedFolderItem_PropertyChanged;

			openedFolderItem = lvi is null ? null : FileList.ItemFromContainer(lvi) as ListedItem;
			if (openedFolderItem is not null)
				openedFolderItem.PropertyChanged += OpenedFolderItem_PropertyChanged;
		}

		// Reopens the next column when its folder is renamed, since that column still shows the old path
		private void OpenedFolderItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is not nameof(ListedItem.ItemPath) || sender is not ListedItem item || item != openedFolderItem || item is IShortcutItem)
				return;

			if (FileList.SelectedItem == item)
				ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = item.ItemPath, ListView = FileList }, EventArgs.Empty);
			else
				CloseFolder();
		}

		private static void SetRowStyle(ListViewItem? lvi, Style? style)
		{
			if (lvi?.FindDescendant<Grid>() is Grid row)
				row.Style = style;
		}

		// Methods

		private void OnItemLoadStatusChanged(object? sender, ItemLoadStatusChangedEventArgs args)
		{
			if (args.Status is ItemLoadStatusChangedEventArgs.ItemLoadStatus.Starting)
				fittedNames = null;
			else if (args.Status is ItemLoadStatusChangedEventArgs.ItemLoadStatus.Complete)
				FitColumnWidth();
		}

		private const int LongestNamesToMeasure = 10;

		private void FitColumnWidth()
		{
			// The width is measured from the rows, which exist once the list is laid out
			FileList.UpdateLayout();

			var names = GetLongestNames();
			var currentBladeIndex = (ParentShellPageInstance is ColumnShellPage associatedColumnShellPage) ? associatedColumnShellPage.ColumnParams?.Column ?? 0 : 0;
			this.FindAscendant<ColumnsLayoutPage>()?.SetWidth(currentBladeIndex, MeasureNameWidth(names));
			fittedNames = FileList.IsLoaded ? names : null;
		}

		private string[] GetLongestNames()
		{
			return ParentShellPageInstance?.ShellViewModel?.FilesAndFolders
				.Select(item => item.Name ?? string.Empty)
				.OrderByDescending(name => name.Length)
				.Take(LongestNamesToMeasure)
				.Where(name => name.Length > 0)
				.ToArray() ?? [];
		}

		/// <summary>
		/// Measures the longest item names, since rows only exist for the items on screen.
		/// </summary>
		private double MeasureNameWidth(string[] names)
		{
			if (names.Length == 0)
				return 0;

			var measuringBlock = new TextBlock();
			if (FileList.FindDescendant<TextBlock>(textBlock => textBlock.Name == "ItemName") is { } nameBlock)
			{
				measuringBlock.FontSize = nameBlock.FontSize;
				measuringBlock.FontFamily = nameBlock.FontFamily;
				measuringBlock.FontWeight = nameBlock.FontWeight;
				measuringBlock.FontStyle = nameBlock.FontStyle;
			}

			double width = 0;
			foreach (var name in names)
			{
				measuringBlock.Text = name;
				measuringBlock.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
				width = Math.Max(width, measuringBlock.DesiredSize.Width);
			}

			return width;
		}


		private void FileList_Loaded(object sender, RoutedEventArgs e)
		{
			ContentScroller = FileList.FindDescendant<ScrollViewer>(x => x.Name == "ScrollViewer");
			if (ContentScroller?.FindDescendant<FrameworkElement>() is { } scrollerRoot)
			{
				scrollerRoot.PointerWheelChanged -= ContentScroller_PointerWheelChanged;
				scrollerRoot.PointerWheelChanged += ContentScroller_PointerWheelChanged;
			}

			var shellViewModel = ParentShellPageInstance.GetRequiredShellViewModel();
			shellViewModel.ItemLoadStatusChanged -= OnItemLoadStatusChanged;
			shellViewModel.ItemLoadStatusChanged += OnItemLoadStatusChanged;

			// The items can finish loading before the list does, including when the folder is empty
			if (shellViewModel.LoadState is ItemLoadState.Completed && (fittedNames is null || !fittedNames.SequenceEqual(GetLongestNames())))
				FitColumnWidth();
		}

		// The column would scroll vertically on a horizontal wheel, so the columns are scrolled before it gets the event
		private void ContentScroller_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
		{
			var properties = e.GetCurrentPoint(null).Properties;
			if (!properties.IsHorizontalMouseWheel || this.FindAscendant<ScrollViewer>() is not { } columnsScroller)
				return;

			columnsScroller.ChangeView(columnsScroller.HorizontalOffset + properties.MouseWheelDelta, null, null, true);
			e.Handled = true;
		}

		private void ColumnViewBase_GotFocus(object sender, RoutedEventArgs e)
		{
			// Keeps the selection of another column when focus returns here on its own, e.g. after switching tabs
			if (FileList.SelectedItem == null && openedFolderPresenter != null &&
				this.FindAscendant<ColumnsLayoutPage>()?.HasSelectionInOtherColumn(this) is not true)
			{
				openedFolderPresenter.Focus(FocusState.Programmatic);
				FileList.SelectedItem = FileList.ItemFromContainer(openedFolderPresenter);
			}
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		private void ColumnViewBase_ItemInvoked(object? sender, EventArgs e)
		{
			SetOpenedFolder(FileList.ContainerFromItem(FileList.SelectedItem) as ListViewItem);
		}

		internal void ClearOpenedFolderSelectionIndicator() => SetOpenedFolder(null);

		protected override void ItemManipulationModel_ScrollIntoViewInvoked(object? sender, ListedItem e)
		{
			try
			{
				FileList.ScrollIntoView(e, ScrollIntoViewAlignment.Default);
			}
			catch (Exception)
			{
				// Catch error where row index could not be found
			}
		}

		protected override void ItemManipulationModel_ScrollToTopInvoked(object? sender, EventArgs e)
		{
			// Sorting keeps the first visible item in place, which is only applied with the layout
			FileList.UpdateLayout();
			ContentScroller?.ChangeView(null, 0, null, true);
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		protected override void ItemManipulationModel_FocusSelectedItemsInvoked(object? sender, EventArgs e)
		{
			if (SelectedItems?.Any() ?? false)
			{
				FileList.ScrollIntoView(SelectedItems.Last());
				(FileList.ContainerFromItem(SelectedItems.Last()) as ListViewItem)?.Focus(FocusState.Keyboard);
			}
		}

		protected override void ItemManipulationModel_AddSelectedItemInvoked(object? sender, ListedItem e)
		{
			if (NextRenameIndex != 0 && TryStartRenameNextItem(e))
				return;

			FileList?.SelectedItems.Add(e);
		}

		protected override void ItemManipulationModel_RemoveSelectedItemInvoked(object? sender, ListedItem e)
		{
			FileList?.SelectedItems.Remove(e);
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		protected override void OnNavigatedTo(NavigationEventArgs eventArgs)
		{
			if (eventArgs.Parameter is NavigationArguments navArgs)
			{
				columnsOwner = (navArgs.AssociatedTabInstance as FrameworkElement)?.FindAscendant<ColumnsLayoutPage>();
				var index = (navArgs.AssociatedTabInstance as ColumnShellPage)?.ColumnParams?.Column;

				if (index < columnsOwner?.FocusIndex)
					FileList.ContainerContentChanging += HighlightPathDirectory;
			}

			base.OnNavigatedTo(eventArgs);

			currentIconSize = LayoutSizeKindHelper.GetIconSize(FolderLayoutModes.ColumnView);

			UserSettingsService.LayoutSettingsService.PropertyChanged += LayoutSettingsService_PropertyChanged;

			SetItemContainerStyle();
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		private void HighlightPathDirectory(ListViewBase sender, ContainerContentChangingEventArgs args)
		{
			if (args.Item is ListedItem item && columnsOwner?.OwnerPath is string ownerPath)
			{
				var itemPath = item.ItemPath!;
				if (ownerPath == itemPath || (ownerPath.Length > itemPath.Length && ownerPath.StartsWith(itemPath) && ownerPath[itemPath.Length] is '/' or '\\'))
				{
					SetOpenedFolder(FileList.ContainerFromItem(item) as ListViewItem);
					FileList.ContainerContentChanging -= HighlightPathDirectory;
				}
			}
		}

		protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
		{
			base.OnNavigatingFrom(e);
			UserSettingsService.LayoutSettingsService.PropertyChanged -= LayoutSettingsService_PropertyChanged;
			var shellViewModel = ParentShellPageInstance.GetRequiredShellViewModel();
			shellViewModel.ItemLoadStatusChanged -= OnItemLoadStatusChanged;
		}

		private void LayoutSettingsService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(ILayoutSettingsService.ColumnsViewSize))
			{
				// Get current scroll position
				var previousOffset = ContentScroller?.VerticalOffset;

				NotifyPropertyChanged(nameof(RowHeight));
				NotifyPropertyChanged(nameof(IconBoxSize));

				// Update the container style to match the item size
				SetItemContainerStyle();

				// Restore correct scroll position
				ContentScroller?.ChangeView(null, previousOffset, null);

				// Check if icons need to be reloaded
				var newIconSize = LayoutSizeKindHelper.GetIconSize(FolderLayoutModes.ColumnView);
				if (newIconSize != currentIconSize)
				{
					currentIconSize = newIconSize;
					_ = ReloadItemIconsAsync();
				}
			}
		}

		private async Task ReloadItemIconsAsync()
		{
			if (ParentShellPageInstance is not { } parentShellPage)
				return;
			var shellViewModel = parentShellPage.GetRequiredShellViewModel();

			shellViewModel.CancelExtendedPropertiesLoading();
			var filesAndFolders = shellViewModel.FilesAndFolders.ToList();
			foreach (ListedItem listedItem in filesAndFolders)
			{
				listedItem.ItemPropertiesInitialized = false;
				if (FileList.ContainerFromItem(listedItem) is not null)
					await shellViewModel.LoadExtendedItemPropertiesAsync(listedItem);
			}
		}

		protected override bool IsRenameTextBoxCompact
			=> UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.Compact;

		override public void StartRenameItem()
		{
			StartRenameItem("ListViewTextBoxItemName");
		}

		private async void ItemNameTextBox_BeforeTextChanging(TextBox textBox, TextBoxBeforeTextChangingEventArgs args)
		{
			if (IsRenamingItem)
			{
				await ValidateItemNameInputTextAsync(textBox, args, (showError) =>
				{
					FileNameTeachingTip.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
					FileNameTeachingTip.IsOpen = showError;
				});
			}
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		[DynamicWindowsRuntimeCast(typeof(TextBlock))]
		protected override void EndRename(TextBox textBox)
		{
			FileNameTeachingTip.IsOpen = false;
			IsRenamingItem = false;

			// Unsubscribe from events
			if (textBox is not null)
			{
				textBox!.LostFocus -= RenameTextBox_LostFocus;
				textBox.KeyDown -= RenameTextBox_KeyDown;
			}

			if (textBox is not null && textBox.Parent is not null)
			{
				ListViewItem? listViewItem = (FileList.ContainerFromItem(RenamingItem) ?? FindRenameContainer(textBox)) as ListViewItem;
				if (listViewItem is null)
					return;

				// Re-focus selected list item
				listViewItem.Focus(FocusState.Programmatic);

				TextBlock? textBlock = listViewItem.FindDescendant("ItemName") as TextBlock;
				textBox!.Visibility = Visibility.Collapsed;
				textBlock!.Visibility = Visibility.Visible;
			}
		}

		public override void ResetItemOpacity()
		{
			// throw new NotImplementedException();
		}

		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		protected override bool CanGetItemFromElement(object element)
			=> element is ListViewItem;

		/// <summary>
		/// Sets the item size and spacing
		/// </summary>
		private void SetItemContainerStyle()
		{
			var size = UserSettingsService.LayoutSettingsService.ColumnsViewSize;
			if (itemContainerSize == size)
				return;

			FileList.ItemContainerStyle = size == ColumnsViewSizeKind.Compact ? RegularItemContainerStyle : CompactItemContainerStyle;
			FileList.ItemContainerStyle = size == ColumnsViewSizeKind.Compact ? CompactItemContainerStyle : RegularItemContainerStyle;
			itemContainerSize = size;
		}

		public override void Dispose()
		{
			Bindings.StopTracking();
			storageArchiveService.CompressionCompleted -= StorageArchiveService_CompressionCompleted;
			UserSettingsService.LayoutSettingsService.PropertyChanged -= LayoutSettingsService_PropertyChanged;
			if (ParentShellPageInstance?.ShellViewModel is { } shellViewModel)
				shellViewModel.ItemLoadStatusChanged -= OnItemLoadStatusChanged;
			if (openedFolderItem is not null)
				openedFolderItem.PropertyChanged -= OpenedFolderItem_PropertyChanged;

			keyboardOpenTimer.Stop();

			base.Dispose();
			columnsOwner = null;
		}

		protected override void OnSelectionChanged(SelectionChangedEventArgs e)
		{
			if (e.AddedItems.Count > 0)
			{
				ItemToSelectOnReturn = null;
				columnsOwner?.HandleSelectionChange(this);
			}

			if (SelectedItems?.Count == 1 && SelectedItem?.PrimaryItemAttribute is StorageItemTypes.Folder)
			{
				// A folder selected with the keyboard opens at once, but while the keys follow each other quickly,
				// e.g. when Down is held, only the one the selection stops on is opened
				if (isSelectingWithKeyboard && keyboardOpenTimer.IsRunning)
				{
					// Up and Down clear the opened folder before the selection moves, so the column is closed once here
					if (!isNextColumnClosedForKeys)
					{
						CloseFolder();
						isNextColumnClosedForKeys = true;
					}
				}
				else
				{
					isNextColumnClosedForKeys = false;
					TryOpenSelectedFolder();
				}

				if (isSelectingWithKeyboard)
					keyboardOpenTimer.Debounce(OpenFolderSelectedWithKeyboard, TimeSpan.FromMilliseconds(KeyboardOpenDelayMs));
			}
			else if (SelectedItems?.Count > 1
				|| SelectedItem?.PrimaryItemAttribute is StorageItemTypes.File
				|| openedFolderPresenter != null && ParentShellPageInstance != null
				&& !ParentShellPageInstance.GetRequiredShellViewModel()
					.FilesAndFolders.ToList().Contains(FileList.ItemFromContainer(openedFolderPresenter))
				&& !isDraggingSelectionRectangle) // Skip closing if dragging since nothing should be open
			{
				CloseFolder();
			}
		}

		private void OpenFolderSelectedWithKeyboard()
		{
			isNextColumnClosedForKeys = false;
			if (SelectedItems?.Count == 1 && SelectedItem?.PrimaryItemAttribute is StorageItemTypes.Folder)
				TryOpenSelectedFolder();
		}

		private void TryOpenSelectedFolder()
		{
			if (SelectedItem is null)
				return;

			// // Prevents the first selected folder from opening if the user is currently dragging the selection rectangle (#13418)
			if (isDraggingSelectionRectangle)
			{
				CloseFolder();
				return;
			}

			// Hold off opening freshly-created archives that haven't finished compressing — the
			// 7-zip stream is still writing, and navigating into it triggers "Drive Unplugged"
			// (#13695). StorageArchiveService raises CompressionCompleted on success, which we
			// handle below to retry the open if the archive is still selected.
			if (SelectedItem.IsArchive && storageArchiveService.IsCompressionInProgress(SelectedItem.ItemPath!))
				return;

			if (openedFolderPresenter == FileList.ContainerFromItem(SelectedItem))
				return;

			// Right-click should never navigate into the folder; close any stale subcolumn since
			// selection moved away from its source folder (#18584).
			if (isRightButtonPressed)
			{
				CloseFolder();
				return;
			}

			// Open the selected folder if selected through tap
			if (UserSettingsService.FoldersSettingsService.OpenFoldersInColumnsViewWithSingleClick.ShouldOpenWithSingleClick(lastPointerDeviceType))
				ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = SelectedItem is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : SelectedItem.ItemPath, ListView = FileList }, EventArgs.Empty);
			else
				CloseFolder();
		}

		private void StorageArchiveService_CompressionCompleted(object? sender, string archivePath)
		{
			if (DispatcherQueue is null)
				return;

			DispatcherQueue.TryEnqueue(() =>
			{
				// Only retry the open if the just-finished archive is still the lone selection.
				// If the user moved on, do nothing — don't surprise-navigate.
				if (SelectedItems?.Count != 1
					|| SelectedItem is null
					|| !string.Equals(SelectedItem.ItemPath, archivePath, StringComparison.OrdinalIgnoreCase))
					return;

				TryOpenSelectedFolder();
			});
		}

		private void CloseFolder()
		{
			var currentBladeIndex = (ParentShellPageInstance is ColumnShellPage associatedColumnShellPage)
				? associatedColumnShellPage.ColumnParams!.Column
				: 0;
			this.FindAscendant<ColumnsLayoutPage>()?.DismissOtherBladesInPlace(currentBladeIndex);
			ClearOpenedFolderSelectionIndicator();
		}

		private void FileList_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			if (!IsRenamingItem)
				HandleRightClick();

			// The right-click selection-change has already been consumed by OnSelectionChanged;
			// clear the flag so the next interaction (e.g. a left-click whose PointerPressed
			// the ListView may swallow) is treated as a normal navigation.
			isRightButtonPressed = false;
		}

		protected override async void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			// Keyboard navigation has no pointer device; clear the cached value so SelectionChanged
			// falls back to the helper's "null is mouse-like" semantics instead of using a stale device.
			lastPointerDeviceType = null;
			isRightButtonPressed = false;
			isSelectingWithKeyboard = true;

			if
			(
				ParentShellPageInstance is null ||
				IsRenamingItem ||
				SelectedItems?.Count > 1
			)
				return;

			var ctrlPressed = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
			var shiftPressed = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

			if (ctrlPressed && e.Key is VirtualKey.A)
			{
				e.Handled = true;

				var commands = Ioc.Default.GetRequiredService<ICommandManager>();
				var hotKey = new HotKey(Keys.A, KeyModifiers.Ctrl);

				await commands[hotKey].ExecuteAsync();
			}
			else if (e.Key == VirtualKey.Enter && !e.KeyStatus.IsMenuKeyDown)
			{
				e.Handled = true;

				if (IsItemSelected && SelectedItem?.PrimaryItemAttribute == StorageItemTypes.Folder)
					ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = SelectedItem is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : SelectedItem.ItemPath, ListView = FileList }, EventArgs.Empty);
			}
			else if (e.Key == VirtualKey.Enter && e.KeyStatus.IsMenuKeyDown)
			{
				FilePropertiesHelpers.OpenPropertiesWindow(ParentShellPageInstance);
				e.Handled = true;
			}
			else if (e.Key == VirtualKey.Space)
			{
				e.Handled = true;
			}
			else if (e.KeyStatus.IsMenuKeyDown && (e.Key == VirtualKey.Left || e.Key == VirtualKey.Right || e.Key == VirtualKey.Up))
			{
				// Unfocus the GridView so keyboard shortcut can be handled
				Focus(FocusState.Pointer);
			}
			else if (e.KeyStatus.IsMenuKeyDown && shiftPressed && e.Key == VirtualKey.Add)
			{
				// Unfocus the ListView so keyboard shortcut can be handled (alt + shift + "+")
				Focus(FocusState.Pointer);
			}
			else if (e.Key == VirtualKey.Up || e.Key == VirtualKey.Down)
			{
				ClearOpenedFolderSelectionIndicator();

				// If list has only one item, select it on arrow down/up (#5681)
				if (!IsItemSelected)
				{
					FileList.SelectedIndex = 0;
					e.Handled = true;
				}
			}
			else if (e.Key == VirtualKey.Left) // Left arrow: select parent folder (previous column)
			{
				var currentBladeIndex = (ParentShellPageInstance is ColumnShellPage associatedColumnShellPage)
					? associatedColumnShellPage.ColumnParams!.Column
					: 0;
				var itemToSelectOnReturn = SelectedItem;
				this.FindAscendant<ColumnsLayoutPage>()?.MoveFocusToPreviousBlade(currentBladeIndex);
				FileList.SelectedItem = null;
				ItemToSelectOnReturn = itemToSelectOnReturn;
				ClearOpenedFolderSelectionIndicator();
				e.Handled = true;
			}
			else if (e.Key == VirtualKey.Right) // Right arrow: switch focus to next column
			{
				var currentBladeIndex = (ParentShellPageInstance is ColumnShellPage associatedColumnShellPage)
					? associatedColumnShellPage.ColumnParams!.Column
					: 0;
				var owner = this.FindAscendant<ColumnsLayoutPage>();

				// Open the folder the keys stopped on now rather than after the delay, and move to its column once its page is ready
				if (keyboardOpenTimer.IsRunning)
				{
					keyboardOpenTimer.Stop();
					OpenFolderSelectedWithKeyboard();
					owner?.MoveFocusToNextBladeWhenReady(currentBladeIndex + 1);
				}
				else
					owner?.MoveFocusToNextBlade(currentBladeIndex + 1);

				e.Handled = true;
			}
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private async void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
		{
			doubleClickTimer.Stop();

			var clickedItem = e.OriginalSource as FrameworkElement;

			CancelRenameOnDoubleClick(clickedItem?.DataContext as ListedItem);

			if (clickedItem?.DataContext is ListedItem item)
			{
				switch (item.PrimaryItemAttribute)
				{
					case StorageItemTypes.File:
						if (!UserSettingsService.FoldersSettingsService.OpenFilesWithSingleClick.ShouldOpenWithSingleClick(e.PointerDeviceType))
							await Commands.OpenItem.ExecuteAsync();
						break;
					case StorageItemTypes.Folder:
						if (!UserSettingsService.FoldersSettingsService.OpenFoldersInColumnsViewWithSingleClick.ShouldOpenWithSingleClick(e.PointerDeviceType))
							ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = item is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : item.ItemPath, ListView = FileList }, EventArgs.Empty);
						break;
					default:
						if (UserSettingsService.FoldersSettingsService.DoubleClickToGoUp)
							await Commands.NavigateUp.ExecuteAsync();
						break;
				}
			}
			else if (UserSettingsService.FoldersSettingsService.DoubleClickToGoUp)
			{
				await Commands.NavigateUp.ExecuteAsync();
			}

			ResetRenameDoubleClick();
		}

		private void FileList_Holding(object sender, HoldingRoutedEventArgs e)
		{
			HandleRightClick();
		}

		private void FileList_PointerPressed(object sender, PointerRoutedEventArgs e)
		{
			lastPointerDeviceType = e.Pointer.PointerDeviceType;
			isRightButtonPressed = e.GetCurrentPoint(null).Properties.IsRightButtonPressed;
		}

		private void FileList_PointerPressedAlways(object sender, PointerRoutedEventArgs e)
		{
			isSelectingWithKeyboard = false;
			keyboardOpenTimer.Stop();
			columnsOwner?.CancelPendingFocus();
		}

		[DynamicWindowsRuntimeCast(typeof(UIElement))]
		private void HandleRightClick()
		{
			if (ParentShellPageInstance is UIElement element &&
				(!ParentShellPageInstance.IsCurrentPane
				|| columnsOwner is not null && ParentShellPageInstance != columnsOwner.ActiveColumnShellPage))
				element.Focus(FocusState.Programmatic);
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		[DynamicWindowsRuntimeCast(typeof(TextBlock))]
		[DynamicWindowsRuntimeCast(typeof(ListViewItem))]
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		private async void FileList_ItemTapped(object sender, TappedRoutedEventArgs e)
		{
			var ctrlPressed = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
			var shiftPressed = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
			var item = (e.OriginalSource as FrameworkElement)?.DataContext as ListedItem;

			// Allow for Ctrl+Shift selection
			if (ctrlPressed || shiftPressed)
				return;

			var isItemFile = item?.PrimaryItemAttribute is StorageItemTypes.File;
			var isItemFolder = item?.PrimaryItemAttribute is StorageItemTypes.Folder;

			// Check if the setting to open items with a single click is turned on
			if (UserSettingsService.FoldersSettingsService.OpenFilesWithSingleClick.ShouldOpenWithSingleClick(e.PointerDeviceType) && isItemFile)
			{
				ResetRenameDoubleClick();
				await Commands.OpenItem.ExecuteAsync();
			}
			else if (isItemFolder
				&& openedFolderPresenter != FileList.ContainerFromItem(item)
				&& UserSettingsService.FoldersSettingsService.OpenFoldersInColumnsViewWithSingleClick.ShouldOpenWithSingleClick(e.PointerDeviceType))
			{
				// SelectionChanged won't fire if the folder is already selected (e.g. from a prior right-click),
				// so drive the single-click open from here too (#18584).
				ResetRenameDoubleClick();
				ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = item is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : item!.ItemPath, ListView = FileList }, EventArgs.Empty);
			}
			else if (item is not null)
			{
				if (IsWithinRenameDoubleClickWindow && item == RenamingItem)
				{
					// A tap this soon after the tap that started renaming is the second click of a double click
					CancelRenameOnDoubleClick(item);
					ResetRenameDoubleClick();

					if (isItemFile)
						await Commands.OpenItem.ExecuteAsync();
					else if (isItemFolder)
						ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = item is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : item.ItemPath, ListView = FileList }, EventArgs.Empty);

					return;
				}

				var clickedItem = e.OriginalSource as FrameworkElement;
				if (clickedItem is TextBlock textBlock && textBlock.Name == "ItemName")
				{
					CheckRenameDoubleClick(clickedItem.DataContext);
				}
				else if (IsRenamingItem &&
					FileList.ContainerFromItem(RenamingItem) is ListViewItem listViewItem &&
					listViewItem.FindDescendant("ListViewTextBoxItemName") is TextBox textBox)
				{
					await CommitRenameAsync(textBox);
				}

				if (!IsRenamingItem && isItemFile)
				{
					CheckDoubleClick(item!);
				}
			}
			else
			{
				CloseFolder();

				// Clear selection when clicking empty area via touch
				// https://github.com/files-community/Files/issues/15051
				if (e.PointerDeviceType == PointerDeviceType.Touch)
					ItemManipulationModel.ClearSelection();
			}
		}

		private void CheckDoubleClick(ListedItem item)
		{
			doubleClickTimer.Debounce(() =>
			{
				ClearOpenedFolderSelectionIndicator();

				var fullItemPath = item.ItemPath!;
				var itemPath = fullItemPath.EndsWith('\\')
					? fullItemPath.Substring(0, fullItemPath.Length - 1)
					: fullItemPath;

				ItemTapped?.Invoke(new ColumnParam { Source = this, NavPathParam = Path.GetDirectoryName(itemPath), ListView = FileList }, EventArgs.Empty);

				doubleClickTimer.Stop();
			},
			TimeSpan.FromMilliseconds(200));
		}

		[DynamicWindowsRuntimeCast(typeof(Grid))]
		private void Grid_Loaded(object sender, RoutedEventArgs e)
		{
			var itemContainer = (sender as Grid)?.FindAscendant<ListViewItem>();

			if (itemContainer is null)
				return;

			itemContainer.ContextFlyout = ItemContextMenuFlyout;
		}

		protected override void BaseFolderSettings_LayoutModeChangeRequested(object? sender, LayoutModeEventArgs e)
		{
			var parent = this.FindAscendant<ModernShellPage>();

			if (parent is null)
				return;

			switch (e.LayoutMode)
			{
				case FolderLayoutModes.ColumnView:
					break;
				case FolderLayoutModes.DetailsView:
					parent.FolderSettings.ToggleLayoutModeDetailsView(true);
					break;
				case FolderLayoutModes.ListView:
					parent.FolderSettings.ToggleLayoutModeList(true);
					break;
				case FolderLayoutModes.CardsView:
					parent.FolderSettings.ToggleLayoutModeCards(true);
					break;
				case FolderLayoutModes.GridView:
					parent.FolderSettings.ToggleLayoutModeGridView(true);
					break;
				case FolderLayoutModes.Adaptive:
					parent.FolderSettings.ToggleLayoutModeAdaptive();
					break;
			}
		}

		protected override void SelectionRectangle_SelectionEnded(object? sender, EventArgs e)
		{
			// Open selected folder (if only one folder is selected) after the user finishes dragging the selection rectangle
			if (SelectedItems?.Count is 1
				&& SelectedItem is not null
				&& SelectedItem.PrimaryItemAttribute is StorageItemTypes.Folder)
				ItemInvoked?.Invoke(new ColumnParam { Source = this, NavPathParam = SelectedItem is IShortcutItem { TargetPath.Length: > 0 } shortcut ? shortcut.TargetPath : SelectedItem.ItemPath, ListView = FileList }, EventArgs.Empty);

			base.SelectionRectangle_SelectionEnded(sender, e);
		}

		internal void ClearSelectionIndicator()
		{
			LockPreviewPaneContent = true;
			FileList.SelectedItem = null;
			LockPreviewPaneContent = false;
		}
	}
}
