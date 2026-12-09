// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Services.SizeProvider;
using Windows.Storage;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class CalculateFolderSizeAction : ObservableObject, IAction
	{
		private readonly IContentPageContext context = Ioc.Default.GetRequiredService<IContentPageContext>();
		private readonly ISizeProvider sizeProvider = Ioc.Default.GetRequiredService<ISizeProvider>();

		public string Label
			=> Strings.CalculateFolderSize.GetLocalizedResource();

		public string Description
			=> Strings.CalculateFolderSizeDescription.GetLocalizedResource();

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public bool IsExecutable
			=> context.PageType is not ContentPageTypes.Home and not ContentPageTypes.None;

		public CalculateFolderSizeAction()
		{
			context.PropertyChanged += Context_PropertyChanged;
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			if (context.ShellPage?.ShellViewModel is not { } viewModel)
				return;

			// The selected folders, or every folder in the location when nothing is selected
			var items = context.HasSelection ? context.SelectedItems : viewModel.FilesAndFolders.ToList();
			var paths = items
				.Where(x => x.PrimaryItemAttribute is StorageItemTypes.Folder && !x.IsArchive && !x.IsShortcut)
				.Select(x => x.ItemPath)
				.ToList();

			// Leaving the location stops the calculation
			using var cts = new CancellationTokenSource();
			ShellViewModel.WorkingDirectoryModifiedEventHandler cancel = (_, _) => cts.Cancel();
			viewModel.WorkingDirectoryModified += cancel;

			try
			{
				await Task.Run(async () =>
				{
					foreach (var path in paths.TakeWhile(_ => !cts.IsCancellationRequested))
						await sizeProvider.UpdateAsync(path!, cts.Token);
				});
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