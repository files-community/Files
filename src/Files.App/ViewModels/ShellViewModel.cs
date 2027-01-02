// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Services.SizeProvider;
using Files.Shared.Helpers;
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using Windows.Win32;
using Windows.Win32.System.SystemServices;
using static Files.App.Helpers.Win32PInvoke;
using ByteSize = ByteSizeLib.ByteSize;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using FileAttributes = System.IO.FileAttributes;

namespace Files.App.ViewModels
{
	/// <summary>
	/// Represents view model of <see cref="IShellPage"/>.
	/// </summary>
	public sealed partial class ShellViewModel : ObservableObject, IDisposable
	{
		private const int MaxSearchResultsAppendedPerTick = 500;

		private readonly SemaphoreSlim enumFolderSemaphore;
		private readonly SemaphoreSlim getFileOrFolderSemaphore;
		private readonly SemaphoreSlim bulkOperationSemaphore;
		private readonly SemaphoreSlim loadThumbnailSemaphore;
		private readonly SemaphoreSlim gitPropertiesSemaphore;
		private readonly ConcurrentDictionary<IGitItem, byte> pendingGitLoads = new();
		private readonly ConcurrentDictionary<ListedItem, CancellationToken> pendingExtendedPropertiesLoads = new();
		private readonly ConcurrentDictionary<string, CancellationTokenSource> thumbnailRetryDebounce;
		private readonly ConcurrentQueue<(uint Action, string FileName)> operationQueue;
		private readonly ConcurrentQueue<uint> gitChangesQueue;
		private readonly ConcurrentDictionary<string, bool> itemLoadQueue;
		private readonly AsyncManualResetEvent operationEvent;
		private readonly AsyncManualResetEvent gitChangedEvent;
		private readonly DispatcherQueue dispatcherQueue;
		private readonly string folderTypeTextLocalized = Strings.Folder.GetLocalizedResource();

		private Task? aProcessQueueAction;
		private Task? gitProcessQueueAction;
		private volatile Task? desktopIniUpdateTask;

		// Files and folders list for manipulating
		private ConcurrentCollection<ListedItem> filesAndFolders;

		// Search results waiting to be displayed, only accessed on the UI thread
		private readonly Queue<ListedItem> pendingSearchResults = new();

		private readonly IWindowsIniService WindowsIniService = Ioc.Default.GetRequiredService<IWindowsIniService>();
		private readonly IWindowsJumpListService jumpListService = Ioc.Default.GetRequiredService<IWindowsJumpListService>();
		private readonly IDialogService dialogService = Ioc.Default.GetRequiredService<IDialogService>();
		private IUserSettingsService UserSettingsService { get; } = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private readonly INetworkService NetworkService = Ioc.Default.GetRequiredService<INetworkService>();
		private readonly IFileTagsSettingsService fileTagsSettingsService = Ioc.Default.GetRequiredService<IFileTagsSettingsService>();
		private readonly IIconCacheService iconCacheService = Ioc.Default.GetRequiredService<IIconCacheService>();
		private readonly ISizeProvider folderSizeProvider = Ioc.Default.GetRequiredService<ISizeProvider>();
		private readonly IStorageCacheService fileListCache = Ioc.Default.GetRequiredService<IStorageCacheService>();
		private readonly IWindowsSecurityService WindowsSecurityService = Ioc.Default.GetRequiredService<IWindowsSecurityService>();
		private readonly IStorageTrashBinService StorageTrashBinService = Ioc.Default.GetRequiredService<IStorageTrashBinService>();
		private readonly IContentPageContext ContentPageContext = Ioc.Default.GetRequiredService<IContentPageContext>();

		// Only used for Binding and ApplyFilesAndFoldersChangesAsync, don't manipulate on this!
		public GroupableBulkConcurrentObservableCollection<ListedItem> FilesAndFolders { get; }

		// Number of folders in FilesAndFolders
		public int FoldersCount { get; private set; }

		// Number of items in the folder, including the ones hidden by the filter
		public int TotalItemsCount { get; private set; }

		private readonly LayoutPreferencesManager folderSettings;

		private ListedItem? currentFolder;
		public ListedItem? CurrentFolder
		{
			get => currentFolder;
			internal set => SetProperty(ref currentFolder, value);
		}

		private string? _SolutionFilePath;
		public string? SolutionFilePath
		{
			get => _SolutionFilePath;
			private set => SetProperty(ref _SolutionFilePath, value);
		}

		private ImageSource? _FolderBackgroundImageSource;
		public ImageSource? FolderBackgroundImageSource
		{
			get => _FolderBackgroundImageSource;
			private set => SetProperty(ref _FolderBackgroundImageSource, value);
		}

		private float _FolderBackgroundImageOpacity = 1f;
		public float FolderBackgroundImageOpacity
		{
			get => _FolderBackgroundImageOpacity;
			private set => SetProperty(ref _FolderBackgroundImageOpacity, value);
		}

		private Stretch _FolderBackgroundImageFit = Stretch.UniformToFill;
		public Stretch FolderBackgroundImageFit
		{
			get => _FolderBackgroundImageFit;
			private set => SetProperty(ref _FolderBackgroundImageFit, value);
		}

		private VerticalAlignment _FolderBackgroundImageVerticalAlignment = VerticalAlignment.Center;
		public VerticalAlignment FolderBackgroundImageVerticalAlignment
		{
			get => _FolderBackgroundImageVerticalAlignment;
			private set => SetProperty(ref _FolderBackgroundImageVerticalAlignment, value);
		}

		private HorizontalAlignment _FolderBackgroundImageHorizontalAlignment = HorizontalAlignment.Center;
		public HorizontalAlignment FolderBackgroundImageHorizontalAlignment
		{
			get => _FolderBackgroundImageHorizontalAlignment;
			private set => SetProperty(ref _FolderBackgroundImageHorizontalAlignment, value);
		}

		private ImageSource? _FolderThumbnailImageSource;
		public ImageSource? FolderThumbnailImageSource
		{
			get => _FolderThumbnailImageSource;
			private set => SetProperty(ref _FolderThumbnailImageSource, value);
		}

		private BitmapImage? _SearchIconBitmapImage;
		public BitmapImage? SearchIconBitmapImage
		{
			get => _SearchIconBitmapImage;
			private set => SetProperty(ref _SearchIconBitmapImage, value);
		}


		public bool ShowFilterHeader =>
			UserSettingsService.GeneralSettingsService.ShowFilterHeader &&
			WorkingDirectory != "Home" &&
			WorkingDirectory != "ReleaseNotes" &&
			WorkingDirectory != "Settings";

		private GitProperties _EnabledGitProperties;
		public GitProperties EnabledGitProperties
		{
			get => _EnabledGitProperties;
			set
			{
				if (SetProperty(ref _EnabledGitProperties, value) && value is not GitProperties.None)
				{
					foreach (var item in filesAndFolders)
					{
						if (item is IGitItem gitItem &&
							(!gitItem.StatusPropertiesInitialized && value is (GitProperties.All or GitProperties.Status)
							|| !gitItem.CommitPropertiesInitialized && value is (GitProperties.All or GitProperties.Commit)))
						{
							_ = LoadGitPropertiesAsync(gitItem);
						}
					}
				}
			}
		}

		public CollectionViewSource? viewSource;

		private FileSystemWatcher? watcher;

		private static BitmapImage? shieldIcon;

		private CancellationTokenSource addFilesCTS;
		// Cancelled when the folder is left, even after loading has finished
		private CancellationTokenSource folderSizesCTS = new();
		private static readonly TimeSpan SizeChangesFlushDelay = TimeSpan.FromMilliseconds(100);
		private readonly ConcurrentQueue<Services.SizeProvider.SizeChangedEventArgs> pendingSizeChanges = new();
		private int isSizeChangesFlushScheduled;
		private CancellationTokenSource semaphoreCTS;
		private CancellationTokenSource loadPropsCTS;
		private CancellationTokenSource watcherCTS;
		private Task<IntPtr>? watchHandleTask;
		private CancellationTokenSource? searchCTS;
		private CancellationTokenSource? updateTagGroupCTS;
		private CancellationTokenSource? filterDebounceCS;
		private CancellationTokenSource? networkAvailabilityCTS;
		private bool isDisposed;

		private DateTimeOffset? lastDateDisplayUpdate;
		private int dateFormatChanges;
		private int lastDateDisplayFormatChanges;

		public event EventHandler? FocusFilterHeader;

		public event EventHandler? DirectoryInfoUpdated;

		public event EventHandler? GitDirectoryUpdated;

		public event EventHandler<List<ListedItem>>? OnSelectionRequestedEvent;

		public string? WorkingDirectory { get; private set; }

		public string? GitDirectory { get; private set; }

		public bool IsValidGitDirectory { get; private set; }

		public List<IniSectionDataItem>? DesktopIni { get; private set; }

		private StorageFolderWithPath? currentStorageFolder;
		private StorageFolderWithPath? workingRoot;

		// Carries the enumeration's cloud sync result to the post-enum switch, avoiding a second query.
		private CloudDriveSyncStatus? enumeratedCloudSyncStatus;

		public delegate void WorkingDirectoryModifiedEventHandler(object? sender, WorkingDirectoryModifiedEventArgs e);

		public event WorkingDirectoryModifiedEventHandler? WorkingDirectoryModified;

		public delegate void PageTypeUpdatedEventHandler(object? sender, PageTypeUpdatedEventArgs e);

		public event PageTypeUpdatedEventHandler? PageTypeUpdated;

		public delegate void ItemLoadStatusChangedEventHandler(object? sender, ItemLoadStatusChangedEventArgs e);

		public event ItemLoadStatusChangedEventHandler? ItemLoadStatusChanged;

		public void InvokeFocusFilterHeader()
		{
			FocusFilterHeader?.Invoke(this, EventArgs.Empty);
		}

		public async Task SetWorkingDirectoryAsync(string? value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return;
			
			if (value != WorkingDirectory)
				FilesAndFoldersFilter = null;

			// These pages have no folder, so the info pane must not show the previous one when they are left
			var isPageWithoutFolder = value is "Home" or "ReleaseNotes" or "Settings";
			if (isPageWithoutFolder)
				CurrentFolder = null;

			var isLibrary = false;
			string? name = null;
			if (App.LibraryManager.TryGetLibrary(value, out var library))
			{
				isLibrary = true;
				name = library.Text;
			}

			WorkingDirectoryModified?.Invoke(this, new WorkingDirectoryModifiedEventArgs { Path = value, IsLibrary = isLibrary, Name = name });
			_ = ShellFolderColumns.GetAsync(value);

			if (isLibrary || !Path.IsPathRooted(value))
				workingRoot = currentStorageFolder = null;
			else if (!Path.IsPathRooted(WorkingDirectory) || Path.GetPathRoot(WorkingDirectory) != Path.GetPathRoot(value))
				workingRoot = await FilesystemTasks.WrapNullable(() => DriveHelpers.GetRootFromPathAsync(value));

			if (!isPageWithoutFolder)
				_ = Task.Run(() => jumpListService.AddFolderAsync(value));

			WorkingDirectory = value;

			string? pathRoot = null;
			if (!FtpHelpers.IsFtpPath(WorkingDirectory))
			{
				pathRoot = Path.GetPathRoot(WorkingDirectory);
			}

			var gitDirectory = await Task.Run(() => GitHelpers.GetGitRepositoryPath(value, pathRoot));
			if (isDisposed || WorkingDirectory != value)
				return;

			GitDirectory = gitDirectory;
			var headName = await GitHelpers.GetRepositoryHeadName(gitDirectory);
			if (isDisposed || WorkingDirectory != value)
				return;

			IsValidGitDirectory = !string.IsNullOrEmpty(headName);

			_ = UpdateFolderThumbnailImageSource();

			OnPropertyChanged(nameof(WorkingDirectory));
			OnPropertyChanged(nameof(ShowFilterHeader));
		}

		public async Task<FilesystemResult<BaseStorageFolder>> GetFolderFromPathAsync(string value, CancellationToken cancellationToken = default)
		{
			await getFileOrFolderSemaphore.WaitAsync(cancellationToken);
			try
			{
				return await FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFolderFromPathAsync(value, workingRoot, currentStorageFolder));
			}
			finally
			{
				getFileOrFolderSemaphore.Release();
			}
		}

		public async Task<FilesystemResult<BaseStorageFile>> GetFileFromPathAsync(string value, CancellationToken cancellationToken = default)
		{
			await getFileOrFolderSemaphore.WaitAsync(cancellationToken);
			try
			{
				return await FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFileFromPathAsync(value, workingRoot, currentStorageFolder));
			}
			finally
			{
				getFileOrFolderSemaphore.Release();
			}
		}

		public async Task<FilesystemResult<StorageFolderWithPath>> GetFolderWithPathFromPathAsync(string value, CancellationToken cancellationToken = default)
		{
			await getFileOrFolderSemaphore.WaitAsync(cancellationToken);
			try
			{
				return await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(value, workingRoot, currentStorageFolder));
			}
			finally
			{
				getFileOrFolderSemaphore.Release();
			}
		}

		public async Task<FilesystemResult<StorageFileWithPath>> GetFileWithPathFromPathAsync(string value, CancellationToken cancellationToken = default)
		{
			await getFileOrFolderSemaphore.WaitAsync(cancellationToken);
			try
			{
				return await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFileWithPathFromPathAsync(value, workingRoot, currentStorageFolder));
			}
			finally
			{
				getFileOrFolderSemaphore.Release();
			}
		}

		private EmptyTextType emptyTextType;
		public EmptyTextType EmptyTextType
		{
			get => emptyTextType;
			set => SetProperty(ref emptyTextType, value);
		}

		private bool isNetworkDiscoveryInfoBarOpen;
		public bool IsNetworkDiscoveryInfoBarOpen
		{
			get => isNetworkDiscoveryInfoBarOpen;
			set => SetProperty(ref isNetworkDiscoveryInfoBarOpen, value);
		}

		private bool isLocationUnavailable;
		public bool IsLocationUnavailable
		{
			get => isLocationUnavailable;
			set
			{
				if (SetProperty(ref isLocationUnavailable, value))
					UpdateEmptyTextType();
			}
		}

		private string? locationUnavailableGlyph;
		public string? LocationUnavailableGlyph
		{
			get => locationUnavailableGlyph;
			set => SetProperty(ref locationUnavailableGlyph, value);
		}

		private string? locationUnavailableTitle;
		public string? LocationUnavailableTitle
		{
			get => locationUnavailableTitle;
			set => SetProperty(ref locationUnavailableTitle, value);
		}

		private string? locationUnavailableMessage;
		public string? LocationUnavailableMessage
		{
			get => locationUnavailableMessage;
			set => SetProperty(ref locationUnavailableMessage, value);
		}

		private enum LocationUnavailableKind
		{
			AccessDenied,
			NotFound,
			DriveUnplugged,
			PasswordRequired,
		}

		private void ShowLocationUnavailable(LocationUnavailableKind kind, string? message = null)
		{
			(LocationUnavailableGlyph, LocationUnavailableTitle, LocationUnavailableMessage) = kind switch
			{
				LocationUnavailableKind.AccessDenied => ("\uE72E", Strings.AccessDenied.GetLocalizedResource(), Strings.AccessDeniedToFolder.GetLocalizedResource()),
				LocationUnavailableKind.NotFound => ("\uE838", Strings.FolderNotFoundDialogTitle.GetLocalizedResource(), Strings.FolderNotFoundDialogText.GetLocalizedResource()),
				LocationUnavailableKind.PasswordRequired => ("\uE8D7", Strings.PasswordRequired.GetLocalizedResource(), Strings.PasswordRequiredMessage.GetLocalizedResource()),
				_ => ("\uE7BA", Strings.DriveUnpluggedDialogTitle.GetLocalizedResource(), message ?? Strings.DriveUnpluggedDialogText.GetLocalizedResource()),
			};

			// The previous listing stays visible through navigation, so drop it before showing the indicator
			FilesAndFolders.Clear();
			FoldersCount = 0;
			TotalItemsCount = 0;
			IsLocationUnavailable = true;
		}

		private void ShowLocationInaccessibleOrMissing(string path)
		{
			// A folder pending deletion fails enumeration with ERROR_ACCESS_DENIED;
			// Directory.Exists is false for it but true for folders that deny listing
			if (Directory.Exists(path))
			{
				ShowLocationUnavailable(LocationUnavailableKind.AccessDenied);
			}
			else
			{
				ShowLocationUnavailable(LocationUnavailableKind.NotFound);
				WatchForLocationRestoration(path);
			}
		}

		private FileSystemWatcher? locationRestorationWatcher;

		private void WatchForLocationRestoration(string path)
		{
			StopWatchingForLocationRestoration();

			var trimmedPath = path.TrimEnd(Path.DirectorySeparatorChar);
			var parentPath = Path.GetDirectoryName(trimmedPath);
			var folderName = Path.GetFileName(trimmedPath);
			if (string.IsNullOrEmpty(parentPath) || string.IsNullOrEmpty(folderName) || !Directory.Exists(parentPath))
				return;

			try
			{
				var restorationWatcher = new FileSystemWatcher(parentPath, folderName)
				{
					NotifyFilter = NotifyFilters.DirectoryName
				};
				restorationWatcher.Created += LocationRestorationWatcher_Restored;
				restorationWatcher.Renamed += LocationRestorationWatcher_Restored;
				locationRestorationWatcher = restorationWatcher;
				restorationWatcher.EnableRaisingEvents = true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Parent folder was removed or is inaccessible
				StopWatchingForLocationRestoration();
				return;
			}

			// The folder may have been restored before the watcher was armed
			if (Directory.Exists(path))
				LocationRestorationWatcher_Restored(this, new FileSystemEventArgs(WatcherChangeTypes.Created, parentPath, folderName));
		}

		private void StopWatchingForLocationRestoration()
		{
			if (Interlocked.Exchange(ref locationRestorationWatcher, null) is FileSystemWatcher restorationWatcher)
				restorationWatcher.Dispose();
		}

		private async void LocationRestorationWatcher_Restored(object sender, FileSystemEventArgs e)
		{
			if (Interlocked.Exchange(ref locationRestorationWatcher, null) is not FileSystemWatcher restorationWatcher)
				return;

			restorationWatcher.Dispose();
			await dispatcherQueue.EnqueueOrInvokeAsync(() => RefreshItems(null));
		}

		private NetworkAvailability networkAvailability = NetworkAvailability.All;
		public NetworkAvailability NetworkAvailability
		{
			get => networkAvailability;
			private set
			{
				if (SetProperty(ref networkAvailability, value))
					OnPropertyChanged(nameof(NetworkDiscoveryInfoBarMessage));
			}
		}

		public string NetworkDiscoveryInfoBarMessage
		{
			get
			{
				return NetworkAvailability switch
				{
					NetworkAvailability.None => Strings.NetworkDiscoveryAndFileSharingTurnedOffInfoBarMessage.GetLocalizedResource(),
					NetworkAvailability.Discovery => Strings.FileSharingTurnedOffInfoBarMessage.GetLocalizedResource(),
					NetworkAvailability.Sharing => Strings.NetworkDiscoveryTurnedOffInfoBarMessage.GetLocalizedResource(),
					_ => string.Empty,
				};
			}
		}

		public async Task UpdateFolderThumbnailImageSource()
		{
			FolderThumbnailImageSource = await NavigationHelpers.GetIconForPathAsync(WorkingDirectory);
		}

		public async Task UpdateSortOptionStatusAsync()
		{
			OnPropertyChanged(nameof(IsSortedByName));
			OnPropertyChanged(nameof(IsSortedByDate));
			OnPropertyChanged(nameof(IsSortedByType));
			OnPropertyChanged(nameof(IsSortedBySize));
			OnPropertyChanged(nameof(IsSortedByPath));
			OnPropertyChanged(nameof(IsSortedByOriginalPath));
			OnPropertyChanged(nameof(IsSortedByDateDeleted));
			OnPropertyChanged(nameof(IsSortedByDateCreated));
			OnPropertyChanged(nameof(IsSortedBySyncStatus));
			OnPropertyChanged(nameof(IsSortedByFileTag));

			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		public async Task UpdateSortDirectionStatusAsync()
		{
			OnPropertyChanged(nameof(IsSortedAscending));
			OnPropertyChanged(nameof(IsSortedDescending));

			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		public async Task UpdateSortDirectoriesAlongsideFilesAsync()
		{
			OnPropertyChanged(nameof(AreDirectoriesSortedAlongsideFiles));

			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		public async Task UpdateSortFilesFirstAsync()
		{
			OnPropertyChanged(nameof(AreFilesSortedFirst));

			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		private void UpdateSortAndGroupOptions()
		{
			OnPropertyChanged(nameof(IsSortedByName));
			OnPropertyChanged(nameof(IsSortedByDate));
			OnPropertyChanged(nameof(IsSortedByType));
			OnPropertyChanged(nameof(IsSortedBySize));
			OnPropertyChanged(nameof(IsSortedByPath));
			OnPropertyChanged(nameof(IsSortedByOriginalPath));
			OnPropertyChanged(nameof(IsSortedByDateDeleted));
			OnPropertyChanged(nameof(IsSortedByDateCreated));
			OnPropertyChanged(nameof(IsSortedBySyncStatus));
			OnPropertyChanged(nameof(IsSortedByFileTag));
			OnPropertyChanged(nameof(IsSortedAscending));
			OnPropertyChanged(nameof(IsSortedDescending));
			OnPropertyChanged(nameof(AreDirectoriesSortedAlongsideFiles));
			OnPropertyChanged(nameof(AreFilesSortedFirst));
		}

		public bool IsSortedByName
		{
			get => folderSettings.DirectorySortOption == SortOption.Name;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.Name;
					OnPropertyChanged(nameof(IsSortedByName));
				}
			}
		}

		public bool IsSortedByPath
		{
			get => folderSettings.DirectorySortOption == SortOption.Path;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.Path;

					OnPropertyChanged(nameof(IsSortedByPath));
				}
			}
		}

		public bool IsSortedByOriginalPath
		{
			get => folderSettings.DirectorySortOption == SortOption.OriginalFolder;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.OriginalFolder;

					OnPropertyChanged(nameof(IsSortedByOriginalPath));
				}
			}
		}

		public bool IsSortedByDateDeleted
		{
			get => folderSettings.DirectorySortOption == SortOption.DateDeleted;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.DateDeleted;

					OnPropertyChanged(nameof(IsSortedByDateDeleted));
				}
			}
		}

		public bool IsSortedByDate
		{
			get => folderSettings.DirectorySortOption == SortOption.DateModified;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.DateModified;

					OnPropertyChanged(nameof(IsSortedByDate));
				}
			}
		}

		public bool IsSortedByDateCreated
		{
			get => folderSettings.DirectorySortOption == SortOption.DateCreated;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.DateCreated;

					OnPropertyChanged(nameof(IsSortedByDateCreated));
				}
			}
		}

		public bool IsSortedByType
		{
			get => folderSettings.DirectorySortOption == SortOption.FileType;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.FileType;

					OnPropertyChanged(nameof(IsSortedByType));
				}
			}
		}

		public bool IsSortedBySize
		{
			get => folderSettings.DirectorySortOption == SortOption.Size;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.Size;
					OnPropertyChanged(nameof(IsSortedBySize));
				}
			}
		}

		public bool IsSortedBySyncStatus
		{
			get => folderSettings.DirectorySortOption == SortOption.SyncStatus;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.SyncStatus;
					OnPropertyChanged(nameof(IsSortedBySyncStatus));
				}
			}
		}

		public bool IsSortedByFileTag
		{
			get => folderSettings.DirectorySortOption == SortOption.FileTag;
			set
			{
				if (value)
				{
					folderSettings.DirectorySortOption = SortOption.FileTag;
					OnPropertyChanged(nameof(IsSortedByFileTag));
				}
			}
		}

		public bool IsSortedAscending
		{
			get => folderSettings.DirectorySortDirection == SortDirection.Ascending;
			set
			{
				folderSettings.DirectorySortDirection = value ? SortDirection.Ascending : SortDirection.Descending;
				OnPropertyChanged(nameof(IsSortedAscending));
				OnPropertyChanged(nameof(IsSortedDescending));
			}
		}

		public bool IsSortedDescending
		{
			get => !IsSortedAscending;
			set
			{
				folderSettings.DirectorySortDirection = value ? SortDirection.Descending : SortDirection.Ascending;
				OnPropertyChanged(nameof(IsSortedAscending));
				OnPropertyChanged(nameof(IsSortedDescending));
			}
		}

		public bool AreDirectoriesSortedAlongsideFiles
		{
			get => folderSettings.SortDirectoriesAlongsideFiles;
			set
			{
				folderSettings.SortDirectoriesAlongsideFiles = value;
				OnPropertyChanged(nameof(AreDirectoriesSortedAlongsideFiles));
			}
		}

		public bool AreFilesSortedFirst
		{
			get => folderSettings.SortFilesFirst;
			set
			{
				folderSettings.SortFilesFirst = value;
				OnPropertyChanged(nameof(AreFilesSortedFirst));
			}
		}

		public bool HasNoWatcher { get; private set; }

		public ShellViewModel(LayoutPreferencesManager folderSettingsViewModel)
		{
			folderSettings = folderSettingsViewModel;
			filesAndFolders = [];
			FilesAndFolders = [];
			operationQueue = new ConcurrentQueue<(uint Action, string FileName)>();
			gitChangesQueue = new ConcurrentQueue<uint>();
			itemLoadQueue = new ConcurrentDictionary<string, bool>();
			thumbnailRetryDebounce = new ConcurrentDictionary<string, CancellationTokenSource>();
			addFilesCTS = new CancellationTokenSource();
			semaphoreCTS = new CancellationTokenSource();
			loadPropsCTS = new CancellationTokenSource();
			watcherCTS = new CancellationTokenSource();
			operationEvent = new AsyncManualResetEvent();
			gitChangedEvent = new AsyncManualResetEvent();
			enumFolderSemaphore = new SemaphoreSlim(1, 1);
			getFileOrFolderSemaphore = new SemaphoreSlim(50);
			bulkOperationSemaphore = new SemaphoreSlim(1, 1);
			loadThumbnailSemaphore = new SemaphoreSlim(8, 8);
			gitPropertiesSemaphore = new SemaphoreSlim(1, 1);
			dispatcherQueue = DispatcherQueue.GetForCurrentThread();

			UserSettingsService.OnSettingChangedEvent += UserSettingsService_OnSettingChangedEvent;
			fileTagsSettingsService.OnSettingImportedEvent += FileTagsSettingsService_OnSettingUpdated;
			fileTagsSettingsService.OnTagsUpdated += FileTagsSettingsService_OnSettingUpdated;
			folderSizeProvider.SizeChanged += FolderSizeProvider_SizeChanged;
			folderSettings.LayoutModeChangeRequested += LayoutModeChangeRequested;
			App.ServerChanged += App_ServerChanged;
			StorageTrashBinService.Watcher.ItemAdded += RecycleBinItemCreatedAsync;
			StorageTrashBinService.Watcher.ItemDeleted += RecycleBinItemDeletedAsync;
			StorageTrashBinService.Watcher.RefreshRequested += RecycleBinRefreshRequestedAsync;
		}

		private async void LayoutModeChangeRequested(object? sender, LayoutModeEventArgs e)
		{
			await dispatcherQueue.EnqueueOrInvokeAsync(CheckForBackgroundImage, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
		}

		private async void RecycleBinRefreshRequestedAsync(object? sender, FileSystemEventArgs e)
		{
			if (!Constants.UserEnvironmentPaths.RecycleBinPath.Equals(CurrentFolder?.ItemPath, StringComparison.OrdinalIgnoreCase))
				return;

			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				RefreshItems(null);
			});
		}

		private async void RecycleBinItemDeletedAsync(object? sender, FileSystemEventArgs e)
		{
			if (!Constants.UserEnvironmentPaths.RecycleBinPath.Equals(CurrentFolder?.ItemPath, StringComparison.OrdinalIgnoreCase))
				return;

			var removedItem = await RemoveFileOrFolderAsync(e.FullPath);

			if (removedItem is not null)
				await ApplyFilesAndFoldersChangesAsync();
		}

		private async void RecycleBinItemCreatedAsync(object? sender, FileSystemEventArgs e)
		{
			if (!Constants.UserEnvironmentPaths.RecycleBinPath.Equals(CurrentFolder?.ItemPath, StringComparison.OrdinalIgnoreCase))
				return;

			using var folderItem = SafetyExtensions.IgnoreExceptions(() => new ShellItem(ShellPath.GetRecycleBinParsingName(e.FullPath)));
			if (folderItem is null)
				return;

			var shellFileItem = ShellFolderExtensions.GetShellFileItem(folderItem);
			if (shellFileItem is null)
				throw new InvalidDataException("The recycle-bin item could not be converted to a shell item.");

			var newListedItem = await AddFileOrFolderFromShellFile(shellFileItem);
			if (newListedItem is null)
				return;

			await AddFileOrFolderAsync(newListedItem);
			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		private async void App_ServerChanged(object? sender, string name)
		{
			// Search results list folders from other parents
			if (isDisposed || !ServerChangeNames.TryGetFolderUpdatedPath(name, out var path) ||
				(!IsSearchResults && !IsShownFolder(Path.GetDirectoryName(path) ?? string.Empty)))
				return;

			// The folder watcher doesn't see changes inside subfolders, such as a new custom icon
			// Folders that aren't on screen load their icon when they're scrolled into view
			var item = filesAndFolders.ToList().FirstOrDefault(x => x.IsFolder && x.ItemPropertiesInitialized && string.Equals(x.ItemPath, path, StringComparison.OrdinalIgnoreCase));
			var cancellationToken = loadPropsCTS.Token;
			if (item is not null)
				await SafetyExtensions.IgnoreExceptions(() => Task.Run(() => LoadThumbnailAsync(item, cancellationToken)), App.Logger);
		}

		public async Task CalculateFolderSizeAsync(ListedItem item, CancellationToken cancellationToken = default)
		{
			item.IsCalculatingSize = true;
			var updateTask = Task.Run(() => folderSizeProvider.UpdateAsync(item.ItemPath!, cancellationToken, isUserRequested: true));

			try
			{
				if (await Task.WhenAny(updateTask, Task.Delay(300)) != updateTask)
					item.ShowCalculatingText = true;
				await updateTask;

				// The final size may still be waiting in the batch, so it is shown before the row stops calculating
				await ApplySizeChangesAsync();
			}
			finally
			{
				item.ShowCalculatingText = false;
				item.IsCalculatingSize = false;
			}
		}

		private void FolderSizeProvider_SizeChanged(object? sender, Services.SizeProvider.SizeChangedEventArgs e)
		{
			pendingSizeChanges.Enqueue(e);
			if (Interlocked.Exchange(ref isSizeChangesFlushScheduled, 1) is 0)
				_ = FlushSizeChangesAsync();
		}

		// Applies the size results that arrived in the last moment in one UI update instead of one per folder
		private async Task FlushSizeChangesAsync()
		{
			await Task.Delay(SizeChangesFlushDelay);
			Volatile.Write(ref isSizeChangesFlushScheduled, 0);
			await ApplySizeChangesAsync();
		}

		private async Task ApplySizeChangesAsync()
		{
			try
			{
				await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			try
			{
				var changes = new List<Services.SizeProvider.SizeChangedEventArgs>();
				while (pendingSizeChanges.TryDequeue(out var change))
					changes.Add(change);

				var paths = changes.Select(x => x.Path).ToHashSet();
				var matchingItems = new Dictionary<string, ListedItem>();
				foreach (var item in filesAndFolders.ToList())
					if (item.ItemPath is not null && paths.Contains(item.ItemPath))
						matchingItems.TryAdd(item.ItemPath, item);

				if (matchingItems.Count is 0)
					return;

				await dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					var isUpdated = false;
					foreach (var e in changes)
					{
						if (!matchingItems.TryGetValue(e.Path, out var matchingItem))
							continue;

						if (e.ValueState is SizeChangedValueState.None)
						{
							matchingItem.FileSizeBytes = 0;
							matchingItem.IsCalculatingSize = true;
							matchingItem.ShowCalculatingText = true;
							isUpdated = true;
						}
						else if (e.ValueState is SizeChangedValueState.Final || (long)e.NewSize > matchingItem.FileSizeBytes)
						{
							matchingItem.FileSizeBytes = (long)e.NewSize;
							matchingItem.FileSize = e.NewSize.ToSizeString();
							if (e.ValueState is SizeChangedValueState.Final)
							{
								matchingItem.ShowCalculatingText = false;
								matchingItem.IsCalculatingSize = false;
							}
							isUpdated = true;
						}
					}

					if (isUpdated)
						DirectoryInfoUpdated?.Invoke(this, EventArgs.Empty);
				},
				Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
			}
			finally
			{
				enumFolderSemaphore.Release();
			}
		}

		private async void FileTagsSettingsService_OnSettingUpdated(object? sender, EventArgs e)
		{
			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				if (WorkingDirectory != "Home" && WorkingDirectory != "ReleaseNotes" && WorkingDirectory != "Settings")
					RefreshItems(null);
			});
		}

		private async void UserSettingsService_OnSettingChangedEvent(object? sender, SettingChangedEventArgs e)
		{
			switch (e.SettingName)
			{
				case nameof(UserSettingsService.GeneralSettingsService.DateTimeFormat):
					// Labels formatted from now on use the new format, so the next date refresh checks every label
					Interlocked.Increment(ref dateFormatChanges);
					break;
				case nameof(UserSettingsService.FoldersSettingsService.ShowFileExtensions):
				case nameof(UserSettingsService.FoldersSettingsService.ShowThumbnails):
				case nameof(UserSettingsService.FoldersSettingsService.ShowHiddenItems):
				case nameof(UserSettingsService.FoldersSettingsService.ShowProtectedSystemFiles):
				case nameof(UserSettingsService.FoldersSettingsService.AreAlternateStreamsVisible):
				case nameof(UserSettingsService.FoldersSettingsService.ShowDotFiles):
				case nameof(UserSettingsService.FoldersSettingsService.CalculateFolderSizes):
				case nameof(UserSettingsService.FoldersSettingsService.SelectFilesOnHover):
				case nameof(UserSettingsService.FoldersSettingsService.ShowCheckboxesWhenSelectingItems):
				case nameof(UserSettingsService.FoldersSettingsService.SizeUnitFormat):
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						if (WorkingDirectory != "Home" && WorkingDirectory != "ReleaseNotes" && WorkingDirectory != "Settings")
							RefreshItems(null);
					});
					break;
				case nameof(UserSettingsService.LayoutSettingsService.DefaultSortOption):
				case nameof(UserSettingsService.LayoutSettingsService.DefaultGroupOption):
				case nameof(UserSettingsService.LayoutSettingsService.DefaultSortDirectoriesAlongsideFiles):
				case nameof(UserSettingsService.LayoutSettingsService.DefaultSortFilesFirst):
				case nameof(UserSettingsService.LayoutSettingsService.SyncFolderPreferencesAcrossDirectories):
				case nameof(UserSettingsService.LayoutSettingsService.DefaultGroupByDateUnit):
				case nameof(UserSettingsService.LayoutSettingsService.DefaultLayoutMode):
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						folderSettings.OnDefaultPreferencesChanged(WorkingDirectory, e.SettingName);
						UpdateSortAndGroupOptions();
					});
					await OrderFilesAndFoldersAsync();
					await ApplyFilesAndFoldersChangesAsync();
					break;
				case nameof(UserSettingsService.GeneralSettingsService.ShowFilterHeader):
					OnPropertyChanged(nameof(ShowFilterHeader));
					break;
			}
		}

		private bool IsLoadingCancelled { get; set; }

		public void CancelLoadAndClearFiles()
		{
			Debug.WriteLine("CancelLoadAndClearFiles");
			CloseWatcher();
			CancelNetworkAvailabilityUpdate();
			IsNetworkDiscoveryInfoBarOpen = false;
			folderSizesCTS.Cancel();
			folderSizesCTS = new CancellationTokenSource();
			if (IsLoadingItems)
			{
				IsLoadingCancelled = true;
				addFilesCTS.Cancel();
				addFilesCTS = new CancellationTokenSource();
			}
			CancelExtendedPropertiesLoading();
			foreach (var key in thumbnailRetryDebounce.Keys)
			{
				// Only the thread that removes an entry may cancel/dispose it, otherwise
				// a concurrent retry continuation could touch an already disposed source
				if (thumbnailRetryDebounce.TryRemove(key, out var cts))
				{
					cts.Cancel();
					cts.Dispose();
				}
			}
			if (filesAndFolders.Count >= 100)
				AppMemoryHelper.RequestTrim();
			filesAndFolders.Clear();
			FilesAndFolders.Clear();
			FoldersCount = 0;
			TotalItemsCount = 0;
			CancelSearch();
		}

		public void CancelExtendedPropertiesLoading()
		{
			if (isDisposed)
				return;

			loadPropsCTS.Cancel();
			loadPropsCTS = new CancellationTokenSource();

			// Release parked loads so they can observe the cancellation
			Interlocked.Exchange(ref scrollSettledTcs, null)?.TrySetResult();
		}

		private TaskCompletionSource? scrollSettledTcs;

		public bool IsScrollInFlight => scrollSettledTcs is not null;

		/// <summary>
		/// Parks extended-property loads while a scroll gesture is in flight and releases them when it settles.
		/// </summary>
		public void NotifyScrollStateChanged(bool isScrolling)
		{
			// The unsynchronized field update is only safe while all callers arrive on the UI dispatcher
			if (!dispatcherQueue.HasThreadAccess)
				throw new InvalidOperationException($"{nameof(NotifyScrollStateChanged)} must be called from the UI thread.");

			if (isScrolling)
				scrollSettledTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			else
				Interlocked.Exchange(ref scrollSettledTcs, null)?.TrySetResult();
		}

		public void CancelExtendedPropertiesLoadingForItem(ListedItem item)
		{
			itemLoadQueue.TryUpdate(item.GetRequiredPath(), true, false);
		}

		/// <summary>
		/// Drops an off-screen item's images so their memory can be reclaimed; they reload when the item is realized again.
		/// </summary>
		public void ReleaseExtendedProperties(ListedItem item)
		{
			item.ItemPropertiesInitialized = false;
			item.FileImage = null;
			item.IconOverlay = null;
			item.ShieldIcon = null;
		}

		private bool _isSearchResults;
		public bool IsSearchResults
		{
			get => _isSearchResults;
			set
			{
				if (SetProperty(ref _isSearchResults, value))
				{
					if (!value)
						SearchHeaderTitle = string.Empty;
				}
			}
		}

		private string? _searchHeaderTitle;
		public string? SearchHeaderTitle
		{
			get => _searchHeaderTitle;
			set => SetProperty(ref _searchHeaderTitle, value);
		}

		public void UpdateEmptyTextType()
		{
			var isFolderEmpty = FilesAndFolders.Count == 0 && !IsLocationUnavailable;

			EmptyTextType = isFolderEmpty ? (IsSearchResults ? EmptyTextType.NoSearchResultsFound : EmptyTextType.FolderEmpty) : EmptyTextType.None;
		}

		public void UpdateNetworkAvailabilityInfoBar()
		{
			var workingDirectory = WorkingDirectory;
			if (!IsSearchResults && IsNetworkFolder(workingDirectory))
				QueueNetworkAvailabilityUpdate(workingDirectory);
			else
			{
				CancelNetworkAvailabilityUpdate();
				IsNetworkDiscoveryInfoBarOpen = false;
			}
		}

		private void QueueNetworkAvailabilityUpdate(string workingDirectory)
		{
			CancelNetworkAvailabilityUpdate();

			networkAvailabilityCTS = new CancellationTokenSource();
			IsNetworkDiscoveryInfoBarOpen = false;

			_ = UpdateNetworkAvailabilityInfoBarAsync(workingDirectory, networkAvailabilityCTS.Token);
		}

		private void CancelNetworkAvailabilityUpdate()
		{
			networkAvailabilityCTS?.Cancel();
			networkAvailabilityCTS?.Dispose();
			networkAvailabilityCTS = null;
		}

		private async Task UpdateNetworkAvailabilityInfoBarAsync(string workingDirectory, CancellationToken cancellationToken)
		{
			var availability = await NetworkService.GetNetworkAvailabilityAsync();
			if (cancellationToken.IsCancellationRequested)
				return;

			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				if (cancellationToken.IsCancellationRequested ||
					IsSearchResults ||
					!string.Equals(WorkingDirectory, workingDirectory, StringComparison.OrdinalIgnoreCase))
				{
					return;
				}

				if (availability is null or NetworkAvailability.All)
				{
					IsNetworkDiscoveryInfoBarOpen = false;
					return;
				}

				NetworkAvailability = availability.Value;
				IsNetworkDiscoveryInfoBarOpen = true;
			});
		}

		private static bool IsNetworkFolder([NotNullWhen(true)] string? path)
		{
			return string.Equals(path, Constants.UserEnvironmentPaths.NetworkFolderPath, StringComparison.OrdinalIgnoreCase);
		}

		private string? _filesAndFoldersFilter;
		public string? FilesAndFoldersFilter
		{
			get => _filesAndFoldersFilter;
			set
			{
				if (SetProperty(ref _filesAndFoldersFilter, value))
				{
					FilesAndFolderFilterUpdated();
				}
			}
		}

		private void FilesAndFolderFilterUpdated()
		{
			if (filterDebounceCS is not null)
			{
				filterDebounceCS.Cancel();
				filterDebounceCS.Dispose();
			}

			filterDebounceCS = new CancellationTokenSource();
			var token = filterDebounceCS.Token;

			// filterDebounceCS is disposed on the next update, so the continuation must not register on its token.
			_ = Task.Delay(250, token)
				.ContinueWith(_ => ApplyFilesAndFoldersChangesAsync(), CancellationToken.None,
					TaskContinuationOptions.OnlyOnRanToCompletion,
					TaskScheduler.Default)
				.Unwrap();
		}


		private static bool MatchesFilter(ListedItem item, string? filter)
			=> string.IsNullOrEmpty(filter) || item.Name?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

		// Apply changes immediately after manipulating on filesAndFolders completed
		public async Task ApplyFilesAndFoldersChangesAsync()
		{
			try
			{
				// CollectionChanged will cause UI update, which may cause significant performance degradation,
				// so suppress CollectionChanged event here while loading items heavily.

				// Note that both DataGrid and GridView don't support multi-items changes notification, so here
				// we have to call BeginBulkOperation to suppress CollectionChanged and call EndBulkOperation
				// in the end to fire a CollectionChanged event with NotifyCollectionChangedAction.Reset
				await bulkOperationSemaphore.WaitAsync(addFilesCTS.Token);

				var filter = FilesAndFoldersFilter;
				var isSemaphoreReleased = false;
				try
				{
					// Snapshot under the semaphore so a late apply reflects the current list, not a stale pre-lock copy;
					// concurrent watcher removals (e.g. emptying the Recycle Bin) otherwise leave the last item painted.
					var filesAndFoldersLocal = filesAndFolders?.ToList() ?? new List<ListedItem>();

					var displayedFilesAndFolders = string.IsNullOrEmpty(filter)
						? filesAndFoldersLocal
						: await Task.Run(() => filesAndFoldersLocal.Where(x => MatchesFilter(x, filter)).ToList(), addFilesCTS.Token);

					var displayedFoldersCount = displayedFilesAndFolders.Count(x => x.PrimaryItemAttribute == StorageItemTypes.Folder && !x.IsArchive);
					var totalItemsCount = filesAndFoldersLocal.Count(x => !x.IsAlternateStream);

					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						try
						{
							if (addFilesCTS.IsCancellationRequested || FilesAndFoldersFilter != filter)
								return;

							pendingSearchResults.Clear();

							FoldersCount = displayedFoldersCount;
							TotalItemsCount = totalItemsCount;

							if (folderSettings.DirectoryGroupOption != GroupOption.None || !TryApplyAddedAndRemovedItems(displayedFilesAndFolders))
							{
								FilesAndFolders.BeginBulkOperation();
								try
								{
									FilesAndFolders.Clear();
									FilesAndFolders.AddRange(displayedFilesAndFolders);

									if (folderSettings.DirectoryGroupOption != GroupOption.None)
										OrderGroups();
								}
								finally
								{
									// Trigger CollectionChanged with NotifyCollectionChangedAction.Reset
									// once loading is completed so that UI can be updated
									FilesAndFolders.EndBulkOperation();
								}
							}

							UpdateEmptyTextType();
							UpdateNetworkAvailabilityInfoBar();
							DirectoryInfoUpdated?.Invoke(this, EventArgs.Empty);
						}
						finally
						{
							isSemaphoreReleased = true;
							bulkOperationSemaphore.Release();
						}
					});

					// The semaphore will be released in UI thread
					isSemaphoreReleased = true;
				}
				finally
				{
					if (!isSemaphoreReleased)
						bulkOperationSemaphore.Release();
				}
			}
			catch (Exception ex)
			{
				// A newer load cancelled this one or disposed its token source, which is not worth reporting
				if (ex is not (OperationCanceledException or ObjectDisposedException))
					App.Logger.LogWarning(ex, ex.Message);
			}
		}

		// Applies a few added and removed items one by one when the other items keep their order, so the list isn't reset
		private bool TryApplyAddedAndRemovedItems(List<ListedItem> items)
		{
			const int MaxChanges = 32;

			var currentItems = FilesAndFolders.ToList();
			if (currentItems.Count == 0 || Math.Abs(items.Count - currentItems.Count) > MaxChanges)
				return false;

			var newItems = items.ToHashSet();
			var oldItems = currentItems.ToHashSet();
			var removedItems = currentItems.Where(x => !newItems.Contains(x)).ToList();
			var changesCount = removedItems.Count + items.Count(x => !oldItems.Contains(x));

			if (changesCount is 0 or > MaxChanges || newItems.Count != items.Count || oldItems.Count != currentItems.Count ||
				!currentItems.Where(newItems.Contains).SequenceEqual(items.Where(oldItems.Contains)))
				return false;

			foreach (var item in removedItems)
				FilesAndFolders.Remove(item);

			for (var i = 0; i < items.Count; i++)
			{
				if (!oldItems.Contains(items[i]))
					FilesAndFolders.Insert(i, items[i]);
			}

			return true;
		}

		private Task RequestSelectionAsync(List<ListedItem> itemsToSelect)
		{
			// Don't notify if shell page is not the active pane (eg. Dual Pane)
			// https://github.com/files-community/Files/issues/17427
			var activeShellViewModel = ContentPageContext.ShellPage?.ShellViewModel
				?? throw new InvalidOperationException("The active shell page is not available.");
			if (WorkingDirectory != activeShellViewModel.WorkingDirectory)
				return Task.CompletedTask;

			// Don't notify if there weren't listed items
			if (itemsToSelect is null || itemsToSelect.IsEmpty())
				return Task.CompletedTask;

			return dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				OnSelectionRequestedEvent?.Invoke(this, itemsToSelect);
			});
		}

		private async Task OrderFilesAndFoldersAsync()
		{
			void OrderEntries()
			{
				if (filesAndFolders.Count == 0)
					return;

				filesAndFolders = new ConcurrentCollection<ListedItem>(SortingHelper.OrderFileList(filesAndFolders.ToList(), folderSettings.DirectorySortOption, folderSettings.DirectorySortDirection,
					folderSettings.SortDirectoriesAlongsideFiles, folderSettings.SortFilesFirst, folderSettings.DirectorySortPropertyId));
			}

			await LoadColumnValuesAsync(
				folderSettings.DirectoryGroupOption == GroupOption.Property ? folderSettings.DirectoryGroupPropertyId : null,
				folderSettings.DirectorySortOption == SortOption.Property ? folderSettings.DirectorySortPropertyId : null);

			if (folderSettings.DirectorySortOption == SortOption.FileTag)
				await LoadFileTagsAsync();

			if (dispatcherQueue.HasThreadAccess)
			{
				await Task.Run(OrderEntries);
				return;
			}

			OrderEntries();
		}

		// Tags are otherwise only read for the rows that were shown
		private async Task LoadFileTagsAsync()
		{
			var items = filesAndFolders.Where(x => x.FileTags is null).ToList();
			if (items.Count == 0)
				return;

			var tags = await Task.Run(() => items.Select(x => FileTagsHelper.ReadFileTag(x.GetRequiredPath())).ToList());
			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				for (var i = 0; i < items.Count; i++)
					items[i].FileTags ??= tags[i];
			});
		}

		private async Task LoadColumnValuesAsync(params string?[] columnIds)
		{
			var propertyIds = columnIds.Where(ColumnValueHelper.IsShellPropertyColumn).Distinct().Cast<string>().ToArray();
			var gitProperties = columnIds.Where(ColumnValueHelper.IsGitColumn)
				.Aggregate(GitProperties.None, (properties, id) => properties | (id == DetailsLayoutColumnIds.GitStatus ? GitProperties.Status : GitProperties.Commit));
			if (isDisposed || (propertyIds.Length == 0 && gitProperties is GitProperties.None))
				return;

			CancellationToken token;
			try
			{
				token = loadPropsCTS.Token;
			}
			catch (ObjectDisposedException)
			{
				return;
			}

			var items = filesAndFolders.ToList();
			await Task.WhenAll(
				ShellPropertyValueLoader.LoadAsync(items, propertyIds, token),
				LoadGitPropertiesAsync(items.OfType<IGitItem>().ToArray(), gitProperties, token));
		}

		private void OrderGroups(CancellationToken token = default)
		{
			var gps = FilesAndFolders.GroupedCollection?.Where(x => !x.IsSorted);
			if (gps is null)
				return;

			foreach (var gp in gps)
			{
				if (token.IsCancellationRequested)
					return;

				gp.Order(list => SortingHelper.OrderFileList(list, folderSettings.DirectorySortOption, folderSettings.DirectorySortDirection,
					folderSettings.SortDirectoriesAlongsideFiles, folderSettings.SortFilesFirst, folderSettings.DirectorySortPropertyId));
			}

			if (FilesAndFolders.GroupedCollection is null || FilesAndFolders.GroupedCollection.IsSorted)
				return;

			if (folderSettings.DirectoryGroupDirection == SortDirection.Ascending)
			{
				if (folderSettings.DirectoryGroupOption == GroupOption.Size)
					// Always show file sections below folders
					FilesAndFolders.GroupedCollection.Order(x => x.OrderBy(y => y.First().PrimaryItemAttribute != StorageItemTypes.Folder || y.First().IsArchive)
						.ThenBy(y => y.Model.SortIndexOverride).ThenBy(y => y.Model.Text));
				else
					FilesAndFolders.GroupedCollection.Order(x => x.OrderBy(y => y.Model.SortIndexOverride == GroupingHelper.EmptyPropertyGroupIndex).ThenBy(y => y.Model.SortIndexOverride).ThenBy(y => y.Model.Text));
			}
			else
			{
				if (folderSettings.DirectoryGroupOption == GroupOption.Size)
					// Always show file sections below folders
					FilesAndFolders.GroupedCollection.Order(x => x.OrderBy(y => y.First().PrimaryItemAttribute != StorageItemTypes.Folder || y.First().IsArchive)
						.ThenByDescending(y => y.Model.SortIndexOverride).ThenByDescending(y => y.Model.Text));
				else
					FilesAndFolders.GroupedCollection.Order(x => x.OrderBy(y => y.Model.SortIndexOverride == GroupingHelper.EmptyPropertyGroupIndex).ThenByDescending(y => y.Model.SortIndexOverride).ThenByDescending(y => y.Model.Text));
			}

			FilesAndFolders.GroupedCollection.IsSorted = true;
		}

		public async Task GroupOptionsUpdatedAsync(CancellationToken token)
		{
			try
			{
				// Conflicts will occur if re-grouping is run while items are still being enumerated,
				// so wait for enumeration to complete first
				await enumFolderSemaphore.WaitAsync(token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			try
			{
				if (folderSettings.DirectoryGroupOption == GroupOption.Property)
					await LoadColumnValuesAsync(folderSettings.DirectoryGroupPropertyId);

				await bulkOperationSemaphore.WaitAsync(token);

				var isSemaphoreReleased = false;
				try
				{
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						try
						{
							if (token.IsCancellationRequested)
								return;

							FilesAndFolders.BeginBulkOperation();
							try
							{
								UpdateGroupOptions();

								if (FilesAndFolders.IsGrouped)
								{
									FilesAndFolders.ResetGroups(token);
									if (!token.IsCancellationRequested)
										OrderGroups();
								}
							}
							finally
							{
								FilesAndFolders.EndBulkOperation();
							}
						}
						finally
						{
							isSemaphoreReleased = true;
							bulkOperationSemaphore.Release();
						}
					});

					// The semaphore will be released in UI thread
					isSemaphoreReleased = true;
				}
				finally
				{
					if (!isSemaphoreReleased)
						bulkOperationSemaphore.Release();
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, ex.Message);
			}
			finally
			{
				enumFolderSemaphore.Release();
			}
		}

		public Task ReloadItemGroupHeaderImagesAsync()
		{
			// This is needed to update the group icons for file type groups
			if (folderSettings.DirectoryGroupOption != GroupOption.FileType || FilesAndFolders.GroupedCollection is null)
				return Task.CompletedTask;

			return Task.Run(async () =>
			{
				foreach (var gp in FilesAndFolders.GroupedCollection.ToList())
				{
					var item = gp.FirstOrDefault()
						?? throw new InvalidOperationException("A file-type group does not contain an item.");

					var img = await GetItemTypeGroupIcon(item);
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						gp.Model.ImageSource = img;
					}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
				}
			});
		}

		public void UpdateGroupOptions()
		{
			FilesAndFolders.ItemGroupKeySelector = GroupingHelper.GetItemGroupKeySelector(folderSettings.DirectoryGroupOption, folderSettings.DirectoryGroupByDateUnit, folderSettings.DirectoryGroupPropertyId);
			var groupInfoSelector = GroupingHelper.GetGroupInfoSelector(folderSettings.DirectoryGroupOption, folderSettings.DirectoryGroupByDateUnit, folderSettings.DirectoryGroupPropertyId);
			FilesAndFolders.GetGroupHeaderInfo = groupInfoSelector.Item1;
			FilesAndFolders.GetExtendedGroupHeaderInfo = groupInfoSelector.Item2;
		}

		/// <summary>
		/// How far the item load of the current folder or search has gone.
		/// </summary>
		public ItemLoadState LoadState { get; private set; }

		// Identifies the latest folder load or search, so one that was replaced doesn't mark the next one as completed
		private int itemLoadId;

		/// <summary>
		/// Whether the items are being enumerated.
		/// </summary>
		public bool IsLoadingItems
			=> LoadState is ItemLoadState.Enumerating;

		private int displayNameReorderRequested;
		private int displayNameReorderRunning;

		private async Task ReorderAfterDisplayNameChangeAsync()
		{
			Volatile.Write(ref displayNameReorderRequested, 1);

			while (Interlocked.CompareExchange(ref displayNameReorderRunning, 1, 0) == 0)
			{
				try
				{
					while (Interlocked.Exchange(ref displayNameReorderRequested, 0) == 1)
					{
						if (folderSettings.DirectorySortOption != SortOption.Name || IsLoadingItems)
							continue;

						try
						{
							await OrderFilesAndFoldersAsync();
							await ApplyFilesAndFoldersChangesAsync();
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							// Requests from other rows were coalesced into this run, so a failure must not end it or fail this row's load
							App.Logger.LogWarning(ex, ex.Message);
						}
					}
				}
				finally
				{
					Volatile.Write(ref displayNameReorderRunning, 0);
				}

				if (Volatile.Read(ref displayNameReorderRequested) == 0)
					return;
			}
		}

		private async Task<BitmapImage?> GetShieldIcon()
		{
			shieldIcon ??= await UIHelpers.GetShieldIconResource();

			return shieldIcon;
		}

		/// <summary>
		/// Paints an item's first image at realization: the system-cached thumbnail when one exists, otherwise the preloaded icon.
		/// </summary>
		public async Task ApplyCachedThumbnailOrPreloadedIconAsync(ListedItem item)
		{
			if (!item.IsFolder
				&& FileExtensionHelpers.IsImageFile(item.FileExtension)
				&& UserSettingsService.FoldersSettingsService.ShowThumbnails)
			{
				var thumbnailSize = LayoutSizeKindHelper.GetIconSize(folderSettings.LayoutMode);
				if (thumbnailSize >= 48)
				{
					var cached = await FileThumbnailHelper.GetIconAsync(
						item.ItemPath,
						thumbnailSize,
						false,
						IconOptions.ReturnThumbnailOnly | IconOptions.ReturnOnlyIfCached);

					if (cached is not null && item.FileImage is null)
					{
						await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
						{
							var image = await cached.ToBitmapAsync();
							if (image is not null && item.FileImage is null)
								item.FileImage = image;
						});

						return;
					}
				}
			}

			if (item.PreloadedIconData is not null && item.FileImage is null)
			{
				// Fetched at the current layout's size and scale so the placeholder is pixel-identical to the final icon
				var iconSize = GetPreloadIconSize();
				await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
				{
					if (item.FileImage is not null)
						return;

					var image = await iconCacheService.GetIconImageAsync(item.ItemPath, item.FileExtension, item.IsFolder, iconSize);
					if (image is not null && item.FileImage is null)
						item.FileImage = image;
				});
			}
		}

		private uint GetPreloadIconSize()
			=> LayoutSizeKindHelper.GetIconSize(folderSettings.LayoutMode);

		private async Task LoadThumbnailAsync(ListedItem item, CancellationToken cancellationToken, bool scheduleTimerRetry = true)
		{
			var loadNonCachedThumbnail = false;
			var thumbnailSize = LayoutSizeKindHelper.GetIconSize(folderSettings.LayoutMode);
			var returnIconOnly = UserSettingsService.FoldersSettingsService.ShowThumbnails == false || thumbnailSize < 48;

			byte[]? result = null;

			// Non-cached thumbnails take longer to generate
			if (item.IsFolder || !FileExtensionHelpers.IsExecutableFile(item.FileExtension))
			{
				if (!returnIconOnly)
				{
					// Get cached thumbnail
					result = await FileThumbnailHelper.GetIconAsync(
							item.ItemPath,
							thumbnailSize,
							item.IsFolder,
							IconOptions.ReturnThumbnailOnly | IconOptions.ReturnOnlyIfCached);

					cancellationToken.ThrowIfCancellationRequested();

					// A full-size cached image thumbnail is what the non-cached request returns; other types, such as videos, can be cached at lower quality
					loadNonCachedThumbnail = result is null || !FileExtensionHelpers.IsImageFile(item.FileExtension) || !FileThumbnailHelper.IsFullSize(result, thumbnailSize);
				}

				// Skip the per-item icon fetch when the preloaded per-extension icon cannot differ from the final icon
				var preloadedIconIsFinal = item.PreloadedIconData is not null && !item.IsFolder &&
					(loadNonCachedThumbnail && FileExtensionHelpers.IsImageFile(item.FileExtension) ||
					returnIconOnly && !item.IsShortcut && !HasPerFileIcon(item.FileExtension));

				if (result is null && !preloadedIconIsFinal)
				{
					// Get icon
					result = await FileThumbnailHelper.GetIconAsync(
							item.ItemPath,
							thumbnailSize,
							item.IsFolder,
							IconOptions.ReturnIconOnly);

					cancellationToken.ThrowIfCancellationRequested();
				}
				else if (result is null)
				{
					// The final icon is the shared per-extension icon; apply it so an image from a previous layout size doesn't linger
					await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
					{
						var image = await iconCacheService.GetIconImageAsync(item.ItemPath, item.FileExtension, item.IsFolder, thumbnailSize);
						if (image is not null)
							item.FileImage = image;
					}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

					cancellationToken.ThrowIfCancellationRequested();
				}
			}
			else
			{
				// Get icon or thumbnail
				result = await FileThumbnailHelper.GetIconAsync(
						item.ItemPath,
						thumbnailSize,
						item.IsFolder,
						(returnIconOnly ? IconOptions.ReturnIconOnly : IconOptions.None));

				cancellationToken.ThrowIfCancellationRequested();
			}

			// Get icon overlay
			var iconOverlay = await FileThumbnailHelper.GetIconOverlayAsync(item.ItemPath, thumbnailSize, true);

			cancellationToken.ThrowIfCancellationRequested();

			if (result is not null || iconOverlay is not null)
			{
				await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
				{
					if (result is not null)
					{
						var image = await result.ToBitmapAsync();
						if (image is not null)
							item.FileImage = image;
					}

					if (iconOverlay is not null)
					{
						item.IconOverlay = await iconOverlay.ToBitmapAsync();
						item.ShieldIcon = await GetShieldIcon();
					}
				}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

				cancellationToken.ThrowIfCancellationRequested();
			}

			if (loadNonCachedThumbnail)
			{
				// Get non-cached thumbnail asynchronously
				_ = Task.Run(async () =>
				{
					await loadThumbnailSemaphore.WaitAsync(cancellationToken);
					try
					{
						result = await FileThumbnailHelper.GetIconAsync(
								item.ItemPath,
								thumbnailSize,
								item.IsFolder,
								IconOptions.ReturnThumbnailOnly);
					}
					finally
					{
						loadThumbnailSemaphore.Release();
					}

					cancellationToken.ThrowIfCancellationRequested();

					if (result is null)
					{
						item.NeedsDelayedThumbnailLoad = true;

						// Some writers never emit a FILE_ACTION_MODIFIED event after finalizing the file, so the normal event-driven retry never fires.
						// Schedule a 2s timer as a fallback; the FILE_ACTION_MODIFIED handler cancels it if the event arrives first.
						if (scheduleTimerRetry)
						{
							var retryCts = new CancellationTokenSource();
							// Capture the token before publishing the source to the debounce map,
							// as another thread may remove and dispose it at any point afterwards
							var retryToken = retryCts.Token;
							if (thumbnailRetryDebounce.TryAdd(item.GetRequiredPath(), retryCts))
							{
								App.Logger.LogWarning("Thumbnail load failed [{Id}] '{Extension}'; scheduling 2s timer retry.", item.GetRequiredPath().GetHashCode(), Path.GetExtension(item.ItemPath));

								_ = Task.Delay(2000, retryToken)
									.ContinueWith(_ =>
									{
										// Skip if another thread already took ownership of the entry
										if (!thumbnailRetryDebounce.TryRemove(new KeyValuePair<string, CancellationTokenSource>(item.GetRequiredPath(), retryCts)))
											return Task.CompletedTask;

										retryCts.Dispose();

										App.Logger.LogInformation("Timer-based thumbnail retry firing [{Id}] '{Extension}'.", item.GetRequiredPath().GetHashCode(), Path.GetExtension(item.ItemPath));

										item.NeedsDelayedThumbnailLoad = false;
										return LoadThumbnailAsync(item, retryToken, scheduleTimerRetry: false);
									}, retryToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
									.Unwrap();
							}
							else
							{
								App.Logger.LogWarning("Thumbnail load failed [{Id}] '{Extension}'; mod-retry already pending, skipping timer.", item.GetRequiredPath().GetHashCode(), Path.GetExtension(item.ItemPath));
								retryCts.Dispose();
							}
						}
						else
						{
							App.Logger.LogWarning("Thumbnail load failed [{Id}] '{Extension}' on timer retry; awaiting next FILE_ACTION_MODIFIED.", item.GetRequiredPath().GetHashCode(), Path.GetExtension(item.ItemPath));
						}
					}
					else
					{
						await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
						{
							// Assign FileImage property
							var image = await result.ToBitmapAsync();
							if (image is not null)
								item.FileImage = image;
						}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal);
					}
				}, cancellationToken);
			}
		}

		private static bool HasPerFileIcon(string? extension)
			=> extension is not null && _perFileIconExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

		// Types whose icon is embedded in the file itself rather than shared by the extension
		private static readonly string[] _perFileIconExtensions = [".ico", ".cur", ".ani", ".scr", ".msc", ".appref-ms", ".lnk", ".url"];

		private static void SetFileTag(ListedItem item)
		{
			var dbInstance = FileTagsHelper.GetDbInstance();
			dbInstance.SetTags(item.GetRequiredPath(), item.FileFRN, item.FileTags ?? []);
		}

		// Sets the properties a file's tooltip and Cards row show; a share's row keeps the ones an on-demand load found
		private static void SetExtendedFileProperties(ListedItem item, IDictionary<string, object>? properties, bool keepLoaded = false)
		{
			if (!keepLoaded)
			{
				item.ImageDimensions = properties?["System.Image.Dimensions"]?.ToString() ?? string.Empty;
				item.FileVersion = properties?["System.FileVersion"]?.ToString() ?? string.Empty;
				item.MediaDuration = ulong.TryParse(properties?["System.Media.Duration"]?.ToString(), out ulong duration)
					? TimeSpan.FromTicks((long)duration).ToString(@"hh\:mm\:ss")
					: string.Empty;
			}

			switch (true)
			{
				case var _ when !string.IsNullOrEmpty(item.ImageDimensions):
					item.ContextualProperty = $"{Strings.PropertyDimensions.GetLocalizedResource()}: {item.ImageDimensions}";
					break;
				case var _ when !string.IsNullOrEmpty(item.MediaDuration):
					item.ContextualProperty = $"{Strings.PropertyDuration.GetLocalizedResource()}: {item.MediaDuration}";
					break;
				case var _ when !string.IsNullOrEmpty(item.FileVersion):
					item.ContextualProperty = $"{Strings.PropertyVersion.GetLocalizedResource()}: {item.FileVersion}";
					break;
				default:
					item.ContextualProperty = $"{Strings.Modified.GetLocalizedResource()}: {item.ItemDateModified}";
					break;
			}
		}

		// A null ImageDimensions marks a file whose properties are still to load
		public static bool NeedsExtendedFileProperties(ListedItem item)
			=> item.ImageDimensions is null && item.PrimaryItemAttribute is StorageItemTypes.File && !item.IsShortcut;

		// Loads a share file's extended properties when Cards or its tooltip shows them, as its row skips the storage file they need.
		// Returns whether it stored them.
		public async Task<bool> LoadExtendedFilePropertiesAsync(ListedItem item, CancellationToken? rowToken = null)
		{
			try
			{
				// Taken before the first await, so a navigation meanwhile discards this load
				var token = rowToken ?? loadPropsCTS.Token;
				var path = item.GetRequiredPath();
				if (!NeedsExtendedFileProperties(item) || !await DriveHelpers.IsNetworkStorageItemAsync(path))
					return false;

				// One load runs per file, and a cancelled one gives way to its replacement
				if (!pendingExtendedPropertiesLoads.TryAdd(item, token) &&
					!(pendingExtendedPropertiesLoads.TryGetValue(item, out var pendingToken) && pendingToken.IsCancellationRequested &&
					pendingExtendedPropertiesLoads.TryUpdate(item, token, pendingToken)))
					return false;

				try
				{
					var properties = await Task.Run(async () =>
						(await GetFileFromPathAsync(path, token)).Result is { } file ? (await GetExtraProperties(file))?.Result : null);

					// A read that finds no properties stores empty values, so later hovers don't repeat its server opens;
					// a rename, rotation or navigation meanwhile discards it
					var stored = false;
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						if (token.IsCancellationRequested || item.GetRequiredPath() != path)
							return;

						SetExtendedFileProperties(item, properties);
						stored = true;
					}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
					return stored;
				}
				finally
				{
					pendingExtendedPropertiesLoads.TryRemove(new KeyValuePair<ListedItem, CancellationToken>(item, token));
				}
			}
			catch (OperationCanceledException)
			{
				// Navigation or a reload cancelled the deferred load
			}
			catch (Exception)
			{
				// Extended properties are best-effort; ignore failures reading them over the wire
			}

			return false;
		}

		// This works for recycle bin as well as GetFileFromPathAsync/GetFolderFromPathAsync work
		// for file inside the recycle bin (but not on the recycle bin folder itself)
		public async Task LoadExtendedItemPropertiesAsync(ListedItem item)
		{
			if (item is null)
				return;

			if (isDisposed)
				return;

			itemLoadQueue[item.GetRequiredPath()] = false;

			var token = loadPropsCTS.Token;

			try
			{
				token.ThrowIfCancellationRequested();

				// Defer while a scroll gesture is in flight; flung-past items are canceled by their container's recycle before this resumes
				var settledTask = scrollSettledTcs?.Task;
				if (settledTask is not null)
				{
					await settledTask.WaitAsync(token);
					token.ThrowIfCancellationRequested();
				}

				if (itemLoadQueue.TryGetValue(item.GetRequiredPath(), out var canceled) && canceled)
					return;

				item.ItemPropertiesInitialized = true;
				var wasSyncStatusLoaded = false;
				var loadGroupHeaderInfo = false;
				ImageSource? groupImage = null;
				GroupedCollection<ListedItem>? gp = null;

				try
				{
					var isFileTypeGroupMode = folderSettings.DirectoryGroupOption == GroupOption.FileType;
					BaseStorageFile? matchingStorageFile = null;
					if (item.Key is not null && FilesAndFolders.IsGrouped && FilesAndFolders.GetExtendedGroupHeaderInfo is not null)
					{
						gp = FilesAndFolders.GroupedCollection?.Find(x => x.Model.Key == item.Key);
						loadGroupHeaderInfo = gp is not null && !gp.Model.Initialized && gp.GetExtendedGroupHeaderInfo is not null;
					}

					token.ThrowIfCancellationRequested();
					await Task.Run(() => LoadThumbnailAsync(item, token));

					var isItemNetwork = await DriveHelpers.IsNetworkStorageItemAsync(item.GetRequiredPath());

					token.ThrowIfCancellationRequested();
					if (item.IsLibrary || item.PrimaryItemAttribute == StorageItemTypes.File || item.IsArchive)
					{
						if (!item.IsShortcut && !FtpHelpers.IsFtpPath(item.ItemPath))
						{
							var syncStatus = CloudDriveSyncStatus.Unknown;
							ulong? fileFRN = null;
							string[] fileTag = [];
							var fileTagsBefore = item.FileTags;
							IDictionary<string, object>? properties = null;
							string? folderRelativeId = null;
							await Task.Run(async () =>
							{
								// A share's row skips the storage file, whose lookup costs three server opens, and reads the FRN by path in one
								if (!isItemNetwork)
								{
									matchingStorageFile = await GetFileFromPathAsync(item.GetRequiredPath(), token);
									if (matchingStorageFile is null)
										return;
								}

								folderRelativeId = matchingStorageFile?.FolderRelativeId ?? item.FolderRelativeId;
								token.ThrowIfCancellationRequested();

								// A network share is never a cloud placeholder root and its extended properties load on demand
								// A stream row has no FRN of its own, as its storage file had none
								if (isItemNetwork)
									fileFRN = item is AlternateStreamItem ? null : FileTagsHelper.GetFileFRN(item.GetRequiredPath());
								else if (matchingStorageFile?.Properties is null)
									fileFRN = await FileTagsHelper.GetFileFRN(matchingStorageFile);
								else
								{
									properties = await matchingStorageFile.Properties.RetrievePropertiesAsync((string[])["System.FilePlaceholderStatus", "System.FileFRN", "System.Image.Dimensions", "System.Media.Duration", "System.FileVersion"]);
									syncStatus = ToCloudDriveSyncStatus((int?)(uint?)properties["System.FilePlaceholderStatus"]);
									fileFRN = (ulong?)properties["System.FileFRN"];
								}
								fileTag = FileTagsHelper.ReadFileTag(item.GetRequiredPath(), isItemNetwork);
							});

							if (matchingStorageFile is not null || isItemNetwork)
							{
								var syncStatusUI = CloudDriveSyncStatusUI.FromCloudDriveSyncStatus(syncStatus);
								var isElevationRequired = !syncStatusUI.LoadSyncStatus && await Task.Run(() => CheckElevationRights(item));

								token.ThrowIfCancellationRequested();

								await dispatcherQueue.EnqueueOrInvokeAsync(() =>
								{
									item.FolderRelativeId = folderRelativeId;
									item.SyncStatusUI = syncStatusUI;
									item.FileFRN = fileFRN;
									// Skip tags changed while this load read them, as they are newer
									if (ReferenceEquals(item.FileTags, fileTagsBefore))
										item.FileTags = fileTag;
									item.IsElevationRequired = isElevationRequired;
									SetExtendedFileProperties(item, properties, isItemNetwork);
								},
								Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

								await Task.Run(() => SetFileTag(item));

								// Only Cards above its small size shows them on the row; the tooltip loads them on hover
								if (isItemNetwork && folderSettings.LayoutMode is FolderLayoutModes.CardsView && UserSettingsService.LayoutSettingsService.CardsViewSize is not CardsViewSizeKind.Small)
									_ = LoadExtendedFilePropertiesAsync(item, token);

								wasSyncStatusLoaded = true;
							}
						}
					}
					else
					{
						if (!item.IsShortcut && !item.IsHiddenItem && !FtpHelpers.IsFtpPath(item.ItemPath))
						{
							string displayName = string.Empty, folderRelativeId = string.Empty;
							BaseStorageFolder? matchingStorageFolder = await Task.Run(async () =>
							{
								BaseStorageFolder? folder = await GetFolderFromPathAsync(item.GetRequiredPath(), token);
								if (folder is not null)
								{
									displayName = folder.DisplayName;
									folderRelativeId = folder.FolderRelativeId;
								}

								return folder;
							});
							if (matchingStorageFolder is not null)
							{
								if (displayName != item.Name && !displayName.StartsWith("$R", StringComparison.Ordinal))
								{
									token.ThrowIfCancellationRequested();
									await dispatcherQueue.EnqueueOrInvokeAsync(() =>
									{
										item.ItemNameRaw = displayName;
									});
									await fileListCache.AddDisplayName(item.GetRequiredPath(), displayName);
									await ReorderAfterDisplayNameChangeAsync();
								}

								token.ThrowIfCancellationRequested();
								var syncStatus = CloudDriveSyncStatus.Unknown;
								ulong? fileFRN = null;
								string[] fileTag = [];
								var fileTagsBefore = item.FileTags;
								FilesystemResult<IDictionary<string, object>>? extraProperties = null;
								(ulong Capacity, ulong FreeSpace)? driveSpace = null;
								await Task.Run(async () =>
								{
									var combinedProperties = isItemNetwork ? null : await TryRetrieveFolderRowPropertiesAsync(matchingStorageFolder);
									if (combinedProperties is not null)
									{
										syncStatus = GetFolderSyncStatus(combinedProperties);
										fileFRN = (ulong?)combinedProperties["System.FileFRN"];
										extraProperties = new FilesystemResult<IDictionary<string, object>>(combinedProperties, FileSystemStatusCode.Success);
									}
									else
									{
										// A network share is never a cloud placeholder root, so skip that round-trip
										syncStatus = isItemNetwork ? CloudDriveSyncStatus.Unknown : await CheckCloudDriveSyncStatusAsync(matchingStorageFolder);
										fileFRN = await FileTagsHelper.GetFileFRN(matchingStorageFolder);

										// Folder extended properties only carry drive storage details, irrelevant on a network subfolder
										extraProperties = isItemNetwork ? null : await GetExtraProperties(matchingStorageFolder);
									}

									fileTag = FileTagsHelper.ReadFileTag(item.GetRequiredPath(), isItemNetwork);

									// Drive Storage Details
									if (extraProperties?.Result is { } properties &&
										properties["System.SFGAOFlags"] is uint attributesRaw &&
										properties["System.Capacity"] is ulong capacityRaw &&
										properties["System.FreeSpace"] is ulong freeSpaceRaw &&
										((SFGAO_FLAGS)attributesRaw).HasFlag(SFGAO_FLAGS.SFGAO_REMOVABLE) &&
										!((SFGAO_FLAGS)attributesRaw).HasFlag(SFGAO_FLAGS.SFGAO_FILESYSTEM))
										driveSpace = (capacityRaw, freeSpaceRaw);
								});

								token.ThrowIfCancellationRequested();

								await dispatcherQueue.EnqueueOrInvokeAsync(() =>
								{
									item.FolderRelativeId = folderRelativeId;
									item.SyncStatusUI = CloudDriveSyncStatusUI.FromCloudDriveSyncStatus(syncStatus);
									item.FileFRN = fileFRN;
									// Skip tags changed while this load read them, as they are newer
									if (ReferenceEquals(item.FileTags, fileTagsBefore))
										item.FileTags = fileTag;

									if (extraProperties is not null)
									{
										if (extraProperties.Result is null)
											throw new InvalidOperationException("A folder-property lookup did not return properties.");

										if (driveSpace is { } space)
										{
											var maxSpace = ByteSize.FromBytes(space.Capacity);
											var freeSpace = ByteSize.FromBytes(space.FreeSpace);

											item.MaxSpace = maxSpace;
											item.SpaceUsed = maxSpace - freeSpace;
											item.FileSize = string.Format(Strings.DriveFreeSpaceAndCapacity.GetLocalizedResource(), freeSpace.ToSizeString(), maxSpace.ToSizeString());
											item.ShowDriveStorageDetails = true;
										}

									}
									else
									{
										item.ContextualProperty = $"{Strings.Modified.GetLocalizedResource()}: {item.ItemDateModified}";
									}
								},
								Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

								await Task.Run(() => SetFileTag(item));
								wasSyncStatusLoaded = true;
							}
						}
					}

					if (loadGroupHeaderInfo && isFileTypeGroupMode)
						groupImage = await GetItemTypeGroupIcon(item, matchingStorageFile);
				}
				catch (Exception)
				{
				}
				finally
				{
					if (!wasSyncStatusLoaded)
					{
						token.ThrowIfCancellationRequested();
						await FilesystemTasks.Wrap(async () =>
						{
							var fileTagsBefore = item.FileTags;
							var fileTag = await Task.Run(() => FileTagsHelper.ReadFileTag(item.GetRequiredPath()));

							await dispatcherQueue.EnqueueOrInvokeAsync(() =>
							{
								// Reset cloud sync status icon
								item.SyncStatusUI = new CloudDriveSyncStatusUI();

								// Skip tags changed while this load read them, as they are newer
								if (ReferenceEquals(item.FileTags, fileTagsBefore))
									item.FileTags = fileTag;
							},
							Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

							await Task.Run(() => SetFileTag(item));
						});
					}
					else
					{
						// Try loading thumbnail for cloud files in case they weren't cached the first time
						if (item.SyncStatusUI.SyncStatus != CloudDriveSyncStatus.NotSynced && item.SyncStatusUI.SyncStatus != CloudDriveSyncStatus.Unknown)
						{
							_ = Task.Run(async () =>
							{
								await Task.Delay(500);
								token.ThrowIfCancellationRequested();
								await LoadThumbnailAsync(item, token);
							});
						}
					}

					if (loadGroupHeaderInfo)
					{
						var group = gp
							?? throw new InvalidOperationException("The item group is unavailable while loading its header.");
						token.ThrowIfCancellationRequested();
						await SafetyExtensions.IgnoreExceptions(() =>
							dispatcherQueue.EnqueueOrInvokeAsync(() =>
							{
								group.Model.ImageSource = groupImage;
								group.InitializeExtendedGroupHeaderInfoAsync();
							}));
					}
				}
			}
			catch (OperationCanceledException)
			{
				// Ignored
			}
			finally
			{
				itemLoadQueue.TryRemove(item.GetRequiredPath(), out _);
				await RefreshOutdatedTagGroupsAsync();
			}
		}

		// Regrouping recycles the rows and reloads their properties, so only regroup when an item is in the wrong group
		private Task RefreshOutdatedTagGroupsAsync()
		{
			if (!itemLoadQueue.IsEmpty() ||
				folderSettings.DirectoryGroupOption is not GroupOption.FileTag ||
				FilesAndFolders.ItemGroupKeySelector is not { } getGroupKey)
				return Task.CompletedTask;

			return FilesAndFolders.ToList().Any(x => x.Key != getGroupKey(x))
				? RefreshTagGroups()
				: Task.CompletedTask;
		}

		public async Task RefreshTagGroups()
		{
			if (FilesAndFolders.IsGrouped &&
				folderSettings.DirectoryGroupOption is GroupOption.FileTag &&
				itemLoadQueue.IsEmpty())
			{
				updateTagGroupCTS?.Cancel();
				updateTagGroupCTS = new();

				await GroupOptionsUpdatedAsync(updateTagGroupCTS.Token);
			}
		}

		public Task UpdateItemsTags(Dictionary<string, string[]> newTags)
		{
			return dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				int count = newTags.Count;
				foreach (var item in FilesAndFolders)
				{
					if (newTags.TryGetValue(item.GetRequiredPath(), out var tags))
					{
						item.FileTags = tags;
						if (--count == 0)
							break;
					}
				}
			},
			Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
		}

		private bool CheckElevationRights(ListedItem item)
		{
			var targetPath = (item as IShortcutItem)?.TargetPath;
			return WindowsSecurityService.IsElevationRequired(!string.IsNullOrEmpty(targetPath) ? targetPath : item.ItemPath);
		}

		public async Task LoadGitPropertiesAsync(IGitItem gitItem)
		{
			var getStatus = EnabledGitProperties is (GitProperties.All or GitProperties.Status) &&
				!gitItem.StatusPropertiesInitialized;
			var getCommit = EnabledGitProperties is (GitProperties.All or GitProperties.Commit) &&
				!gitItem.CommitPropertiesInitialized;

			if (!getStatus && !getCommit)
				return;

			if (isDisposed)
				return;

			var token = loadPropsCTS.Token;
			var semaphoreEntered = false;
			var propertiesLoaded = false;
			if (getStatus)
				gitItem.StatusPropertiesInitialized = true;
			if (getCommit)
				gitItem.CommitPropertiesInitialized = true;
			pendingGitLoads.TryAdd(gitItem, 0);

			try
			{
				await gitPropertiesSemaphore.WaitAsync(token);
				semaphoreEntered = true;

				var gitItemModel = await Task.Run(() =>
				{
					token.ThrowIfCancellationRequested();
					if (!GitHelpers.IsRepositoryEx(gitItem.ItemPath, out var repositoryPath))
						return null;

					using var repository = new Repository(repositoryPath);
					return GitHelpers.GetGitInformationForItem(repository, gitItem.ItemPath, getStatus, getCommit);
				}, token);

				if (gitItemModel is null)
					return;

				token.ThrowIfCancellationRequested();
				await dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					token.ThrowIfCancellationRequested();
					ApplyGitProperties(gitItem, gitItemModel, getStatus, getCommit);
				}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

				propertiesLoaded = true;
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to load Git properties for '{ItemPath}'.", LogPathHelper.RedactPath(gitItem.ItemPath));
			}
			finally
			{
				if (!propertiesLoaded)
				{
					if (getStatus)
						gitItem.StatusPropertiesInitialized = false;
					if (getCommit)
						gitItem.CommitPropertiesInitialized = false;
				}

				pendingGitLoads.TryRemove(gitItem, out _);
				if (semaphoreEntered)
					gitPropertiesSemaphore.Release();
			}
		}

		private async Task LoadGitPropertiesAsync(IReadOnlyList<IGitItem> gitItems, GitProperties properties, CancellationToken token)
		{
			if (properties is GitProperties.None || isDisposed)
				return;

			(IGitItem Item, bool GetStatus, bool GetCommit)[] loads = [];
			var loaded = new HashSet<IGitItem>();
			var semaphoreEntered = false;
			try
			{
				await gitPropertiesSemaphore.WaitAsync(token);
				semaphoreEntered = true;

				// Items with a single load still waiting are read here too
				loads = gitItems
					.Select(gitItem => (Item: gitItem,
						GetStatus: properties is (GitProperties.All or GitProperties.Status) && (!gitItem.StatusPropertiesInitialized || pendingGitLoads.ContainsKey(gitItem)),
						GetCommit: properties is (GitProperties.All or GitProperties.Commit) && (!gitItem.CommitPropertiesInitialized || pendingGitLoads.ContainsKey(gitItem))))
					.Where(load => load.GetStatus || load.GetCommit)
					.ToArray();

				foreach (var (gitItem, getStatus, getCommit) in loads)
				{
					gitItem.StatusPropertiesInitialized |= getStatus;
					gitItem.CommitPropertiesInitialized |= getCommit;
				}

				if (loads.Length == 0)
					return;

				var models = await Task.Run(() =>
				{
					var repositories = new Dictionary<string, Repository>(StringComparer.OrdinalIgnoreCase);
					try
					{
						var results = new GitItemModel?[loads.Length];
						for (var i = 0; i < loads.Length; i++)
						{
							token.ThrowIfCancellationRequested();
							var (gitItem, getStatus, getCommit) = loads[i];
							if (!GitHelpers.IsRepositoryEx(gitItem.ItemPath, out var repositoryPath))
								continue;

							if (!repositories.TryGetValue(repositoryPath, out var repository))
								repositories[repositoryPath] = repository = new Repository(repositoryPath);

							results[i] = GitHelpers.GetGitInformationForItem(repository, gitItem.ItemPath, getStatus, getCommit);
						}

						return results;
					}
					finally
					{
						foreach (var repository in repositories.Values)
							repository.Dispose();
					}
				}, token);

				await dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					for (var i = 0; i < loads.Length && !token.IsCancellationRequested; i++)
					{
						if (models[i] is { } model)
							ApplyGitProperties(loads[i].Item, model, loads[i].GetStatus, loads[i].GetCommit);

						loaded.Add(loads[i].Item);
					}
				}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to load Git properties.");
			}
			finally
			{
				foreach (var (gitItem, getStatus, getCommit) in loads.Where(load => !loaded.Contains(load.Item)))
				{
					if (getStatus)
						gitItem.StatusPropertiesInitialized = false;
					if (getCommit)
						gitItem.CommitPropertiesInitialized = false;
				}

				if (semaphoreEntered)
					gitPropertiesSemaphore.Release();
			}
		}

		[WinRT.DynamicWindowsRuntimeCast(typeof(Style))]
		private static void ApplyGitProperties(IGitItem gitItem, GitItemModel gitItemModel, bool getStatus, bool getCommit)
		{
			if (getStatus)
			{
				gitItem.UnmergedGitStatusIcon = gitItemModel.Status switch
				{
					ChangeKind.Added => (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["App.ThemedIcons.Status.Added"],
					ChangeKind.Deleted => (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["App.ThemedIcons.Status.Removed"],
					ChangeKind.Modified => (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["App.ThemedIcons.Status.Modified"],
					ChangeKind.Untracked => (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["App.ThemedIcons.Status.Removed"],
					_ => null,
				};
				gitItem.UnmergedGitStatusName = gitItemModel.StatusHumanized;
			}

			if (getCommit)
			{
				gitItem.GitLastCommitDate = gitItemModel.LastCommitDate;
				gitItem.GitLastCommitMessage = gitItemModel.LastCommitMessage;
				gitItem.GitLastCommitAuthor = gitItemModel.LastCommitAuthor;
				gitItem.GitLastCommitSha = gitItemModel.LastCommitSha is { Length: >= 7 } sha
					? sha[..7]
					: gitItemModel.LastCommitSha;
				gitItem.GitLastCommitFullSha = gitItemModel.LastCommitSha;
			}
		}

		private async Task<ImageSource?> GetItemTypeGroupIcon(ListedItem item, BaseStorageFile? matchingStorageItem = null)
		{
			ImageSource? groupImage = null;
			if (item.PrimaryItemAttribute != StorageItemTypes.Folder || item.IsArchive)
			{
				var result = await FileThumbnailHelper.GetIconAsync(
					item.ItemPath,
					Constants.ShellIconSizes.Large,
					false,
					IconOptions.ReturnIconOnly);

				if (result is not null && !item.IsShortcut)
					groupImage = await dispatcherQueue.EnqueueOrInvokeAsync(() => result.ToBitmapAsync(), Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

				// The groupImage is null if loading icon from fulltrust process failed
				if (!item.IsShortcut && !item.IsHiddenItem && !FtpHelpers.IsFtpPath(item.ItemPath) && groupImage is null)
				{
					matchingStorageItem ??= await GetFileFromPathAsync(item.GetRequiredPath());

					if (matchingStorageItem is not null)
					{
						using StorageItemThumbnail? headerThumbnail = await FilesystemTasks.Wrap(() => matchingStorageItem.GetThumbnailAsync(ThumbnailMode.DocumentsView, 36, ThumbnailOptions.UseCurrentScale).AsTask());
						if (headerThumbnail is not null)
						{
							await dispatcherQueue.EnqueueOrInvokeAsync(async () =>
							{
								var bmp = new BitmapImage();
								await bmp.SetSourceAsync(headerThumbnail);
								groupImage = bmp;
							});
						}

					}
				}
			}
			// This prevents both the shortcut glyph and folder icon being shown
			else if (!item.IsShortcut)
			{
				await dispatcherQueue.EnqueueOrInvokeAsync(() => groupImage = new SvgImageSource(new Uri("ms-appx:///Assets/FolderIcon2.svg"))
				{
					RasterizePixelHeight = 128,
					RasterizePixelWidth = 128,
				}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
			}

			return groupImage;
		}

		public void RefreshItems(string? previousDir, Action? postLoadCallback = null)
		{
			_ = RapidAddItemsToCollectionAsync(WorkingDirectory, previousDir, postLoadCallback);
		}

		private async Task RapidAddItemsToCollectionAsync(string? path, string? previousDir, Action? postLoadCallback)
		{
			if (isDisposed)
				return;

			IsSearchResults = false;
			HasNoWatcher = false;
			IsLocationUnavailable = false;
			StopWatchingForLocationRestoration();

			var loadId = ++itemLoadId;

			// A previous load that is still enumerating keeps its state, so that CancelLoadAndClearFiles cancels it
			if (LoadState is ItemLoadState.Completed)
				LoadState = ItemLoadState.None;

			ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.Starting });

			CancelLoadAndClearFiles();

			if (string.IsNullOrEmpty(path))
				return;

			// Drop the instances that are still waiting, so the folder opened last is the one that is loaded
			semaphoreCTS.Cancel();
			var currentSemaphoreCTS = semaphoreCTS = new CancellationTokenSource();

			try
			{
				// Only one instance at a time should access this function
				// Wait here until the previous one has ended
				// If we're waiting and a new update request comes through simply drop this instance
				await enumFolderSemaphore.WaitAsync(currentSemaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			try
			{
				// Another folder was opened right after the wait ended
				if (currentSemaphoreCTS.IsCancellationRequested)
					return;

				// Drop all the other waiting instances
				semaphoreCTS.Cancel();
				semaphoreCTS = new CancellationTokenSource();

				LoadState = ItemLoadState.Enumerating;

				filesAndFolders.Clear();
				desktopIniUpdateTask = null;

				ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.InProgress });

				if (path.ToLowerInvariant().EndsWith(ShellLibraryItem.EXTENSION, StringComparison.Ordinal))
				{
					if (App.LibraryManager.TryGetLibrary(path, out var library) && !library.IsEmpty)
					{
						var libItem = new LibraryItem(library);
						foreach (var folder in library.Folders)
							await RapidAddItemsToCollectionAsync(folder, libItem);
					}
				}
				else
				{
					await RapidAddItemsToCollectionAsync(path);
				}

				ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.Complete, PreviousDirectory = previousDir, Path = path });
				if (itemLoadId == loadId)
					LoadState = ItemLoadState.Completed;
				else
					EndEnumeration();

				if (Interlocked.Exchange(ref desktopIniUpdateTask, null) is Task task)
					await task;

				AdaptiveLayoutHelpers.ApplyAdaptativeLayout(folderSettings, filesAndFolders.ToList());
			}
			finally
			{
				// Make sure item count is updated
				DirectoryInfoUpdated?.Invoke(this, EventArgs.Empty);
				CloseUnusedWatchHandle();
				enumFolderSemaphore.Release();
			}

			postLoadCallback?.Invoke();
		}

		private async Task RapidAddItemsToCollectionAsync(string? path, LibraryItem? library = null)
		{
			if (string.IsNullOrEmpty(path))
				return;

			var stopwatch = new Stopwatch();
			stopwatch.Start();

			var isRecycleBin = path.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.Ordinal);
			var cancellationToken = addFilesCTS.Token;
			int enumerated;

			try
			{
				enumerated = await EnumerateItemsFromStandardFolderAsync(path, cancellationToken, library);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				// The next folder waits for this one, and phones, servers or cloud providers can take seconds to answer
				enumerated = -1;
			}

			// A cancelled load must not start watching the folder that was left
			if (cancellationToken.IsCancellationRequested)
				enumerated = -1;

			// Hide progressbar after enumeration
			EndEnumeration();

			switch (enumerated)
			{
				// Enumerated with FindFirstFileExFromApp
				// Is folder synced to cloud storage?
				case 0:
					currentStorageFolder ??= await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(path));
					var syncStatus = enumeratedCloudSyncStatus ?? await CheckCloudDriveSyncStatusAsync(currentStorageFolder?.Item);

					PageTypeUpdated?.Invoke(this, new PageTypeUpdatedEventArgs()
					{
						IsTypeCloudDrive = syncStatus != CloudDriveSyncStatus.NotSynced && syncStatus != CloudDriveSyncStatus.Unknown,
						IsTypeGitRepository = IsValidGitDirectory
					});

					if (!HasNoWatcher && watchHandleTask is not null)
						WatchForDirectoryChanges(path, syncStatus, await watchHandleTask);
					if (IsValidGitDirectory)
						WatchForGitChanges();
					break;

				// Enumerated with StorageFolder
				case 1:
					PageTypeUpdated?.Invoke(this, new PageTypeUpdatedEventArgs() { IsTypeCloudDrive = false, IsTypeRecycleBin = isRecycleBin });
					currentStorageFolder ??= await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(path));
					if (!HasNoWatcher)
						_ = WatchForStorageFolderChangesAsync(currentStorageFolder?.Item);
					break;

				// Watch for changes using Win32 in Box Drive folder (#7428) and network drives (#5869)
				case 2:
					PageTypeUpdated?.Invoke(this, new PageTypeUpdatedEventArgs() { IsTypeCloudDrive = false });
					if (!HasNoWatcher)
						WatchForWin32FolderChanges(path);
					break;

				// Enumeration failed
				case -1:
				default:
					break;
			}

			if (IsLoadingCancelled)
			{
				IsLoadingCancelled = false;
				EndEnumeration();
				return;
			}

			stopwatch.Stop();
			Debug.WriteLine($"Loading of items in {path} completed in {stopwatch.ElapsedMilliseconds} milliseconds.\n");
		}

		// A load that completed meanwhile keeps its state
		private void EndEnumeration()
		{
			if (LoadState is ItemLoadState.Enumerating)
				LoadState = ItemLoadState.None;
		}

		public void CloseWatcher()
		{
			App.Logger.LogInformation($"CloseWatcher: aProcessQueueAction={aProcessQueueAction?.Status.ToString()}, gitProcessQueueAction={gitProcessQueueAction?.Status.ToString()}");

			watcher?.Dispose();
			watcher = null;

			aProcessQueueAction = null;
			gitProcessQueueAction = null;
			watcherCTS?.Cancel();
			watcherCTS = new CancellationTokenSource();
		}

		private async Task PromptToUnlockBitlockerIfLockedAsync(string path, string pathRoot)
		{
			try
			{
				var rootFolder = await FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFolderFromPathAsync(path));
				if (await FolderHelpers.CheckBitlockerStatusAsync(rootFolder, path))
					await ContextMenu.InvokeVerb("unlock-bde", pathRoot);
			}
			catch (Exception ex)
			{
				// Runs detached, so swallow: the property probe or the unlock-bde shell verb can throw (e.g. COMException)
				App.Logger.LogWarning(ex, ex.Message);
			}
		}

		private async Task<int> EnumerateItemsFromStandardFolderAsync(string path, CancellationToken cancellationToken, LibraryItem? library = null)
		{
			var workingDirectory = WorkingDirectory
				?? throw new InvalidOperationException("The working directory has not been initialized.");
			enumeratedCloudSyncStatus = null;
			CloseUnusedWatchHandle();

			// Flag to use FindFirstFileExFromApp or StorageFolder enumeration - Use storage folder for Box Drive (#4629)
			var isBoxFolder = CloudDrivesManager.Drives.FirstOrDefault(x => x.Text == "Box")?.Path?.TrimEnd('\\') is string boxFolder && path.StartsWith(boxFolder);
			bool isWslDistro = path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase)
				|| path.Equals(@"\\wsl$", StringComparison.OrdinalIgnoreCase) || path.Equals(@"\\wsl.localhost", StringComparison.OrdinalIgnoreCase);
			bool isMtp = path.StartsWith(@"\\?\", StringComparison.Ordinal);
			bool isShellFolder = path.StartsWith(@"\\SHELL\", StringComparison.Ordinal);
			bool isNetwork = path.StartsWith(@"\\", StringComparison.Ordinal) &&
				!isMtp &&
				!isShellFolder &&
				!isWslDistro;
			bool isNetdisk = false;

			try
			{
				// Special handling for network drives
				if (!isNetwork)
					isNetdisk = await Task.Run(() => new DriveInfo(path).DriveType == System.IO.DriveType.Network);
			}
			catch { }

			bool isFtp = FtpHelpers.IsFtpPath(path);
			bool enumFromStorageFolder = isBoxFolder || isFtp;

			BaseStorageFolder? rootFolder = null;

			if (isNetwork || isNetdisk)
			{
				var auth = await NetworkService.AuthenticateNetworkShare(path, cancellationToken);
				if (!auth)
					return -1;
			}

			// Off the UI thread: FindFirstFileEx blocks until the SMB timeout on an unreachable share.
			Win32PInvoke.SafeFindHandle? hFile = null;
			WIN32_FIND_DATA findData = default;
			int errorCode = 0;
			if (!enumFromStorageFolder)
			{
				// Opened off the UI thread while the folder is listed
				if (!isWslDistro && !isMtp && !isShellFolder)
					watchHandleTask = Task.Run(() => OpenWatchHandle(path));

				(hFile, findData, errorCode) = await Task.Run(() =>
				{
					var hFileTsk = FindFirstFileExFromAppSafe(
						path + "\\*.*",
						FINDEX_INFO_LEVELS.FindExInfoBasic,
						out WIN32_FIND_DATA findDataTsk,
						FINDEX_SEARCH_OPS.FindExSearchNameMatch,
						IntPtr.Zero,
						FIND_FIRST_EX_LARGE_FETCH);

					return (hFileTsk, findDataTsk, hFileTsk.IsInvalid ? Marshal.GetLastWin32Error() : 0);
				})
				.WithTimeoutAsync(TimeSpan.FromSeconds(5));
			}

			if (!enumFromStorageFolder && hFile is not null && !hFile.IsInvalid)
			{
				// Enumerate with the handle opened above; rootFolder only used for Bitlocker
				currentStorageFolder = null;
			}
			else if (workingRoot is not null)
			{
				var res = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(path, workingRoot, currentStorageFolder));
				if (!res)
					return -1;

				var storageFolder = res.Result
					?? throw new InvalidOperationException("A successful folder lookup did not return a storage folder.");

				currentStorageFolder = storageFolder;
				rootFolder = storageFolder.Item;
				enumFromStorageFolder = true;
			}
			else
			{
				var res = await FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(path, workingRoot, currentStorageFolder));
				if (res)
				{
					var storageFolder = res.Result
						?? throw new InvalidOperationException("A successful folder lookup did not return a storage folder.");
					currentStorageFolder = storageFolder;
					rootFolder = storageFolder.Item;
				}
				else if (res == FileSystemStatusCode.Unauthorized)
				{
					ShowLocationInaccessibleOrMissing(path);

					return -1;
				}
				else if (res == FileSystemStatusCode.NotFound)
				{
					ShowLocationInaccessibleOrMissing(path);

					return -1;
				}
				else
				{
					ShowLocationUnavailable(LocationUnavailableKind.DriveUnplugged, res.ErrorCode.ToString());

					return -1;
				}
			}

			var pathRoot = Path.GetPathRoot(path);
			if (Path.IsPathRooted(path) && pathRoot == path)
			{
				// Off the critical path: a locked drive fails enumeration anyway, so don't block the listing on the BitLocker probe.
				_ = PromptToUnlockBitlockerIfLockedAsync(path, pathRoot);
			}

			HasNoWatcher = isFtp || isWslDistro || isMtp || currentStorageFolder?.Item is ZipStorageFolder;

			if (enumFromStorageFolder)
			{
				// The handle from the open above is unused on the storage-folder path.
				hFile?.Dispose();

				var basicProps = await rootFolder!.GetBasicPropertiesAsync().AsCancelableTask(cancellationToken);
				var currentFolder = library ?? new ListedItem(rootFolder?.FolderRelativeId ?? string.Empty)
				{
					PrimaryItemAttribute = StorageItemTypes.Folder,
					ItemPropertiesInitialized = true,
					ItemNameRaw = rootFolder?.DisplayName ?? string.Empty,
					ItemDateModifiedReal = basicProps.DateModified,
					ItemType = rootFolder?.DisplayType ?? string.Empty,
					FileImage = null,
					LoadFileIcon = false,
					ItemPath = string.IsNullOrEmpty(rootFolder?.Path) ? currentStorageFolder?.Path ?? string.Empty : rootFolder.Path,
					FileSize = null,
					FileSizeBytes = 0,
				};

				if (library is null)
					currentFolder.ItemDateCreatedReal = rootFolder?.DateCreated ?? DateTimeOffset.Now;

				CurrentFolder = currentFolder;
				await EnumFromStorageFolderAsync(path, rootFolder, currentStorageFolder, cancellationToken);

				// Workaround for #7428
				return isBoxFolder ? 2 : 1;
			}
			else
			{
				var itemModifiedDate = DateTime.Now;
				var itemCreatedDate = DateTime.Now;

				try
				{
					FileTimeToSystemTime(in findData.ftLastWriteTime, out var systemModifiedTimeOutput);
					itemModifiedDate = systemModifiedTimeOutput.ToDateTime();

					FileTimeToSystemTime(in findData.ftCreationTime, out SYSTEMTIME systemCreatedTimeOutput);
					itemCreatedDate = systemCreatedTimeOutput.ToDateTime();
				}
				catch (ArgumentException)
				{
				}

				var isHidden = (((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden);
				var opacity = isHidden ? Constants.UI.DimItemOpacity : 1d;

				var currentFolder = library ?? new ListedItem(null)
				{
					PrimaryItemAttribute = StorageItemTypes.Folder,
					ItemPropertiesInitialized = true,
					ItemNameRaw = rootFolder?.DisplayName ?? Path.GetFileName(path.TrimEnd('\\')),
					ItemDateModifiedReal = itemModifiedDate,
					ItemDateCreatedReal = itemCreatedDate,
					ItemType = folderTypeTextLocalized,
					FileImage = null,
					IsHiddenItem = isHidden,
					Opacity = opacity,
					LoadFileIcon = false,
					ItemPath = path,
					FileSize = null,
					FileSizeBytes = 0,
				};

				CurrentFolder = currentFolder;

				if (hFile is null)
				{
					ShowLocationUnavailable(LocationUnavailableKind.DriveUnplugged);

					return -1;
				}
				else if (hFile.IsInvalid)
				{
					hFile.Dispose();
					await EnumFromStorageFolderAsync(path, rootFolder, currentStorageFolder, cancellationToken);

					// errorCode == ERROR_ACCESS_DENIED
					if (filesAndFolders.Count == 0 && errorCode == 0x5)
					{
						ShowLocationInaccessibleOrMissing(path);

						return -1;
					}

					return 1;
				}
				else
				{
					// Resolved while the folder is listed
					var storageFolderTask = FilesystemTasks.Wrap(() => StorageFileExtensions.DangerousGetFolderWithPathFromPathAsync(path, cancellationToken: cancellationToken));

					var folderSizesToken = folderSizesCTS.Token;
					await Task.Run(async () =>
					{
						List<ListedItem> fileList = await Win32StorageEnumerator.ListEntries(path, hFile, findData, cancellationToken, -1, GetPreloadIconSize(), folderSizesToken: folderSizesToken, intermediateAction: async (intermediateList) =>
						{
							filesAndFolders.AddRange(intermediateList);

							// The stable sort lands new items in final position without reordering visible ones; capped for huge listings
							if (filesAndFolders.Count <= 10_000)
								await OrderFilesAndFoldersAsync();

							await ApplyFilesAndFoldersChangesAsync();
						});

						// The list now belongs to the folder that was opened next
						if (cancellationToken.IsCancellationRequested)
							return;

						// Waits for the handle so the watcher starts right after the list is shown
						if (watchHandleTask is not null)
							await watchHandleTask.WaitAsync(cancellationToken);

						filesAndFolders.AddRange(fileList);

						await OrderFilesAndFoldersAsync();
						await ApplyFilesAndFoldersChangesAsync();
						// Not awaited here: with Low priority these don't run until the UI thread goes idle
						// after the final list update, which would delay load completion and watcher setup.
						// The desktop.ini task is awaited before applying the adaptive layout, which reads DesktopIni.
						_ = dispatcherQueue.EnqueueOrInvokeAsync(CheckForSolutionFile, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
						desktopIniUpdateTask = UpdateDesktopIniAsync(workingDirectory, cancellationToken);
					});

					// Cache the resolved folder so the post-enum switch reuses it.
					currentStorageFolder ??= await storageFolderTask;
					rootFolder ??= currentStorageFolder?.Item;
					if (rootFolder is not null)
					{
						if (rootFolder.DisplayName is not null)
							currentFolder.ItemNameRaw = rootFolder.DisplayName;

						if (!string.Equals(path, Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.OrdinalIgnoreCase))
						{
							enumeratedCloudSyncStatus = await CheckCloudDriveSyncStatusAsync(rootFolder, cancellationToken);
							currentFolder.SyncStatusUI = CloudDriveSyncStatusUI.FromCloudDriveSyncStatus(enumeratedCloudSyncStatus.Value);
						}
					}

					return 0;
				}
			}
		}

		private async Task EnumFromStorageFolderAsync(string path, BaseStorageFolder? rootFolder, StorageFolderWithPath? currentStorageFolder, CancellationToken cancellationToken)
		{
			if (rootFolder is null)
				return;

			// Null when a concurrent navigation or dispose cleared the context; this enumeration is stale
			if (currentStorageFolder is null)
				return;

			if (rootFolder is IPasswordProtectedItem ppis)
				ppis.PasswordRequestedCallback = async (item) =>
				{
					await dispatcherQueue.EnqueueOrInvokeAsync(() => ShowLocationUnavailable(LocationUnavailableKind.PasswordRequired));

					return await UIFilesystemHelpers.RequestPassword(item);
				};

			try
			{
				var folderSizesToken = folderSizesCTS.Token;
				await Task.Run(async () =>
				{
					List<ListedItem> finalList = await UniversalStorageEnumerator.ListEntries(
						rootFolder,
						currentStorageFolder,
						cancellationToken,
						-1,
						GetPreloadIconSize(),
						async (intermediateList) =>
						{
							filesAndFolders.AddRange(intermediateList);

							// The stable sort lands new items in final position without reordering visible ones; capped for huge listings
							if (filesAndFolders.Count <= 10_000)
								await OrderFilesAndFoldersAsync();

							await ApplyFilesAndFoldersChangesAsync();
						},
						folderSizesToken: folderSizesToken);

					if (cancellationToken.IsCancellationRequested)
						return;

					filesAndFolders.AddRange(finalList);

					await OrderFilesAndFoldersAsync();
					await ApplyFilesAndFoldersChangesAsync();
				}, cancellationToken);

				IsLocationUnavailable = false;
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) // Password dialog dismissed
			{
				ShowLocationUnavailable(LocationUnavailableKind.PasswordRequired);
			}

			if (rootFolder is IPasswordProtectedItem ppiu)
				ppiu.PasswordRequestedCallback = null;
		}

		private void CheckForSolutionFile()
		{
			SolutionFilePath = filesAndFolders.ToList()
				.FirstOrDefault(item => string.Equals(item.FileExtension, ".sln", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(item.FileExtension, ".slnx", StringComparison.OrdinalIgnoreCase))?.ItemPath;
		}

		private async Task UpdateDesktopIniAsync(string directoryPath, CancellationToken cancellationToken)
		{
			// File.Exists and ReadLines can wait for the SMB timeout on an unavailable share.
			var data = await Task.Run(() => WindowsIniService.GetData(Path.Combine(directoryPath, "desktop.ini")));
			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				if (cancellationToken.IsCancellationRequested || WorkingDirectory != directoryPath)
					return;

				DesktopIni = data;
				CheckForBackgroundImage();
			}, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
		}

		public void CheckForBackgroundImage()
		{
			if (WorkingDirectory == "Home" || WorkingDirectory == "ReleaseNotes" || WorkingDirectory == "Settings")
			{
				FolderBackgroundImageSource = null;
				return;
			}

			var filesAppSection = DesktopIni?.FirstOrDefault(x => x.SectionName == "FilesApp");
			if (filesAppSection is null || folderSettings.LayoutMode is FolderLayoutModes.ColumnView)
			{
				FolderBackgroundImageSource = null;
				return;
			}

			// Image source
			var backgroundImage = filesAppSection.Parameters.FirstOrDefault(x => x.Key == "Files_BackgroundImage").Value;
			if (string.IsNullOrEmpty(backgroundImage))
			{
				FolderBackgroundImageSource = null;
				return;
			}
			else
			{
				try
				{
					FolderBackgroundImageSource = new BitmapImage
					{
						UriSource = new Uri(new Uri(Path.Combine(WorkingDirectory ?? string.Empty, "desktop.ini")), backgroundImage),
						CreateOptions = BitmapCreateOptions.IgnoreImageCache
					};
				}
				catch (Exception ex)
				{
					// Handle errors with setting the URI
					App.Logger.LogWarning(ex, ex.Message);
				}
			}

			// Opacity
			var backgroundOpacity = filesAppSection.Parameters.FirstOrDefault(x => x.Key == "Files_BackgroundOpacity").Value;
			if (float.TryParse(backgroundOpacity, out var opacity))
				FolderBackgroundImageOpacity = opacity;
			else
				FolderBackgroundImageOpacity = 1f;

			// Stretch
			var backgroundFit = filesAppSection.Parameters.FirstOrDefault(x => x.Key == "Files_BackgroundFit").Value;
			if (Enum.TryParse<Stretch>(backgroundFit, out var fit))
				FolderBackgroundImageFit = fit;
			else
				FolderBackgroundImageFit = Stretch.UniformToFill;

			// Vertical alignment
			var verticalAlignment = filesAppSection.Parameters.FirstOrDefault(x => x.Key == "Files_BackgroundVerticalAlignment").Value;
			if (Enum.TryParse<VerticalAlignment>(verticalAlignment, out var vAlignment))
				FolderBackgroundImageVerticalAlignment = vAlignment;
			else
				FolderBackgroundImageVerticalAlignment = VerticalAlignment.Center;

			// Horizontal alignment
			var horizontalAlignment = filesAppSection.Parameters.FirstOrDefault(x => x.Key == "Files_BackgroundHorizontalAlignment").Value;
			if (Enum.TryParse<HorizontalAlignment>(horizontalAlignment, out var hAlignment))
				FolderBackgroundImageHorizontalAlignment = hAlignment;
			else
				FolderBackgroundImageHorizontalAlignment = HorizontalAlignment.Center;
		}

		public async Task<CloudDriveSyncStatus> CheckCloudDriveSyncStatusAsync(IStorageItem? item, CancellationToken cancellationToken = default)
		{
			int? syncStatus = null;
			if (item is BaseStorageFile file && file.Properties is not null)
			{
				var extraProperties = await FilesystemTasks.Wrap(() => file.Properties.RetrievePropertiesAsync((string[])["System.FilePlaceholderStatus"]).AsTask(cancellationToken));
				if (extraProperties)
				{
					var properties = extraProperties.Result
						?? throw new InvalidOperationException("A successful file-property lookup did not return properties.");
					syncStatus = (int?)(uint?)properties["System.FilePlaceholderStatus"];
				}
			}
			else if (item is BaseStorageFolder folder && folder.Properties is not null)
			{
				var extraProperties = await FilesystemTasks.Wrap(() => folder.Properties.RetrievePropertiesAsync(FolderSyncStatusProperties).AsTask(cancellationToken));
				if (extraProperties)
				{
					var properties = extraProperties.Result
						?? throw new InvalidOperationException("A successful folder-property lookup did not return properties.");
					return GetFolderSyncStatus(properties);
				}
			}

			return ToCloudDriveSyncStatus(syncStatus);
		}

		private static readonly string[] FolderSyncStatusProperties = ["System.FilePlaceholderStatus", "System.FileOfflineAvailabilityStatus"];
		private static readonly string[] FolderStorageProperties = ["System.FreeSpace", "System.Capacity", "System.SFGAOFlags"];
		private static readonly string[] FolderRowProperties = [.. FolderSyncStatusProperties, .. FolderStorageProperties, "System.FileFRN"];

		private static CloudDriveSyncStatus GetFolderSyncStatus(IDictionary<string, object> properties)
		{
			var syncStatus = (int?)(uint?)properties["System.FileOfflineAvailabilityStatus"];

			// If no FileOfflineAvailabilityStatus, check FilePlaceholderStatus
			syncStatus ??= (int?)(uint?)properties["System.FilePlaceholderStatus"];

			return ToCloudDriveSyncStatus(syncStatus);
		}

		private static async Task<IDictionary<string, object>?> TryRetrieveFolderRowPropertiesAsync(BaseStorageFolder folder)
		{
			if (folder.Properties is null)
				return null;

			try
			{
				return await folder.Properties.RetrievePropertiesAsync(FolderRowProperties);
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static CloudDriveSyncStatus ToCloudDriveSyncStatus(int? syncStatus)
		{
			if (syncStatus is null || !Enum.IsDefined(typeof(CloudDriveSyncStatus), syncStatus))
				return CloudDriveSyncStatus.Unknown;

			return (CloudDriveSyncStatus)syncStatus;
		}

		private async Task<FilesystemResult<IDictionary<string, object>>?> GetExtraProperties(IStorageItem matchingStorageItem)
		{
			if (matchingStorageItem is BaseStorageFile file && file.Properties != null)
				return await FilesystemTasks.Wrap(() => file.Properties.RetrievePropertiesAsync((string[])["System.Image.Dimensions", "System.Media.Duration", "System.FileVersion"]).AsTask());

			else if (matchingStorageItem is BaseStorageFolder folder && folder.Properties != null)
				return await FilesystemTasks.Wrap(() => folder.Properties.RetrievePropertiesAsync(FolderStorageProperties).AsTask());

			return null;
		}

		private async Task WatchForStorageFolderChangesAsync(BaseStorageFolder? rootFolder)
		{
			if (rootFolder is null)
				return;

			await Task.Run(() =>
			{
				var options = new QueryOptions()
				{
					FolderDepth = FolderDepth.Shallow,
					IndexerOption = IndexerOption.OnlyUseIndexerAndOptimizeForIndexedProperties
				};

				options.SetPropertyPrefetch(PropertyPrefetchOptions.None, null);
				options.SetThumbnailPrefetch(ThumbnailMode.ListView, 0, ThumbnailOptions.ReturnOnlyIfCached);

				if (rootFolder.AreQueryOptionsSupported(options))
				{
					var itemQueryResult = rootFolder.CreateItemQueryWithOptions(options).ToStorageItemQueryResult()
						?? throw new InvalidOperationException("The folder query could not be converted to a storage query.");

					itemQueryResult.ContentsChanged += ItemQueryResult_ContentsChanged;

					// Just get one item to start getting notifications
					var watchedItemsOperation = itemQueryResult.GetItemsAsync(0, 1);

					watcherCTS.Token.Register(() =>
					{
						itemQueryResult.ContentsChanged -= ItemQueryResult_ContentsChanged;
						watchedItemsOperation?.Cancel();
					});
				}
			});
		}

		private void WatchForWin32FolderChanges(string? folderPath)
		{
			if (!Directory.Exists(folderPath))
				return;

			// NOTE: Suppressed NullReferenceException caused by EnableRaisingEvents
			SafetyExtensions.IgnoreExceptions(() =>
			{
				watcher = new FileSystemWatcher
				{
					Path = folderPath,
					Filter = "*.*",
					NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName
				};

				watcher.Created += DirectoryWatcher_Changed;
				watcher.Deleted += DirectoryWatcher_Changed;
				watcher.Renamed += DirectoryWatcher_Changed;
				watcher.EnableRaisingEvents = true;
			}, App.Logger);
		}

		private async void DirectoryWatcher_Changed(object sender, FileSystemEventArgs e)
		{
			Debug.WriteLine($"Directory watcher event: {e.ChangeType}, {e.FullPath}");

			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				RefreshItems(null);
			});
		}

		private async void ItemQueryResult_ContentsChanged(IStorageQueryResultBase sender, object args)
		{
			// Query options have to be reapplied otherwise old results are returned
			var options = new QueryOptions()
			{
				FolderDepth = FolderDepth.Shallow,
				IndexerOption = IndexerOption.OnlyUseIndexerAndOptimizeForIndexedProperties
			};

			options.SetPropertyPrefetch(PropertyPrefetchOptions.None, null);
			options.SetThumbnailPrefetch(ThumbnailMode.ListView, 0, ThumbnailOptions.ReturnOnlyIfCached);

			sender.ApplyNewQueryOptions(options);

			await dispatcherQueue.EnqueueOrInvokeAsync(() =>
			{
				RefreshItems(null);
			});
		}

		// Opens a folder to read its changes with DirectoryChangesReader
		private static IntPtr OpenWatchHandle(string path)
			=> Win32PInvoke.CreateFileFromApp(path, 1, 1 | 2 | 4,
				IntPtr.Zero, 3, (uint)Win32PInvoke.File_Attributes.BackupSemantics | (uint)Win32PInvoke.File_Attributes.Overlapped, IntPtr.Zero);

		// Closes the handle of a folder that isn't watched after all, without waiting for it to open
		private void CloseUnusedWatchHandle()
		{
			Interlocked.Exchange(ref watchHandleTask, null)?.ContinueWith(t =>
			{
				if (t.Result.ToInt64() != -1)
					Win32PInvoke.CloseHandle(t.Result);
			}, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
		}

		private void WatchForDirectoryChanges(string path, CloudDriveSyncStatus syncStatus, IntPtr hWatchDir)
		{
			// Enumeration is fire-and-forget; don't set up a watcher on a disposed view model.
			if (isDisposed)
				return;

			Debug.WriteLine($"WatchForDirectoryChanges: {path}");
			if (hWatchDir.ToInt64() == -1)
				return;

			var hasSyncStatus = syncStatus != CloudDriveSyncStatus.NotSynced && syncStatus != CloudDriveSyncStatus.Unknown;

			aProcessQueueAction ??= Task.Run(() => ProcessOperationQueueAsync(watcherCTS.Token, hasSyncStatus));

			var notifyFilters = FILE_NOTIFY_CHANGE_DIR_NAME | FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_SIZE;

			if (hasSyncStatus)
				notifyFilters |= FILE_NOTIFY_CHANGE_ATTRIBUTES;

			if (UserSettingsService.FoldersSettingsService.AreAlternateStreamsVisible)
				notifyFilters |= FILE_NOTIFY_CHANGE_STREAM_NAME | FILE_NOTIFY_CHANGE_STREAM_SIZE | FILE_NOTIFY_CHANGE_STREAM_WRITE;

			var reader = new DirectoryChangesReader(hWatchDir, false, (uint)notifyFilters, changes =>
			{
				// Nothing is returned when more changes occurred than the buffer can hold
				if (changes.IsEmpty)
				{
					QueueLostChanges(path);
					return;
				}

				foreach (var (action, name) in ReadChanges(changes))
					operationQueue.Enqueue((action, Path.Combine(path, name)));

				operationEvent.Set();
			});

			// The reader closes the handle from here on
			watchHandleTask = null;

			watcherCTS.Token.Register(() =>
			{
				reader.Stop();
				operationQueue.Clear();
			});

			reader.Start();

			// Changes made while the folder was loading raised no notification
			QueueLostChanges(path);
		}

		// Reads the action and the relative name of each change record
		private static List<(uint Action, string Name)> ReadChanges(ReadOnlySpan<byte> changes)
		{
			var result = new List<(uint, string)>();
			var offset = 0;
			while (true)
			{
				// FILE_NOTIFY_INFORMATION: NextEntryOffset, Action and FileNameLength, then the name
				var record = changes[offset..];
				var nextEntryOffset = MemoryMarshal.Read<uint>(record);
				var action = MemoryMarshal.Read<uint>(record[4..]);
				var nameLength = MemoryMarshal.Read<uint>(record[8..]);
				result.Add((action, new string(MemoryMarshal.Cast<byte, char>(record.Slice(12, (int)nameLength)))));

				if (nextEntryOffset == 0)
					return result;

				offset += (int)nextEntryOffset;
			}
		}

		// Not a system action, queued by the watcher for the changes it had no notification for
		private const uint FILE_ACTION_LOST_CHANGES = 0xFFFFFFFE;

		// Changes made while the folder was loading or that overflowed the watcher's buffer raise no notification
		private void QueueLostChanges(string path)
		{
			// A slow share shouldn't be listed a second time
			if (DriveHelpers.IsNetworkPath(path))
				return;

			operationQueue.Enqueue((FILE_ACTION_LOST_CHANGES, path));
			operationEvent.Set();
		}

		// The watcher of a folder that was left can still queue changes
		private bool IsShownFolder(string path)
		{
			var currentPath = CurrentFolder?.ItemPath;
			if (string.Equals(path.TrimPath(), currentPath.TrimPath(), StringComparison.OrdinalIgnoreCase))
				return true;

			return App.LibraryManager.TryGetLibrary(currentPath, out var library) &&
				library.Folders.Any(x => string.Equals(x.TrimPath(), path.TrimPath(), StringComparison.OrdinalIgnoreCase));
		}

		private (List<string> AddedPaths, List<string> RemovedPaths) GetLostChanges(string path)
		{
			// A library also lists the items of its other folders
			var loadedPaths = filesAndFolders.ToList()
				.Select(x => x.GetRequiredPath())
				.Where(x => string.Equals(Path.GetDirectoryName(x).TrimPath(), path.TrimPath(), StringComparison.OrdinalIgnoreCase))
				.ToList();
			var loadedNames = loadedPaths.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
			var showHiddenItems = UserSettingsService.FoldersSettingsService.ShowHiddenItems;

			// A folder deleted before or during the listing has no items
			var directory = new DirectoryInfo(path);
			HashSet<string> currentNames;
			try
			{
				currentNames = directory.Exists
					? directory.EnumerateFileSystemInfos()
						.Where(x => showHiddenItems || !x.Attributes.HasFlag(FileAttributes.Hidden))
						.Select(x => x.Name)
						.ToHashSet(StringComparer.Ordinal)
					: new HashSet<string>(StringComparer.Ordinal);
			}
			catch (Exception ex) when (ex is DirectoryNotFoundException || (ex is UnauthorizedAccessException && !Directory.Exists(path)))
			{
				// A folder pending deletion fails the listing with ERROR_ACCESS_DENIED
				currentNames = new HashSet<string>(StringComparer.Ordinal);
			}
			catch (UnauthorizedAccessException)
			{
				// Nothing can be known about a folder that denies listing, so the list is kept
				return ([], []);
			}

			// Names are compared with their case so that a change of case is seen as a rename
			var currentNamesIgnoringCase = currentNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
			var addedPaths = currentNames.Where(x => !loadedNames.Contains(x)).Select(x => Path.Combine(path, x)).ToList();

			// Alternate streams are listed as items but aren't directory entries
			var removedPaths = loadedPaths
				.Where(x => !currentNames.Contains(Path.GetFileName(x)) && (currentNamesIgnoringCase.Contains(Path.GetFileName(x)) || !Path.Exists(x)))
				.ToList();

			return (addedPaths, removedPaths);
		}

		private void WatchForGitChanges()
		{
			// Enumeration is fire-and-forget; don't set up a watcher on a disposed view model.
			if (isDisposed)
				return;

			var hWatchDir = OpenWatchHandle(GitDirectory!);
			if (hWatchDir.ToInt64() == -1)
				return;

			gitProcessQueueAction ??= Task.Run(() => ProcessGitChangesQueueAsync(watcherCTS.Token));

			var notifyFilters = FILE_NOTIFY_CHANGE_DIR_NAME | FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_SIZE | FILE_NOTIFY_CHANGE_CREATION;

			var reader = new DirectoryChangesReader(hWatchDir, true, (uint)notifyFilters, changes =>
			{
				// The repository is checked again when more changes occurred than the buffer can hold
				if (changes.IsEmpty)
					gitChangesQueue.Enqueue(FILE_ACTION_LOST_CHANGES);
				else
					foreach (var (action, _) in ReadChanges(changes))
						gitChangesQueue.Enqueue(action);

				gitChangedEvent.Set();
			});

			watcherCTS.Token.Register(() =>
			{
				reader.Stop();
				gitChangesQueue.Clear();
			});

			reader.Start();
		}

		private static async Task<bool> WaitForEventAsync(AsyncManualResetEvent resetEvent, int millisecondsTimeout, CancellationToken cancellationToken)
		{
			if (millisecondsTimeout != Timeout.Infinite)
				return await resetEvent.WaitAsync(millisecondsTimeout, cancellationToken);

			await resetEvent.WaitAsync(cancellationToken);
			return true;
		}

		private async Task ProcessGitChangesQueueAsync(CancellationToken cancellationToken)
		{
			const int DELAY = 200;
			var sampler = new IntervalSampler(100);
			int changes = 0;

			try
			{
				while (!cancellationToken.IsCancellationRequested)
				{
					// Only a pending report needs a wake-up, so an unchanged repository costs no timer
					if (await WaitForEventAsync(gitChangedEvent, changes != 0 ? DELAY : Timeout.Infinite, cancellationToken))
					{
						gitChangedEvent.Reset();
						while (gitChangesQueue.TryDequeue(out var _))
							++changes;
					}

					if (changes != 0 && sampler.CheckNow())
					{
						await dispatcherQueue.EnqueueOrInvokeAsync(() => GitDirectoryUpdated?.Invoke(null, null!));
						changes = 0;
					}
				}
			}
			catch { }
		}

		private async Task ProcessOperationQueueAsync(CancellationToken cancellationToken, bool hasSyncStatus)
		{
			const uint FILE_ACTION_ADDED = 0x00000001;
			const uint FILE_ACTION_REMOVED = 0x00000002;
			const uint FILE_ACTION_MODIFIED = 0x00000003;
			const uint FILE_ACTION_RENAMED_OLD_NAME = 0x00000004;
			const uint FILE_ACTION_RENAMED_NEW_NAME = 0x00000005;
			const uint FILE_ACTION_ADDED_STREAM = 0x00000006;
			const uint FILE_ACTION_REMOVED_STREAM = 0x00000007;
			const uint FILE_ACTION_MODIFIED_STREAM = 0x00000008;

			// Not a system action, requeued by the stream cases below
			const uint FILE_ACTION_RECHECK_STREAM = 0xFFFFFFFF;

			const int UPDATE_BATCH_SIZE = 32;
			var sampler = new IntervalSampler(200);
			var updateQueue = new Queue<string>();

			var anyEdits = false;
			ListedItem? lastItemAdded = null;
			var rand = Guid.NewGuid();

			// Call when any edits have occurred
			async Task HandleChangesOccurredAsync()
			{
				anyEdits = false;

				// Sorting replaces the item list, so it must not overlap loading another folder
				try
				{
					await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
				}
				catch (OperationCanceledException)
				{
					return;
				}

				try
				{
					if (cancellationToken.IsCancellationRequested)
						return;

					await OrderFilesAndFoldersAsync();
				}
				finally
				{
					enumFolderSemaphore.Release();
				}

				await ApplyFilesAndFoldersChangesAsync();

				if (lastItemAdded is not null)
				{
					await RequestSelectionAsync([lastItemAdded]);
					lastItemAdded = null;
				}
			}

			try
			{
				while (!cancellationToken.IsCancellationRequested)
				{
					// Only pending edits or updates need a wake-up, so an unchanged folder costs no timer
					if (await WaitForEventAsync(operationEvent, anyEdits || updateQueue.Count > 0 ? 200 : Timeout.Infinite, cancellationToken))
					{
						operationEvent.Reset();

						while (operationQueue.TryDequeue(out var operation))
						{
							if (cancellationToken.IsCancellationRequested)
								break;

							try
							{
								switch (operation.Action)
								{
									case FILE_ACTION_ADDED:
									case FILE_ACTION_RENAMED_NEW_NAME:
										lastItemAdded = await AddFileOrFolderAsync(operation.FileName, cancellationToken);
										if (lastItemAdded is not null)
											anyEdits = true;
										break;

									case FILE_ACTION_MODIFIED:
										if (!updateQueue.Contains(operation.FileName))
											updateQueue.Enqueue(operation.FileName);
										break;

									case FILE_ACTION_REMOVED:
										// Changing only the case of a name is reported as a deletion before the rename, while the item still exists
										if (Path.Exists(operation.FileName))
											break;

										var itemRemoved = await RemoveFileOrFolderAsync(operation.FileName);
										if (itemRemoved is not null)
											anyEdits = true;
										break;

									case FILE_ACTION_RENAMED_OLD_NAME:
										// Pair OLD_NAME with the following NEW_NAME so the item can be updated
										// in place and stay at its current position instead of jumping to a new
										// sorted slot after a rename (issue #4214). Leaving anyEdits false skips
										// OrderFilesAndFoldersAsync; PropertyChanged keeps the visible name in sync.
										if (operationQueue.TryPeek(out var nextOp) && nextOp.Action == FILE_ACTION_RENAMED_NEW_NAME &&
											filesAndFolders.ToList().FirstOrDefault(x => x.GetRequiredPath().Equals(operation.FileName, StringComparison.OrdinalIgnoreCase)) is { } renamed)
										{
											operationQueue.TryDequeue(out _);
											var newPath = nextOp.FileName;
											var oldPath = operation.FileName;

											// A rescan can already list the new name
											if (filesAndFolders.ToList().Any(x => x != renamed && x.GetRequiredPath().Equals(newPath, StringComparison.OrdinalIgnoreCase)))
											{
												anyEdits |= await RemoveFileOrFolderAsync(oldPath) is not null;
												break;
											}

											var newExtension = Path.GetExtension(newPath);
											var isFile = renamed.PrimaryItemAttribute == StorageItemTypes.File || renamed.IsArchive;
											var isExtensionChanged = isFile && !newExtension.Equals(Path.GetExtension(oldPath), StringComparison.OrdinalIgnoreCase);
											var newTypeName = isExtensionChanged ? FileTypesHelper.GetLocalizedTypeName(newExtension) : null;

											await dispatcherQueue.EnqueueOrInvokeAsync(() =>
											{
												renamed.ItemPath = newPath;
												renamed.ItemNameRaw = Path.GetFileName(newPath);
												renamed.ItemFile = null;
												if (isFile)
													renamed.FileExtension = newExtension;

												if (isExtensionChanged)
												{
													renamed.ItemType = string.IsNullOrEmpty(newTypeName) ? $"{newExtension.Trim('.')} {Strings.File.GetLocalizedResource()}".Trim() : newTypeName;
													// The file loads the new type's properties again
													renamed.ImageDimensions = renamed.FileVersion = renamed.MediaDuration = null;
												}

												foreach (var adsItem in filesAndFolders.OfType<AlternateStreamItem>().Where(x => x.MainStreamPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase)))
													adsItem.ItemPath = $"{newPath}:{adsItem.ItemNameRaw}";
											});

											// The icon, size and extended properties depend on the extension
											if (isExtensionChanged)
											{
												updateQueue.Enqueue(newPath);
												_ = LoadExtendedItemPropertiesAsync(renamed);
											}
										}
										else
										{
											var itemRenamedOld = await RemoveFileOrFolderAsync(operation.FileName);
											if (itemRenamedOld is not null)
												anyEdits = true;
										}
										break;

									case FILE_ACTION_LOST_CHANGES:
										if (!IsShownFolder(operation.FileName))
											break;

										var (addedPaths, removedPaths) = GetLostChanges(operation.FileName);
										foreach (var removedPath in removedPaths)
										{
											if (cancellationToken.IsCancellationRequested || !IsShownFolder(operation.FileName))
												break;

											anyEdits |= await RemoveFileOrFolderAsync(removedPath) is not null;
										}

										foreach (var addedPath in addedPaths)
										{
											if (cancellationToken.IsCancellationRequested || !IsShownFolder(operation.FileName))
												break;

											if (await AddFileOrFolderAsync(addedPath, cancellationToken) is { } itemAdded)
											{
												lastItemAdded = itemAdded;
												anyEdits = true;
											}
										}
										break;

									case FILE_ACTION_ADDED_STREAM:
									case FILE_ACTION_REMOVED_STREAM:
									case FILE_ACTION_MODIFIED_STREAM:
									case FILE_ACTION_RECHECK_STREAM:
										{
											if (await SyncAlternateStreamsAsync(operation.FileName))
											{
												anyEdits = true;
											}
											else if (operation.Action != FILE_ACTION_RECHECK_STREAM)
											{
												// The notification can arrive before the change is visible on disk
												var streamPath = operation.FileName;
												_ = Task.Delay(500, cancellationToken).ContinueWith(_ =>
												{
													operationQueue.Enqueue((FILE_ACTION_RECHECK_STREAM, streamPath));
													operationEvent.Set();
												}, TaskContinuationOptions.OnlyOnRanToCompletion);
											}

											break;
										}
								}
							}
							catch (Exception ex)
							{
								App.Logger.LogWarning(ex, ex.Message);
							}

							if (anyEdits && sampler.CheckNow())
								await HandleChangesOccurredAsync();
						}

						var itemsToUpdate = new List<string>();
						for (var i = 0; i < UPDATE_BATCH_SIZE && updateQueue.Count > 0; i++)
							itemsToUpdate.Add(updateQueue.Dequeue());

						await UpdateFilesOrFoldersAsync(itemsToUpdate, hasSyncStatus);
					}

					if (updateQueue.Count > 0)
					{
						var itemsToUpdate = new List<string>();
						for (var i = 0; i < UPDATE_BATCH_SIZE && updateQueue.Count > 0; i++)
							itemsToUpdate.Add(updateQueue.Dequeue());

						await UpdateFilesOrFoldersAsync(itemsToUpdate, hasSyncStatus);
					}

					if (anyEdits && sampler.CheckNow())
						await HandleChangesOccurredAsync();
				}
			}
			catch
			{
				// Prevent disposed cancellation token
			}

			Debug.WriteLine("aProcessQueueAction done: {0}", rand);
		}

		public Task<ListedItem?> AddFileOrFolderFromShellFile(ShellFileItem item)
		{
			return
				item.IsFolder ?
				UniversalStorageEnumerator.AddFolderAsync(ShellStorageFolder.FromShellItem(item), currentStorageFolder, addFilesCTS.Token) :
				UniversalStorageEnumerator.AddFileAsync(ShellStorageFile.FromShellItem(item), currentStorageFolder, addFilesCTS.Token);
		}

		private async Task AddFileOrFolderAsync(ListedItem? item, CancellationToken cancellationToken = default, string? parentPath = null)
		{
			if (item is null)
				return;

			try
			{
				await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			// The folder may have been left while waiting
			if (cancellationToken.IsCancellationRequested || (parentPath is not null && !IsShownFolder(parentPath)))
			{
				enumFolderSemaphore.Release();
				return;
			}

			if (!filesAndFolders.ToList().Any(x => x.GetRequiredPath().Equals(item.GetRequiredPath(), StringComparison.OrdinalIgnoreCase))) // Avoid adding duplicate items
			{
				filesAndFolders.Add(item);

				if (UserSettingsService.FoldersSettingsService.AreAlternateStreamsVisible)
				{
					// New file added, enumerate ADS
					foreach (var ads in Win32Helper.GetAlternateStreams(item.GetRequiredPath()))
					{
						var adsItem = Win32StorageEnumerator.GetAlternateStream(ads, item);
						filesAndFolders.Add(adsItem);
					}
				}
			}

			enumFolderSemaphore.Release();
		}

		private async Task<ListedItem?> AddFileOrFolderAsync(string fileOrFolderPath, CancellationToken cancellationToken = default)
		{
			FINDEX_INFO_LEVELS findInfoLevel = FINDEX_INFO_LEVELS.FindExInfoBasic;
			var additionalFlags = FIND_FIRST_EX_CASE_SENSITIVE;

			IntPtr hFile = FindFirstFileExFromApp(fileOrFolderPath, findInfoLevel, out WIN32_FIND_DATA findData, FINDEX_SEARCH_OPS.FindExSearchNameMatch, IntPtr.Zero,
												  additionalFlags);
			if (hFile.ToInt64() == -1)
			{
				// If we cannot find the file (probably since it doesn't exist anymore) simply exit without adding it
				return null;
			}

			FindClose(hFile);

			var isSystem = ((FileAttributes)findData.dwFileAttributes & FileAttributes.System) == FileAttributes.System;
			var isHidden = ((FileAttributes)findData.dwFileAttributes & FileAttributes.Hidden) == FileAttributes.Hidden;
			var startWithDot = findData.cFileName.StartsWith('.');
			if ((isHidden &&
			   (!UserSettingsService.FoldersSettingsService.ShowHiddenItems ||
			   (isSystem && !UserSettingsService.FoldersSettingsService.ShowProtectedSystemFiles))) ||
			   (startWithDot && !UserSettingsService.FoldersSettingsService.ShowDotFiles))
			{
				// Do not add to file list if hidden/system attribute is set and system/hidden file are not to be shown
				return null;
			}

			var parentPath = Directory.GetParent(fileOrFolderPath)?.FullName
				?? throw new InvalidOperationException("The added item does not have a parent directory.");

			ListedItem? listedItem;

			// FILE_ATTRIBUTE_DIRECTORY
			if ((findData.dwFileAttributes & 0x10) > 0)
				listedItem = await Win32StorageEnumerator.GetFolder(findData, parentPath, IsValidGitDirectory, addFilesCTS.Token);
			else
				listedItem = await Win32StorageEnumerator.GetFile(findData, parentPath, IsValidGitDirectory, addFilesCTS.Token);

			if (listedItem is null)
				return null;

			await AddFileOrFolderAsync(listedItem, cancellationToken, parentPath);

			return cancellationToken.IsCancellationRequested || !IsShownFolder(parentPath) ? null : listedItem;
		}

		private async Task<(ListedItem Item, CloudDriveSyncStatus? SyncStatus, long? Size, DateTimeOffset Created, DateTimeOffset Modified)?> GetFileOrFolderUpdateInfoAsync(ListedItem item, bool hasSyncStatus)
		{
			IStorageItem? storageItem = null;
			if (item.PrimaryItemAttribute == StorageItemTypes.File)
				storageItem = (await GetFileFromPathAsync(item.GetRequiredPath())).Result;
			else if (item.PrimaryItemAttribute == StorageItemTypes.Folder)
				storageItem = (await GetFolderFromPathAsync(item.GetRequiredPath())).Result;

			if (storageItem is not null)
			{
				CloudDriveSyncStatus? syncStatus = hasSyncStatus ? await CheckCloudDriveSyncStatusAsync(storageItem) : null;
				long? size = null;
				DateTimeOffset created = default, modified = default;

				if (storageItem.IsOfType(StorageItemTypes.File))
				{
					var file = storageItem.AsBaseStorageFile()
						?? throw new InvalidOperationException("The storage item reported a file type but is not a storage file.");

					var properties = await file.GetBasicPropertiesAsync();
					size = (long)properties.Size;
					modified = properties.DateModified;
					created = properties.DateCreated;
				}
				else if (storageItem.IsOfType(StorageItemTypes.Folder))
				{
					var folder = storageItem.AsBaseStorageFolder()
						?? throw new InvalidOperationException("The storage item reported a folder type but is not a storage folder.");

					var properties = await folder.GetBasicPropertiesAsync();
					size = item.IsArchive ? (long)properties.Size : null;
					modified = properties.DateModified;
					created = properties.DateCreated;
				}

				return (item, syncStatus, size, created, modified);
			}

			return null;
		}

		private async Task UpdateFilesOrFoldersAsync(IEnumerable<string> paths, bool hasSyncStatus)
		{
			foreach (var path in paths)
			{
				var item = filesAndFolders.ToList().FirstOrDefault(x => x.GetRequiredPath().Equals(path, StringComparison.OrdinalIgnoreCase));
				if (item is not null && item.NeedsDelayedThumbnailLoad)
				{
					App.Logger.LogInformation("FILE_ACTION_MODIFIED thumbnail retry triggered [{Id}] '{Extension}'.", path.GetHashCode(), Path.GetExtension(path));

					// Removing the entry takes ownership; a concurrent continuation that lost the
					// race sees its entry gone and backs off without touching the disposed source
					if (thumbnailRetryDebounce.TryRemove(path, out var existingCts))
					{
						existingCts.Cancel();
						existingCts.Dispose();
					}

					var debounceCts = new CancellationTokenSource();
					var debounceToken = debounceCts.Token;
					thumbnailRetryDebounce[path] = debounceCts;

					_ = Task.Delay(500, debounceToken)
						.ContinueWith(_ =>
						{
							if (!thumbnailRetryDebounce.TryRemove(new KeyValuePair<string, CancellationTokenSource>(path, debounceCts)))
								return Task.CompletedTask;

							debounceCts.Dispose();

							item.NeedsDelayedThumbnailLoad = false;
							return LoadThumbnailAsync(item, debounceToken);
						}, debounceToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
						.Unwrap();
				}
			}

			try
			{
				await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			try
			{
				var matchingItems = filesAndFolders.ToList().Where(x => paths.Any(p => p.Equals(x.ItemPath, StringComparison.OrdinalIgnoreCase))).ToList();
				var results = await Task.WhenAll(matchingItems.Select(x => SafetyExtensions.IgnoreExceptions(() => GetFileOrFolderUpdateInfoAsync(x, hasSyncStatus), App.Logger)));
				await Task.WhenAll(matchingItems.Select(ShellPropertyValueLoader.ReloadAsync));
				// A modified file on a share loads its properties again when next shown, as the next row reload did before
				var modifiedShareFiles = await Task.Run(() => results.Where(x => x is { } r && r.Item.ImageDimensions is not null &&
					r.Item.ItemDateModifiedReal != r.Modified && DriveHelpers.IsNetworkStorageItem(r.Item.GetRequiredPath())).Select(x => x!.Value.Item).ToHashSet());

				await dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					var itemsRegrouped = false;

					foreach (var result in results)
					{
						if (result is not null)
						{
							var item = result.Value.Item;
							if (modifiedShareFiles.Contains(item))
								item.ImageDimensions = item.FileVersion = item.MediaDuration = null;
							item.ItemDateModifiedReal = result.Value.Modified;
							item.ItemDateCreatedReal = result.Value.Created;

							if (result.Value.SyncStatus is not null)
								item.SyncStatusUI = CloudDriveSyncStatusUI.FromCloudDriveSyncStatus(result.Value.SyncStatus.Value);

							if (result.Value.Size is not null)
							{
								item.FileSizeBytes = result.Value.Size.Value;
								item.FileSize = item.FileSizeBytes.ToSizeString();
							}

							// Move the item to its correct group when the updated properties change
							// its group key, e.g. when the date modified is restored after
							// extracting an archive, see #14461
							itemsRegrouped |= FilesAndFolders.UpdateItemGroup(item);
						}
					}

					// Sort the changed groups and their position among the other groups
					if (itemsRegrouped)
					{
						// Suppress the multi-item Replace notifications raised while sorting,
						// which the XAML list controls cannot process, and fire a single Reset
						FilesAndFolders.BeginBulkOperation();
						try
						{
							OrderGroups();
						}
						finally
						{
							FilesAndFolders.EndBulkOperation();
						}
					}
				},
				Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
			}
			finally
			{
				enumFolderSemaphore.Release();
			}
		}

		public async Task<ListedItem?> RemoveFileOrFolderAsync(string path)
		{
			try
			{
				await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return null;
			}

			try
			{
				var matchingItem = filesAndFolders.ToList().FirstOrDefault(x => x.GetRequiredPath().Equals(path, StringComparison.OrdinalIgnoreCase));

				if (matchingItem is not null)
				{
					filesAndFolders.Remove(matchingItem);

					if (thumbnailRetryDebounce.TryRemove(matchingItem.GetRequiredPath(), out var debounceCts))
					{
						debounceCts.Cancel();
						debounceCts.Dispose();
					}

					if (UserSettingsService.FoldersSettingsService.AreAlternateStreamsVisible)
					{
						// Main file is removed, remove connected ADS
						foreach (var adsItem in filesAndFolders.ToArray().Where(x => x is AlternateStreamItem ads && ads.MainStreamPath.Equals(matchingItem.ItemPath, StringComparison.OrdinalIgnoreCase)))
							filesAndFolders.Remove(adsItem);
					}

					return matchingItem;
				}
			}
			finally
			{
				enumFolderSemaphore.Release();
			}

			return null;
		}

		public async Task RefreshAlternateStreamsAsync(string streamPath)
		{
			if (await SyncAlternateStreamsAsync(streamPath))
			{
				await OrderFilesAndFoldersAsync();
				await ApplyFilesAndFoldersChangesAsync();
			}
		}

		private Task<bool> SyncAlternateStreamsAsync(string streamPath)
		{
			// Streams are named "<file>:<stream>", a colon before the last separator is the drive colon
			var separatorIndex = streamPath.LastIndexOf(':');
			if (separatorIndex <= streamPath.LastIndexOf('\\'))
				return Task.FromResult(false);

			return SyncAlternateStreamsForFileAsync(streamPath.Substring(0, separatorIndex));
		}

		private async Task<bool> SyncAlternateStreamsForFileAsync(string mainStreamPath)
		{
			if (!UserSettingsService.FoldersSettingsService.AreAlternateStreamsVisible)
				return false;

			try
			{
				await enumFolderSemaphore.WaitAsync(semaphoreCTS.Token);
			}
			catch (OperationCanceledException)
			{
				return false;
			}

			try
			{
				var items = filesAndFolders.ToArray();
				var mainItem = items.FirstOrDefault(x => x is not AlternateStreamItem && x.GetRequiredPath().Equals(mainStreamPath, StringComparison.OrdinalIgnoreCase));
				if (mainItem is null)
					return false;

				// Opening a stream raises more stream notifications, so only enumerate them
				var onDisk = Win32Helper.GetAlternateStreams(mainStreamPath)
					.Select(ads => Win32StorageEnumerator.GetAlternateStream(ads, mainItem))
					.ToDictionary(x => x.GetRequiredPath(), StringComparer.OrdinalIgnoreCase);

				var anyChanges = false;
				var resizedItems = new List<(ListedItem Item, ListedItem Current)>();

				foreach (var adsItem in items.OfType<AlternateStreamItem>().Where(x => x.MainStreamPath.Equals(mainStreamPath, StringComparison.OrdinalIgnoreCase)))
				{
					if (!onDisk.Remove(adsItem.GetRequiredPath(), out var current))
					{
						filesAndFolders.Remove(adsItem);
						anyChanges = true;
					}
					else if (current.FileSizeBytes != adsItem.FileSizeBytes)
					{
						resizedItems.Add((adsItem, current));
					}
				}

				foreach (var adsItem in onDisk.Values)
				{
					filesAndFolders.Add(adsItem);
					anyChanges = true;
				}

				if (resizedItems.Count > 0)
				{
					await dispatcherQueue.EnqueueOrInvokeAsync(() =>
					{
						foreach (var (item, current) in resizedItems)
						{
							item.FileSizeBytes = current.FileSizeBytes;
							item.FileSize = current.FileSize;
						}
					});
				}

				return anyChanges;
			}
			finally
			{
				enumFolderSemaphore.Release();
			}
		}

		public async Task AddSearchResultsToCollectionAsync(ObservableCollection<ListedItem> searchItems, string currentSearchPath)
		{
			filesAndFolders.Clear();
			filesAndFolders.AddRange(searchItems);

			await OrderFilesAndFoldersAsync();
			await ApplyFilesAndFoldersChangesAsync();
		}

		public async Task SearchAsync(FolderSearch search)
		{
			var loadId = ++itemLoadId;
			if (LoadState is ItemLoadState.Completed)
				LoadState = ItemLoadState.None;

			ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.Starting });

			CancelSearch();
			var currentSearchCTS = searchCTS = new CancellationTokenSource();
			var token = currentSearchCTS.Token;
			filesAndFolders.Clear();
			LoadState = ItemLoadState.Enumerating;
			IsSearchResults = true;
			HasNoWatcher = true;
			await ApplyFilesAndFoldersChangesAsync();
			EmptyTextType = EmptyTextType.None;

			SearchHeaderTitle = !string.IsNullOrEmpty(search.Query)
				? string.Format(Strings.SearchResultsFor.GetLocalizedResource(), search.Query)
				: string.Empty;

			// Load the header icon alongside the search instead of before it
			if (SearchIconBitmapImage is null)
				_ = LoadSearchIconAsync();

			ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.InProgress });

			if (UserSettingsService.GeneralSettingsService.EnableNaturalLanguageSearch &&
				search.Query is { } query && await NaturalLanguageSearch.TryTranslateToAqsAsync(query, token) is { } aqs)
				search.Query = $"${aqs}";

			// Stops late ticks from appending after the final apply
			using var tickCTS = CancellationTokenSource.CreateLinkedTokenSource(token);
			var tickToken = tickCTS.Token;
			void Search_SearchTick(object? sender, IReadOnlyList<ListedItem> newItems) => _ = AppendSearchResultsAsync(newItems, tickToken);

			var results = new List<ListedItem>();
			search.DispatcherQueue = dispatcherQueue;
			search.SearchTick += Search_SearchTick;
			await search.SearchAsync(results, token);
			search.SearchTick -= Search_SearchTick;
			tickCTS.Cancel();

			if (!token.IsCancellationRequested)
			{
				await PreloadIconsAsync(results);
				filesAndFolders = new ConcurrentCollection<ListedItem>(results);

				await OrderFilesAndFoldersAsync();
				await ApplyFilesAndFoldersChangesAsync();
			}

			// A newer search owns the loading state
			if (ReferenceEquals(searchCTS, currentSearchCTS))
			{
				ItemLoadStatusChanged?.Invoke(this, new ItemLoadStatusChangedEventArgs() { Status = ItemLoadStatusChangedEventArgs.ItemLoadStatus.Complete });
				if (itemLoadId == loadId)
					LoadState = ItemLoadState.Completed;
				else
					EndEnumeration();
			}
		}

		private async Task LoadSearchIconAsync()
		{
			SearchIconBitmapImage ??= await UIHelpers.GetSearchIconResource();
		}

		private async Task AppendSearchResultsAsync(IReadOnlyList<ListedItem> newItems, CancellationToken token)
		{
			try
			{
				await bulkOperationSemaphore.WaitAsync(token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			try
			{
				await PreloadIconsAsync(newItems);
				await dispatcherQueue.EnqueueOrInvokeAsync(() =>
				{
					if (token.IsCancellationRequested)
						return;

					filesAndFolders.AddRange(newItems);
					foreach (var item in newItems)
						pendingSearchResults.Enqueue(item);

					var filter = FilesAndFoldersFilter;
					var appendedCount = 0;
					while (appendedCount < MaxSearchResultsAppendedPerTick && pendingSearchResults.TryDequeue(out var item))
					{
						if (!MatchesFilter(item, filter))
							continue;

						FilesAndFolders.Add(item);
						appendedCount++;
					}

					UpdateEmptyTextType();
					DirectoryInfoUpdated?.Invoke(this, EventArgs.Empty);
				});
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, ex.Message);
			}
			finally
			{
				bulkOperationSemaphore.Release();
			}
		}

		private async Task PreloadIconsAsync(IEnumerable<ListedItem> items)
		{
			var iconSize = GetPreloadIconSize();
			foreach (var item in items)
				item.PreloadedIconData ??= await iconCacheService.GetIconAsync(item.ItemPath, item.IsFolder ? null : item.FileExtension, item.IsFolder, iconSize);
		}

		public void CancelSearch()
		{
			searchCTS?.Cancel();
		}

		public void UpdateDateDisplay()
		{
			App.Logger.LogDebug($"UpdateDateDisplay: itemCount={filesAndFolders.Count}");

			var formatChanges = Volatile.Read(ref dateFormatChanges);
			var passStart = DateTimeOffset.Now;

			// A relative label turns into a fixed date after a week, so labels that were already fixed at the last pass can't change.
			// Labels formatted since a format change, or after the clock was moved back, are checked again.
			var finalBefore = UserSettingsService.GeneralSettingsService.DateTimeFormat == DateTimeFormats.Application &&
				formatChanges == lastDateDisplayFormatChanges &&
				lastDateDisplayUpdate is { } lastUpdate && passStart >= lastUpdate
					? lastDateDisplayUpdate
					: null;

			foreach (var item in filesAndFolders)
			{
				if (finalBefore is { } since && item.AreDateLabelsFinal(since))
					continue;

				if (item.IsRealChanges)
					item.UpdateReal();
			}

			lastDateDisplayUpdate = passStart;
			lastDateDisplayFormatChanges = formatChanges;
		}

		public void Dispose()
		{
			if (isDisposed)
				return;

			isDisposed = true;
			CancelLoadAndClearFiles();
			StopWatchingForLocationRestoration();
			filterDebounceCS?.Cancel();
			networkAvailabilityCTS?.Dispose();
			semaphoreCTS.Cancel();
			searchCTS?.Cancel();
			updateTagGroupCTS?.Cancel();
			App.Logger.LogInformation($"ShellViewModel.Dispose: CurrentFolder={LogPathHelper.RedactPath(CurrentFolder?.ItemPath)}");

			StorageTrashBinService.Watcher.ItemAdded -= RecycleBinItemCreatedAsync;
			StorageTrashBinService.Watcher.ItemDeleted -= RecycleBinItemDeletedAsync;
			StorageTrashBinService.Watcher.RefreshRequested -= RecycleBinRefreshRequestedAsync;
			UserSettingsService.OnSettingChangedEvent -= UserSettingsService_OnSettingChangedEvent;
			fileTagsSettingsService.OnSettingImportedEvent -= FileTagsSettingsService_OnSettingUpdated;
			fileTagsSettingsService.OnTagsUpdated -= FileTagsSettingsService_OnSettingUpdated;
			folderSizeProvider.SizeChanged -= FolderSizeProvider_SizeChanged;
			folderSettings.LayoutModeChangeRequested -= LayoutModeChangeRequested;
			App.ServerChanged -= App_ServerChanged;

			addFilesCTS.Cancel();
			loadPropsCTS.Cancel();
			loadPropsCTS.Dispose();

			// Cancel but don't dispose: fire-and-forget watcher setup may still read watcherCTS.Token,
			// which throws once disposed. Cancel() still fires the handle-releasing callbacks.
			watcherCTS.Cancel();
			SearchIconBitmapImage = null;
			currentStorageFolder = null;
		}
	}

	public sealed class PageTypeUpdatedEventArgs
	{
		public bool IsTypeCloudDrive { get; set; }

		public bool IsTypeRecycleBin { get; set; }

		public bool IsTypeGitRepository { get; set; }

		public bool IsTypeSearchResults { get; set; }
	}

	public sealed class WorkingDirectoryModifiedEventArgs : EventArgs
	{
		public string? Path { get; set; }

		public string? Name { get; set; }

		public bool IsLibrary { get; set; }
	}

	public sealed class ItemLoadStatusChangedEventArgs : EventArgs
	{
		public enum ItemLoadStatus
		{
			Starting,
			InProgress,
			Complete
		}

		public ItemLoadStatus Status { get; set; }

		/// <summary>
		/// This property may not be provided consistently if Status is not Complete
		/// </summary>
		public string? PreviousDirectory { get; set; }

		/// <summary>
		/// This property may not be provided consistently if Status is not Complete
		/// </summary>
		public string? Path { get; set; }
	}

	public enum GitProperties
	{
		None,
		Status,
		Commit,
		All,
	}
}
