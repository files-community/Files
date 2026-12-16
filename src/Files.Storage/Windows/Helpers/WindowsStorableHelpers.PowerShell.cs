// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Files.Shared.Helpers;

namespace Files.Storage
{
	public static partial class WindowsStorableHelpers
	{
		public static async Task<bool> TrySetShortcutIconOnPowerShellAsElevatedAsync(this IWindowsStorable storable, IWindowsStorable iconFile, int index)
		{
			var filePath = storable.ToString();
			var iconPath = iconFile.ToString();
			if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(iconPath))
				return false;

			string psScript =
				$@"$FilePath = {PowerShellHelpers.ToStringLiteral(filePath)}
					$IconFile = {PowerShellHelpers.ToStringLiteral(iconPath)}
					$IconIndex = '{index}'

					$Shell = New-Object -ComObject WScript.Shell
					$Shortcut = $Shell.CreateShortcut($FilePath)
					$Shortcut.IconLocation = ""$IconFile, $IconIndex""
					$Shortcut.Save()";

			var process = new Process()
			{
				StartInfo = new ProcessStartInfo()
				{
					FileName = "PowerShell.exe",
					Arguments = $"-NoProfile -EncodedCommand {Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psScript))}",
					Verb = "RunAs",
					CreateNoWindow = true,
					WindowStyle = ProcessWindowStyle.Hidden,
					UseShellExecute = true
				},
			};

			process.Start();
			await process.WaitForExitAsync();

			return true;
		}
	}
}
