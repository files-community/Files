// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.UserControls.FilePreviews;
using Files.App.ViewModels.Previews;
using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Windows.Storage;
using WinRT;

namespace Files.App.ViewModels.UserControls
{
	public sealed partial class InfoPaneViewModel : ObservableObject, IDisposable
	{
		private IInfoPaneSettingsService infoPaneSettingsService { get; } = Ioc.Default.GetRequiredService<IInfoPaneSettingsService>();
		private IContentPageContext contentPageContext { get; } = Ioc.Default.GetRequiredService<IContentPageContext>();
		private DrivesViewModel drivesViewModel { get; } = Ioc.Default.GetRequiredService<DrivesViewModel>();
		private IStorageTrashBinService storageTrashBinService { get; } = Ioc.Default.GetRequiredService<IStorageTrashBinService>();

		private CancellationTokenSource? loadCancellationTokenSource;
		private DispatcherQueueTimer? recycleBinRefreshTimer;
		private Files.App.UserControls.Menus.FileTagsContextMenu? cachedTagsContextMenu;

		/// <summary>
		/// Value indicating if the info pane is on/off
		/// </summary>
		private bool isEnabled;
		public bool IsEnabled
		{
			get => isEnabled;
			set
			{
				infoPaneSettingsService.IsInfoPaneEnabled = value;

				SetProperty(ref isEnabled, value);
			}
		}

		/// <summary>
		/// Current selected item in the file list.
		/// TODO see about removing this and accessing it from the page context instead
		/// </summary>
		private ListedItem? selectedItem;
		public ListedItem? SelectedItem
		{
			get => selectedItem;
			set
			{
				if (selectedItem is not null)
					selectedItem.PropertyChanged -= SelectedItem_PropertyChanged;

				if (SetProperty(ref selectedItem, value))
				{
					UpdateTagsItems();
					SetDriveItem();
					OnPropertyChanged(nameof(LoadTagsList));

					if (value is not null)
						value.PropertyChanged += SelectedItem_PropertyChanged;
				}
			}
		}

		/// <summary>
		/// Current selected drive if any.
		/// </summary>
		private DriveItem? selectedDriveItem;
		public DriveItem? SelectedDriveItem
		{
			get => selectedDriveItem;
			set
			{
				SetProperty(ref selectedDriveItem, value);
			}
		}

		/// <summary>
		/// Enum indicating whether to show the details or preview tab
		/// </summary>
		public InfoPaneTabs SelectedTab
		{
			get => infoPaneSettingsService.SelectedTab;
			set
			{
				if (value != infoPaneSettingsService.SelectedTab)
				{
					infoPaneSettingsService.SelectedTab = value;
				}
			}
		}

		/// <summary>
		/// Enum indicating if details/preview are available
		/// </summary>
		private PreviewPaneStates previewPaneState;
		public PreviewPaneStates PreviewPaneState
		{
			get => previewPaneState;
			set
			{
				if (SetProperty(ref previewPaneState, value))
					OnPropertyChanged(nameof(LoadTagsList));
			}
		}

		private string? _DirectoryItemCount;
		public string? DirectoryItemCount
		{
			get => _DirectoryItemCount;
			set
			{
				SetProperty(ref _DirectoryItemCount, value);
				(PreviewPaneContent as FolderPreview)?.Model.UpdateItemCount();
			}
		}

		/// <summary>
		/// Value indicating if the download cloud files option should be displayed
		/// </summary>
		private bool showCloudItemButton;
		public bool ShowCloudItemButton
		{
			get => showCloudItemButton;
			set => SetProperty(ref showCloudItemButton, value);
		}

		private UIElement? previewPaneContent;
		public UIElement? PreviewPaneContent
		{
			get => previewPaneContent;
			set
			{
				var oldType = previewPaneContent?.GetType()?.Name;
				var newType = value?.GetType()?.Name;
				App.Logger.LogDebug($"PreviewPaneContent changing: {oldType} -> {newType}");
				SetProperty(ref previewPaneContent, value);
			}
		}

		public bool LoadTagsList
			=> SelectedItem?.HasTags ?? false &&
			PreviewPaneState is PreviewPaneStates.NoPreviewAvailable ||
			PreviewPaneState is PreviewPaneStates.PreviewAndDetailsAvailable;

		public ObservableCollection<TagsListItem> Items { get; } = [];

		public InfoPaneViewModel()
		{
			infoPaneSettingsService.PropertyChanged += PreviewSettingsService_OnPropertyChangedEvent;
			contentPageContext.PropertyChanged += ContentPageContext_PropertyChanged;
			CloudDrivesManager.DataChanged += CloudDrivesManager_DataChanged;
			storageTrashBinService.StateChanged += StorageTrashBinService_StateChanged;

			IsEnabled = infoPaneSettingsService.IsInfoPaneEnabled;
		}

		private bool IsShowingRecycleBin
			=> IsEnabled && string.Equals(SelectedItem?.ItemPath, Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.OrdinalIgnoreCase);

		private void StorageTrashBinService_StateChanged(object? sender, EventArgs e)
		{
			// The Recycle Bin icon and item count change when items are added or removed
			if (!IsShowingRecycleBin)
				return;

			// Changes are reported per item, so reload once they settle
			recycleBinRefreshTimer ??= MainWindow.Instance.DispatcherQueue.CreateTimer();
			recycleBinRefreshTimer.Debounce(() =>
			{
				if (IsShowingRecycleBin)
					_ = UpdateSelectedItemPreviewAsync();
			}, TimeSpan.FromMilliseconds(300));
		}

		private void CloudDrivesManager_DataChanged(object? sender, NotifyCollectionChangedEventArgs e)
		{
			_ = MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				if (SelectedItem is null)
					return;

				SetDriveItem();

				if (PreviewPaneState is PreviewPaneStates.PreviewAndDetailsAvailable && SelectedDriveItem is not null)
					PreviewPaneState = PreviewPaneStates.DriveStorageDetailsAvailable;
				else if (PreviewPaneState is PreviewPaneStates.DriveStorageDetailsAvailable && SelectedDriveItem is null)
					PreviewPaneState = PreviewPaneStates.PreviewAndDetailsAvailable;
			});
		}

		// When the selection or folder last changed, to tell a single change from a rapid series
		private long lastSelectionChangeTime;

		// The item last shown without waiting, so a Folder change raised right after it doesn't load it again
		private ListedItem? lastImmediateSelectedItem;

		[DynamicWindowsRuntimeCast(typeof(Frame))]
		private async void ContentPageContext_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(IContentPageContext.Folder):
				case nameof(IContentPageContext.SelectedItem):

					// Don't update preview pane when the selected item changes too frequently
					var tempSelectedItem = contentPageContext.SelectedItem;
					const int delayBeforeUpdatingPreviewPane = 100;

					// A selection made after a pause is shown right away; only rapid changes, e.g. holding an arrow key, wait to settle
					var now = Environment.TickCount64;
					var isSelectionSettled = now - lastSelectionChangeTime >= delayBeforeUpdatingPreviewPane;
					var isImmediate = isSelectionSettled && tempSelectedItem is not null && e.PropertyName is nameof(IContentPageContext.SelectedItem);

					// Switching panes or tabs raises Folder right after SelectedItem
					var followsImmediateUpdate = !isImmediate && !isSelectionSettled && tempSelectedItem is not null && ReferenceEquals(tempSelectedItem, lastImmediateSelectedItem);

					lastSelectionChangeTime = now;
					lastImmediateSelectedItem = isImmediate ? tempSelectedItem : null;

					if (followsImmediateUpdate)
						return;

					if (!isImmediate)
						await Task.Delay(delayBeforeUpdatingPreviewPane);

					// Skip if the selection changed while waiting (e.g. right-click clears then adds the item)
					if (tempSelectedItem != contentPageContext.SelectedItem)
						return;

					// The pane's bindings can't be updated once the window is closed
					if (App.AppModel.IsMainWindowClosed)
						return;

					SelectedItem = tempSelectedItem;

					try
					{
						var shouldUpdatePreview = ((MainWindow.Instance.Content as Frame)?.Content as MainPage)?.ViewModel.ShouldPreviewPaneBeActive;
						if (shouldUpdatePreview == true)
							_ = UpdateSelectedItemPreviewAsync();
					}
					catch (Exception ex)
					{
						// Handle exception in case WinUI Windows is closed
						// (see https://github.com/files-community/Files/issues/15599)

						App.Logger.LogWarning(ex, ex.Message);
					}

					break;
			}
		}

		private async Task LoadPreviewControlAsync(CancellationToken token, bool downloadItem)
		{
			var item = SelectedItem;
			if (item is null)
				throw new InvalidOperationException("The preview pane does not have a selected item.");

			if (item.IsHiddenItem && !item.ItemPath!.EndsWith('\\'))
			{
				PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;

				PreviewPaneContent = null;
				return;
			}

			var control = await GetBuiltInPreviewControlAsync(item, downloadItem);

			if (token.IsCancellationRequested)
				return;

			if (control is not null)
			{
				if (control is ShellPreview shellPreview && FileExtensionHelpers.IsRichTextFile(item.FileExtension))
				{
					shellPreview.PreviewFailed += async (_, _) =>
					{
						await SafetyExtensions.IgnoreExceptions(async () =>
						{
							if (token.IsCancellationRequested || !ReferenceEquals(PreviewPaneContent, shellPreview))
								return;

							var fallback = await CreateRichTextPreviewAsync(item);
							if (!token.IsCancellationRequested && ReferenceEquals(PreviewPaneContent, shellPreview))
								PreviewPaneContent = fallback;
						}, App.Logger);
					};
				}

				PreviewPaneContent = control;
				PreviewPaneState = SelectedDriveItem is not null ? PreviewPaneStates.DriveStorageDetailsAvailable : PreviewPaneStates.PreviewAndDetailsAvailable;
				return;
			}

			var basicModel = new BasicPreviewViewModel(item);
			await basicModel.LoadAsync();

			control = new BasicPreview(basicModel);

			if (token.IsCancellationRequested)
				return;

			PreviewPaneContent = control;
			PreviewPaneState = SelectedDriveItem is not null ? PreviewPaneStates.DriveStorageDetailsAvailable : PreviewPaneStates.PreviewAndDetailsAvailable;
		}

		private async Task<UserControl?> GetBuiltInPreviewControlAsync(ListedItem item, bool downloadItem)
		{
			ShowCloudItemButton = false;

			if (item.IsRecycleBinItem)
			{
				if (item.PrimaryItemAttribute == StorageItemTypes.Folder && !item.IsArchive)
				{
					var model = new FolderPreviewViewModel(item);
					await model.LoadAsync();

					return new FolderPreview(model);
				}
				else
				{
					var model = new BasicPreviewViewModel(item);
					await model.LoadAsync();

					return new BasicPreview(model);
				}
			}

			if (item.IsShortcut)
			{
				var model = new ShortcutPreviewViewModel(item);
				await model.LoadAsync();

				return new BasicPreview(model);
			}

			if (FileExtensionHelpers.IsBrowsableZipFile(item.FileExtension, out _))
			{
				var model = new ArchivePreviewViewModel(item);
				await model.LoadAsync();

				return new BasicPreview(model);
			}

			if (item.PrimaryItemAttribute == StorageItemTypes.Folder)
			{
				var model = new FolderPreviewViewModel(item);
				await model.LoadAsync();

				if (contentPageContext.SelectedItems.Count == 0)
					item.FileTags ??= FileTagsHelper.ReadFileTag(item.ItemPath!);

				return new FolderPreview(model);
			}

			if (item.FileExtension is null)
				return null;

			if (item.SyncStatusUI.SyncStatus is CloudDriveSyncStatus.FileOnline && !downloadItem)
			{
				ShowCloudItemButton = true;

				return null;
			}

			var ext = item.FileExtension.ToLowerInvariant();

			if (!item.IsFtpItem &&
				contentPageContext.PageType != ContentPageTypes.ZipFolder &&
				(FileExtensionHelpers.IsAudioFile(ext) || FileExtensionHelpers.IsVideoFile(ext)))
			{
				var model = new MediaPreviewViewModel(item);
				await model.LoadAsync();

				return new MediaPreview(model);
			}

			if (FileExtensionHelpers.IsMarkdownFile(ext))
			{
				var model = new MarkdownPreviewViewModel(item);
				await model.LoadAsync();

				return new MarkdownPreview(model);
			}

			if (FileExtensionHelpers.IsImagePreviewFile(ext))
			{
				var model = new ImagePreviewViewModel(item);
				await model.LoadAsync();

				return new ImagePreview(model);
			}

			if (FileExtensionHelpers.IsTextFile(ext))
			{
				var model = new TextPreviewViewModel(item);
				await model.LoadAsync();

				return new TextPreview(model);
			}

			/*if (FileExtensionHelpers.IsPdfFile(ext))
			{
				var model = new PDFPreviewViewModel(item);
				await model.LoadAsync();

				return new PDFPreview(model);
			}*/

			/*if (FileExtensionHelpers.IsHtmlFile(ext))
			{
				var model = new HtmlPreviewViewModel(item);
				await model.LoadAsync();

				return new HtmlPreview(model);
			}*/

			if (CodePreviewViewModel.IsCodeFile(ext))
			{
				var model = new CodePreviewViewModel(item);
				await model.LoadAsync();

				return new CodePreview(model);
			}

			if (!FileExtensionHelpers.IsFontFile(item.FileExtension) &&
				!FileExtensionHelpers.IsExecutableFile(item.FileExtension))
			{
				var previewHandlerClassId = await STATask.RunPooled(() => ShellPreviewViewModel.FindPreviewHandlerFor(ext, 0), App.Logger);
				if (previewHandlerClassId is Guid classId)
				{
					var model = new ShellPreviewViewModel(item, classId);
					await model.LoadAsync();

					return new ShellPreview(model);
				}
			}

			if (FileExtensionHelpers.IsRichTextFile(ext))
				return await CreateRichTextPreviewAsync(item);

			var control = await TextPreviewViewModel.TryLoadAsTextAsync(item);

			return control ?? null;
		}

		private static async Task<RichTextPreview> CreateRichTextPreviewAsync(ListedItem item)
		{
			var model = new RichTextPreviewViewModel(item);
			await model.LoadAsync();
			return new RichTextPreview(model);
		}

		private int previewRequestVersion;

		public Task UpdateSelectedItemPreviewAsync(bool downloadItem = false)
		{
			CancelPreviewLoad();
			var version = ++previewRequestVersion;
			return App.UiDispatcher.EnqueueDeferredAsync(() =>
			{
				if (version != previewRequestVersion || App.AppModel.IsMainWindowClosed)
					return Task.CompletedTask;
				return UpdateSelectedItemPreviewCoreAsync(downloadItem);
			});
		}

		private async Task UpdateSelectedItemPreviewCoreAsync(bool downloadItem)
		{
			if (contentPageContext.PageType is ContentPageTypes.ReleaseNotes || contentPageContext.PageType is ContentPageTypes.Settings)
			{
				PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;
				PreviewPaneContent = null;
				return;
			}
			else if (SelectedItem is not null && contentPageContext.SelectedItems.Count == 1)
			{
				SelectedItem?.FileDetails?.Clear();
				var token = CreatePreviewLoadToken();

				try
				{
					PreviewPaneState = PreviewPaneStates.LoadingPreview;

					if (SelectedTab == InfoPaneTabs.Preview ||
						SelectedItem?.PrimaryItemAttribute == StorageItemTypes.Folder)
					{
						await LoadPreviewControlAsync(token, downloadItem);
					}
					else
					{
						await LoadBasicPreviewAsync(token);
						return;
					}
				}
				catch (Exception e)
				{
					Debug.WriteLine(e);

					if (token.IsCancellationRequested)
						return;

					// If initial loading fails, attempt to load a basic preview (thumbnail and details only)
					// If that fails, revert to no preview/details available as long as the item is not a shortcut or folder
					if (SelectedItem is not null && !SelectedItem.IsShortcut && SelectedItem.PrimaryItemAttribute != StorageItemTypes.Folder)
					{
						await LoadBasicPreviewAsync(token);
						return;
					}

					PreviewPaneContent = null;
					PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;
				}
			}
			else if (contentPageContext.SelectedItems.Count > 0)
			{
				PreviewPaneContent = null;
				PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;
			}
			else
			{
				SelectedItem?.FileDetails?.Clear();
				var currentFolder = contentPageContext.Folder;

				if (currentFolder is null)
				{
					PreviewPaneContent = null;
					PreviewPaneState = PreviewPaneStates.NoItemSelected;
					return;
				}

				var token = CreatePreviewLoadToken();

				try
				{
					PreviewPaneState = PreviewPaneStates.LoadingPreview;

					SelectedItem = currentFolder;
					await LoadPreviewControlAsync(token, downloadItem);
				}
				catch (Exception e)
				{
					Debug.WriteLine(e);

					if (token.IsCancellationRequested)
						return;

					PreviewPaneContent = null;
					PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;
				}
			}
		}

		public void UpdateDateDisplay()
		{
			SelectedItem?.FileDetails?.ForEach(property =>
			{
				if (property.Value is DateTimeOffset)
					property.UpdateValueText();
			});
		}

		[DynamicWindowsRuntimeCast(typeof(Frame))]
		private async void PreviewSettingsService_OnPropertyChangedEvent(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(infoPaneSettingsService.SelectedTab))
			{
				OnPropertyChanged(nameof(SelectedTab));

				// The preview will need refreshing as the file details won't be accurate
				var shouldUpdatePreview = ((MainWindow.Instance.Content as Frame)?.Content as MainPage)?.ViewModel.ShouldPreviewPaneBeActive;
				if (shouldUpdatePreview == true)
					await UpdateSelectedItemPreviewAsync();
			}
			else if (e.PropertyName is nameof(infoPaneSettingsService.IsInfoPaneEnabled))
			{
				var newEnablingStatus = infoPaneSettingsService.IsInfoPaneEnabled;
				if (isEnabled != newEnablingStatus)
				{
					isEnabled = newEnablingStatus;
					if (!isEnabled)
						UnloadPreview();

					OnPropertyChanged(nameof(IsEnabled));
				}
			}
		}

		private async Task LoadBasicPreviewAsync(CancellationToken token)
		{
			try
			{
				if (SelectedItem is not { } selectedItem)
					throw new InvalidOperationException("The preview pane does not have a selected item.");

				var basicModel = new BasicPreviewViewModel(selectedItem);
				await basicModel.LoadAsync();

				if (token.IsCancellationRequested)
					return;

				PreviewPaneContent = new BasicPreview(basicModel);
				PreviewPaneState = SelectedDriveItem is not null ? PreviewPaneStates.DriveStorageDetailsAvailable : PreviewPaneStates.PreviewAndDetailsAvailable;
			}
			catch (Exception ex)
			{
				Debug.WriteLine(ex);

				if (token.IsCancellationRequested)
					return;

				PreviewPaneContent = null;
				PreviewPaneState = PreviewPaneStates.NoPreviewOrDetailsAvailable;
			}
		}

		private CancellationToken CreatePreviewLoadToken()
		{
			CancelPreviewLoad();
			loadCancellationTokenSource = new CancellationTokenSource();

			return loadCancellationTokenSource.Token;
		}

		private void CancelPreviewLoad()
		{
			var cancellationTokenSource = loadCancellationTokenSource;
			loadCancellationTokenSource = null;

			cancellationTokenSource?.Cancel();
			cancellationTokenSource?.Dispose();
		}

		public void UnloadPreview()
		{
			previewRequestVersion++;
			CancelPreviewLoad();

			// Release the native preview host before clearing its view.
			if (previewPaneContent is ShellPreview shellPreview)
				shellPreview.UnloadPreview();

			PreviewPaneContent = null;
		}

		private void SelectedItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(ListedItem.HasTags))
				OnPropertyChanged(nameof(LoadTagsList));
			else if (e.PropertyName is nameof(ListedItem.FileTagsUI))
				UpdateTagsItems();
		}

		private void UpdateTagsItems()
		{
			try
			{
				Items.Clear();
				var selectedItem = SelectedItem;
				selectedItem?.FileTagsUI?.ForEach(tag => Items.Add(new TagItem(tag)));
				ListedItem[] selectedItems = selectedItem is null ? [] : [selectedItem];

				// Create menu once and reuse it for subsequent selections
				if (cachedTagsContextMenu is null)
				{
					cachedTagsContextMenu = new Files.App.UserControls.Menus.FileTagsContextMenu(selectedItems);
					cachedTagsContextMenu.TagsChanged += async (s, e) =>
					{
						if (contentPageContext.ShellPage is { } shellPage)
							await shellPage.GetRequiredShellViewModel().RefreshTagGroups();
					};
				}
				else
				{
					// Reset menu for new selection
					cachedTagsContextMenu.ResetForItems(selectedItems);
				}

				Items.Add(new FlyoutItem(cachedTagsContextMenu));
			}
			catch (COMException ex)
			{
				// MenuFlyout construction fails (0x8001010E: RPC_E_DISCONNECTED) when UI is being torn down
				App.Logger.LogInformation($"InfoPaneViewModel.UpdateTagsItems: Suppressed COMException during UI teardown: {ex.HResult}");
				Items.Clear(); // Clean up partial state
			}
		}

		private void SetDriveItem()
		{
			if (selectedItem is null)
			{
				selectedDriveItem = null;
				return;
			}

			var normalizedPath = PathNormalization.NormalizePath(selectedItem.ItemPath!);

			SelectedDriveItem = drivesViewModel.Drives
				.OfType<DriveItem>()
				.Concat(CloudDrivesManager.Drives)
				.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Path) &&
					normalizedPath.Equals(PathNormalization.NormalizePath(d.Path), StringComparison.OrdinalIgnoreCase));
		}

		public void Dispose()
		{
			UnloadPreview();
			infoPaneSettingsService.PropertyChanged -= PreviewSettingsService_OnPropertyChangedEvent;
			contentPageContext.PropertyChanged -= ContentPageContext_PropertyChanged;
			CloudDrivesManager.DataChanged -= CloudDrivesManager_DataChanged;
			storageTrashBinService.StateChanged -= StorageTrashBinService_StateChanged;
			recycleBinRefreshTimer?.Stop();
			cachedTagsContextMenu = null;
		}
	}
}
