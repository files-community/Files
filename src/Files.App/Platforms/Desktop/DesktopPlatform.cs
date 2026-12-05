// Copyright (c) Files Community
// Licensed under the MIT License.

#if !DESKTOP_MACOS
using Files.Platform.Linux.Instance;
#endif
using Microsoft.Extensions.DependencyInjection;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App
{
	/// <summary>
	/// The single place where the shared app layer binds to the desktop head's platform assembly.
	/// </summary>
	internal static class DesktopPlatform
	{
		/// <summary>
		/// Creates the user directories before the DI container exists (used by static path constants).
		/// </summary>
		public static IUserDirectories CreateUserDirectories()
#if DESKTOP_MACOS
			=> new Files.Platform.MacOS.MacOSUserDirectories();
#else
			=> new Files.Platform.Linux.LinuxUserDirectories();
#endif

		/// <summary>
		/// Adds the file list of a drag to <paramref name="data"/> in the format other applications of the desktop read.
		/// </summary>
		public static void SetDraggedFiles(DataPackage data, IReadOnlyList<string> paths)
		{
#if DESKTOP_MACOS
			// The AppKit host does not offer a file list to other applications yet.
#else
			data.SetData(Files.Platform.Linux.Clipboard.ClipboardFormats.UriList, Files.Platform.Linux.Clipboard.ClipboardFormats.BuildUriList(paths));
#endif
		}

		/// <summary>
		/// Gets the effective display scale used to size windows from physical pixels.
		/// </summary>
		public static double GetDisplayScale()
#if DESKTOP_MACOS
			=> App.AppModel.AppWindowDPI;
#else
			=> Files.Platform.Linux.Windowing.DisplayScaleResolver.GetEffectiveScale();
#endif

		/// <summary>
		/// Gets the palette for themed monochrome icons, following the application theme.
		/// </summary>
		public static Files.Platform.Posix.Icons.IconColorScheme CurrentIconColorScheme
		{
			get
			{
#if DESKTOP_MACOS
				var mode = Ioc.Default.GetService<IAppThemeModeService>()?.AppThemeMode ?? Microsoft.UI.Xaml.ElementTheme.Default;
				var isDark = mode switch
				{
					Microsoft.UI.Xaml.ElementTheme.Dark => true,
					Microsoft.UI.Xaml.ElementTheme.Light => false,
					_ => Microsoft.UI.Xaml.Application.Current.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Dark,
				};
				return Files.Platform.Posix.Icons.IconColorScheme.ForTheme(isDark);
#else
				return Files.App.Utils.Storage.LinuxIconHelper.CurrentColorScheme;
#endif
			}
		}

		/// <summary>
		/// Starts or stops the desktop's file manager service (FileManager1 on Linux).
		/// </summary>
		public static Task SetDefaultFileManagerAsync(bool enabled)
		{
#if DESKTOP_MACOS
			return Task.CompletedTask;
#else
			var fileManager = Ioc.Default.GetRequiredService<Files.Platform.Linux.DBus.FileManagerService>();
			return enabled ? fileManager.StartAsync() : fileManager.StopAsync();
#endif
		}

		/// <summary>
		/// Registers the platform and system integration services of the desktop head.
		/// </summary>
		public static IServiceCollection AddDesktopPlatform(this IServiceCollection services)
#if DESKTOP_MACOS
			=> services.AddMacOSPlatform();
#else
			=> services
				.AddLinuxPlatform()
				.AddSingleton<LinuxSingleInstanceService>(_ => Program.SingleInstance ?? new LinuxSingleInstanceService())
				.AddLinuxSystemIntegration();
#endif
	}
}
