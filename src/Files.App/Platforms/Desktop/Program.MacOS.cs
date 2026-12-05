// Copyright (c) Files Community
// Licensed under the MIT License.

using Uno.UI.Hosting;

namespace Files.App
{
	/// <summary>
	/// The macOS (AppKit) part of the entry point. macOS owns windows, the menu bar, fonts and single instance
	/// (Launch Services), so none of the X11 startup work (root mode, fontconfig, display scaling, cursor theme,
	/// renderer probing) applies.
	/// </summary>
	internal sealed partial class Program
	{
		/// <summary>
		/// Always null on macOS: Launch Services keeps the app to one instance.
		/// </summary>
		internal static IAsyncDisposable? SingleInstance => null;

		private static bool TryRunPlatformHelper(string[] args, out int exitCode)
		{
			exitCode = 0;
			return false;
		}

		private static bool TryApplyStartupEnvironment(string[] args)
			=> true;

		private static void InitializePlatform()
		{
			// Uno resolves ms-appx:/// resources (fonts, assets) against the process working directory. A
			// bundle launched from Finder/Dock has an arbitrary cwd, so run from the bundle directory;
			// relative command-line paths keep using the captured launch cwd.
			Environment.CurrentDirectory = AppContext.BaseDirectory;

			// Register the bundled fonts with CoreText so the Fluent icon glyphs and Selawik are available
			// before the first layout (avoids a Release-time font-loading race that renders tofu boxes).
			Files.Platform.MacOS.MacOSFontRegistration.Register(System.IO.Path.Combine(AppContext.BaseDirectory, "Uno.Fonts.Fluent", "Fonts", "uno-fluentui-assets.ttf"));
			Files.Platform.MacOS.MacOSFontRegistration.Register(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Linux", "selawk.ttf"));
		}

		private static bool TryBecomePrimaryInstance(string[] args)
			=> true;

		private static void RunHost()
		{
			var host = UnoPlatformHostBuilder.Create()
				.App(() => new App())
				.UseMacOS()
				.Build();

			host.Run();
		}
	}
}
