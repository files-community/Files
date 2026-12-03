// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Windows.Storage;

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
		private static async Task RunFromArchiveAsync(string itemPath)
		{
			var tempFolderPath = SystemIO.Path.Combine(SystemIO.Path.GetTempPath(), Guid.NewGuid().ToString("n"));

			try
			{
				SystemIO.Directory.CreateDirectory(tempFolderPath);

				if (await ZipStorageFile.FromPathAsync(itemPath) is not { } archivedFile)
					return;

				var tempFolder = await StorageFolder.GetFolderFromPathAsync(tempFolderPath);
				if (await archivedFile.CopyAsync(tempFolder) is null)
					return;

				var scriptPath = SystemIO.Path.Combine(tempFolderPath, archivedFile.Name);
				await Win32Helper.RunPowershellCommandAsync(
					$"& {Win32Helper.ToPowerShellStringLiteral(scriptPath)}",
					PowerShellExecutionOptions.None,
					tempFolderPath
				);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to run '{ItemPath}' from the archive.", LogPathHelper.RedactPath(itemPath));
			}
			finally
			{
				DeleteTemporaryFolder(tempFolderPath);
			}
		}

		// The script may still be running (and using the folder as its working directory), so retry later if needed
		private static void DeleteTemporaryFolder(string folderPath)
		{
			if (SafetyExtensions.IgnoreExceptions(() => SystemIO.Directory.Delete(folderPath, true), App.Logger))
				return;

			_ = Task.Run(async () =>
			{
				foreach (var delay in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30) })
				{
					await Task.Delay(delay);
					if (!SystemIO.Directory.Exists(folderPath) ||
						SafetyExtensions.IgnoreExceptions(() => SystemIO.Directory.Delete(folderPath, true), App.Logger))
						return;
				}
			});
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
