// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class RunWithPowershellAction : ObservableObject, IAction
	{
		private readonly IContentPageContext context;

		public string Label
			=> Strings.RunWithPowerShell.GetLocalizedResource();

		public string Description
			=> Strings.RunWithPowershellDescription.GetLocalizedResource();

		public ActionCategory Category
			=> ActionCategory.Run;

		public RichGlyph Glyph
			=> new("\uE756");

		public bool IsExecutable =>
			context.SelectedItem is not null &&
			context.PageType != ContentPageTypes.RecycleBin &&
			FileExtensionHelpers.IsPowerShellFile(context.SelectedItem.FileExtension);

		public RunWithPowershellAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			var itemPath = context.ShellPage?.SlimContentPage?.SelectedItem?.ItemPath;

			if (context.PageType is ContentPageTypes.ZipFolder && ZipStorageFolder.IsZipPath(itemPath, false))
			{
				await RunFromArchiveAsync(itemPath);
				return;
			}

			await Win32Helper.RunPowershellCommandAsync(
				$"& {Win32Helper.ToPowerShellStringLiteral(itemPath)}",
				PowerShellExecutionOptions.None,
				context.Folder?.ItemPath
			);
		}

		// The archive entry has no real path on disk, so extract it to a temporary folder and run the copy
		private async Task RunFromArchiveAsync(string itemPath)
		{
			var started = false;

			try
			{
				started = await TryExtractAndStartAsync(itemPath);
			}
			catch (OperationCanceledException)
			{
				// The user dismissed the password prompt, so there is nothing to report
				return;
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to run '{ItemPath}' from the archive.", LogPathHelper.RedactPath(itemPath));
			}

			if (!started)
			{
				await DialogDisplayHelper.ShowDialogAsync(
					Strings.RunScriptFromArchiveFailedTitle.GetLocalizedResource(),
					string.Format(Strings.RunScriptFromArchiveFailedText.GetLocalizedResource(), SystemIO.Path.GetFileName(itemPath)));
			}
		}

		// Only the selected script is extracted, not the rest of the archive, so a script that needs other files from it can't find them
		private async Task<bool> TryExtractAndStartAsync(string itemPath)
		{
			// Resolving the file through the shell view model lets it inherit the password entered for the open archive
			BaseStorageFile? file = null;
			if (context.ShellPage?.ShellViewModel is { } shellViewModel)
				file = (await shellViewModel.GetFileWithPathFromPathAsync(itemPath)).Result?.Item;

			file ??= await ZipStorageFile.FromPathAsync(itemPath);

			if (file is not ZipStorageFile archivedFile)
				return false;

			// The archive may be password protected without the password being known yet, so ask for it like when browsing the archive
			archivedFile.PasswordRequestedCallback = UIFilesystemHelpers.RequestPassword;

			var tempFolderPath = LaunchHelper.CreateTemporaryFolder();
			var isTempFolderInUse = false;

			try
			{
				var tempFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(tempFolderPath);
				var scriptPath = SystemIO.Path.Combine(tempFolderPath, archivedFile.Name);

				// The folder is new, so replacing is safe. It also lets the copy be retried after the password prompt if the first attempt left a partial file
				if (await archivedFile.CopyAsync(tempFolder, archivedFile.Name, Windows.Storage.NameCollisionOption.ReplaceExisting) is null || !SystemIO.File.Exists(scriptPath))
					return false;

				// Give the copy the archive's Mark of the Web, if any, so execution policy treats it like a normally extracted file
				if (!TryCopyZoneIdentifier(itemPath, scriptPath))
					return false;

				// The process has no timeout: a script can run for as long as it needs, and the folder must stay until it exits
				var process = Win32Helper.StartPowershellProcess(
					$"& {Win32Helper.ToPowerShellStringLiteral(scriptPath)}",
					PowerShellExecutionOptions.None,
					tempFolderPath);

				if (process is null)
					return false;

				isTempFolderInUse = true;
				_ = DeleteTempFolderAfterExitAsync(process, tempFolderPath);

				return true;
			}
			finally
			{
				// The script never started, so nothing uses the folder
				if (!isTempFolderInUse)
					LaunchHelper.TryDeleteTemporaryFolder(tempFolderPath);
			}
		}

		// Copies the archive's Zone.Identifier stream onto the extracted copy, so a script from an archive downloaded
		// from the internet stays blocked by execution policy like a normally extracted one would be. Returns false
		// without running the script if the archive has such a stream but it cannot be copied: running the copy
		// without it would run a downloaded script that should be blocked.
		private static bool TryCopyZoneIdentifier(string itemPath, string scriptPath)
		{
			var archivePath = ZipStorageFolder.GetContainerPath(itemPath);
			if (archivePath is null)
				return false;

			var hasZoneIdentifier = Win32Helper.GetAlternateStreams(archivePath)
				.Any(stream => string.Equals(stream.Name, ":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase));

			if (!hasZoneIdentifier)
				return true;

			var zoneIdentifier = Win32Helper.ReadStringFromFile($"{archivePath}:Zone.Identifier");
			if (zoneIdentifier is null)
				return false;

			// An extracted copy can be read-only, which would make opening its stream for writing fail
			SafetyExtensions.IgnoreExceptions(() => SystemIO.File.SetAttributes(scriptPath, SystemIO.FileAttributes.Normal), App.Logger);

			return Win32Helper.WriteStringToFile($"{scriptPath}:Zone.Identifier", zoneIdentifier);
		}

		// If this doesn't complete (e.g. Files is closed first), the folder is removed by the cleanup at the next startup
		// ConfigureAwait(false) keeps the deletion off the UI thread
		private static async Task DeleteTempFolderAfterExitAsync(Process process, string tempFolderPath)
		{
			try
			{
				using (process)
					await process.WaitForExitAsync().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				// The script may still be running, so don't delete its folder
				App.Logger.LogWarning(ex, "Failed to wait for a script extracted from an archive to exit.");
				return;
			}

			// Something may still use the folder for a moment after the exit (e.g. an antivirus scan)
			for (var attempt = 0; attempt < 5; attempt++)
			{
				if (LaunchHelper.TryDeleteTemporaryFolder(tempFolderPath))
					return;

				await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
			}
		}

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(IContentPageContext.SelectedItems):
				case nameof(IContentPageContext.Folder):
					OnPropertyChanged(nameof(IsExecutable));
					break;
			}
		}
	}
}
