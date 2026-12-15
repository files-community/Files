// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using System.IO;
using Windows.Storage;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class RunWithPowershellAction : ObservableObject, IAction
	{
		private const uint InternetZone = 3;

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

		public Task ExecuteAsync(object? parameter = null)
		{
			var itemPath = context.ShellPage?.SlimContentPage?.SelectedItem?.ItemPath;
			if (ZipStorageFolder.IsZipPath(itemPath, false))
				return RunScriptInArchiveAsync(itemPath);

			return Win32Helper.RunPowershellCommandAsync(
				$"& {Win32Helper.ToPowerShellStringLiteral(itemPath)}",
				PowerShellExecutionOptions.None,
				context.Folder?.ItemPath
			);
		}

		// The script is run from a temporary copy that keeps the security zone of the archive
		private async Task RunScriptInArchiveAsync(string itemPath)
		{
			if (ZipStorageFolder.GetContainerPath(itemPath) is not { } archivePath)
				return;

			var folderPath = Path.Combine(Path.GetTempPath(), "Files.TemporaryLaunch", Guid.NewGuid().ToString());
			var scriptPath = Path.Combine(folderPath, Path.GetFileName(itemPath));
			string? error = null;

			try
			{
				var file = context.ShellPage?.ShellViewModel is { } shellViewModel ? (await shellViewModel.GetFileWithPathFromPathAsync(itemPath)).Result?.Item : null;
				if (file is IPasswordProtectedItem protectedItem)
					protectedItem.PasswordRequestedCallback ??= UIFilesystemHelpers.RequestPassword;

				var isExtracted = false;
				try
				{
					Directory.CreateDirectory(folderPath);
					var folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
					isExtracted = file is not null && await file.CopyAsync(folder) is not null;
				}
				catch (OperationCanceledException)
				{
					return;
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "Failed to extract the script from the archive.");
				}

				if (!isExtracted)
					error = Strings.ScriptInArchiveExtractionFailed.GetLocalizedResource();
				else if (Win32Helper.GetFileZone(archivePath) is not { } zone || (zone >= InternetZone && !Win32Helper.TrySetFileZone(scriptPath, zone)))
					error = Strings.ScriptInArchiveZoneFailed.GetLocalizedResource();
				else
				{
					// The copy is also deleted by PowerShell, as the app can be closed while the script runs
					var scriptLiteral = Win32Helper.ToPowerShellStringLiteral(scriptPath);
					var folderLiteral = Win32Helper.ToPowerShellStringLiteral(folderPath);
					await Win32Helper.RunPowershellCommandAsync(
						$"try {{ & {scriptLiteral} }} catch {{ Write-Host $_ -ForegroundColor Red; cmd /c pause }} finally {{ try {{ [IO.File]::Delete({scriptLiteral}); [IO.Directory]::Delete({folderLiteral}) }} catch {{ }} }}",
						PowerShellExecutionOptions.None,
						Path.GetDirectoryName(archivePath),
						true);
				}
			}
			finally
			{
				// Only the copy of the script is deleted, the folder is kept when the script left files in it
				SafetyExtensions.IgnoreExceptions(() =>
				{
					File.Delete(scriptPath);
					Directory.Delete(folderPath);
				});
			}

			if (error is not null)
				await DialogDisplayHelper.ShowDialogAsync(Strings.RunWithPowerShell.GetLocalizedResource(), error);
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
