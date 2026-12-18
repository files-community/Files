// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace Files.App.Utils.Shell
{
	public static class ShellHelpers
	{
		public static string ResolveShellPath(string shPath)
		{
			if (!ShellStorageFolder.IsShellPath(shPath))
				return shPath;

			shPath = Constants.UserEnvironmentPaths.ShellPlaces.GetValueOrDefault(
				GetShellPathLookupKey(shPath),
				shPath);

			if (shPath.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.OrdinalIgnoreCase))
				return Constants.UserEnvironmentPaths.RecycleBinPath;

			if (shPath.StartsWith(Constants.UserEnvironmentPaths.MyComputerPath, StringComparison.OrdinalIgnoreCase))
				return Constants.UserEnvironmentPaths.MyComputerPath;

			if (shPath.StartsWith(Constants.UserEnvironmentPaths.NetworkFolderPath, StringComparison.OrdinalIgnoreCase))
				return Constants.UserEnvironmentPaths.NetworkFolderPath;

			return shPath;
		}

		public static bool IsSupportedShellPath(string shPath)
		{
			return ShellStorageFolder.IsShellPath(shPath) &&
				Constants.UserEnvironmentPaths.ShellPlaces.ContainsKey(GetShellPathLookupKey(shPath));
		}

		private static string GetShellPathLookupKey(string shPath)
		{
			var lookupPath = shPath.StartsWith("shell:::", StringComparison.OrdinalIgnoreCase)
				? shPath.Substring("shell:".Length)
				: shPath;

			return lookupPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
		}

		public static string GetShellNameFromPath(string shPath)
		{
			return shPath switch
			{
				"Home" => Strings.Home.GetLocalizedResource(),
				"ReleaseNotes" => Strings.ReleaseNotes.GetLocalizedResource(),
				"Settings" => Strings.Settings.GetLocalizedResource(),
				Constants.UserEnvironmentPaths.RecycleBinPath => Strings.RecycleBin.GetLocalizedResource(),
				Constants.UserEnvironmentPaths.NetworkFolderPath => Strings.Network.GetLocalizedResource(),
				Constants.UserEnvironmentPaths.MyComputerPath => Strings.ThisPC.GetLocalizedResource(),
				Constants.UserEnvironmentPaths.LibrariesFolderPath => Strings.SidebarLibraries.GetLocalizedResource(),
				_ => shPath
			};
		}

		public static bool TryGetShellPathFromName(string name, [NotNullWhen(true)] out string? shPath)
		{
			if (name.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase) ||
				name.Equals(Strings.RecycleBin.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				shPath = Constants.UserEnvironmentPaths.RecycleBinPath;
			else if (name.Equals("This PC", StringComparison.OrdinalIgnoreCase) ||
				name.Equals(Strings.ThisPC.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				shPath = Constants.UserEnvironmentPaths.MyComputerPath;
			else if (name.Equals("Network", StringComparison.OrdinalIgnoreCase) ||
				name.Equals(Strings.Network.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				shPath = Constants.UserEnvironmentPaths.NetworkFolderPath;
			else if (name.Equals("Libraries", StringComparison.OrdinalIgnoreCase) ||
				name.Equals(Strings.SidebarLibraries.GetLocalizedResource(), StringComparison.OrdinalIgnoreCase))
				shPath = Constants.UserEnvironmentPaths.LibrariesFolderPath;
			else
				shPath = null;

			return shPath is not null;
		}

		public static string GetLibraryFullPathFromShell(string shPath)
		{
			var partialPath = shPath.Substring(shPath.IndexOf('\\') + 1);
			return Path.Combine(ShellLibraryItem.LibrariesPath, partialPath);
		}
	}
}
