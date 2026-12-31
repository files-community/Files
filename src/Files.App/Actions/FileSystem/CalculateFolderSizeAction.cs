// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Windows.Storage;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class CalculateFolderSizeAction : ObservableObject, IAction
	{
		// Folders sized at once on a network share
		private const int MaxFoldersAtOnce = 4;

		private readonly IContentPageContext context = Ioc.Default.GetRequiredService<IContentPageContext>();

		public string Label
			=> Strings.CalculateFolderSize.GetLocalizedResource();

		public string Description
			=> Strings.CalculateFolderSizeDescription.GetLocalizedResource();

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public bool IsExecutable
			=> context.PageType is ContentPageTypes.Folder or ContentPageTypes.Library or ContentPageTypes.CloudDrive or ContentPageTypes.RecycleBin or ContentPageTypes.SearchResults;

		public CalculateFolderSizeAction()
		{
			context.PropertyChanged += Context_PropertyChanged;
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			if (context.ShellPage?.ShellViewModel is not { } viewModel)
				return;

			// Every folder in the current folder, whatever is selected
			var folders = viewModel.FilesAndFolders.ToList()
				.Where(x => x.PrimaryItemAttribute is StorageItemTypes.Folder && !x.IsArchive && !x.IsShortcut)
				.ToList();

			// Leaving the location stops the calculation
			using var cts = new CancellationTokenSource();
			ShellViewModel.WorkingDirectoryModifiedEventHandler cancel = (_, _) => cts.Cancel();
			viewModel.WorkingDirectoryModified += cancel;

			try
			{
				var isNetwork = await Task.Run(() => folders.All(x => DriveHelpers.IsNetworkPath(x.ItemPath!)));
				using var slots = new SemaphoreSlim(isNetwork ? MaxFoldersAtOnce : 1);
				await Task.WhenAll(folders.Select(async folder =>
				{
					await slots.WaitAsync();
					try
					{
						if (!cts.IsCancellationRequested)
							await viewModel.CalculateFolderSizeAsync(folder, cts.Token);
					}
					catch
					{
						// A failure cancels the folders still running or waiting
						cts.Cancel();
						throw;
					}
					finally
					{
						slots.Release();
					}
				}));
			}
			finally
			{
				viewModel.WorkingDirectoryModified -= cancel;
			}
		}

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(IContentPageContext.PageType))
				OnPropertyChanged(nameof(IsExecutable));
		}
	}
}