// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.ViewModels.Properties;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;

namespace Files.App.ViewModels.Previews
{
	public sealed class FolderPreviewViewModel
	{
		private readonly InfoPaneViewModel infoPaneViewModel = Ioc.Default.GetRequiredService<InfoPaneViewModel>();
		private readonly IContentPageContext contentPageContext = Ioc.Default.GetRequiredService<IContentPageContext>();

		private FileProperty? itemCountProperty;
		private bool isCountedOnDisk;

		public ListedItem Item { get; }

		public BitmapImage? Thumbnail { get; set; } = new();

		public FolderPreviewViewModel(ListedItem item)
			=> Item = item;

		public Task LoadAsync()
			=> LoadPreviewAndDetailsAsync();

		/// <summary>
		/// Updates the item count when the items of the open folder change.
		/// </summary>
		public void UpdateItemCount()
		{
			if (itemCountProperty is null || Item != contentPageContext.Folder ||
				contentPageContext.ShellPage?.ShellViewModel is not { IsSearchResults: false } shellViewModel)
				return;

			// The file list isn't complete yet
			if (isCountedOnDisk && shellViewModel.IsLoadingItems)
				return;

			var count = shellViewModel.TotalItemsCount;
			itemCountProperty.Value = $"{count} {Strings.Items.GetLocalizedFormatResource(count)}";
			itemCountProperty.UpdateValueText();
		}

		private async Task LoadPreviewAndDetailsAsync()
		{
			var itemPath = Item.ItemPath!;

			// Drive roots and cloud drives only show the thumbnail, their properties come from the DrivesViewModel service
			var loadsDetails = !Item.IsDriveRoot && infoPaneViewModel?.SelectedDriveItem is null;

			var thumbnailTask = FileThumbnailHelper.GetIconAsync(
				itemPath,
				Constants.ShellIconSizes.Jumbo,
				true,
				IconOptions.None);

			var datesTask = loadsDetails ? GetFolderDatesAsync(itemPath) : Task.FromResult(default((DateTimeOffset, DateTimeOffset)));

			var settings = Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService;

			// Counted with the rule the file list uses, locations that can't be enumerated keep the count of the current folder
			var itemCountTask = !loadsDetails ? Task.FromResult<string?>(null) : Task.Run(() => SafetyExtensions.IgnoreExceptions(() =>
			{
				var count = new DirectoryInfo(itemPath).EnumerateFileSystemInfos("*", new EnumerationOptions() { AttributesToSkip = 0, IgnoreInaccessible = false }).Count(x =>
					(!x.Attributes.HasFlag(FileAttributes.Hidden) || (settings.ShowHiddenItems && (!x.Attributes.HasFlag(FileAttributes.System) || settings.ShowProtectedSystemFiles))) &&
					(!x.Name.StartsWith('.') || settings.ShowDotFiles));
				return $"{count} {Strings.Items.GetLocalizedFormatResource(count)}";
			}));

			var gitDirectoryTask = !loadsDetails ? Task.FromResult<string?>(null) : Task.Run(() => GitHelpers.IsRepositoryEx(itemPath, out var repoPath) ? repoPath : null);

			await Task.WhenAll(thumbnailTask, datesTask);
			var (dateModified, dateCreated) = datesTask.Result;

			if (thumbnailTask.Result is { } result)
				Thumbnail = await result.ToBitmapAsync();

			if (!loadsDetails)
				return;

			var itemCount = await itemCountTask;
			isCountedOnDisk = itemCount is not null;
			if (!isCountedOnDisk && Item == contentPageContext.Folder)
				itemCount = infoPaneViewModel?.DirectoryItemCount;

			Item.FileDetails =
			[
				GetFileProperty("PropertyDateModified", dateModified),
				GetFileProperty("PropertyDateCreated", dateCreated),
				GetFileProperty("PropertyParsingPath", itemPath),
			];

			if (itemCount is not null)
				Item.FileDetails.Insert(0, itemCountProperty = GetFileProperty("PropertyItemCount", itemCount));

			if (await gitDirectoryTask is { Length: > 0 } gitDirectory)
			{
				var headNameTask = GitHelpers.GetRepositoryHeadName(gitDirectory);
				var repositoryNameTask = Task.Run<string?>(() => GitHelpers.GetOriginRepositoryName(gitDirectory));
				await Task.WhenAll(headNameTask, repositoryNameTask);

				Item.FileDetails.Add(GetFileProperty("GitOriginRepositoryName", repositoryNameTask.Result));

				if (headNameTask.Result is { } headName && !string.IsNullOrWhiteSpace(headName))
					Item.FileDetails.Add(GetFileProperty("GitCurrentBranch", headName));
			}
		}

		private static async Task<(DateTimeOffset Modified, DateTimeOffset Created)> GetFolderDatesAsync(string path)
		{
			if (await Task.Run(() => SafetyExtensions.IgnoreExceptions(() => new DirectoryInfo(path) is { Exists: true } info ? info : null)) is { } directory)
				return (directory.LastWriteTime, directory.CreationTime);

			// Archives, FTP and other locations that aren't file system folders
			var rootItem = await FilesystemTasks.WrapNullable(() => DriveHelpers.GetRootFromPathAsync(path));
			var folder = await StorageFileExtensions.DangerousGetFolderFromPathAsync(path, rootItem.Result)
				?? throw new InvalidOperationException("The preview folder could not be opened.");

			var properties = await folder.GetBasicPropertiesAsync();
			return (properties.DateModified, properties.DateCreated);
		}

		private static FileProperty GetFileProperty(string nameResource, object? value)
			=> new() { NameResource = nameResource, Value = value };
	}
}
