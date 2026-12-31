// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Win32;
using IO = System.IO;

namespace Files.App.Utils.FileTags
{

	public static class FileTagsHelper
	{
		private static readonly Lazy<FileTagsDatabase> dbInstance = new(() => new());

		public static FileTagsDatabase GetDbInstance() => dbInstance.Value;

		// Changes run one at a time so each starts from the tags the previous one saved
		private static readonly SemaphoreSlim changeTagsLock = new(1, 1);

		public static string[] ReadFileTag(string filePath, bool isNetwork = false)
		{
			// Skips the read on shares when the item has no tags stream
			if (isNetwork && Win32Helper.TryGetAlternateStreams(filePath) is { } streams
				&& !streams.Any(stream => stream.Name.Equals(":files:$DATA", StringComparison.OrdinalIgnoreCase)))
				return [];

			var tagString = Win32Helper.ReadStringFromFile($"{filePath}:files");
			return tagString?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
		}

		/// <summary>
		/// Changes and saves the tags of the given items, including items whose tags haven't loaded yet.
		/// </summary>
		/// <param name="change">Returns the new tags for an item's current tags. It runs off the UI thread.</param>
		public static async Task ChangeTagsAsync(IEnumerable<ListedItem> items, Func<string[], string[]> change)
		{
			var itemList = items.Where(item => item is not null).ToList();
			var anyFailed = false;
			await changeTagsLock.WaitAsync();
			try
			{
				var entries = itemList.Select(item => (Item: item, Path: item.GetRequiredPath(), Frn: item.FileFRN, Tags: item.FileTags)).ToList();
				var changed = await Task.Run(() =>
				{
					var result = new List<(ListedItem Item, string Path, ulong? Frn, string[] Tags)>();
					foreach (var (item, path, frn, tags) in entries)
					{
						// Writing the tags of a file deleted meanwhile would create it again
						if (!IO.Path.Exists(path))
							continue;

						var current = tags ?? ReadFileTag(path);
						var updated = change(current);
						if (updated.SequenceEqual(current))
							continue;

						if (WriteFileTag(path, updated))
							result.Add((item, path, frn ?? GetFileFRN(path), updated));
						else
							anyFailed = true;
					}

					return result;
				});

				foreach (var (item, _, _, tags) in changed)
					item.FileTags = tags;

				// Saved after the items show the new tags, so this overwrites older tags that a row load saved meanwhile
				await Task.Run(() =>
				{
					var db = GetDbInstance();
					foreach (var (_, path, frn, tags) in changed)
						db.SetTags(path, frn, tags);
				});
			}
			finally
			{
				changeTagsLock.Release();
			}

			if (anyFailed)
				await ShowWriteErrorDialogAsync();
		}

		public static async Task<bool> WriteFileTagAsync(string filePath, string[] tag, CancellationToken cancellationToken = default)
		{
			if (cancellationToken.IsCancellationRequested)
				return false;

			var succeeded = WriteFileTag(filePath, tag);
			if (!succeeded)
				await ShowWriteErrorDialogAsync();

			return succeeded;
		}

		private static bool WriteFileTag(string filePath, string[] tag)
		{
			var isDateOk = false;
			var isReadOnly = false;
			System.Runtime.InteropServices.ComTypes.FILETIME dateModified = default;

			try
			{
				isDateOk = Win32Helper.GetFileDateModified(filePath, out dateModified); // Backup date modified
				isReadOnly = Win32Helper.HasFileAttribute(filePath, IO.FileAttributes.ReadOnly);
				if (isReadOnly) // Unset read-only attribute (#7534)
					Win32Helper.UnsetFileAttribute(filePath, IO.FileAttributes.ReadOnly);

				var currentTags = ReadFileTag(filePath);
				if (tag.SequenceEqual(currentTags))
					return true;

				return tag.Length == 0
					? PInvoke.DeleteFileFromApp($"{filePath}:files")
					: Win32Helper.WriteStringToFile($"{filePath}:files", string.Join(',', tag));
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to write tags for '{FilePath}'.", LogPathHelper.RedactPath(filePath));
				return false;
			}
			finally
			{
				if (isReadOnly) // Restore read-only attribute (#7534)
					SafetyExtensions.IgnoreExceptions(() => Win32Helper.SetFileAttribute(filePath, IO.FileAttributes.ReadOnly), App.Logger);
				if (isDateOk)
					SafetyExtensions.IgnoreExceptions(() => Win32Helper.SetFileDateModified(filePath, dateModified), App.Logger); // Restore date modified
			}
		}

		private static Task ShowWriteErrorDialogAsync()
		{
			return SafetyExtensions.IgnoreExceptions(() => MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(async () =>
			{
				ContentDialog dialog = new()
				{
					Title = Strings.ErrorApplyingTagTitle.GetLocalizedResource(),
					Content = Strings.ErrorApplyingTagContent.GetLocalizedResource(),
					PrimaryButtonText = "Ok".GetLocalizedResource()
				};

				if (ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 8))
					dialog.XamlRoot = MainWindow.Instance.Content.XamlRoot;

				await dialog.TryShowAsync();
			}), App.Logger);
		}

		/// <summary>
		/// Prompts the user for confirmation, then removes all tags from the given items that have tags.
		/// </summary>
		/// <returns>True if the user confirmed and tags were removed; otherwise false.</returns>
		public static async Task<bool> RemoveTagsAsync(IEnumerable<ListedItem> items)
		{
			var itemList = items.ToList();
			if (!itemList.Any(item => item.FileTags is { Length: > 0 }))
				return false;

			var confirmed = await DialogDisplayHelper.ShowDialogAsync(
				Strings.RemoveTags.GetLocalizedResource(),
				Strings.ConfirmRemoveTagsDialogContent.GetLocalizedResource(),
				Strings.Yes.GetLocalizedResource(),
				Strings.Cancel.GetLocalizedResource());

			if (!confirmed)
				return false;

			// Every item, as those whose tags haven't loaded yet may have tags too
			await ChangeTagsAsync(itemList, _ => []);
			return true;
		}

		public static ulong? GetFileFRN(string filePath) => Win32Helper.GetFileFRN(filePath);

		public static Task<ulong?> GetFileFRN(IStorageItem? item)
		{
			return item switch
			{
				BaseStorageFolder { Properties: not null } folder => GetFileFRN(folder.Properties),
				BaseStorageFile { Properties: not null } file => GetFileFRN(file.Properties),
				_ => Task.FromResult<ulong?>(null),
			};

			static async Task<ulong?> GetFileFRN(IStorageItemExtraProperties properties)
			{
				var extra = await properties.RetrievePropertiesAsync((string[])["System.FileFRN"]);
				return (ulong?)extra["System.FileFRN"];
			}
		}
	}
}
