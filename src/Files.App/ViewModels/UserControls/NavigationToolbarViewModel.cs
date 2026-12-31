// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.Controls;
using Files.App.ViewModels.Settings;
using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.IO;
using System.Windows.Input;
using Windows.ApplicationModel.DataTransfer;
using WinRT;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Files.App.ViewModels.UserControls
{
	public sealed partial class NavigationToolbarViewModel : ObservableObject, IAddressToolbarViewModel, IDisposable
	{
		// Constants

		private const int MaxSuggestionsCount = 10;

		public const string OmnibarPathModeName = "OmnibarPathMode";
		public const string OmnibarPaletteModeName = "OmnibarCommandPaletteMode";
		public const string OmnibarSearchModeName = "OmnibarSearchMode";

		// Dependency injections

		private readonly IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private readonly IAppearanceSettingsService AppearanceSettingsService = Ioc.Default.GetRequiredService<IAppearanceSettingsService>();
		private readonly DrivesViewModel drivesViewModel = Ioc.Default.GetRequiredService<DrivesViewModel>();
		private readonly IUpdateService UpdateService = Ioc.Default.GetRequiredService<IUpdateService>();
		private readonly ICommandManager Commands = Ioc.Default.GetRequiredService<ICommandManager>();
		private readonly IContentPageContext ContentPageContext = Ioc.Default.GetRequiredService<IContentPageContext>();
		private readonly ILayoutTemplatesService LayoutTemplatesService = Ioc.Default.GetRequiredService<ILayoutTemplatesService>();
		private readonly StatusCenterViewModel OngoingTasksViewModel = Ioc.Default.GetRequiredService<StatusCenterViewModel>();

		// Fields

		private readonly DispatcherQueue _dispatcherQueue;
		private DispatcherQueueTimer? _dragOverTimer;
		private bool _isDisposed;

		private string? _dragOverPath;
		private bool _lockFlag;
		private PointerRoutedEventArgs? _pointerRoutedEventArgs;
		private CancellationTokenSource _suggestSearchCTS = new();
		private CancellationTokenSource _pathModeSuggestionsCTS = new();
		private IReadOnlyList<FolderAliasItem>? _measuredAliases;
		private double _aliasNameWidth;

		// Events

		public delegate void ToolbarPathItemInvokedEventHandler(object sender, PathNavigationEventArgs e);
		public delegate void PathBoxItemDroppedEventHandler(object sender, PathBoxItemDroppedEventArgs e);
		public event ToolbarPathItemInvokedEventHandler? ToolbarPathItemInvoked;
		public event IAddressToolbarViewModel.ItemDraggedOverPathItemEventHandler? ItemDraggedOverPathItem;
		public event IAddressToolbarViewModel.ToolbarQuerySubmittedEventHandler? PathBoxQuerySubmitted;

		public event PathBoxItemDroppedEventHandler? PathBoxItemDropped;
		public event EventHandler? RefreshWidgetsRequested;

		// Properties

		public ObservableCollection<PathBoxItem> PathComponents { get; } = [];

		public ObservableCollection<NavigationBarSuggestionItem> NavigationBarSuggestions { get; } = [];

		internal ObservableCollection<OmnibarPathModeSuggestionModel> PathModeSuggestionItems { get; } = [];

		internal ObservableCollection<NavigationBarSuggestionItem> OmnibarCommandPaletteModeSuggestionItems { get; } = [];

		internal ObservableCollection<SuggestionModel> OmnibarSearchModeSuggestionItems { get; } = [];

		public bool IsSingleItemOverride { get; set; }

		public bool ShowStatusCenterButton =>
			AppearanceSettingsService.StatusCenterVisibility == StatusCenterVisibility.Always ||
			(AppearanceSettingsService.StatusCenterVisibility == StatusCenterVisibility.DuringOngoingFileOperations && OngoingTasksViewModel.HasAnyItem);

		public bool ShowShelfPaneToggleButton => AppearanceSettingsService.ShowShelfPaneToggleButton && AppLifecycleHelper.AppEnvironment is AppEnvironment.Dev;

		private NavigationToolbar? AddressToolbar
		{
			[DynamicWindowsRuntimeCast(typeof(Frame))]
			get => (MainWindow.Instance.Content as Frame)?.FindDescendant<NavigationToolbar>();
		}

		public bool HasAdditionalAction =>
			InstanceViewModel.IsPageTypeRecycleBin ||
			Commands.RunWithPowershell.IsExecutable ||
			CanExtract ||
			Commands.DecompressArchive.IsExecutable ||
			Commands.DecompressArchiveHere.IsExecutable ||
			Commands.DecompressArchiveHereSmart.IsExecutable ||
			Commands.DecompressArchiveToChildFolder.IsExecutable ||
			Commands.EditInNotepad.IsExecutable ||
			Commands.RotateLeft.IsExecutable ||
			Commands.RotateRight.IsExecutable ||
			Commands.SetAsAppBackground.IsExecutable ||
			Commands.SetAsWallpaperBackground.IsExecutable ||
			Commands.SetAsLockscreenBackground.IsExecutable ||
			Commands.SetAsSlideshowBackground.IsExecutable ||
			Commands.InstallFont.IsExecutable ||
			Commands.InstallInfDriver.IsExecutable ||
			Commands.InstallCertificate.IsExecutable;

		public bool CanExtract => Commands.DecompressArchive.CanExecute(null) || Commands.DecompressArchiveHere.CanExecute(null) || Commands.DecompressArchiveHereSmart.CanExecute(null) || Commands.DecompressArchiveToChildFolder.CanExecute(null);

		public bool IsCardsLayout => _InstanceViewModel?.FolderSettings.LayoutMode is FolderLayoutModes.CardsView;
		public bool IsColumnLayout => _InstanceViewModel?.FolderSettings.LayoutMode is FolderLayoutModes.ColumnView;
		public bool IsGridLayout => _InstanceViewModel?.FolderSettings.LayoutMode is FolderLayoutModes.GridView;
		public bool IsDetailsLayout => _InstanceViewModel?.FolderSettings.LayoutMode is FolderLayoutModes.DetailsView;
		public bool IsListLayout => _InstanceViewModel?.FolderSettings.LayoutMode is FolderLayoutModes.ListView;

		/// <summary>
		/// Gets whether the layout button shows as selected, which it doesn't when the layout comes from a template.
		/// </summary>
		public bool IsCardsLayoutChecked => IsCardsLayout && !IsLayoutTemplateApplied;
		public bool IsColumnLayoutChecked => IsColumnLayout && !IsLayoutTemplateApplied;
		public bool IsGridLayoutChecked => IsGridLayout && !IsLayoutTemplateApplied;
		public bool IsDetailsLayoutChecked => IsDetailsLayout && !IsLayoutTemplateApplied;
		public bool IsListLayoutChecked => IsListLayout && !IsLayoutTemplateApplied;

		/// <summary>
		/// Gets whether the layout is the current one and comes from the template of the folder.
		/// </summary>
		public bool IsCardsLayoutFromTemplate => IsCardsLayout && IsLayoutTemplateApplied;
		public bool IsColumnLayoutFromTemplate => IsColumnLayout && IsLayoutTemplateApplied;
		public bool IsGridLayoutFromTemplate => IsGridLayout && IsLayoutTemplateApplied;
		public bool IsDetailsLayoutFromTemplate => IsDetailsLayout && IsLayoutTemplateApplied;
		public bool IsListLayoutFromTemplate => IsListLayout && IsLayoutTemplateApplied;

		public bool IsLayoutSizeCompact =>
			(IsDetailsLayout && UserSettingsService.LayoutSettingsService.DetailsViewSize == DetailsViewSizeKind.Compact) ||
			(IsListLayout && UserSettingsService.LayoutSettingsService.ListViewSize == ListViewSizeKind.Compact) ||
			(IsColumnLayout && UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.Compact);

		public bool IsLayoutSizeSmall =>
			(IsDetailsLayout && UserSettingsService.LayoutSettingsService.DetailsViewSize == DetailsViewSizeKind.Small) ||
			(IsListLayout && UserSettingsService.LayoutSettingsService.ListViewSize == ListViewSizeKind.Small) ||
			(IsColumnLayout && UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.Small) ||
			(IsCardsLayout && UserSettingsService.LayoutSettingsService.CardsViewSize == CardsViewSizeKind.Small) ||
			(IsGridLayout && UserSettingsService.LayoutSettingsService.GridViewSize == GridViewSizeKind.Small);

		public bool IsLayoutSizeMedium =>
			(IsDetailsLayout && UserSettingsService.LayoutSettingsService.DetailsViewSize == DetailsViewSizeKind.Medium) ||
			(IsListLayout && UserSettingsService.LayoutSettingsService.ListViewSize == ListViewSizeKind.Medium) ||
			(IsColumnLayout && UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.Medium) ||
			(IsCardsLayout && UserSettingsService.LayoutSettingsService.CardsViewSize == CardsViewSizeKind.Medium) ||
			(IsGridLayout && UserSettingsService.LayoutSettingsService.GridViewSize == GridViewSizeKind.Medium);

		public bool IsLayoutSizeLarge =>
			(IsDetailsLayout && UserSettingsService.LayoutSettingsService.DetailsViewSize == DetailsViewSizeKind.Large) ||
			(IsListLayout && UserSettingsService.LayoutSettingsService.ListViewSize == ListViewSizeKind.Large) ||
			(IsColumnLayout && UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.Large) ||
			(IsCardsLayout && UserSettingsService.LayoutSettingsService.CardsViewSize == CardsViewSizeKind.Large) ||
			(IsGridLayout && UserSettingsService.LayoutSettingsService.GridViewSize == GridViewSizeKind.Large);

		public bool IsLayoutSizeExtraLarge =>
			(IsDetailsLayout && UserSettingsService.LayoutSettingsService.DetailsViewSize == DetailsViewSizeKind.ExtraLarge) ||
			(IsListLayout && UserSettingsService.LayoutSettingsService.ListViewSize == ListViewSizeKind.ExtraLarge) ||
			(IsColumnLayout && UserSettingsService.LayoutSettingsService.ColumnsViewSize == ColumnsViewSizeKind.ExtraLarge) ||
			(IsCardsLayout && UserSettingsService.LayoutSettingsService.CardsViewSize == CardsViewSizeKind.ExtraLarge) ||
			(IsGridLayout && UserSettingsService.LayoutSettingsService.GridViewSize == GridViewSizeKind.ExtraLarge);

		private bool _IsDynamicOverflowEnabled;
		public bool IsDynamicOverflowEnabled { get => _IsDynamicOverflowEnabled; set => SetProperty(ref _IsDynamicOverflowEnabled, value); }

		private bool _IsUpdating;
		public bool IsUpdating { get => _IsUpdating; set => SetProperty(ref _IsUpdating, value); }

		private int _UpdateProgress;
		public int UpdateProgress
		{
			get => _UpdateProgress;
			set
			{
				if (SetProperty(ref _UpdateProgress, value))
					OnPropertyChanged(nameof(IsUpdateProgressIndeterminate));
			}
		}

		// AddPackageByAppInstallerFileAsync often reports 0% for most of the deployment,
		// so fall back to an indeterminate ring until a real percentage arrives.
		public bool IsUpdateProgressIndeterminate => _UpdateProgress == 0;

		private bool _IsUpdateAvailable;
		public bool IsUpdateAvailable { get => _IsUpdateAvailable; set => SetProperty(ref _IsUpdateAvailable, value); }

		private bool _CanCopyPathInPage;
		public bool CanCopyPathInPage { get => _CanCopyPathInPage; set => SetProperty(ref _CanCopyPathInPage, value); }

		private bool _CanGoBack;
		public bool CanGoBack { get => _CanGoBack; set => SetProperty(ref _CanGoBack, value); }

		private bool _CanGoForward;
		public bool CanGoForward { get => _CanGoForward; set => SetProperty(ref _CanGoForward, value); }

		private bool _CanNavigateToParent;
		public bool CanNavigateToParent { get => _CanNavigateToParent; set => SetProperty(ref _CanNavigateToParent, value); }

		private bool _PreviewPaneEnabled;
		public bool PreviewPaneEnabled { get => _PreviewPaneEnabled; set => SetProperty(ref _PreviewPaneEnabled, value); }

		private bool _CanRefresh;
		public bool CanRefresh { get => _CanRefresh; set => SetProperty(ref _CanRefresh, value); }

		private string? _PathControlDisplayText;
		[Obsolete("Superseded by Omnibar.")]
		public string? PathControlDisplayText { get => _PathControlDisplayText; set => SetProperty(ref _PathControlDisplayText, value); }

		private bool _HasItem = false;
		public bool HasItem { get => _HasItem; set => SetProperty(ref _HasItem, value); }

		private Style? _LayoutThemedIcon;
		public Style? LayoutThemedIcon { get => _LayoutThemedIcon; set => SetProperty(ref _LayoutThemedIcon, value); }

		private bool _IsPathModeSuggestionAutoSelected;
		public bool IsPathModeSuggestionAutoSelected { get => _IsPathModeSuggestionAutoSelected; set => SetProperty(ref _IsPathModeSuggestionAutoSelected, value); }

		private string? _pendingPathModeInput;

		// SetProperty doesn't seem to properly notify the binding in path bar
		private string? _PathText;
		public string? PathText
		{
			get => _PathText;
			set
			{
				_PathText = value;
				OnPropertyChanged(nameof(PathText));
			}
		}

		// Workaround to ensure Omnibar is only loaded after the ViewModel is initialized
		public bool LoadOmnibar =>
			true;

		private string? _OmnibarCommandPaletteModeText;
		public string? OmnibarCommandPaletteModeText { get => _OmnibarCommandPaletteModeText; set => SetProperty(ref _OmnibarCommandPaletteModeText, value); }

		private string? _OmnibarSearchModeText;
		public string? OmnibarSearchModeText
		{
			get => _OmnibarSearchModeText;
			set
			{
				if (!SetProperty(ref _OmnibarSearchModeText, value) ||
					value is null ||
					!UserSettingsService.GeneralSettingsService.EnableNaturalLanguageSearch ||
					!NaturalLanguageSearch.IsNaturalLanguageQuery(value))
					return;

				if (_isNaturalLanguageSearchSupported)
					NaturalLanguageSearch.Prewarm();
				else
					_ = CheckNaturalLanguageSearchSupportAsync();
			}
		}

		private bool _isNaturalLanguageSearchSupported;
		private int _isCheckingNaturalLanguageSearchSupport;
		public bool IsNaturalLanguageSearchAvailable => _isNaturalLanguageSearchSupported && UserSettingsService.GeneralSettingsService.EnableNaturalLanguageSearch && _InstanceViewModel?.IsPageTypeSettings != true;

		public string OmnibarSearchModePlaceholder => _InstanceViewModel?.IsPageTypeSettings == true
			? Strings.SearchSettings.GetLocalizedResource()
			: Strings.OmnibarSearchModeTextPlaceholder.GetLocalizedResource();

		private List<SettingsSearchResult>? _settingsSearchIndex;

		private string _OmnibarCurrentSelectedModeName = OmnibarPathModeName;
		public string OmnibarCurrentSelectedModeName { get => _OmnibarCurrentSelectedModeName; set => SetProperty(ref _OmnibarCurrentSelectedModeName, value); }

		private CurrentInstanceViewModel? _InstanceViewModel;
		public CurrentInstanceViewModel InstanceViewModel
		{
			get => _InstanceViewModel!;
			set
			{
				if (_InstanceViewModel is { } previousViewModel)
				{
					previousViewModel.FolderSettings.PropertyChanged -= FolderSettings_PropertyChanged;
					previousViewModel.PropertyChanged -= InstanceViewModel_PropertyChanged;
				}

				if (SetProperty(ref _InstanceViewModel, value) && value is not null)
				{
					FolderSettings_PropertyChanged(this, new PropertyChangedEventArgs(nameof(LayoutPreferencesManager.LayoutMode)));
					UpdateLayoutTemplateProperties();
					value.FolderSettings.PropertyChanged += FolderSettings_PropertyChanged;
					value.PropertyChanged += InstanceViewModel_PropertyChanged;
					OnPropertyChanged(nameof(OmnibarSearchModePlaceholder));
					OnPropertyChanged(nameof(IsNaturalLanguageSearchAvailable));
				}
			}
		}

		private void InstanceViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(CurrentInstanceViewModel.IsPageTypeSettings))
			{
				OnPropertyChanged(nameof(OmnibarSearchModePlaceholder));
				OnPropertyChanged(nameof(IsNaturalLanguageSearchAvailable));

				// Suggestion source differs between settings and file search — drop stale items.
				OmnibarSearchModeSuggestionItems.Clear();
				OmnibarSearchModeText = string.Empty;
			}
		}

		private List<ListedItem>? _SelectedItems;
		public List<ListedItem>? SelectedItems
		{
			get => _SelectedItems;
			set
			{
				if (SetProperty(ref _SelectedItems, value))
				{
					OnPropertyChanged(nameof(CanExtract));
					OnPropertyChanged(nameof(HasAdditionalAction));

					// Workaround to ensure the overflow button is only displayed when there are overflow items
					IsDynamicOverflowEnabled = false;
					IsDynamicOverflowEnabled = true;
				}
			}
		}

		// Commands

		public IAsyncRelayCommand? OpenNewWindowCommand { get; set; }
		public ICommand? CreateNewFileCommand { get; set; }
		public ICommand? Share { get; set; }
		public ICommand? UpdateCommand { get; set; }

		private static readonly LayoutTemplate NoLayoutTemplate = new() { Name = Strings.None.GetLocalizedResource() };

		public List<LayoutTemplate> LayoutTemplates
			=> [NoLayoutTemplate, .. LayoutTemplatesService.Templates.Where(template => template.Id != LayoutTemplateIds.Default)];

		/// <summary>
		/// Gets or sets the template the current folder uses, or the "No template selected" choice when it uses the default layout or has its own changes.
		/// </summary>
		public LayoutTemplate SelectedLayoutTemplate
		{
			get => LayoutHelpers.GetAppliedTemplate(_InstanceViewModel?.FolderSettings) ?? NoLayoutTemplate;
			set
			{
				if (value is null || value.Id == SelectedLayoutTemplate.Id)
					return;

				if (value == NoLayoutTemplate)
					_InstanceViewModel?.FolderSettings.DetachFromTemplate();
				else
					LayoutHelpers.ChangeFolderPreferences(ContentPageContext.ShellPage, path => LayoutPreferencesManager.SetTemplateForPath(path, value.Id));
			}
		}

		public bool IsLayoutTemplateApplied
			=> SelectedLayoutTemplate != NoLayoutTemplate;

		public IAsyncRelayCommand SaveAsNewLayoutTemplateCommand { get; }

		public IAsyncRelayCommand EditLayoutTemplateCommand { get; }

		public IAsyncRelayCommand RestoreDefaultViewCommand { get; }

		// Constructor

		public NavigationToolbarViewModel()
		{
			_dispatcherQueue = DispatcherQueue.GetForCurrentThread();
			UserSettingsService.OnSettingChangedEvent += UserSettingsService_OnSettingChangedEvent;
			UpdateService.PropertyChanged += UpdateService_OnPropertyChanged;
			LayoutTemplatesService.PropertyChanged += LayoutTemplatesService_PropertyChanged;

			SaveAsNewLayoutTemplateCommand = new AsyncRelayCommand(() => Commands.SaveLayoutAsTemplate.ExecuteAsync(), () => !IsLayoutTemplateApplied);
			EditLayoutTemplateCommand = new AsyncRelayCommand(() => EditLayoutTemplateAsync(SelectedLayoutTemplate.Id), () => IsLayoutTemplateApplied);
			RestoreDefaultViewCommand = new AsyncRelayCommand(() => Commands.RestoreDefaultView.ExecuteAsync());

			Commands.DecompressArchive.PropertyChanged += DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveHere.PropertyChanged += DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveHereSmart.PropertyChanged += DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveToChildFolder.PropertyChanged += DecompressCommand_PropertyChanged;
			AppearanceSettingsService.PropertyChanged += AppearanceSettingsService_PropertyChanged;
			OngoingTasksViewModel.PropertyChanged += OngoingTasksViewModel_PropertyChanged;

			UserSettingsService.GeneralSettingsService.PropertyChanged += GeneralSettingsService_PropertyChanged;

			_ = CheckNaturalLanguageSearchSupportAsync();
		}

		private async Task CheckNaturalLanguageSearchSupportAsync()
		{
			if (Interlocked.Exchange(ref _isCheckingNaturalLanguageSearchSupport, 1) is 1)
				return;

			try
			{
				var isSupported = await Task.Run(NaturalLanguageSearch.IsAvailable);
				if (isSupported == _isNaturalLanguageSearchSupported)
					return;

				await _dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					_isNaturalLanguageSearchSupported = isSupported;
					OnPropertyChanged(nameof(IsNaturalLanguageSearchAvailable));
				});
			}
			finally
			{
				Volatile.Write(ref _isCheckingNaturalLanguageSearchSupport, 0);
			}
		}

		private void GeneralSettingsService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(IGeneralSettingsService.EnableNaturalLanguageSearch))
				OnPropertyChanged(nameof(IsNaturalLanguageSearchAvailable));
		}

		// Methods

		private void DecompressCommand_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(Commands.DecompressArchive.IsExecutable))
				OnPropertyChanged(nameof(CanExtract));
		}

		private void AppearanceSettingsService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(AppearanceSettingsService.StatusCenterVisibility):
					OnPropertyChanged(nameof(ShowStatusCenterButton));
					break;
				case nameof(AppearanceSettingsService.ShowShelfPaneToggleButton):
					OnPropertyChanged(nameof(ShowShelfPaneToggleButton));
					break;
			}
		}

		private void OngoingTasksViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(OngoingTasksViewModel.HasAnyItem))
				OnPropertyChanged(nameof(ShowStatusCenterButton));
		}

		private void UpdateService_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			// Update services raise PropertyChanged from background update checks;
			// these properties are x:Bind-bound, so set them on the UI thread
			_dispatcherQueue.TryEnqueue(() =>
			{
				IsUpdateAvailable = UpdateService.IsUpdateAvailable;
				IsUpdating = UpdateService.IsUpdating;
				UpdateProgress = UpdateService.UpdateProgress;
			});
		}

		private void UserSettingsService_OnSettingChangedEvent(object? sender, SettingChangedEventArgs e)
		{
			switch (e.SettingName)
			{
				// TODO: Move this to the widget page, it doesn't belong here.
				case nameof(UserSettingsService.GeneralSettingsService.ShowQuickAccessWidget):
				case nameof(UserSettingsService.GeneralSettingsService.ShowDrivesWidget):
				case nameof(UserSettingsService.GeneralSettingsService.ShowNetworkLocationsWidget):
				case nameof(UserSettingsService.GeneralSettingsService.ShowFileTagsWidget):
				case nameof(UserSettingsService.GeneralSettingsService.ShowRecentFilesWidget):
					RefreshWidgetsRequested?.Invoke(this, EventArgs.Empty);
					OnPropertyChanged(e.SettingName);
					break;
				case nameof(UserSettingsService.LayoutSettingsService.DetailsViewSize):
				case nameof(UserSettingsService.LayoutSettingsService.ListViewSize):
				case nameof(UserSettingsService.LayoutSettingsService.ColumnsViewSize):
				case nameof(UserSettingsService.LayoutSettingsService.CardsViewSize):
				case nameof(UserSettingsService.LayoutSettingsService.GridViewSize):
					OnPropertyChanged(nameof(IsLayoutSizeCompact));
					OnPropertyChanged(nameof(IsLayoutSizeSmall));
					OnPropertyChanged(nameof(IsLayoutSizeMedium));
					OnPropertyChanged(nameof(IsLayoutSizeLarge));
					OnPropertyChanged(nameof(IsLayoutSizeExtraLarge));
					break;
			}
		}

		[Obsolete("Superseded by Omnibar.")]
		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		public void PathBoxItem_DragLeave(object sender, DragEventArgs e)
		{
			if (((FrameworkElement)sender).DataContext is not PathBoxItem pathBoxItem ||
				pathBoxItem.Path == "Home" ||
				pathBoxItem.Path == "ReleaseNotes" ||
				pathBoxItem.Path == "Settings")
			{
				return;
			}

			// Reset dragged over pathbox item
			if (pathBoxItem.Path == _dragOverPath)
				_dragOverPath = null;
		}

		[Obsolete("Superseded by Omnibar.")]
		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		public async Task PathBoxItem_Drop(object sender, DragEventArgs e)
		{
			if (_lockFlag)
				return;

			_lockFlag = true;

			// Reset dragged over pathbox item
			_dragOverPath = null;

			if (((FrameworkElement)sender).DataContext is not PathBoxItem pathBoxItem ||
				pathBoxItem.Path == "Home" ||
				pathBoxItem.Path == "ReleaseNotes" ||
				pathBoxItem.Path == "Settings")
			{
				return;
			}

			var deferral = e.GetDeferral();

			var signal = new AsyncManualResetEvent();

			PathBoxItemDropped?.Invoke(this, new PathBoxItemDroppedEventArgs()
			{
				AcceptedOperation = e.AcceptedOperation,
				Package = e.DataView,
				Path = pathBoxItem.Path,
				SignalEvent = signal
			});

			await signal.WaitAsync();

			deferral.Complete();
			await Task.Yield();

			_lockFlag = false;
		}

		[Obsolete("Superseded by Omnibar.")]
		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		public async Task PathBoxItem_DragOver(object sender, DragEventArgs e)
		{
			if (IsSingleItemOverride ||
				((FrameworkElement)sender).DataContext is not PathBoxItem pathBoxItem ||
				pathBoxItem.Path == "Home" ||
				pathBoxItem.Path == "ReleaseNotes" ||
				pathBoxItem.Path == "Settings")
			{
				return;
			}

			if (_dragOverPath != pathBoxItem.Path)
			{
				_dragOverPath = pathBoxItem.Path;
				_dragOverTimer?.Stop();

				if (_dragOverPath != (this as IAddressToolbarViewModel).PathComponents.LastOrDefault()?.Path)
				{
					if (_dragOverTimer is null)
					{
						_dragOverTimer = _dispatcherQueue.CreateTimer();
					}

					_dragOverTimer.Debounce(() =>
					{
						if (_dragOverPath is not null)
						{
							_dragOverTimer?.Stop();
							ItemDraggedOverPathItem?.Invoke(this, new PathNavigationEventArgs()
							{
								ItemPath = _dragOverPath
							});
							_dragOverPath = null;
						}
					},
					TimeSpan.FromMilliseconds(Constants.DragAndDrop.HoverToOpenTimespan), false);
				}
			}

			// In search page
			if (!FilesystemHelpers.HasDraggedStorageItems(e.DataView) || string.IsNullOrEmpty(pathBoxItem.Path))
			{
				e.AcceptedOperation = DataPackageOperation.None;

				return;
			}

			e.Handled = true;
			var deferral = e.GetDeferral();

			var storageItems = await FilesystemHelpers.GetDraggedStorageItems(e.DataView);

			if (storageItems.ContainsDestinationOrAncestor(pathBoxItem.Path) ||
				!storageItems.Any(storageItem =>
					!string.IsNullOrEmpty(storageItem?.Path) &&
					storageItem.Path.Replace(pathBoxItem.Path, string.Empty, StringComparison.Ordinal)
						.Trim(Path.DirectorySeparatorChar)
						.Contains(Path.DirectorySeparatorChar)))
			{
				e.AcceptedOperation = DataPackageOperation.None;
			}

			// Copy be default when dragging from zip
			else if (storageItems.Any(x =>
					x.Item is ZipStorageFile ||
					x.Item is ZipStorageFolder ||
					ZipStorageFolder.IsZipPath(x.Path, false)) ||
					ZipStorageFolder.IsZipPath(pathBoxItem.Path))
			{
				e.DragUIOverride.Caption = string.Format(Strings.CopyToFolderCaptionText.GetLocalizedResource(), pathBoxItem.Title);
				e.AcceptedOperation = DataPackageOperation.Copy;
			}
			else
			{
				e.DragUIOverride.IsCaptionVisible = true;
				e.DragUIOverride.Caption = string.Format(Strings.MoveToFolderCaptionText.GetLocalizedResource(), pathBoxItem.Title);
				// Some applications such as Edge can't raise the drop event by the Move flag (#14008), so we set the Copy flag as well.
				e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
			}

			deferral.Complete();
		}

		[Obsolete("Superseded by Omnibar.")]
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		public void CurrentPathSetTextBox_TextChanged(object sender, TextChangedEventArgs args)
		{
			if (sender is TextBox textBox)
				PathBoxQuerySubmitted?.Invoke(this, new ToolbarQuerySubmittedEventArgs() { QueryText = textBox.Text });
		}

		public async Task HandleFolderNavigationAsync(string path, bool openNewTab = false)
		{
			openNewTab |= _pointerRoutedEventArgs is not null;
			if (openNewTab)
			{
				await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(
					async () =>
					{
						await NavigationHelpers.AddNewTabByPathAsync(typeof(ShellPanesPage), path, true);
					},
					DispatcherQueuePriority.Low);

				_pointerRoutedEventArgs = null;

				return;
			}

			ToolbarPathItemInvoked?.Invoke(this, new() { ItemPath = path });
		}

		public async Task<bool> HandleItemNavigationAsync(string path)
		{
			var shellPage = ContentPageContext.ShellPage;
			if (shellPage is null)
				return true;

			var shellViewModel = shellPage.ShellViewModel
				?? throw new InvalidOperationException("The current shell page does not have a view model.");

			if (FolderAliasHelpers.HasPrefix(path))
			{
				var aliases = FolderAliasHelpers.Aliases;
				if (FolderAliasHelpers.TryResolve(path, aliases, out var aliasPath))
					path = aliasPath;
				else if (aliases.Count is 0 && FolderAliasHelpers.IsAliasQuery(path))
				{
					var openSettings = await DialogDisplayHelper.ShowDialogAsync(
						Strings.FolderAliases.GetLocalizedResource(),
						Strings.NoFolderAliasesDialogContent.GetLocalizedResource(),
						Strings.OpenSettings.GetLocalizedResource(),
						Strings.Cancel.GetLocalizedResource());

					if (openSettings)
						shellPage.NavigateToSettings(nameof(SettingsPageKind.FoldersPage));

					return openSettings;
				}
				else if (FolderAliasHelpers.GetName(path) is { Length: > 0 } name)
				{
					await DialogDisplayHelper.ShowDialogAsync(
						Strings.FolderAliasNotFoundDialogTitle.GetLocalizedResource(),
						string.Format(Strings.FolderAliasNotFoundDialogContent.GetLocalizedResource(), name));

					return false;
				}
				else
				{
					await DialogDisplayHelper.ShowDialogAsync(
						Strings.FolderAliases.GetLocalizedResource(),
						Strings.FolderAliasNameRequiredDialogContent.GetLocalizedResource());

					return false;
				}
			}

			var currentPath = PathComponents.LastOrDefault()?.Path;
			path = FtpHelpers.ExtractCredentials(path);
			var isFtp = FtpHelpers.IsFtpPath(path);
			var normalizedInput = NormalizePathInput(path, isFtp);
			if (currentPath is not null && currentPath.Equals(normalizedInput, StringComparison.OrdinalIgnoreCase) ||
				string.IsNullOrWhiteSpace(normalizedInput))
				return true;

			if (normalizedInput.Equals(shellViewModel.WorkingDirectory) &&
				shellPage.CurrentPageType != typeof(HomePage) &&
				!shellViewModel.IsSearchResults)
				return true;

			if (normalizedInput.Equals("Home", StringComparison.OrdinalIgnoreCase) ||
				normalizedInput.Equals(Strings.Home.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
			{
				SavePathToHistory("Home");
				shellPage.NavigateHome();
			}
			else if (normalizedInput.Equals("ReleaseNotes", StringComparison.OrdinalIgnoreCase) ||
				normalizedInput.Equals(Strings.ReleaseNotes.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
			{
				SavePathToHistory("ReleaseNotes");
				shellPage.NavigateToReleaseNotes();
			}
			else if (normalizedInput.Equals("Settings", StringComparison.OrdinalIgnoreCase) ||
				normalizedInput.Equals(Strings.Settings.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
			{
				SavePathToHistory("Settings");
				shellPage.NavigateToSettings();
			}
			else if (ShellHelpers.TryGetShellPathFromName(normalizedInput, out var shellPath))
			{
				if (shellPath.Equals(shellViewModel.WorkingDirectory, StringComparison.OrdinalIgnoreCase) &&
					!shellViewModel.IsSearchResults)
					return true;

				SavePathToHistory(shellPath);
				shellPage.NavigateToPath(shellPath);
			}
			else
			{
				normalizedInput = StorageFileExtensions.GetResolvedPath(normalizedInput, isFtp);
				if (currentPath is not null && currentPath.Equals(normalizedInput, StringComparison.OrdinalIgnoreCase))
					return true;

				var item = await FilesystemTasks.Wrap(() => DriveHelpers.GetRootFromPathAsync(normalizedInput));

				var resFolder = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(normalizedInput, item));
				shellPage = ContentPageContext.ShellPage
					?? throw new InvalidOperationException("The current shell page is no longer available.");

				if (resFolder || FolderHelpers.CheckFolderAccessWithWin32(normalizedInput))
				{
					var matchingDrive = drivesViewModel.Drives.Cast<DriveItem>().FirstOrDefault(x => PathNormalization.NormalizePath(normalizedInput).StartsWith(
						PathNormalization.NormalizePath(x.GetRequiredPath()),
						StringComparison.Ordinal));
					if (matchingDrive is not null && matchingDrive.Type == DriveType.CDRom && matchingDrive.MaxSpace == ByteSizeLib.ByteSize.FromBytes(0))
					{
						var drivePath = matchingDrive.GetRequiredPath();
						bool ejectButton = await DialogDisplayHelper.ShowDialogAsync(Strings.InsertDiscDialogTitle.GetLocalizedResource(), string.Format(Strings.InsertDiscDialogText.GetLocalizedResource(), drivePath), Strings.InsertDiscDialog_OpenDriveButton.GetLocalizedResource(), Strings.Close.GetLocalizedResource());
						if (ejectButton)
							DriveHelpers.EjectDeviceAsync(drivePath);
						return true;
					}

					var pathToNavigate = resFolder.Result?.Path ?? normalizedInput;
					SavePathToHistory(pathToNavigate);
					shellPage.NavigateToPath(pathToNavigate);
				}
				else if (isFtp)
				{
					SavePathToHistory(normalizedInput);
					shellPage.NavigateToPath(normalizedInput);
				}
				else // Not a folder or inaccessible
				{
					var resFile = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFileWithPathFromPathAsync(normalizedInput, item));
					shellPage = ContentPageContext.ShellPage
						?? throw new InvalidOperationException("The current shell page is no longer available.");

					if (resFile)
					{
						var storageFile = resFile.Result
							?? throw new InvalidOperationException("A successful file lookup did not return a storage file.");
						await Win32Helper.InvokeWin32ComponentAsync(storageFile.Path, shellPage);
					}
					else // Not a file or not accessible
					{
						shellViewModel = shellPage.ShellViewModel
							?? throw new InvalidOperationException("The current shell page does not have a view model.");

						var workingDir =
							string.IsNullOrEmpty(shellViewModel.WorkingDirectory) ||
							shellPage.CurrentPageType == typeof(HomePage)
								? Constants.UserEnvironmentPaths.HomePath
								: shellViewModel.WorkingDirectory;
						var pathText = PathText ?? path;

						// A folder name typed without its path is opened from the current folder, like in File Explorer
						var relativeFolderPath = Path.Combine(workingDir, normalizedInput);
						if (!Path.IsPathRooted(normalizedInput) && FolderHelpers.CheckFolderAccessWithWin32(relativeFolderPath))
						{
							SavePathToHistory(relativeFolderPath);
							shellPage.NavigateToPath(relativeFolderPath);
							return true;
						}

						if (await LaunchApplicationFromPath(pathText, workingDir))
							return true;

						var isValid = false;
						try
						{
							isValid = await Windows.System.Launcher.LaunchUriAsync(new Uri(pathText));
						}
						catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
						{
						}

						if (!isValid)
						{
							await DialogDisplayHelper.ShowDialogAsync(Strings.InvalidItemDialogTitle.GetLocalizedResource(),
								string.Format(Strings.InvalidItemDialogContent.GetLocalizedResource(), Environment.NewLine, resFolder.ErrorCode.ToString()));
							return false;
						}
					}
				}
			}

			shellPage = ContentPageContext.ShellPage
				?? throw new InvalidOperationException("The current shell page is no longer available.");
			shellViewModel = shellPage.ShellViewModel
				?? throw new InvalidOperationException("The current shell page does not have a view model.");
			PathControlDisplayText = shellViewModel.WorkingDirectory;
			return true;
		}

		public void SwitchToCommandPaletteMode()
		{
			OmnibarCurrentSelectedModeName = OmnibarPaletteModeName;
		}

		public async Task SwitchToSearchMode()
		{
			// If the Omnibar is already focused such as when the user initiates a search via the Command Palette,
			// add a short delay to allow the Command Palette to fully close before switching modes.
			var omnibar = AddressToolbar?.FindDescendant("Omnibar") as Omnibar;
			if (omnibar is not null && omnibar.IsFocused)
				await Task.Delay(100);

			OmnibarCurrentSelectedModeName = OmnibarSearchModeName;
		}

		public async Task SwitchToPathMode()
		{
			// If the Omnibar is already focused such as when the user initiates the Edit Path action via the
			// Command Palette, add a short delay to allow the Command Palette to fully close before switching modes.
			var omnibar = AddressToolbar?.FindDescendant("Omnibar") as Omnibar;
			if (omnibar is not null && omnibar.IsFocused)
				await Task.Delay(100);

			OmnibarCurrentSelectedModeName = OmnibarPathModeName;
			omnibar?.Focus(FocusState.Programmatic);
			(omnibar ?? throw new InvalidOperationException("The omnibar is not available.")).IsFocused = true;
		}

		public async Task SwitchToPathModeWithInputAsync(string input)
		{
			if (AddressToolbar?.FindDescendant("Omnibar") is not Omnibar omnibar)
				return;

			_pendingPathModeInput = input;
			await SwitchToPathMode();
			omnibar.FocusWithCaretAtEnd();
		}

		public string? TakePendingPathModeInput()
		{
			var input = _pendingPathModeInput;
			_pendingPathModeInput = null;
			return input;
		}

		public void UpdateAdditionalActions()
		{
			OnPropertyChanged(nameof(HasAdditionalAction));
		}

		public async Task SetPathBoxDropDownFlyoutAsync(MenuFlyout flyout, PathBoxItem pathItem)
		{
			var path = pathItem.Path
				?? throw new InvalidOperationException("The path box item does not have a path.");

			var childFolders = GetSubfolders(path);

			// Fall back to StorageFolder API for non-filesystem paths (e.g. FTP)
			if (childFolders is null)
			{
				var shellPage = ContentPageContext.ShellPage
					?? throw new InvalidOperationException("The current shell page is not available.");
				var shellViewModel = shellPage.ShellViewModel
					?? throw new InvalidOperationException("The current shell page does not have a view model.");
				var folderResult = await shellViewModel.GetFolderWithPathFromPathAsync(path);
				if (folderResult.Result is { } folder)
				{
					var result = (await FilesystemTasks.Wrap(() => folder.GetFoldersWithPathAsync(string.Empty))).Result;
					childFolders = result?.Select(f => (f.Item!.Name, f.Path, false)).ToList();
				}
			}

			flyout.Items?.Clear();

			if (childFolders is null || childFolders.Count == 0)
			{
				var flyoutItem = new MenuFlyoutItem
				{
					Icon = new FontIcon { Glyph = "\uE7BA" },
					Text = Strings.SubDirectoryAccessDenied.GetLocalizedResource(),
					//Foreground = (SolidColorBrush)Application.Current.Resources["SystemControlErrorTextForegroundBrush"],
				};

				flyout.Items?.Add(flyoutItem);

				return;
			}

			var workingPath =
				PathComponents[PathComponents.Count - 1].Path?.TrimEnd(Path.DirectorySeparatorChar);

			foreach (var (name, childPath, isHidden) in childFolders)
			{
				var flyoutItem = new MenuFlyoutItem
				{
					Icon = new FontIcon { Glyph = "\uE8B7" }, // Use font icon as placeholder
					Text = name,
					Opacity = isHidden ? Constants.UI.DimItemOpacity : 1.0,
				};

				if (workingPath != childPath)
				{
					flyoutItem.Click += (sender, args) =>
					{
						// Navigate to the directory
						ContentPageContext.ShellPage?.NavigateToPath(childPath);
					};
				}

				flyout.Items?.Add(flyoutItem);

				// Start loading the thumbnail in the background
				_ = LoadFlyoutItemIconAsync(flyoutItem, childPath);
			}
		}

		/// <summary>
		/// Enumerates subfolders using Win32 API, including hidden folders based on user settings.
		/// Returns null if the path cannot be enumerated with Win32.
		/// </summary>
		private unsafe List<(string Name, string Path, bool IsHidden)>? GetSubfolders(string parentPath)
		{
			WIN32_FIND_DATAW findData = default;
			using FindCloseSafeHandle hFile = PInvoke.FindFirstFileEx(
				$"{parentPath}{Path.DirectorySeparatorChar}*.*",
				FINDEX_INFO_LEVELS.FindExInfoBasic,
				&findData,
				FINDEX_SEARCH_OPS.FindExSearchNameMatch,
				FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);

			if (hFile.IsInvalid)
				return null;

			var showHidden = UserSettingsService.FoldersSettingsService.ShowHiddenItems;
			var showSystem = UserSettingsService.FoldersSettingsService.ShowProtectedSystemFiles;
			var showDot = UserSettingsService.FoldersSettingsService.ShowDotFiles;
			var folders = new List<(string Name, string Path, bool IsHidden)>();

			do
			{
				if (((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) == 0)
					continue;

				string fileName = findData.cFileName.ToString();
				if (fileName is "." or "..")
					continue;

				bool isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) != 0;
				bool isSystem = ((FileAttributes)findData.dwFileAttributes & FileAttributes.System) != 0;

				if (isHidden && (!showHidden || (isSystem && !showSystem)))
					continue;

				if (fileName.StartsWith('.') && !showDot)
					continue;

				folders.Add((fileName, Path.Combine(parentPath, fileName), isHidden));
			}
			while (PInvoke.FindNextFile(hFile, out findData));

			var naturalComparer = NaturalStringComparer.GetForProcessor();
			folders.Sort((a, b) => naturalComparer.Compare(a.Name, b.Name));

			return folders;
		}

		private async Task LoadFlyoutItemIconAsync(MenuFlyoutItem flyoutItem, string path)
		{
			var imageSource = await NavigationHelpers.GetIconForPathAsync(path);

			if (imageSource is not null)
				flyoutItem.Icon = new ImageIcon { Source = imageSource };
		}

		private static string NormalizePathInput(string currentInput, bool isFtp)
		{
			// Paths copied with "Copy as path" are wrapped in quotes
			if (currentInput.Length > 2 && currentInput[0] == '"' && currentInput.IndexOf('"', 1) == currentInput.Length - 1)
				currentInput = currentInput[1..^1];

			if (currentInput.StartsWith(CommandLineParser.PowerShellFileSystemPrefix, StringComparison.OrdinalIgnoreCase))
				currentInput = currentInput[CommandLineParser.PowerShellFileSystemPrefix.Length..];

			if (currentInput.Contains('/') && !isFtp)
				currentInput = currentInput.Replace('/', '\\');

			currentInput = currentInput.Replace("\\\\", "\\", StringComparison.Ordinal);

			if (currentInput.StartsWith('\\') && !currentInput.StartsWith("\\\\", StringComparison.Ordinal))
				currentInput = currentInput.Insert(0, "\\");

			return currentInput;
		}

		[Obsolete("Superseded by Omnibar.")]
		public async Task CheckPathInputAsync(string currentInput, string? currentSelectedPath, IShellPage shellPage)
		{
			var shellViewModel = shellPage.ShellViewModel
				?? throw new InvalidOperationException("The shell page does not have a view model.");

			if (currentInput.StartsWith('>'))
			{
				var code = currentInput.Substring(1).Trim();
				var command = Commands[code];

				if (command == Commands.None)
					await DialogDisplayHelper.ShowDialogAsync(Strings.InvalidCommand.GetLocalizedResource(),
						string.Format(Strings.InvalidCommandContent.GetLocalizedResource(), code));
				else if (!command.IsExecutable)
					await DialogDisplayHelper.ShowDialogAsync(Strings.CommandNotExecutable.GetLocalizedResource(),
						string.Format(Strings.CommandNotExecutableContent.GetLocalizedResource(), command.Code));
				else
					await command.ExecuteAsync();

				return;
			}

			var isFtp = FtpHelpers.IsFtpPath(currentInput);

			var normalizedInput = NormalizePathInput(currentInput, isFtp);

			if (currentSelectedPath == normalizedInput || string.IsNullOrWhiteSpace(normalizedInput))
				return;

			if (normalizedInput != shellViewModel.WorkingDirectory || shellPage.CurrentPageType == typeof(HomePage))
			{
				if (normalizedInput.Equals("Home", StringComparison.OrdinalIgnoreCase) || normalizedInput.Equals(Strings.Home.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				{
					SavePathToHistory("Home");
					shellPage.NavigateHome();
				}
				else if (normalizedInput.Equals("ReleaseNotes", StringComparison.OrdinalIgnoreCase) || normalizedInput.Equals(Strings.ReleaseNotes.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				{
					SavePathToHistory("ReleaseNotes");
					shellPage.NavigateToReleaseNotes();
				}
				else if (normalizedInput.Equals("Settings", StringComparison.OrdinalIgnoreCase) || normalizedInput.Equals(Strings.Settings.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				{
					SavePathToHistory("Settings");
					shellPage.NavigateToSettings();
				}
				else
				{
					normalizedInput = StorageFileExtensions.GetResolvedPath(normalizedInput, isFtp);
					if (currentSelectedPath == normalizedInput)
						return;

					var item = await FilesystemTasks.WrapNullable(() => DriveHelpers.GetRootFromPathAsync(normalizedInput));

					var resFolder = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(normalizedInput, item));
					if (resFolder || FolderHelpers.CheckFolderAccessWithWin32(normalizedInput))
					{
						var matchingDrive = drivesViewModel.Drives.Cast<DriveItem>().FirstOrDefault(x => PathNormalization.NormalizePath(normalizedInput).StartsWith(
							PathNormalization.NormalizePath(x.GetRequiredPath()),
							StringComparison.Ordinal));
						if (matchingDrive is not null && matchingDrive.Type == DriveType.CDRom && matchingDrive.MaxSpace == ByteSizeLib.ByteSize.FromBytes(0))
						{
							var drivePath = matchingDrive.GetRequiredPath();
							bool ejectButton = await DialogDisplayHelper.ShowDialogAsync(Strings.InsertDiscDialogTitle.GetLocalizedResource(), string.Format(Strings.InsertDiscDialogText.GetLocalizedResource(), drivePath), Strings.InsertDiscDialog_OpenDriveButton.GetLocalizedResource(), Strings.Close.GetLocalizedResource());
							if (ejectButton)
								DriveHelpers.EjectDeviceAsync(drivePath);
							return;
						}
						var pathToNavigate = resFolder.Result?.Path ?? normalizedInput;
						SavePathToHistory(pathToNavigate);
						shellPage.NavigateToPath(pathToNavigate);
					}
					else if (isFtp)
					{
						SavePathToHistory(normalizedInput);
						shellPage.NavigateToPath(normalizedInput);
					}
					else // Not a folder or inaccessible
					{
						var resFile = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFileWithPathFromPathAsync(normalizedInput, item));
						if (resFile)
						{
							var storageFile = resFile.Result
								?? throw new InvalidOperationException("A successful file lookup did not return a storage file.");
							await Win32Helper.InvokeWin32ComponentAsync(storageFile.Path, shellPage);
						}
						else // Not a file or not accessible
						{
							var workingDir =
								string.IsNullOrEmpty(shellViewModel.WorkingDirectory) ||
								shellPage.CurrentPageType == typeof(HomePage) ?
									Constants.UserEnvironmentPaths.HomePath :
									shellViewModel.WorkingDirectory;

							if (await LaunchApplicationFromPath(currentInput, workingDir))
								return;

							try
							{
								if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(currentInput)))
									await DialogDisplayHelper.ShowDialogAsync(Strings.InvalidItemDialogTitle.GetLocalizedResource(),
										string.Format(Strings.InvalidItemDialogContent.GetLocalizedResource(), Environment.NewLine, resFolder.ErrorCode.ToString()));
							}
							catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
							{
								await DialogDisplayHelper.ShowDialogAsync(Strings.InvalidItemDialogTitle.GetLocalizedResource(),
									string.Format(Strings.InvalidItemDialogContent.GetLocalizedResource(), Environment.NewLine, resFolder.ErrorCode.ToString()));
							}
						}
					}
				}

				PathControlDisplayText = shellPage.ShellViewModel.WorkingDirectory;
			}
		}

		private void SavePathToHistory(string path)
		{
			var pathHistoryList = UserSettingsService.GeneralSettingsService.PathHistoryList?.ToList() ?? [];
			pathHistoryList.Remove(path);
			pathHistoryList.Insert(0, path);

			if (pathHistoryList.Count > MaxSuggestionsCount)
				UserSettingsService.GeneralSettingsService.PathHistoryList = pathHistoryList.RemoveFrom(MaxSuggestionsCount + 1);
			else
				UserSettingsService.GeneralSettingsService.PathHistoryList = pathHistoryList;
		}

		public void SaveSearchQueryToList(string searchQuery)
		{
			var previousSearchQueriesList = UserSettingsService.GeneralSettingsService.PreviousSearchQueriesList?.ToList() ?? [];
			previousSearchQueriesList.Remove(searchQuery);
			previousSearchQueriesList.Insert(0, searchQuery);

			if (previousSearchQueriesList.Count > MaxSuggestionsCount)
				UserSettingsService.GeneralSettingsService.PreviousSearchQueriesList = previousSearchQueriesList.RemoveFrom(MaxSuggestionsCount + 1);
			else
				UserSettingsService.GeneralSettingsService.PreviousSearchQueriesList = previousSearchQueriesList;
		}

		private static async Task<bool> LaunchApplicationFromPath(string currentInput, string workingDir)
		{
			var args = CommandLineParser.SplitArguments(currentInput);
			return await LaunchHelper.LaunchAppAsync(
				args.FirstOrDefault("").Trim('"'), string.Join(' ', args.Skip(1)), workingDir
			);
		}

		private List<OmnibarPathModeSuggestionModel> GetFolderAliasSuggestions(string pathText)
		{
			var aliases = FolderAliasHelpers.Aliases;
			if (aliases.Count is 0)
				return [new(pathText, Strings.NoFolderAliasesSuggestion.GetLocalizedResource(), IsPlaceholder: true)];

			if (!ReferenceEquals(_measuredAliases, aliases))
			{
				_aliasNameWidth = aliases.Max(x => UIHelpers.MeasureTextWidth(x.Name, Microsoft.UI.Text.FontWeights.SemiBold));
				_measuredAliases = aliases;
			}

			var matchLength = FolderAliasHelpers.GetQuery(pathText).Length;
			List<OmnibarPathModeSuggestionModel> suggestions =
			[
				.. FolderAliasHelpers.GetMatches(aliases, pathText)
					.Take(MaxSuggestionsCount)
					.Select(x => new FolderAliasSuggestionModel(x.Name, x.Path, matchLength, _aliasNameWidth))
			];

			return suggestions.Count is 0
				? [new(pathText, Strings.NoMatchingFolderAliasesSuggestion.GetLocalizedResource(), IsPlaceholder: true)]
				: suggestions;
		}

		public async Task PopulateOmnibarSuggestionsForPathMode()
		{
			_pathModeSuggestionsCTS.Cancel();
			_pathModeSuggestionsCTS = new CancellationTokenSource();
			var token = _pathModeSuggestionsCTS.Token;

			var result = await SafetyExtensions.IgnoreExceptions((Func<Task<bool>>)(async () =>
			{
				List<OmnibarPathModeSuggestionModel> newSuggestions = [];
				var pathText = this.PathText;

				// If the current input is special, populate navigation history instead.
				if (string.IsNullOrWhiteSpace(pathText) ||
					pathText is "Home" or "ReleaseNotes" or "Settings" ||
					ShellHelpers.TryGetShellPathFromName(pathText, out _))
				{
					// Load previously entered path
					if (UserSettingsService.GeneralSettingsService.PathHistoryList is { } pathHistoryList)
					{
						newSuggestions.AddRange(pathHistoryList.Select(x =>
						{
							var name = ShellHelpers.IsSupportedShellPath(x) ? ShellHelpers.GetShellNameFromPath(x) : x;
							return new OmnibarPathModeSuggestionModel(name, name);
						}));
					}
				}
				else if (FolderAliasHelpers.IsAliasQuery(pathText))
				{
					newSuggestions.AddRange(GetFolderAliasSuggestions(pathText));
				}
				else
				{
					if (FolderAliasHelpers.HasPrefix(pathText) && FolderAliasHelpers.TryResolve(pathText, FolderAliasHelpers.Aliases, out var aliasPath))
						pathText = aliasPath;

					var isFtp = FtpHelpers.IsFtpPath(pathText);
					pathText = NormalizePathInput(pathText, isFtp);
					var expandedPath = StorageFileExtensions.GetResolvedPath(pathText, isFtp);
					var folderPath = PathNormalization.GetParentDir(expandedPath) ?? expandedPath;
					var shellViewModel = ContentPageContext.ShellPage?.ShellViewModel
						?? throw new InvalidOperationException("The current shell page does not have a view model.");

					var folderResult = await shellViewModel.GetFolderWithPathFromPathAsync(folderPath, token);
					if (token.IsCancellationRequested)
						return true;

					if (folderResult.Result is not { } folder)
						return false;

					var currPath = (await folder.GetFoldersWithPathAsync(Path.GetFileName(expandedPath), MaxSuggestionsCount))!;
					if (token.IsCancellationRequested)
						return true;

					if (currPath.Count >= MaxSuggestionsCount)
					{
						newSuggestions.AddRange(currPath.Select(CreateSuggestion));
					}
					else if (currPath.Any())
					{
						var firstPath = currPath.First();
						var subPath = await firstPath.GetFoldersWithPathAsync((uint)(MaxSuggestionsCount - currPath.Count));
						var firstDisplayName = firstPath.Item!.DisplayName;
						newSuggestions.AddRange(currPath.Select(CreateSuggestion));
						newSuggestions.AddRange(subPath.Select(x => new OmnibarPathModeSuggestionModel(
							x.Path,
							PathNormalization.Combine(firstDisplayName, x.Item!.DisplayName))));
					}
				}

				// Drop results superseded by a newer input
				if (token.IsCancellationRequested)
					return true;

				IsPathModeSuggestionAutoSelected = newSuggestions is [FolderAliasSuggestionModel, ..];

				// If there are no suggestions, show "No suggestions"
				if (newSuggestions.Count is 0)
					return false;

				// Check whether at least one item is in common between the old and the new suggestions
				// since the suggestions popup becoming empty causes flickering
				if (!PathModeSuggestionItems.IntersectBy(newSuggestions, x => x.DisplayName).Any())
				{
					// No items in common, update the list in-place
					for (int index = 0; index < newSuggestions.Count; index++)
					{
						if (index < PathModeSuggestionItems.Count)
						{
							PathModeSuggestionItems[index] = newSuggestions[index];
						}
						else
						{
							PathModeSuggestionItems.Add(newSuggestions[index]);
						}
					}

					while (PathModeSuggestionItems.Count > newSuggestions.Count)
						PathModeSuggestionItems.RemoveAt(PathModeSuggestionItems.Count - 1);
				}
				else
				{
					// At least an element in common, show animation
					foreach (var s in PathModeSuggestionItems.ExceptBy(newSuggestions, x => x.DisplayName).ToList())
						PathModeSuggestionItems.Remove(s);

					for (int index = 0; index < newSuggestions.Count; index++)
					{
						if (PathModeSuggestionItems.Count > index && PathModeSuggestionItems[index].DisplayName == newSuggestions[index].DisplayName)
						{
							PathModeSuggestionItems[index] = newSuggestions[index];
						}
						else
							PathModeSuggestionItems.Insert(index, newSuggestions[index]);
					}

					while (PathModeSuggestionItems.Count > newSuggestions.Count)
						PathModeSuggestionItems.RemoveAt(PathModeSuggestionItems.Count - 1);
				}

				return true;

				static OmnibarPathModeSuggestionModel CreateSuggestion(StorageFolderWithPath folder)
					=> new(folder.Path, folder.Item!.DisplayName);
			}));

			if (!result && !token.IsCancellationRequested)
			{
				AddNoResultsItem();
			}

			void AddNoResultsItem()
			{
				IsPathModeSuggestionAutoSelected = false;
				PathModeSuggestionItems.Clear();
				
				// Use null-safe access to avoid NullReferenceException during app lifecycle transitions
				var workingDirectory = ContentPageContext.ShellPage?.ShellViewModel?.WorkingDirectory;
				if (string.IsNullOrEmpty(workingDirectory))
					workingDirectory = Constants.UserEnvironmentPaths.HomePath;
				
				PathModeSuggestionItems.Add(new(
					workingDirectory,
					Strings.NavigationToolbarVisiblePathNoResults.GetLocalizedResource(),
					IsPlaceholder: true));
			}
		}

		public async Task PopulateOmnibarSuggestionsForCommandPaletteMode()
		{
			if (OmnibarCommandPaletteModeText is not { } commandPaletteText)
				return;

			var (suggestionsToProcess, commandsToProcess) = await Task.Run(() =>
			{
				var suggestions = new List<NavigationBarSuggestionItem>();

				var commandsData = Commands
					.Where(command => command.IsAccessibleGlobally
						&& (command.Description.Contains(commandPaletteText, StringComparison.OrdinalIgnoreCase)
							|| command.Code.ToString().Contains(commandPaletteText, StringComparison.OrdinalIgnoreCase)))
					.Where(command => command.Description != Commands.OpenCommandPalette.Description.ToString())
					.ToList();

				return (suggestions, commandsData);
			});

			var newSuggestions = new List<NavigationBarSuggestionItem>(suggestionsToProcess);
			int processedCount = 0;

			foreach (var command in commandsToProcess)
			{				
				if (!command.IsExecutable)
				{
					processedCount++;
					// To allow UI updates
					if (processedCount % 3 == 0)
						await Task.Yield();
					continue;
				}

				var newItem = new NavigationBarSuggestionItem
				{
					ThemedIconStyle = command.Glyph.ToThemedIconStyle(),
					Glyph = command.Glyph.BaseGlyph,
					Text = command.Description,
					PrimaryDisplay = command.Description,
					HotKeys = command.HotKeys,
					SearchText = OmnibarCommandPaletteModeText,
				};

				newSuggestions.Add(newItem);
				processedCount++;

				// To allow UI updates
				if (processedCount % 3 == 0)
					await Task.Yield();
			}

			UpdateCommandPaletteSuggestions(newSuggestions);
		}

		private void UpdateCommandPaletteSuggestions(List<NavigationBarSuggestionItem> newSuggestions)
		{
			if (newSuggestions.Count == 0)
			{
				newSuggestions.Add(new NavigationBarSuggestionItem()
				{
					PrimaryDisplay = string.Format(Strings.NoCommandsFound.GetLocalizedResource(), OmnibarCommandPaletteModeText),
					SearchText = OmnibarCommandPaletteModeText,
				});
			}

			for (int index = 0; index < newSuggestions.Count; index++)
			{
				if (index < OmnibarCommandPaletteModeSuggestionItems.Count)
					OmnibarCommandPaletteModeSuggestionItems[index] = newSuggestions[index];
				else
					OmnibarCommandPaletteModeSuggestionItems.Add(newSuggestions[index]);
			}

			while (OmnibarCommandPaletteModeSuggestionItems.Count > newSuggestions.Count)
				OmnibarCommandPaletteModeSuggestionItems.RemoveAt(OmnibarCommandPaletteModeSuggestionItems.Count - 1);
		}

		public async Task PopulateOmnibarSuggestionsForSearchMode()
		{
			if (_isDisposed || ContentPageContext.ShellPage is null)
				return;

			if (InstanceViewModel?.IsPageTypeSettings == true)
			{
				PopulateOmnibarSuggestionsForSettingsSearch();
				return;
			}

			_suggestSearchCTS.Cancel();
			_suggestSearchCTS = new CancellationTokenSource();
			var token = _suggestSearchCTS.Token;

			UpdateSearchQuerySuggestion();

			List<SuggestionModel> newSuggestions = [];

			if (string.IsNullOrWhiteSpace(OmnibarSearchModeText))
			{
				var previousSearchQueries = UserSettingsService.GeneralSettingsService.PreviousSearchQueriesList;
				if (previousSearchQueries is not null)
					newSuggestions.AddRange(previousSearchQueries.Select(query => new SuggestionModel(query, true)));
			}
			else
			{
				try
				{
					await Task.Delay(200, token);
					var shellViewModel = ContentPageContext.ShellPage?.ShellViewModel
						?? throw new InvalidOperationException("The current shell page does not have a view model.");

					var search = new FolderSearch
					{
						Query = OmnibarSearchModeText,
						Folder = shellViewModel.WorkingDirectory,
						MaxItemCount = 10,
					};

					var results = new List<ListedItem>();
					await search.SearchAsync(results, token);
					newSuggestions.AddRange(results.Select(result => new SuggestionModel(result)));
				}
				catch (OperationCanceledException)
				{
					return;
				}
			}

			if (token.IsCancellationRequested)
				return;

			// Remove outdated suggestions
			var toRemove = OmnibarSearchModeSuggestionItems
				.Where(existing => !existing.IsSearchQuery && !newSuggestions.Any(newItem => newItem.ItemPath == existing.ItemPath))
				.ToList();

			foreach (var item in toRemove)
				OmnibarSearchModeSuggestionItems.Remove(item);

			// Add new suggestions
			var toAdd = newSuggestions
				.Where(newItem => !OmnibarSearchModeSuggestionItems.Any(existing => existing.ItemPath == newItem.ItemPath));

			foreach (var item in toAdd)
				OmnibarSearchModeSuggestionItems.Add(item);
		}

		private void UpdateSearchQuerySuggestion()
		{
			var hasQueryItem = OmnibarSearchModeSuggestionItems.FirstOrDefault() is { IsSearchQuery: true };
			if (string.IsNullOrWhiteSpace(OmnibarSearchModeText))
			{
				if (hasQueryItem)
					OmnibarSearchModeSuggestionItems.RemoveAt(0);

				return;
			}

			var queryItem = new SuggestionModel(OmnibarSearchModeText, false) { IsSearchQuery = true };
			if (hasQueryItem)
				OmnibarSearchModeSuggestionItems[0] = queryItem;
			else
				OmnibarSearchModeSuggestionItems.Insert(0, queryItem);
		}

		private void PopulateOmnibarSuggestionsForSettingsSearch()
		{
			OmnibarSearchModeSuggestionItems.Clear();

			if (string.IsNullOrWhiteSpace(OmnibarSearchModeText))
				return;

			UpdateSearchQuerySuggestion();

			_settingsSearchIndex ??= SettingsSearchIndexer.BuildIndex();
			var terms = OmnibarSearchModeText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

			foreach (var entry in _settingsSearchIndex)
			{
				if (terms.All(term => entry.Haystack.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
					OmnibarSearchModeSuggestionItems.Add(new SuggestionModel(entry));

				if (OmnibarSearchModeSuggestionItems.Count >= MaxSuggestionsCount)
					break;
			}
		}

		private void FolderSettings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(LayoutPreferencesManager.LayoutMode):
					LayoutThemedIcon = InstanceViewModel.FolderSettings.LayoutMode switch
					{
						FolderLayoutModes.ListView => Commands.LayoutList.ThemedIconStyle!,
						FolderLayoutModes.CardsView => Commands.LayoutCards.ThemedIconStyle!,
						FolderLayoutModes.ColumnView => Commands.LayoutColumns.ThemedIconStyle!,
						FolderLayoutModes.GridView => Commands.LayoutGrid.ThemedIconStyle!,
						_ => Commands.LayoutDetails.ThemedIconStyle!
					};
					OnPropertyChanged(nameof(IsCardsLayout));
					OnPropertyChanged(nameof(IsListLayout));
					OnPropertyChanged(nameof(IsColumnLayout));
					OnPropertyChanged(nameof(IsGridLayout));
					OnPropertyChanged(nameof(IsDetailsLayout));
					OnPropertyChangedForLayoutButtons();
					OnPropertyChanged(nameof(IsLayoutSizeCompact));
					OnPropertyChanged(nameof(IsLayoutSizeSmall));
					OnPropertyChanged(nameof(IsLayoutSizeMedium));
					OnPropertyChanged(nameof(IsLayoutSizeLarge));
					OnPropertyChanged(nameof(IsLayoutSizeExtraLarge));
					break;
				case nameof(LayoutPreferencesManager.TemplateId):
				case nameof(LayoutPreferencesManager.IsCustomized):
					UpdateLayoutTemplateProperties();
					break;
			}
		}

		private void LayoutTemplatesService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(ILayoutTemplatesService.Templates))
			{
				OnPropertyChanged(nameof(LayoutTemplates));
				UpdateLayoutTemplateProperties();
			}
		}

		private void OnPropertyChangedForLayoutButtons()
		{
			foreach (var name in (string[])[nameof(IsCardsLayoutChecked), nameof(IsColumnLayoutChecked), nameof(IsGridLayoutChecked), nameof(IsDetailsLayoutChecked), nameof(IsListLayoutChecked),
				nameof(IsCardsLayoutFromTemplate), nameof(IsColumnLayoutFromTemplate), nameof(IsGridLayoutFromTemplate), nameof(IsDetailsLayoutFromTemplate), nameof(IsListLayoutFromTemplate)])
				OnPropertyChanged(name);
		}

		private void UpdateLayoutTemplateProperties()
		{
			OnPropertyChangedForLayoutButtons();
			OnPropertyChanged(nameof(SelectedLayoutTemplate));
			OnPropertyChanged(nameof(IsLayoutTemplateApplied));
			EditLayoutTemplateCommand.NotifyCanExecuteChanged();
			SaveAsNewLayoutTemplateCommand.NotifyCanExecuteChanged();
		}

		private Task EditLayoutTemplateAsync(string id)
			=> Commands.OpenSettings.ExecuteAsync(new SettingsNavigationParams() { PageKind = SettingsPageKind.LayoutPage, LayoutTemplateId = id });

		public void CancelSuggestionSearch()
		{
			if (!_isDisposed)
				_suggestSearchCTS.Cancel();
		}

		/// <summary>
		/// Clears the path suggestions and drops any that are still loading, so they can't show before the next populate.
		/// </summary>
		public void ClearPathModeSuggestions()
		{
			if (!_isDisposed)
				_pathModeSuggestionsCTS.Cancel();

			IsPathModeSuggestionAutoSelected = false;
			PathModeSuggestionItems.Clear();
		}

		// Disposer

		public void Dispose()
		{
			if (_isDisposed)
				return;

			_isDisposed = true;
			_suggestSearchCTS.Cancel();
			_suggestSearchCTS.Dispose();
			_pathModeSuggestionsCTS.Cancel();
			_dragOverTimer?.Stop();
			_dragOverTimer = null;
			InstanceViewModel = null!;
			SelectedItems = null;
			UserSettingsService.OnSettingChangedEvent -= UserSettingsService_OnSettingChangedEvent;
			LayoutTemplatesService.PropertyChanged -= LayoutTemplatesService_PropertyChanged;
			UpdateService.PropertyChanged -= UpdateService_OnPropertyChanged;
			Commands.DecompressArchive.PropertyChanged -= DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveHere.PropertyChanged -= DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveHereSmart.PropertyChanged -= DecompressCommand_PropertyChanged;
			Commands.DecompressArchiveToChildFolder.PropertyChanged -= DecompressCommand_PropertyChanged;
			AppearanceSettingsService.PropertyChanged -= AppearanceSettingsService_PropertyChanged;
			UserSettingsService.GeneralSettingsService.PropertyChanged -= GeneralSettingsService_PropertyChanged;
			OngoingTasksViewModel.PropertyChanged -= OngoingTasksViewModel_PropertyChanged;
		}
	}
}
