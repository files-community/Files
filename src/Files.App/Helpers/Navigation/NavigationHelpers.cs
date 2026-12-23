// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using Windows.Storage;
using Windows.Storage.Search;
using Windows.System;
using WinRT;
using Windows.Win32;

namespace Files.App.Helpers
{
	public static class NavigationHelpers
	{
		private static readonly IGeneralSettingsService GeneralSettingsService = Ioc.Default.GetRequiredService<IGeneralSettingsService>();

		private static readonly IWindowsRecentItemsService WindowsRecentItemsService = Ioc.Default.GetRequiredService<IWindowsRecentItemsService>();
		private static MainPageViewModel MainPageViewModel { get; } = Ioc.Default.GetRequiredService<MainPageViewModel>();
		private static DrivesViewModel DrivesViewModel { get; } = Ioc.Default.GetRequiredService<DrivesViewModel>();
		private static INetworkService NetworkService { get; } = Ioc.Default.GetRequiredService<INetworkService>();

		/// <summary>
		/// Opens the path in a new tab.
		/// </summary>
		/// <param name="path">The path to open in a new tab.</param>
		/// <param name="switchToNewTab">Indicates whether to switch to the new tab.</param>
		/// <returns></returns>
		public static Task OpenPathInNewTab(string? path, bool switchToNewTab)
		{
			return AddNewTabByPathAsync(typeof(ShellPanesPage), path, switchToNewTab);
		}

		/// <summary>
		/// Opens the path in a new tab and automatically switches to the newly
		/// created tab if configured in settings.
		/// </summary>
		/// <param name="path">The path to open in a new tab.</param>
		/// <returns></returns>
		public static Task OpenPathInNewTab(string? path)
		{
			return AddNewTabByPathAsync(typeof(ShellPanesPage), path, GeneralSettingsService.AlwaysSwitchToNewlyOpenedTab);
		}

		public static Task AddNewTabAsync()
		{
			return AddNewTabByPathAsync(typeof(ShellPanesPage), "Home", true);
		}

		public static async Task AddNewTabByPathAsync(Type type, string? path, bool switchToNewTab, int atIndex = -1)
		{
			if (string.IsNullOrEmpty(path))
			{
				path = "Home";
			}
			// Support drives launched through jump list by stripping away the question mark at the end.
			else if (path.EndsWith("\\?", StringComparison.Ordinal))
			{
				path = path.Remove(path.Length - 1);
			}

			var tabItem = new TabBarItem()
			{
				Header = GetInitialTabHeader(path),
				IconSource = GetInitialTabIcon(path),
				Description = GetInitialTabHeader(path),
				ToolTipText = path,
				NavigationParameter = new TabBarItemParameter()
				{
					InitialPageType = type,
					NavigationParameter = path
				}
			};

			tabItem.ContentChanged += Control_ContentChanged;

			var index = atIndex == -1 ? MainPageViewModel.AppInstances.Count : atIndex;

			MainPageViewModel.AppInstances.Insert(index, tabItem);

			if (switchToNewTab)
				App.AppModel.TabStripSelectedIndex = index;

			await SafetyExtensions.IgnoreExceptions(() => UpdateTabInfoAsync(tabItem, path), App.Logger);
		}

		public static async Task AddNewTabByParamAsync(Type type, object? tabViewItemArgs, int atIndex = -1, bool switchToNewTab = true)
		{
			var tabItem = new Files.App.UserControls.TabBar.TabBarItem()
			{
				Header = GetInitialTabHeader(tabViewItemArgs),
				IconSource = GetInitialTabIcon(tabViewItemArgs),
				Description = GetInitialTabHeader(tabViewItemArgs),
				ToolTipText = tabViewItemArgs as string
			};

			tabItem.NavigationParameter = new TabBarItemParameter()
			{
				InitialPageType = type,
				NavigationParameter = tabViewItemArgs
			};

			tabItem.ContentChanged += Control_ContentChanged;

			var index = atIndex == -1 ? MainPageViewModel.AppInstances.Count : atIndex;
			MainPageViewModel.AppInstances.Insert(index, tabItem);

			if (switchToNewTab)
				App.AppModel.TabStripSelectedIndex = index;

			await SafetyExtensions.IgnoreExceptions(() => UpdateTabInfoAsync(tabItem, tabViewItemArgs), App.Logger);
		}

		private static string GetInitialTabHeader(object? navigationArg)
		{
			if (navigationArg is PaneNavigationArguments panes)
			{
				if (!string.IsNullOrEmpty(panes.LeftPaneNavPathParam) && !string.IsNullOrEmpty(panes.RightPaneNavPathParam))
					return $"{GetInitialTabHeader(panes.LeftPaneNavPathParam)} | {GetInitialTabHeader(panes.RightPaneNavPathParam)}";
				return GetInitialTabHeader(panes.LeftPaneNavPathParam ?? panes.RightPaneNavPathParam);
			}

			if (navigationArg is string libraryPath && libraryPath.EndsWith(ShellLibraryItem.EXTENSION, StringComparison.OrdinalIgnoreCase))
			{
				var name = Path.GetFileNameWithoutExtension(libraryPath);
				var localizedName = name.GetLocalizedResource();
				return string.IsNullOrEmpty(localizedName) ? name : localizedName;
			}

			return navigationArg switch
			{
				null or "" or "Home" => Strings.Home.GetLocalizedResource(),
				"Settings" => Strings.Settings.GetLocalizedResource(),
				"ReleaseNotes" => Strings.ReleaseNotes.GetLocalizedResource(),
				string path => ShellHelpers.GetShellNameFromPath(Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path),
				_ => string.Empty,
			};
		}

		private static IconSource GetInitialTabIcon(object? navigationArg)
		{
			if (navigationArg is PaneNavigationArguments panes)
				return GetInitialTabIcon(string.IsNullOrEmpty(panes.LeftPaneNavPathParam) ? panes.RightPaneNavPathParam : panes.LeftPaneNavPathParam);

			return new FontIconSource
			{
				Glyph = navigationArg switch
				{
					null or "" or "Home" => "\uE80F",
					"Settings" => "\uE713",
					_ => "\uE8B7",
				},
			};
		}

		private static async Task UpdateTabInfoAsync(TabBarItem tabItem, object? navigationArg)
		{
			tabItem.AllowStorageItemDrop = true;

			(string? Header, IconSource? Icon, string? ToolTip) result = default;
			if (navigationArg is PaneNavigationArguments paneArgs)
			{
				if (!string.IsNullOrEmpty(paneArgs.LeftPaneNavPathParam) && !string.IsNullOrEmpty(paneArgs.RightPaneNavPathParam))
				{
					var leftTabInfo = await GetSelectedTabInfoAsync(paneArgs.LeftPaneNavPathParam);
					var rightTabInfo = await GetSelectedTabInfoAsync(paneArgs.RightPaneNavPathParam);
					result = ($"{leftTabInfo.tabLocationHeader} | {rightTabInfo.tabLocationHeader}",
						leftTabInfo.tabIcon,
						$"{leftTabInfo.toolTipText} | {rightTabInfo.toolTipText}");
				}
				else
				{
					result = await GetSelectedTabInfoAsync(
						string.IsNullOrEmpty(paneArgs.LeftPaneNavPathParam)
							? string.IsNullOrEmpty(paneArgs.RightPaneNavPathParam)
								? string.Empty
								: paneArgs.RightPaneNavPathParam
							: paneArgs.LeftPaneNavPathParam);
				}
			}
			else if (navigationArg is string pathArgs)
			{
				result = await GetSelectedTabInfoAsync(pathArgs);
			}

			// Don't update tabItem if the contents of the tab have already changed
			if (result.Item1 is not null && tabItem.ContentFrame is not null)
			{
				var navigationParameter = tabItem.NavigationParameter?.NavigationParameter
					?? throw new InvalidOperationException("The tab does not have a navigation parameter.");

				var a1 = navigationParameter is PaneNavigationArguments pna1 ? pna1 : new PaneNavigationArguments() { LeftPaneNavPathParam = navigationParameter as string };
				var a2 = navigationArg is PaneNavigationArguments pna2 ? pna2 : new PaneNavigationArguments() { LeftPaneNavPathParam = navigationArg as string };

				if (a1.LeftPaneNavPathParam == a2.LeftPaneNavPathParam && a1.RightPaneNavPathParam == a2.RightPaneNavPathParam)
				{
					tabItem.Description = result.Item1;
					tabItem.IconSource = result.Item2;
					tabItem.ToolTipText = result.Item3;
					RefreshTabPathHints();
				}
			}
		}

		internal static void RefreshTabPathHints()
		{
			foreach (var group in MainPageViewModel.AppInstances
				.Where(t => !string.IsNullOrEmpty(t.Description))
				.GroupBy(t => t.Description!, StringComparer.OrdinalIgnoreCase))
			{
				var tabs = group.ToArray();

				foreach (var t in tabs)
					t.Header = t.Description;

				if (tabs.Length < 2 || tabs[0].Description!.Contains(" | "))
					continue;

				var hints = tabs.ToDictionary(t => t, t => AncestorHints(t.ToolTipText));

				foreach (var tab in tabs)
				{
					for (var d = 0; d < hints[tab].Length; d++)
					{
						if (tabs.All(t => t == tab || d >= hints[t].Length || hints[t][d] != hints[tab][d]))
						{
							tab.Header = $"{hints[tab][d]}\\{tab.Description}";
							break;
						}
					}
				}
			}
		}

		private static string[] AncestorHints(string? path)
		{
			var result = new List<string>();

			try
			{
				var root = (PathNormalization.GetPathRoot(path) ?? "").TrimEnd('\\', '/');
				var prefix = root.Length >= 2 && root[1] == ':'
					? $"{char.ToUpperInvariant(root[0])}:\\..."
					: root.Length > 0 ? $"{root}\\..." : "...";

				var dir = path?.TrimEnd('\\', '/');
				while ((dir = Path.GetDirectoryName(dir)) is not null
					&& Path.GetFileName(dir) is { Length: > 0 } seg)
				{
					result.Add($"{prefix}\\{seg}");
				}
			}
			catch (ArgumentException) { }

			return result.ToArray();
		}

		public static async Task<ImageSource?> GetIconForPathAsync(string? path)
		{
			ImageSource? imageSource;
			if (string.IsNullOrEmpty(path) || path == "Home")
			{
				var iconPath = SidebarSectionIcons.For(SectionType.Home)
					?? throw new InvalidOperationException("The Home sidebar icon is not configured.");
				imageSource = new BitmapImage(new Uri(iconPath));
			}
			else if (path == "ReleaseNotes")
				imageSource = new BitmapImage(new Uri(AppLifecycleHelper.AppIconPath));
			else if (path == "Settings")
				// Settings uses its own animated icon in the sidebar, so we intentionally skip a file-based icon here.
				imageSource = null;
			else if (WSLDistroManager.TryGetDistro(path, out WslDistroItem? wslDistro) && path.Equals(wslDistro.Path))
				imageSource = new BitmapImage(wslDistro.Icon);
			else
			{
				var normalizedPath = PathNormalization.NormalizePath(path);
				var matchingCloudDrive = CloudDrivesManager.Drives.FirstOrDefault(x => normalizedPath.Equals(PathNormalization.NormalizePath(x.Path), StringComparison.OrdinalIgnoreCase));
				imageSource = matchingCloudDrive?.Icon;

				if (imageSource is null)
				{
					var result = await FileThumbnailHelper.GetIconAsync(
						path,
						Constants.ShellIconSizes.Small,
						true,
						IconOptions.ReturnIconOnly);

					if (result is not null)
						imageSource = await result.ToBitmapAsync();
				}
			}

			return imageSource;
		}

		[DynamicWindowsRuntimeCast(typeof(ImageIconSource))]
		public static async Task<(string? tabLocationHeader, IconSource tabIcon, string toolTipText)> GetSelectedTabInfoAsync(string currentPath)
		{
			string? tabLocationHeader;
			IconSource iconSource = new ImageIconSource();
			string toolTipText = currentPath;

			if (string.IsNullOrEmpty(currentPath) || currentPath == "Home")
			{
				tabLocationHeader = Strings.Home.GetLocalizedResource();
				((ImageIconSource)iconSource).ImageSource = new BitmapImage(new Uri(SidebarSectionIcons.For(SectionType.Home)!));
			}
			else if (currentPath == "ReleaseNotes")
			{
				tabLocationHeader = Strings.ReleaseNotes.GetLocalizedResource();
				((ImageIconSource)iconSource).ImageSource = new BitmapImage(new Uri(AppLifecycleHelper.AppIconPath));
			}
			else if (currentPath == "Settings")
			{
				tabLocationHeader = Strings.Settings.GetLocalizedResource();
				iconSource = new FontIconSource() { Glyph = "\uE713" };
				toolTipText = Strings.Settings.GetLocalizedResource();
			}
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.DesktopPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.Desktop.GetLocalizedResource();
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.DownloadsPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.Downloads.GetLocalizedResource();
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.RecycleBin.GetLocalizedResource();
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.MyComputerPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.ThisPC.GetLocalizedResource();
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.NetworkFolderPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.Network.GetLocalizedResource();
			else if (currentPath.Equals(Constants.UserEnvironmentPaths.LibrariesFolderPath, StringComparison.OrdinalIgnoreCase))
				tabLocationHeader = Strings.SidebarLibraries.GetLocalizedResource();
			else if (App.LibraryManager.TryGetLibrary(currentPath, out var library))
			{
				var libraryName = System.IO.Path.GetFileNameWithoutExtension(library.Path)
					?? throw new InvalidOperationException("The library does not have a file name.");
				var libName = libraryName.GetLocalizedResource();
				// If localized string is empty use the library name.
				tabLocationHeader = string.IsNullOrEmpty(libName) ? library.Text : libName;
			}
			else if (WSLDistroManager.TryGetDistro(currentPath, out WslDistroItem? wslDistro) && currentPath.Equals(wslDistro.Path))
			{
				tabLocationHeader = wslDistro.Text;
				((ImageIconSource)iconSource).ImageSource = new BitmapImage(wslDistro.Icon);
			}
			else
			{
				var normalizedCurrentPath = PathNormalization.NormalizePath(currentPath);
				var matchingCloudDrive = CloudDrivesManager.Drives.FirstOrDefault(x => normalizedCurrentPath.Equals(PathNormalization.NormalizePath(x.Path), StringComparison.OrdinalIgnoreCase));
				if (matchingCloudDrive is not null)
				{
					((ImageIconSource)iconSource).ImageSource = matchingCloudDrive.Icon;
					tabLocationHeader = matchingCloudDrive.Text;
				}
				else if (PathNormalization.NormalizePath(PathNormalization.GetPathRoot(currentPath)) == normalizedCurrentPath) // If path is a drive's root
				{
					var matchingDrive = NetworkService.Computers.Cast<DriveItem>().FirstOrDefault(netDrive => normalizedCurrentPath.Contains(
						PathNormalization.NormalizePath(netDrive.GetRequiredPath()),
						StringComparison.OrdinalIgnoreCase));
					matchingDrive ??= DrivesViewModel.Drives.Cast<DriveItem>().FirstOrDefault(drive => normalizedCurrentPath.Contains(
						PathNormalization.NormalizePath(drive.GetRequiredPath()),
						StringComparison.OrdinalIgnoreCase));
					tabLocationHeader = matchingDrive is not null ? matchingDrive.Text : normalizedCurrentPath;
				}
				else
				{
					tabLocationHeader = currentPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Split('\\', StringSplitOptions.RemoveEmptyEntries).Last();

					var rootItem = await FilesystemTasks.WrapNullable(() => DriveHelpers.GetRootFromPathAsync(currentPath));
					if (rootItem)
					{
						if (BenchToggles.LookupNarrow)
						{
							var displayName = await Task.Run(async () => (await FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFolderFromPathAsync(currentPath, rootItem.Result))).Result?.DisplayName);
							if (!string.IsNullOrEmpty(displayName))
								tabLocationHeader = displayName;
						}
						else
						{
						var currentFolderResult = await FilesystemTasks.WrapNullable(() => StorageFileExtensions.DangerousGetFolderFromPathAsync(currentPath, rootItem.Result));
						if (currentFolderResult.Result is { } currentFolder && !string.IsNullOrEmpty(currentFolder.DisplayName))
							tabLocationHeader = currentFolder.DisplayName;
						}
					}
				}
			}

			if (iconSource is ImageIconSource imageIcon && imageIcon.ImageSource is null)
			{
				var result = await FileThumbnailHelper.GetIconAsync(
					currentPath,
					Constants.ShellIconSizes.Small,
					true,
					IconOptions.ReturnIconOnly);

				if (result is not null)
					imageIcon.ImageSource = await result.ToBitmapAsync();
			}

			return (tabLocationHeader, iconSource is ImageIconSource { ImageSource: null } ? GetInitialTabIcon(currentPath) : iconSource, toolTipText);
		}

		public static async Task UpdateInstancePropertiesAsync(object? navigationArg)
		{
			await SafetyExtensions.IgnoreExceptions(async () =>
			{
				string? windowTitle = string.Empty;
				if (navigationArg is PaneNavigationArguments paneArgs)
				{
					if (!string.IsNullOrEmpty(paneArgs.LeftPaneNavPathParam) && !string.IsNullOrEmpty(paneArgs.RightPaneNavPathParam))
					{
						var leftTabInfo = await GetSelectedTabInfoAsync(paneArgs.LeftPaneNavPathParam);
						var rightTabInfo = await GetSelectedTabInfoAsync(paneArgs.RightPaneNavPathParam);
						windowTitle = $"{leftTabInfo.tabLocationHeader} | {rightTabInfo.tabLocationHeader}";
					}
					else
						(windowTitle, _, _) = await GetSelectedTabInfoAsync(paneArgs.LeftPaneNavPathParam ?? string.Empty);
				}
				else if (navigationArg is string pathArgs)
					(windowTitle, _, _) = await GetSelectedTabInfoAsync(pathArgs);

				if (navigationArg == MainPageViewModel.SelectedTabItem?.NavigationParameter?.NavigationParameter)
					MainWindow.Instance.AppWindow.Title = $"{windowTitle} - Files";
			});
		}

		public static async void Control_ContentChanged(object? sender, TabBarItemParameter e)
		{
			if (sender is null)
				return;

			var matchingTabItem = MainPageViewModel.AppInstances.SingleOrDefault(x => x == (TabBarItem)sender);
			if (matchingTabItem is null)
				return;

			await UpdateTabInfoAsync(matchingTabItem, e.NavigationParameter);
		}

		public static Task<bool> OpenPathInNewWindowAsync(string? path)
		{
			if (string.IsNullOrWhiteSpace(path))
				return Task.FromResult(false);

			var folderUri = new Uri($"files-bench:?folder={Uri.EscapeDataString(path)}");

			return Launcher.LaunchUriAsync(folderUri).AsTask();
		}

		public static Task<bool> OpenTabInNewWindowAsync(string tabArgs, int? dropX = null, int? dropY = null)
		{
			var drop = dropX is int x && dropY is int y ? $"&x={x}&y={y}" : "";
			return Launcher.LaunchUriAsync(new Uri($"files-bench:?tab={Uri.EscapeDataString(tabArgs)}{drop}")).AsTask();
		}

		public static void OpenInSecondaryPane(IShellPage associatedInstance, ListedItem listedItem, ShellPaneArrangement arrangement = ShellPaneArrangement.None)
		{
			if (associatedInstance is null || listedItem is null)
				return;

			var targetPath = (listedItem as IShortcutItem)?.TargetPath;
			var path = !string.IsNullOrEmpty(targetPath) ? targetPath : listedItem.GetRequiredPath();
			associatedInstance.PaneHolder?.OpenSecondaryPane(path, arrangement);
		}

		public static Task LaunchNewWindowAsync()
		{
			return Launcher.LaunchUriAsync(new Uri("files-bench:?window=")).AsTask();
		}

		public static async Task OpenSelectedItemsAsync(IShellPage associatedInstance, bool openViaApplicationPicker = false)
		{
			var shellViewModel = associatedInstance.ShellViewModel;

			// Don't open files and folders inside recycle bin
			if (shellViewModel is null ||
				associatedInstance.SlimContentPage?.SelectedItems is null)
			{
				return;
			}
			var workingDirectory = shellViewModel.WorkingDirectory
				?? throw new InvalidOperationException("The shell page does not have a working directory.");
			if (workingDirectory.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.Ordinal))
				return;

			var forceOpenInNewTab = false;
			var selectedItems = associatedInstance.SlimContentPage.SelectedItems.ToList();
			var opened = false;

			// If multiple files are selected, open them together
			if (!openViaApplicationPicker &&
				selectedItems.Count > 1 &&
				selectedItems.All(x => x.PrimaryItemAttribute == StorageItemTypes.File && !x.IsExecutable && !x.IsShortcut))
			{
				opened = await Win32Helper.InvokeWin32ComponentAsync(string.Join('|', selectedItems.Select(x => x.ItemPath)), associatedInstance);
			}

			if (opened)
				return;

			foreach (ListedItem item in selectedItems)
			{
				var type = item.PrimaryItemAttribute == StorageItemTypes.Folder && !(openViaApplicationPicker && item.IsArchive)
					? FilesystemItemType.Directory
					: FilesystemItemType.File;

				var itemPath = item.GetRequiredPath();
				await OpenPath(itemPath, associatedInstance, type, false, openViaApplicationPicker, forceOpenInNewTab: forceOpenInNewTab);

				if (type == FilesystemItemType.Directory)
					forceOpenInNewTab = true;
			}
		}

		public static async Task OpenItemsWithExecutableAsync(IShellPage associatedInstance, IEnumerable<IStorageItemWithPath> items, string executablePath)
		{
			var shellViewModel = associatedInstance.ShellViewModel;

			// Don't open files and folders inside recycle bin
			if (shellViewModel is null ||
				associatedInstance.SlimContentPage is null)
				return;
			var workingDirectory = shellViewModel.WorkingDirectory
				?? throw new InvalidOperationException("The shell page does not have a working directory.");
			if (workingDirectory.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.Ordinal))
				return;

			var arguments = string.Join(" ", items.Select(item => $"\"{item.Path}\""));
			await Win32Helper.InvokeWin32ComponentAsync(executablePath, associatedInstance, arguments);
		}

		/// <summary>
		/// Navigates to a directory or opens file
		/// </summary>
		/// <param name="path">The path to navigate to or open</param>
		/// <param name="associatedInstance">The instance associated with view</param>
		/// <param name="itemType"></param>
		/// <param name="openSilent">Determines whether history of opened item is saved (... to Recent Items/Windows Timeline/opening in background)</param>
		/// <param name="openViaApplicationPicker">Determines whether open file using application picker</param>
		/// <param name="selectItems">List of filenames that are selected upon navigation</param>
		/// <param name="forceOpenInNewTab">Open folders in a new tab regardless of the "OpenFoldersInNewTab" option</param>
		public static async Task<bool> OpenPath(string path, IShellPage associatedInstance, FilesystemItemType? itemType = null, bool openSilent = false, bool openViaApplicationPicker = false, IEnumerable<string>? selectItems = null, string? args = default, bool forceOpenInNewTab = false)
		{
			if (associatedInstance?.ShellViewModel is null)
				return false;

			if (path.StartsWith("tag:"))
			{
				if (!forceOpenInNewTab)
				{
					associatedInstance.NavigateToPath(path, new NavigationArguments()
					{
						IsSearchResultPage = true,
						SearchPathParam = "Home",
						SearchQuery = path,
						AssociatedTabInstance = associatedInstance,
						NavPathParam = path
					});
				}
				else
				{
					await NavigationHelpers.OpenPathInNewTab(path, true);
				}

				return true;
			}

			string? previousDir = associatedInstance.ShellViewModel.WorkingDirectory;

			var fileAttributes = Win32Helper.GetFileAttributes(path);
			bool isDirectory = fileAttributes.HasFlag(System.IO.FileAttributes.Directory);

			var shortcutInfo = new ShellLinkItem();

			if (!isDirectory && FileExtensionHelpers.IsShortcutOrUrlFile(path))
			{
				var shInfo = await FileOperationsHelpers.ParseLinkAsync(path);

				if (shInfo is null)
					return false;

				itemType = shInfo.IsFolder ? FilesystemItemType.Directory : FilesystemItemType.File;

				shortcutInfo = shInfo;

				if (shortcutInfo.InvalidTarget)
				{
					if (await DialogDisplayHelper.ShowDialogAsync(DynamicDialogFactory.GetFor_ShortcutNotFound(shortcutInfo.TargetPath)) != DynamicDialogResult.Primary)
						return false;

					// Delete shortcut
					var shortcutItem = StorageHelpers.FromPathAndType(path, FilesystemItemType.File);
					await associatedInstance.FilesystemHelpers.DeleteItemAsync(shortcutItem, DeleteConfirmationPolicies.Never, false, true);
				}
			}
			else if (fileAttributes.HasFlag(System.IO.FileAttributes.ReparsePoint))
			{
				if (!isDirectory &&
					Win32Helper.GetWin32FindDataForPath(path, out var findData) &&
					findData.dwReserved0 == PInvoke.IO_REPARSE_TAG_SYMLINK)
				{
					shortcutInfo.TargetPath = Win32Helper.ParseSymLink(path);
				}
				itemType ??= isDirectory ? FilesystemItemType.Directory : FilesystemItemType.File;
			}
			else if (fileAttributes.HasFlag(System.IO.FileAttributes.Hidden))
			{
				itemType = isDirectory ? FilesystemItemType.Directory : FilesystemItemType.File;
			}
			else if (itemType is null)
			{
				itemType = await StorageHelpers.GetTypeFromPath(path);
			}

			FilesystemResult opened = (FilesystemResult)false;
			switch (itemType)
			{
				case FilesystemItemType.Library:
					opened = await OpenLibrary(path, associatedInstance, selectItems, forceOpenInNewTab);
					break;

				case FilesystemItemType.Directory:
					opened = await OpenDirectory(path, associatedInstance, selectItems, shortcutInfo, forceOpenInNewTab, fileAttributes.HasFlag(System.IO.FileAttributes.Hidden));
					break;

				case FilesystemItemType.File:
					// Starts the screensaver in full-screen mode
					if (FileExtensionHelpers.IsScreenSaverFile(path))
						args += "/s";

					opened = await OpenFile(path, associatedInstance, shortcutInfo, openViaApplicationPicker, args);
					break;
			}

			if (opened.ErrorCode == FileSystemStatusCode.NotFound && !openSilent)
			{
				await DialogDisplayHelper.ShowDialogAsync(Strings.FileNotFoundDialogTitle.GetLocalizedResource(), Strings.FileNotFoundDialogText.GetLocalizedResource());
				associatedInstance.ToolbarViewModel.CanRefresh = false;
				associatedInstance.ShellViewModel?.RefreshItems(previousDir);
			}

			return opened;
		}

		private static async Task<FilesystemResult> OpenLibrary(string path, IShellPage associatedInstance, IEnumerable<string>? selectItems, bool forceOpenInNewTab)
		{
			IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();

			var opened = (FilesystemResult)false;
			bool isHiddenItem = Win32Helper.HasFileAttribute(path, System.IO.FileAttributes.Hidden);
			if (isHiddenItem)
			{
				await OpenPath(forceOpenInNewTab, UserSettingsService.FoldersSettingsService.OpenFoldersInNewTab, path, associatedInstance);
				opened = (FilesystemResult)true;
			}
			else if (App.LibraryManager.TryGetLibrary(path, out var library))
			{
				opened = (FilesystemResult)await library.CheckDefaultSaveFolderAccess();
				if (opened)
					await OpenPathAsync(forceOpenInNewTab, UserSettingsService.FoldersSettingsService.OpenFoldersInNewTab, path, library.Text, associatedInstance, selectItems);
			}
			return opened;
		}

		private static async Task<FilesystemResult> OpenDirectory(string path, IShellPage associatedInstance, IEnumerable<string>? selectItems, ShellLinkItem shortcutInfo, bool forceOpenInNewTab, bool isHiddenItem)
		{
			IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();

			var opened = (FilesystemResult)false;
			bool isShortcut = FileExtensionHelpers.IsShortcutOrUrlFile(path);

			if (isShortcut)
			{
				if (string.IsNullOrEmpty(shortcutInfo.TargetPath))
				{
					await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance);
					opened = (FilesystemResult)true;
				}
				else
				{
					await OpenPath(forceOpenInNewTab, UserSettingsService.FoldersSettingsService.OpenFoldersInNewTab, shortcutInfo.TargetPath, associatedInstance, selectItems);
					opened = (FilesystemResult)true;
				}
			}
			else if (isHiddenItem)
			{
				await OpenPath(forceOpenInNewTab, UserSettingsService.FoldersSettingsService.OpenFoldersInNewTab, path, associatedInstance);
				opened = (FilesystemResult)true;
			}
			else
			{
				if (associatedInstance.ShellViewModel is not null)
				{
					opened = await associatedInstance.ShellViewModel.GetFolderWithPathFromPathAsync(path)
						.OnSuccess(async (childFolder) =>
						{
							var folder = childFolder!;
							// Add location to Recent Items List.
							// File.Exists distinguishes an archive root (real file on disk) from an inner path like "archive.zip\sub".
							await STATask.RunPooled(() =>
							{
								if (folder.Item is SystemStorageFolder ||
									(folder.Item is ZipStorageFolder && File.Exists(folder.Path)))
									return WindowsRecentItemsService.Add(folder.Path);

								return false;
							}, App.Logger);
						});
				}
				if (!opened)
					opened = (FilesystemResult)await Task.Run(() => FolderHelpers.CheckFolderAccessWithWin32(path));

				if (opened)
					await OpenPath(forceOpenInNewTab, UserSettingsService.FoldersSettingsService.OpenFoldersInNewTab, path, associatedInstance, selectItems);
				else
					await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance);
			}
			return opened;
		}

		private static async Task<FilesystemResult> OpenFile(string path, IShellPage associatedInstance, ShellLinkItem shortcutInfo, bool openViaApplicationPicker = false, string? args = default)
		{
			var opened = (FilesystemResult)false;
			bool isHiddenItem = Win32Helper.HasFileAttribute(path, System.IO.FileAttributes.Hidden);
			bool isShortcut = FileExtensionHelpers.IsShortcutOrUrlFile(path) || !string.IsNullOrEmpty(shortcutInfo.TargetPath);

			if (isShortcut)
			{
				// Empty or non-rooted shell target (e.g. a shell:appsfolder app): launch the .lnk so the shell activates it
				if (string.IsNullOrEmpty(shortcutInfo.TargetPath) || !Path.IsPathRooted(shortcutInfo.TargetPath))
				{
					await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
				}
				else
				{
					if (!FileExtensionHelpers.IsWebLinkFile(path) && associatedInstance.ShellViewModel is not null)
					{
						var childFileResult = await associatedInstance.ShellViewModel.GetFileWithPathFromPathAsync(shortcutInfo.TargetPath);
						// Add location to Recent Items List
						if (childFileResult.Result is { Item: SystemStorageFile } childFile)
							WindowsRecentItemsService.Add(childFile.Path);
					}
					await Win32Helper.InvokeWin32ComponentAsync(shortcutInfo.TargetPath, associatedInstance, $"{args} {shortcutInfo.Arguments}", shortcutInfo.RunAsAdmin, shortcutInfo.WorkingDirectory);
				}
				opened = (FilesystemResult)true;
			}
			else if (isHiddenItem)
			{
				await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
			}
			else
			{
				if (associatedInstance.ShellViewModel is not null)
				{
					var shellViewModel = associatedInstance.ShellViewModel;

					opened = await shellViewModel.GetFileWithPathFromPathAsync(path)
						.OnSuccess(async childFile =>
						{
							var file = childFile!;
							// Add location to Recent Items List
							if (file.Item is SystemStorageFile)
								WindowsRecentItemsService.Add(file.Path);

							if (openViaApplicationPicker)
							{
								var storageFile = file.Item
									?? throw new InvalidOperationException("The file cannot be opened with the application picker because it has no storage item.");

								LauncherOptions options = InitializeWithWindow(new LauncherOptions
								{
									DisplayApplicationPicker = true
								});
								if (!await Launcher.LaunchFileAsync(storageFile, options))
									await ContextMenu.InvokeVerb("openas", path);
							}
							else
							{
								var fileExtension = Path.GetExtension(path);

								// Use NeighboringFilesQuery to launch photos
								// The query options no longer work with the Windows 11 Photo App but they still work for Windows 10
								if (FileExtensionHelpers.IsImageFile(fileExtension))
								{
									//try using launcher first
									bool launchSuccess = false;

									// The Windows 11 Photos app ignores NeighboringFilesQuery when launched as default app.
									// Use the app URI only when this extension is associated with Microsoft Photos.
									if (FileAssociationHelpers.IsMicrosoftPhotosDefaultAssociation(fileExtension))
									{
										string uri = $"ms-photos:viewer?fileName={Uri.EscapeDataString(path)}";
										launchSuccess = await Launcher.LaunchUriAsync(new Uri(uri));
									}

									BaseStorageFileQueryResult? fileQueryResult = null;
									//Get folder to create a file query (to pass to apps like Photos, Movies & TV..., needed to scroll through the folder like what Windows Explorer does)
									var currentFolderResult = await shellViewModel.GetFolderFromPathAsync(PathNormalization.GetParentDir(path));
									if (!launchSuccess && currentFolderResult.Result is { } currentFolder)
									{
										QueryOptions queryOptions = new(CommonFileQuery.DefaultQuery, null);
										//We can have many sort entries
										SortEntry sortEntry = new()
										{
											AscendingOrder = associatedInstance.InstanceViewModel.FolderSettings.DirectorySortDirection == SortDirection.Ascending
										};
										//Basically we tell to the launched app to follow how we sorted the files in the directory.
										var sortOption = associatedInstance.InstanceViewModel.FolderSettings.DirectorySortOption;
										switch (sortOption)
										{
											case SortOption.Name:
												sortEntry.PropertyName = "System.ItemNameDisplay";
												queryOptions.SortOrder.Clear();
												queryOptions.SortOrder.Add(sortEntry);
												break;
											case SortOption.DateModified:
												sortEntry.PropertyName = "System.DateModified";
												queryOptions.SortOrder.Clear();
												queryOptions.SortOrder.Add(sortEntry);
												break;
											case SortOption.DateCreated:
												sortEntry.PropertyName = "System.DateCreated";
												queryOptions.SortOrder.Clear();
												queryOptions.SortOrder.Add(sortEntry);
												break;
											//Unfortunately this is unsupported | Remarks: https://learn.microsoft.com/uwp/api/windows.storage.search.queryoptions.sortorder?view=winrt-19041
											//case Enums.SortOption.Size:
											//sortEntry.PropertyName = "System.TotalFileSize";
											//queryOptions.SortOrder.Clear();
											//queryOptions.SortOrder.Add(sortEntry);
											//break;
											//Unfortunately this is unsupported | Remarks: https://learn.microsoft.com/uwp/api/windows.storage.search.queryoptions.sortorder?view=winrt-19041
											//case Enums.SortOption.FileType:
											//sortEntry.PropertyName = "System.FileExtension";
											//queryOptions.SortOrder.Clear();
											//queryOptions.SortOrder.Add(sortEntry);
											//break;
											//Handle unsupported
											default:
												//keep the default one in SortOrder IList
												break;
										}
										var options = InitializeWithWindow(new LauncherOptions());
										if (currentFolder.AreQueryOptionsSupported(queryOptions))
										{
											fileQueryResult = currentFolder.CreateFileQueryWithOptions(queryOptions);
											options.NeighboringFilesQuery = fileQueryResult.ToStorageFileQueryResult();
										}
										// Now launch file with options.
										if (file.Item is { } item &&
											(await FilesystemTasks.Wrap(() => item.ToStorageFileAsync().AsTask())).Result is { } storageItem)
										{
											launchSuccess = await Launcher.LaunchFileAsync(storageItem, options);
										}
									}
									if (!launchSuccess)
										await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
								}
								else if (file.Item is ZipStorageFile zipStorageFile)
								{
									var options = InitializeWithWindow(new LauncherOptions());
									var storageItem = (await FilesystemTasks.Wrap(() => zipStorageFile.ToStorageFileAsync().AsTask())).Result;
									if (storageItem is null)
									{
										await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
									}
									else if (!await Launcher.LaunchFileAsync(storageItem, options))
									{
										var pickerOptions = InitializeWithWindow(new LauncherOptions
										{
											DisplayApplicationPicker = true
										});
										if (!await Launcher.LaunchFileAsync(storageItem, pickerOptions))
											await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
									}
								}
								else
								{
									await Win32Helper.InvokeWin32ComponentAsync(path, associatedInstance, args);
								}
							}
						});
				}
			}
			return opened;
		}

		// WINUI3
		private static LauncherOptions InitializeWithWindow(LauncherOptions obj)
		{
			WinRT.Interop.InitializeWithWindow.Initialize(obj, MainWindow.Instance.WindowHandle);
			return obj;
		}

		private static Task OpenPath(bool forceOpenInNewTab, bool openFolderInNewTabSetting, string path, IShellPage associatedInstance, IEnumerable<string>? selectItems = null)
			=> OpenPathAsync(forceOpenInNewTab, openFolderInNewTabSetting, path, path, associatedInstance, selectItems);

		private static async Task OpenPathAsync(bool forceOpenInNewTab, bool openFolderInNewTabSetting, string path, string text, IShellPage associatedInstance, IEnumerable<string>? selectItems = null)
		{
			if (forceOpenInNewTab || openFolderInNewTabSetting)
			{
				await OpenPathInNewTab(text, true);
			}
			else
			{
				associatedInstance.ToolbarViewModel.PathControlDisplayText = text;
				associatedInstance.NavigateWithArguments(associatedInstance.InstanceViewModel.FolderSettings.GetLayoutType(path), new NavigationArguments()
				{
					NavPathParam = path,
					AssociatedTabInstance = associatedInstance,
					SelectItems = selectItems
				});
			}
		}
	}
}
