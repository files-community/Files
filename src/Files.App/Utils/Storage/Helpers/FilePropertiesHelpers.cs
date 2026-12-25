// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Views.Properties;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Collections.Concurrent;
using Windows.Graphics;
using Windows.Win32;
using WinRT;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Represents a helper class that helps users open and handle item properties window
	/// </summary>
	public static class FilePropertiesHelpers
	{
		private static IAppThemeModeService AppThemeModeService { get; } = Ioc.Default.GetRequiredService<IAppThemeModeService>();

		/// <summary>
		/// Get window handle (hWnd) of the given properties window instance
		/// </summary>
		/// <param name="w">Window instance</param>
		/// <returns></returns>
		public static nint GetWindowHandle(Window w)
			=> WinRT.Interop.WindowNative.GetWindowHandle(w);

		private static TaskCompletionSource? PropertiesWindowsClosingTCS;
		private static readonly BlockingCollection<WindowEx> WindowCache = [];

		/// <summary>
		/// Open properties window
		/// </summary>
		/// <param name="associatedInstance">Associated main window instance</param>
		public static void OpenPropertiesWindow(IShellPage associatedInstance)
		{
			if (associatedInstance is null)
				return;

			object item;

			var page = associatedInstance.SlimContentPage;

			// Item(s) selected
			if (page is not null && page.IsItemSelected)
			{
				// Selected item(s)
				item = page.SelectedItems?.Count is 1
					? page.SelectedItem!
					: page.SelectedItems!;
			}
			// No items selected
			else
			{
				// Instance's current folder
				var folder = associatedInstance.ShellViewModel?.CurrentFolder;
				if (folder is null)
					return;

				item = folder;

				var drivesViewModel = Ioc.Default.GetRequiredService<DrivesViewModel>();
				var drives = drivesViewModel.Drives;
				foreach (var drive in drives)
				{
					// Current folder is drive
					if (drive.Id.Equals(folder.ItemPath))
					{
						item = drive;
						break;
					}
				}
			}

			OpenPropertiesWindow(item, associatedInstance);
		}

		/// <summary>
		/// Open properties window with an explicitly specified item
		/// </summary>
		/// <param name="item">An item to view properties</param>
		/// <param name="associatedInstance">Associated main window instance</param>
		/// <param name="defaultPage">The page to show when opening the window</param>
		public static void OpenPropertiesWindow(object item, IShellPage associatedInstance, PropertiesNavigationViewItemType defaultPage = PropertiesNavigationViewItemType.General)
		{
			if (item is null || App.AppModel.IsMainWindowClosed)
				return;

			var frame = new Frame
			{
				RequestedTheme = AppThemeModeService.AppThemeMode
			};

			// A cached window may have been destroyed without a cancellable close, e.g. by
			// an aborted session end; its AppWindow property returns null, so discard it
			if (!WindowCache.TryTake(out var propertiesWindow) || propertiesWindow.AppWindow is null)
			{
				propertiesWindow = new(460, 550);
				propertiesWindow.Closed += PropertiesWindow_Closed;
			}

			var width = Math.Max(1, Convert.ToInt32(800 * App.AppModel.AppWindowDPI));
			var height = Math.Max(1, Convert.ToInt32(500 * App.AppModel.AppWindowDPI));

			propertiesWindow.AppWindow.Resize(new(width, height));
			propertiesWindow.IsMinimizable = false;
			propertiesWindow.IsMaximizable = false;
			propertiesWindow.Content = frame;
			propertiesWindow.SystemBackdrop = new AppSystemBackdrop(true);

			var appWindow = propertiesWindow.AppWindow;
			appWindow.Title = Strings.Properties.GetLocalizedResource();
			appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
			appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
			appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

			appWindow.SetIcon(AppLifecycleHelper.AppIconPath);

			frame.Navigate(
				typeof(MainPropertiesPage),
				new PropertiesPageNavigationParameter
				{
					CancellationTokenSource = new(),
					Parameter = item,
					AppInstance = associatedInstance,
					Window = propertiesWindow
				},
				new SuppressNavigationTransitionInfo());

			if (App.AppModel.IncrementPropertiesWindowCount() == 1)
				PropertiesWindowsClosingTCS = new();

			// WINUI3: Move window to cursor position
			PInvoke.GetCursorPos(out var pointerPosition);

			// Null when no display is available, e.g. while monitors are detached
			var displayArea = DisplayArea.GetFromPoint(new PointInt32(pointerPosition.X, pointerPosition.Y), DisplayAreaFallback.Nearest);
			if (displayArea is not null)
			{
				var appWindowPos = new PointInt32
				{
					X = displayArea.WorkArea.X
						+ Math.Max(0, Math.Min(displayArea.WorkArea.Width - appWindow.Size.Width, pointerPosition.X - displayArea.WorkArea.X)),
					Y = displayArea.WorkArea.Y
						+ Math.Max(0, Math.Min(displayArea.WorkArea.Height - appWindow.Size.Height, pointerPosition.Y - displayArea.WorkArea.Y)),
				};

				appWindow.Move(appWindowPos);
			}

			ShowWhenContentRendered(propertiesWindow, frame);

			(frame.Content as MainPropertiesPage)?.TryNavigateToPage(defaultPage);
		}

		/// <summary>
		/// Shows the window once its content has rendered, so it doesn't appear black at first (#19248)
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private static void ShowWhenContentRendered(WindowEx window, Frame frame)
		{
			var content = frame.Content as FrameworkElement;
			var uncloakTimer = window.DispatcherQueue.CreateTimer();
			var isUncloaked = false;
			var framesToRender = 2;

			void Uncloak()
			{
				if (isUncloaked)
					return;

				isUncloaked = true;
				uncloakTimer.Stop();
				CompositionTarget.Rendering -= CompositionTarget_Rendering;
				window.Closed -= Window_Closed;
				if (content is not null)
					content.Loaded -= Content_Loaded;

				SetWindowCloaked(window, false);
			}

			void CompositionTarget_Rendering(object? sender, object e)
			{
				// Wait for a second frame so the committed content has been presented
				if (--framesToRender == 0)
					Uncloak();
			}

			async void Content_Loaded(object sender, RoutedEventArgs e)
			{
				if (content is null)
					return;

				content.Loaded -= Content_Loaded;

				// Wait until the content of this window has been committed to the compositor
				var compositor = ElementCompositionPreview.GetElementVisual(content).Compositor;
				await SafetyExtensions.IgnoreExceptions(async () => await compositor.RequestCommitAsync(), App.Logger);

				if (!isUncloaked)
					CompositionTarget.Rendering += CompositionTarget_Rendering;
			}

			// The window is cached on close, so a pending uncloak must not affect its next opening
			void Window_Closed(object sender, WindowEventArgs args)
				=> Uncloak();

			// A cloaked window renders normally but isn't drawn on screen
			SetWindowCloaked(window, true);

			if (content is not null && !content.IsLoaded)
				content.Loaded += Content_Loaded;
			else
				CompositionTarget.Rendering += CompositionTarget_Rendering;

			// Never leave the window invisible if its content doesn't load
			uncloakTimer.Interval = TimeSpan.FromMilliseconds(500);
			uncloakTimer.IsRepeating = false;
			uncloakTimer.Tick += (_, _) => Uncloak();
			uncloakTimer.Start();
			window.Closed += Window_Closed;

			window.AppWindow.Show();
		}

		private static unsafe void SetWindowCloaked(Window window, bool isCloaked)
		{
			var cloak = Convert.ToUInt32(isCloaked);

			PInvoke.DwmSetWindowAttribute(
				new(GetWindowHandle(window)),
				Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE.DWMWA_CLOAK,
				&cloak,
				sizeof(uint));
		}

		// Destruction of Window objects seems to cause access violation. (#12057)
		// So instead of destroying the Window object, cache it and reuse it as a workaround.
		private static void PropertiesWindow_Closed(object sender, WindowEventArgs args)
		{
			if (!App.AppModel.IsMainWindowClosed && sender is WindowEx window)
			{
				args.Handled = true;

				window.AppWindow.Hide();
				window.Content = null;
				WindowCache.Add(window);
			}

			if (App.AppModel.DecrementPropertiesWindowCount() == 0)
			{
				PropertiesWindowsClosingTCS?.TrySetResult();
				PropertiesWindowsClosingTCS = null;
			}
		}

		/// <summary>
		/// Destroy all cached properties windows
		/// </summary>
		/// <returns></returns>
		public static void DestroyCachedWindows()
		{
			while (WindowCache?.TryTake(out var window) ?? false)
			{
				if (window is null)
					continue;

				window.Closed -= PropertiesWindow_Closed;
				window.Close();
			}
		}

		/// <summary>
		/// Returns task to wait for all properties windows to close
		/// </summary>
		/// <returns>Task to wait</returns>
		public static Task WaitClosingAll() => PropertiesWindowsClosingTCS?.Task ?? Task.CompletedTask;
	}
}
