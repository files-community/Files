// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Helpers.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Win32;
using WinRT;

namespace Files.App
{
	/// <summary>
	/// Represents the entry point of UI for Files app.
	/// </summary>
	public partial class App : Application
	{
		public static TaskCompletionSource? SplashScreenLoadingTCS { get; private set; }
		public static string? OutputPath { get; set; }

		private static FlyoutBase? _LastOpenedFlyout;
		private static bool _isWindowTeardownCompleted;
		private static bool _isWindowClosing;
		private static readonly TaskCompletionSource _launchCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public static FlyoutBase? LastOpenedFlyout
		{
			set
			{
				_LastOpenedFlyout = value;

				if (_LastOpenedFlyout is not null)
					_LastOpenedFlyout.Closed += LastOpenedFlyout_Closed;
			}
		}

		// TODO: Replace with DI
		public static QuickAccessManager QuickAccessManager { get; private set; } = null!;
		public static StorageHistoryWrapper HistoryWrapper { get; private set; } = null!;
		public static FileTagsManager FileTagsManager { get; private set; } = null!;
		public static LibraryManager LibraryManager { get; private set; } = null!;
		public static AppModel AppModel { get; private set; } = null!;
		public static ILogger Logger { get; private set; } = NullLogger.Instance;

		public static Microsoft.UI.Dispatching.DispatcherQueue? UiDispatcher { get; private set; }

		/// <summary>
		/// Initializes an instance of <see cref="App"/>.
		/// </summary>
		public App()
		{
			InitializeComponent();

			// Configure exception handlers
			AppLifecycleHelper.RecordFirstChanceExceptions();
			UnhandledException += (sender, e) => AppLifecycleHelper.HandleAppUnhandledException(e.Exception, true, "Application.UnhandledException", e.Message);
			AppDomain.CurrentDomain.UnhandledException += (sender, e) => AppLifecycleHelper.HandleAppUnhandledException(e.ExceptionObject as Exception, false, "AppDomain.UnhandledException");
			TaskScheduler.UnobservedTaskException += (sender, e) => AppLifecycleHelper.HandleAppUnhandledException(e.Exception, false, "TaskScheduler.UnobservedTaskException");
			AppDomain.CurrentDomain.ProcessExit += static (_, _) =>
				SafetyExtensions.IgnoreExceptions(() => Ioc.Default.GetService<FileLoggerProvider>()?.TryCompleteAndFlush(TimeSpan.FromSeconds(2)));
		}

		/// <summary>
		/// Gets invoked when the application is launched normally by the end user.
		/// </summary>
		protected override void OnLaunched(LaunchActivatedEventArgs e)
		{
			UiDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
			_ = ServerSession;

			// Constructed on the UI thread: the ctor subscribes the UI-thread-only Clipboard.ContentChanged
			AppModel = new AppModel();

			_ = SafetyExtensions.WrapAsync(ActivateAsync, (_, ex) =>
			{
				AppLifecycleHelper.HandleAppUnhandledException(ex, true, "App.OnLaunched");
				return Task.CompletedTask;
			});

			async Task ActivateAsync()
			{
				var startup = Stopwatch.StartNew();
				var appActivationArguments = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
				var isStartupTask = appActivationArguments.Data is Windows.ApplicationModel.Activation.IStartupTaskActivatedEventArgs;

				// The folder a protocol launch opens is resolved while the window and main page initialize
				MainWindow.PreResolveActivationFolder(appActivationArguments.Data);

				// Build the DI container off-thread while the window initializes
				var appModel = AppModel;
				var servicesTask = Task.Run(() =>
				{
					var provider = AppLifecycleHelper.ConfigureHost(appModel);

					// Configure Ioc here so Ioc.Default-dependent constructions warm off-thread too.
					Ioc.Default.ConfigureServices(provider);
					Logger = provider.GetRequiredService<ILogger<App>>();

					try
					{
						_ = provider.GetRequiredService<IFileTagsSettingsService>();

						// Load the appearance settings needed for the first frame off the UI thread.
						if (isStartupTask && provider.GetRequiredService<IGeneralSettingsService>().CloseToBackground)
							return provider;
						var appearanceSettings = provider.GetRequiredService<IAppearanceSettingsService>();
						_ = appearanceSettings.AppThemeMode;
						_ = appearanceSettings.AppThemeBackdropMaterial;
					}
					catch (Exception ex)
					{
						// Retry UI-thread-only constructors using the same provider on first use.
						Logger.LogWarning(ex, "Could not warm up settings in the background.");
					}
					return provider;
				});

				// Native AOT opens the main page directly; JIT builds retain the splash screen.
				var showSplashScreen = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;

				if (!isStartupTask)
				{
					// Construct the window while appearance settings are loaded.
					_ = MainWindow.Instance;
				}

				var serviceProvider = await servicesTask;

				var userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
				// The server call blocks its calling thread, so it's made off the UI thread to keep the first frame from waiting on it
				var serverInitialization = SafetyExtensions.IgnoreExceptions(() => Task.Run(async () =>
				{
					await ServerSession;
					await Server.AppService.InitializeAsync();
				}), Logger);
				if (isStartupTask && userSettingsService.GeneralSettingsService.CloseToBackground)
				{
					await serverInitialization;
					StopServerSession();
					Exit();
					return;
				}

				// WinRT thumbnails can initialize the same Shell cache outside our icon helpers.
				await STATask.RunPooled(WindowsStorableHelpers.InitializeShellImageList, Logger);

				if (isStartupTask)
					Program.RegisterCurrentInstance();

				// TODO: Replace with DI
				QuickAccessManager = Ioc.Default.GetRequiredService<QuickAccessManager>();
				HistoryWrapper = Ioc.Default.GetRequiredService<StorageHistoryWrapper>();
				FileTagsManager = Ioc.Default.GetRequiredService<FileTagsManager>();
				LibraryManager = Ioc.Default.GetRequiredService<LibraryManager>();
				AppModel = Ioc.Default.GetRequiredService<AppModel>();

				MainWindow.Instance.Closed += Window_Closed;
				MainWindow.Instance.Activated += Window_Activated;

				if (showSplashScreen)
				{
					SplashScreenLoadingTCS = new TaskCompletionSource();
					MainWindow.Instance.ShowSplashScreen();
				}
				else
				{
					MainWindow.Instance.ShowMainPage();
				}

				if (!await MainWindow.Instance.ActivateWithBackdropAsync())
					return;

				Logger.LogInformation("Startup: initial content rendered after {Elapsed} ms", startup.ElapsedMilliseconds);
				_ = serviceProvider.GetRequiredService<ICommandManager>();

				var telemetryInitialization = AppLifecycleHelper.AppEnvironment is AppEnvironment.Dev
					? Task.CompletedTask
					: Task.Run(AppLifecycleHelper.ConfigureSentry);


				Logger.LogInformation($"App launched. Launch args type: {appActivationArguments.Data.GetType().Name}");

				if (SplashScreenLoadingTCS is not null)
				{
					await SplashScreenLoadingTCS.Task.WithTimeoutAsync(TimeSpan.FromMilliseconds(500));
					SplashScreenLoadingTCS = null;
				}

				_launchCompleted.TrySetResult();
				_ = SafetyExtensions.IgnoreExceptions(() => SetServerWindowHandleAsync(MainWindow.Instance.WindowHandle), Logger);
				_ = SafetyExtensions.IgnoreExceptions(async () =>
				{
					await ServerSession;
					await MainWindow.Instance.InitializeApplicationAsync(appActivationArguments.Data);
				}, Logger);

				await telemetryInitialization;
				await AppLifecycleHelper.InitializeAppComponentsAsync();
			}
		}

		/// <summary>
		/// Gets invoked when the application is activated.
		/// </summary>
		public async Task OnActivatedAsync(AppActivationArguments activatedEventArgs)
		{
			var activatedEventArgsData = activatedEventArgs.Data;

			Logger.LogInformation($"The app is being activated. Activation type: {activatedEventArgsData?.GetType().Name ?? "Unknown"}");

			// An activation can arrive on another thread before the window is created on the UI thread
			await _launchCompleted.Task;

			// InitializeApplication accesses UI, needs to be called on UI thread
			await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(()
				=> MainWindow.Instance.InitializeApplicationAsync(activatedEventArgsData));
		}

		/// <summary>
		/// Gets invoked when the main window is activated.
		/// </summary>
		private void Window_Activated(object sender, WindowActivatedEventArgs args)
		{
			Logger.LogInformation($"Window_Activated: State={args.WindowActivationState}");

			ActiveSessionTracker.OnActivationChanged(args.WindowActivationState != WindowActivationState.Deactivated);

			if (!_isWindowClosing && args.WindowActivationState != WindowActivationState.Deactivated)
				AppModel.IsMainWindowClosed = false;
		}

		/// <summary>
		/// Gets invoked when the application execution is closed.
		/// </summary>
		/// <remarks>
		/// Saves the current state of the app such as opened tabs, and disposes all cached resources.
		/// </remarks>
		private async void Window_Closed(object sender, WindowEventArgs args)
		{
			if (_isWindowTeardownCompleted)
				return;

			args.Handled = true;
			if (_isWindowClosing)
				return;

			if (_LastOpenedFlyout?.IsOpen ?? false)
			{
				_LastOpenedFlyout.Closed += (_, _) => MainWindow.Instance.Close();
				_LastOpenedFlyout.Hide();
				return;
			}

			_isWindowClosing = true;

			// Outgoing COM calls fail while a close sent from another thread is being dispatched
			if (PInvoke.InSendMessage())
				await Task.Yield();

			var statusCenter = Ioc.Default.GetRequiredService<StatusCenterViewModel>();

			// An open dialog of a running operation is answered first, so its operation isn't cancelled
			while (statusCenter.HasPendingOperations && !UIHelpers.CanShowDialog)
				await WaitForDialogOrOperationsAsync();

			// Running file operations are never cut off; the user chooses to keep the window or to close when they finish
			if (statusCenter.HasPendingOperations)
			{
				var operationsFinished = false;

				// An unanswered prompt is closed once the operations finish, so the app still exits
				statusCenter.PropertyChanged += StatusCenter_PropertyChanged;
				var prompt = DynamicDialogFactory.ShowFor_FileOperationsStillRunning();

				void StatusCenter_PropertyChanged(object? sender, PropertyChangedEventArgs e)
				{
					if (operationsFinished || statusCenter.HasPendingOperations)
						return;

					operationsFinished = true;
					_ = MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(UIHelpers.CloseAllDialogs);
				}

				try
				{
					var result = await prompt;
					if (result is DynamicDialogResult.Secondary || (result is not DynamicDialogResult.Primary && !operationsFinished))
					{
						_isWindowClosing = false;
						PInvoke.ShutdownBlockReasonDestroy(new(MainWindow.Instance.WindowHandle));
						CancelServerQuit();

						// Closing the last tab closed the window, so the window that stays open gets a tab
						if (MainPageViewModel.AppInstances.Count == 0)
							await NavigationHelpers.AddNewTabAsync();

						return;
					}

					UIHelpers.IsClosingWhenOperationsFinish = true;
				}
				finally
				{
					statusCenter.PropertyChanged -= StatusCenter_PropertyChanged;
				}
			}

			AppModel.IsMainWindowClosed = true;
			ClearServerWindowHandle();
			Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().UnregisterKey();
			ActiveSessionTracker.OnActivationChanged(false);

			try
			{
				FilePropertiesHelpers.DestroyCachedWindows();
				MainWindow.Instance.CloseOtherWindows();

				var settings = Ioc.Default.GetRequiredService<IUserSettingsService>();
				var commands = Ioc.Default.GetRequiredService<ICommandManager>();
				var restoresTabs = settings.GeneralSettingsService.ContinueLastSessionOnStartUp || settings.AppSettingsService.RestoreTabsOnStartup;
				if (restoresTabs)
					AppLifecycleHelper.SaveSessionTabs();

				if (OutputPath is not null)
				{
					var instance = MainPageViewModel.AppInstances.FirstOrDefault(tab => tab.TabItemContent?.IsCurrentInstance == true);
					var items = (instance?.TabItemContent as ShellPanesPage)?.ActivePane?.SlimContentPage?.SelectedItems;
					if (items is not null)
					{
						System.IO.File.WriteAllLines(OutputPath, items.Select(item => item.ItemPath!));
						using var eventHandle = PInvoke.CreateEvent(null, false, false, "FILEDIALOG");
						PInvoke.SetEvent(eventHandle);
					}
				}

				// The window stays visible while a dialog of a running operation is waiting for an answer
				if (UIHelpers.CanShowDialog || !UIHelpers.IsClosingWhenOperationsFinish)
					MainWindow.Instance.AppWindow.Hide();
				SafetyExtensions.IgnoreExceptions(() => Ioc.Default.GetRequiredService<InfoPaneViewModel>().UnloadPreview());

				if (settings.GeneralSettingsService.CloseToBackground && settings.AppSettingsService.ShowBackgroundRunningNotification)
				{
					SafetyExtensions.IgnoreExceptions(() =>
					{
						AppToastNotificationHelper.ShowBackgroundRunningToast();
						settings.AppSettingsService.ShowBackgroundRunningNotification = false;
					});
				}

				SafetyExtensions.IgnoreExceptions(() =>
				{
					var dataPackage = Clipboard.GetContent();
					if (dataPackage.Properties.PackageFamilyName == Package.Current.Id.FamilyName && dataPackage.Contains(StandardDataFormats.StorageItems))
						Clipboard.Flush();
				}, Logger);

				// Compression, extraction and other Status Center operations aren't in the shell operations queue
				await statusCenter.WaitForPendingOperationsAsync();
				await Task.Run(FileOperationsHelpers.WaitForCompletion);

				// A prompt of a running operation can show the window until here, so its tabs are kept
				if (!restoresTabs)
					await commands.CloseAllTabs.ExecuteAsync();
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "Failed to finish window teardown.");
			}
			finally
			{
				StopServerSession();
				_isWindowTeardownCompleted = true;

				// No dialog can be shown once the window is torn down
				UIHelpers.IsClosingWhenOperationsFinish = false;
				SafetyExtensions.IgnoreExceptions(UIHelpers.CloseAllDialogs);

				// The window handlers must not run while the window is being destroyed
				MainWindow.Instance.Dispose();
				MainWindow.Instance.Close();
			}
		}

		// An update closes the app, so the user chooses whether it waits for the running file operations
		internal static async Task<bool> ConfirmUpdateAsync()
		{
			var statusCenter = Ioc.Default.GetRequiredService<StatusCenterViewModel>();
			if (!statusCenter.HasPendingOperations)
				return true;

			if (await DynamicDialogFactory.ShowFor_FileOperationsStillRunning() is not DynamicDialogResult.Primary)
				return false;

			await statusCenter.WaitForPendingOperationsAsync();
			return true;
		}

		private static Task WaitForDialogOrOperationsAsync()
		{
			var statusCenter = Ioc.Default.GetRequiredService<StatusCenterViewModel>();
			var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			UIHelpers.PropertyChanged += OnChanged;
			statusCenter.PropertyChanged += OnChanged;

			return completion.Task;

			void OnChanged(object? sender, PropertyChangedEventArgs e)
			{
				if (!UIHelpers.CanShowDialog && statusCenter.HasPendingOperations)
					return;

				UIHelpers.PropertyChanged -= OnChanged;
				statusCenter.PropertyChanged -= OnChanged;
				completion.TrySetResult();
			}
		}

		/// <summary>
		/// Gets invoked when the last opened flyout is closed.
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(FlyoutBase))]
		private static void LastOpenedFlyout_Closed(object? sender, object e)
		{
			if (sender is not FlyoutBase flyoutBase)
				return;

			flyoutBase.Closed -= LastOpenedFlyout_Closed;
			if (_LastOpenedFlyout == flyoutBase)
				_LastOpenedFlyout = null;
		}
	}
}
