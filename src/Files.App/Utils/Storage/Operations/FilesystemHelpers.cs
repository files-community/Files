// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.UI.Shell;
using FileAttributes = System.IO.FileAttributes;

namespace Files.App.Utils.Storage
{
	public sealed partial class FilesystemHelpers : IFilesystemHelpers
	{
		private readonly IStorageTrashBinService StorageTrashBinService = Ioc.Default.GetRequiredService<IStorageTrashBinService>();
		private readonly static StatusCenterViewModel _statusCenterViewModel = Ioc.Default.GetRequiredService<StatusCenterViewModel>();

		private IShellPage associatedInstance;
		private readonly IWindowsJumpListService jumpListService;
		private ShellFilesystemOperations filesystemOperations;

		private ItemManipulationModel? itemManipulationModel => associatedInstance.SlimContentPage?.ItemManipulationModel;

		private readonly CancellationToken cancellationToken;
		private static char[] RestrictedCharacters
		{
			get
			{
				var userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
				return userSettingsService.FoldersSettingsService.AreAlternateStreamsVisible
					? ['\\', '/', '*', '?', '"', '<', '>', '|'] // Allow ":" char
					: ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
			}
		}

		private static readonly string[] RestrictedFileNames =
		[
				"CON", "PRN", "AUX",
				"NUL", "COM1", "COM2",
				"COM3", "COM4", "COM5",
				"COM6", "COM7", "COM8",
				"COM9", "LPT1", "LPT2",
				"LPT3", "LPT4", "LPT5",
				"LPT6", "LPT7", "LPT8", "LPT9"
		];

		private IUserSettingsService UserSettingsService { get; } = Ioc.Default.GetRequiredService<IUserSettingsService>();
		public FilesystemHelpers(IShellPage associatedInstance, CancellationToken cancellationToken)
		{
			this.associatedInstance = associatedInstance;
			this.cancellationToken = cancellationToken;
			jumpListService = Ioc.Default.GetRequiredService<IWindowsJumpListService>();
			filesystemOperations = new ShellFilesystemOperations(this.associatedInstance);
		}
		public async Task<(ReturnResult, IStorageItem?)> CreateAsync(IStorageItemWithPath source, bool registerHistory)
		{
			var returnStatus = ReturnResult.InProgress;
			var progress = new Progress<StatusCenterItemProgressModel>();
			progress.ProgressChanged += (s, e) => returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			if (!IsValidForFilename(source.Name))
			{
				await DialogDisplayHelper.ShowDialogAsync(
					Strings.ErrorDialogThisActionCannotBeDone.GetLocalizedResource(),
					Strings.ErrorDialogNameNotAllowed.GetLocalizedResource());
				return (ReturnResult.Failed, null);
			}

			var result = await filesystemOperations.CreateAsync(source, progress, cancellationToken);

			if (registerHistory && !string.IsNullOrWhiteSpace(source.Path))
			{
				App.HistoryWrapper.AddHistory(result.Item1);
			}

			await Task.Yield();
			return (returnStatus, result.Item2);
		}

		public async Task<ReturnResult> DeleteItemsAsync(IEnumerable<IStorageItemWithPath> source, DeleteConfirmationPolicies showDialog, bool permanently, bool registerHistory)
		{
			source = await source.ToListAsync();

			var returnStatus = ReturnResult.InProgress;

			var deleteFromRecycleBin = source.Select(item => item.Path).Any(StorageTrashBinService.IsUnderTrashBin);
			var canBeSentToBin = !deleteFromRecycleBin && await StorageTrashBinService.CanGoTrashBin(source.FirstOrDefault()?.Path);

			if (showDialog is DeleteConfirmationPolicies.Always ||
				showDialog is DeleteConfirmationPolicies.PermanentOnly &&
				(permanently || !canBeSentToBin))
			{
				var incomingItems = new List<BaseFileSystemDialogItemViewModel>();
				List<ShellFileItem>? binItems = null;

				foreach (var src in source)
				{
					if (StorageTrashBinService.IsUnderTrashBin(src.Path))
					{
						binItems ??= await StorageTrashBinService.GetAllRecycleBinFoldersAsync();

						if (!binItems.IsEmpty())
						{
							// Get original file name
							var matchingItem = binItems.FirstOrDefault(x => x.RecyclePath == src.Path);
							incomingItems.Add(new FileSystemDialogDefaultItemViewModel() { SourcePath = src.Path, DisplayName = matchingItem?.FileName ?? src.Name });
						}
					}
					else
					{
						incomingItems.Add(new FileSystemDialogDefaultItemViewModel() { SourcePath = src.Path });
					}
				}

				var dialogViewModel = FileSystemDialogViewModel.GetDialogViewModel(
					new() { IsInDeleteMode = true },
					(canBeSentToBin ? permanently : true, canBeSentToBin),
					FilesystemOperationType.Delete,
					incomingItems,
					[]);

				var dialogService = Ioc.Default.GetRequiredService<IDialogService>();

				// Return if the result isn't delete
				if (await dialogService.ShowDialogAsync(dialogViewModel) != DialogResult.Primary)
					return ReturnResult.Cancelled;

				// Delete selected items if the result is Yes
				permanently = dialogViewModel.DeletePermanently;
			}
			else
			{
				// Delete permanently if recycle bin is not supported
				permanently |= !canBeSentToBin;
			}

			// Add an in-progress card in the StatusCenter
			var banner = permanently
				? StatusCenterHelper.AddCard_Delete(returnStatus, source)
				: StatusCenterHelper.AddCard_Recycle(returnStatus, source);

			banner.ProgressEventSource.ProgressChanged += (s, e)
				=> returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			var token = banner.CancellationToken;

			var sw = new Stopwatch();
			sw.Start();

			IStorageHistory? history = await filesystemOperations.DeleteItemsAsync((IList<IStorageItemWithPath>)source, banner.ProgressEventSource, permanently, token);
			banner.Progress.ReportStatus(FileSystemStatusCode.Success);
			await Task.Yield();

			if (!permanently && registerHistory && history is not null)
				App.HistoryWrapper.AddHistory(history);

			// Execute removal tasks concurrently in background
			_ = jumpListService.RemoveFoldersAsync(source.Select(x => x.Path));

			var itemsCount = banner.TotalItemsCount;

			// Remove the in-progress card from the StatusCenter
			_statusCenterViewModel.RemoveItem(banner);

			sw.Stop();

			// Add a complete card in the StatusCenter
			_ = permanently
				? StatusCenterHelper.AddCard_Delete(token.IsCancellationRequested ? ReturnResult.Cancelled : returnStatus, source, itemsCount)
				: StatusCenterHelper.AddCard_Recycle(token.IsCancellationRequested ? ReturnResult.Cancelled : returnStatus, source, itemsCount);

			return returnStatus;
		}

		public Task<ReturnResult> DeleteItemAsync(IStorageItemWithPath source, DeleteConfirmationPolicies showDialog, bool permanently, bool registerHistory)
			=> DeleteItemsAsync(source.CreateEnumerable(), showDialog, permanently, registerHistory);

		public Task<ReturnResult> DeleteItemsAsync(IEnumerable<IStorageItem> source, DeleteConfirmationPolicies showDialog, bool permanently, bool registerHistory)
			=> DeleteItemsAsync(source.Select(item => item.FromStorageItem()
				?? throw new InvalidOperationException("A storage item could not be converted for deletion.")), showDialog, permanently, registerHistory);

		public Task<ReturnResult> DeleteItemAsync(IStorageItem source, DeleteConfirmationPolicies showDialog, bool permanently, bool registerHistory)
			=> DeleteItemAsync(source.FromStorageItem()
				?? throw new InvalidOperationException("The storage item could not be converted for deletion."), showDialog, permanently, registerHistory);

		public Task<ReturnResult> RestoreItemFromTrashAsync(IStorageItem source, string destination, bool registerHistory)
			=> RestoreItemFromTrashAsync(source.FromStorageItem()
				?? throw new InvalidOperationException("The storage item could not be converted for restoration."), destination, registerHistory);

		public Task<ReturnResult> RestoreItemsFromTrashAsync(IEnumerable<IStorageItem> source, IEnumerable<string> destination, bool registerHistory)
			=> RestoreItemsFromTrashAsync(source.Select(item => item.FromStorageItem()
				?? throw new InvalidOperationException("A storage item could not be converted for restoration.")), destination, registerHistory);

		public Task<ReturnResult> RestoreItemFromTrashAsync(IStorageItemWithPath source, string destination, bool registerHistory)
			=> RestoreItemsFromTrashAsync(source.CreateEnumerable(), destination.CreateEnumerable(), registerHistory);

		public async Task<ReturnResult> RestoreItemsFromTrashAsync(IEnumerable<IStorageItemWithPath> source, IEnumerable<string> destination, bool registerHistory)
		{
			source = await source.ToListAsync();
			destination = await destination.ToListAsync();

			var returnStatus = ReturnResult.InProgress;
			var progress = new Progress<StatusCenterItemProgressModel>();
			progress.ProgressChanged += (s, e) => returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			var sw = new Stopwatch();
			sw.Start();

			IStorageHistory? history = await filesystemOperations.RestoreItemsFromTrashAsync((IList<IStorageItemWithPath>)source, (IList<string>)destination, progress, cancellationToken);
			await Task.Yield();

			if (registerHistory && history is not null && source.Any((item) => !string.IsNullOrWhiteSpace(item.Path)))
			{
				App.HistoryWrapper.AddHistory(history);
			}
			int itemsMoved = history?.Source.Count ?? 0;

			sw.Stop();

			return returnStatus;
		}

		public async Task<ReturnResult> PerformOperationTypeAsync(
			DataPackageOperation operation,
			DataPackageView packageView,
			string destination,
			bool showDialog,
			bool registerHistory,
			bool isTargetExecutable = false,
			bool isTargetScriptFile = false)
		{
			var isMoveCompleted = false;

			try
			{
				if (destination is null)
				{
					return default;
				}
				if (destination.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.Ordinal))
				{
					return await RecycleItemsFromClipboard(packageView, destination, UserSettingsService.FoldersSettingsService.DeleteConfirmationPolicy, registerHistory);
				}
				else if (operation.HasFlag(DataPackageOperation.Move))
				{
					(var moveResult, isMoveCompleted) = await MoveItemsFromClipboardAsync(packageView, destination, showDialog, registerHistory);
					return moveResult;
				}
				else if (operation.HasFlag(DataPackageOperation.Copy))
				{
					return await CopyItemsFromClipboard(packageView, destination, showDialog, registerHistory);
				}
				else if (operation.HasFlag(DataPackageOperation.Link))
				{
					// Open with piggybacks off of the link operation, since there isn't one for it
					if (isTargetExecutable || isTargetScriptFile)
					{
						var items = await GetDraggedStorageItems(packageView);
						await NavigationHelpers.OpenItemsWithExecutableAsync(associatedInstance, items, destination);
						return ReturnResult.Success;
					}
					else
					{
						return await CreateShortcutFromClipboard(packageView, destination, showDialog, registerHistory);
					}
				}
				else if (operation.HasFlag(DataPackageOperation.None))
				{
					return await CopyItemsFromClipboard(packageView, destination, showDialog, registerHistory);
				}
				else
				{
					return default;
				}
			}
			finally
			{
				try
				{
					// File Explorer deletes whatever is left of cut items when a move is reported, including skipped ones
					var requestedOperation = packageView.RequestedOperation;
					packageView.ReportOperationCompleted(requestedOperation.HasFlag(DataPackageOperation.Move) && !isMoveCompleted ? DataPackageOperation.None : requestedOperation);
				}
				// The source app owns the data object behind packageView; RequestedOperation and
				// ReportOperationCompleted throw COMException if it revoked the data object or
				// exited while the operation was running
				catch (COMException)
				{
				}
			}
		}

		public Task<ReturnResult> CopyItemsAsync(IEnumerable<IStorageItem> source, IEnumerable<string> destination, bool showDialog, bool registerHistory)
			=> CopyItemsAsync(source.Select(item => item.FromStorageItem()
				?? throw new InvalidOperationException("A storage item could not be converted for copying.")), destination, showDialog, registerHistory);

		public Task<ReturnResult> CopyItemAsync(IStorageItem source, string destination, bool showDialog, bool registerHistory)
			=> CopyItemAsync(source.FromStorageItem()
				?? throw new InvalidOperationException("The storage item could not be converted for copying."), destination, showDialog, registerHistory);

		public async Task<ReturnResult> CopyItemsAsync(IEnumerable<IStorageItemWithPath> source, IEnumerable<string> destination, bool showDialog, bool registerHistory)
		{
			source = await source.ToListAsync();
			destination = await destination.ToListAsync();

			var returnStatus = ReturnResult.InProgress;

			var banner = StatusCenterHelper.AddCard_Copy(
				returnStatus,
				source,
				destination);

			banner.ProgressEventSource.ProgressChanged += (s, e)
				=> returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			var token = banner.CancellationToken;

			var (collisions, cancelOperation, itemsResult) = await GetCollisions(FilesystemOperationType.Copy, source, destination, showDialog);

			if (cancelOperation)
			{
				_statusCenterViewModel.RemoveItem(banner);
				return ReturnResult.Cancelled;
			}

			itemManipulationModel?.ClearSelection();

			IStorageHistory? history = null;
			try
			{
				history = await filesystemOperations.CopyItemsAsync((IList<IStorageItemWithPath>)source, (IList<string>)destination, collisions, banner.ProgressEventSource, token);
			}
			catch (OperationCanceledException)
			{
				returnStatus = ReturnResult.Cancelled;
			}

			if (returnStatus == ReturnResult.InProgress || returnStatus == ReturnResult.Success)
				banner.Progress.ReportStatus(FileSystemStatusCode.Success);

			if (registerHistory &&
				history?.Destination is { } historyDestinations &&
				source.Any((item) => !string.IsNullOrWhiteSpace(item.Path)))
			{
				foreach (var (histSrcItem, histDestItem) in history.Source.Zip(historyDestinations).ToList())
				{
					foreach (var conflictItem in itemsResult)
					{
						if (!string.IsNullOrEmpty(conflictItem.CustomName) && conflictItem.SourcePath == histSrcItem.Path && Path.GetFileName(conflictItem.SourcePath) != conflictItem.CustomName)
						{
							var renameHistory = await filesystemOperations.RenameAsync(histDestItem, conflictItem.CustomName, NameCollisionOption.FailIfExists, banner.ProgressEventSource, token);
							if (renameHistory?.Destination is { Count: > 0 } renameDestinations)
								historyDestinations[history.Source.IndexOf(histSrcItem)] = renameDestinations[0];
						}
					}
				}
				App.HistoryWrapper.AddHistory(history);
			}

			await Task.Yield();

			var itemsCount = banner.TotalItemsCount;

			_statusCenterViewModel.RemoveItem(banner);

			StatusCenterHelper.AddCard_Copy(
				token.IsCancellationRequested ? ReturnResult.Cancelled : returnStatus,
				source,
				destination,
				itemsCount);

			return returnStatus;
		}

		public Task<ReturnResult> CopyItemAsync(IStorageItemWithPath source, string destination, bool showDialog, bool registerHistory)
			=> CopyItemsAsync(source.CreateEnumerable(), destination.CreateEnumerable(), showDialog, registerHistory);

		public async Task<ReturnResult> CopyItemsFromClipboard(DataPackageView packageView, string destination, bool showDialog, bool registerHistory)
		{
			var source = await GetDraggedStorageItems(packageView);

			if (!source.IsEmpty())
			{
				var destinations = await GetPasteDestinationsAsync(source, destination);
				if (destinations is null)
					return ReturnResult.Failed;

				return await CopyItemsAsync(source, destinations, showDialog, registerHistory);
			}

			if (packageView.Contains(StandardDataFormats.Bitmap))
			{
				try
				{
					var imgSource = await packageView.GetBitmapAsync();
					using var imageStream = await imgSource.OpenReadAsync();
					var folder = await StorageFileExtensions.DangerousGetFolderFromPathAsync(destination);
					if (folder is null)
						return ReturnResult.Failed;

					// Set the name of the file to be the current time and date
					var file = await folder.CreateFileAsync($"{DateTime.Now:MM-dd-yy-HHmmss}.png", CreationCollisionOption.GenerateUniqueName);

					SoftwareBitmap softwareBitmap;

					// Create the decoder from the stream
					BitmapDecoder decoder = await BitmapDecoder.CreateAsync(imageStream);

					// Get the SoftwareBitmap representation of the file
					softwareBitmap = await decoder.GetSoftwareBitmapAsync();

					await BitmapHelper.SaveSoftwareBitmapToFileAsync(softwareBitmap, file, BitmapEncoder.PngEncoderId);
					return ReturnResult.Success;
				}
				catch (Exception)
				{
					return ReturnResult.UnknownException;
				}
			}

			// Happens if you copy some text and then you Ctrl+V in Files
			return ReturnResult.BadArgumentException;
		}

		public Task<ReturnResult> MoveItemsAsync(IEnumerable<IStorageItem> source, IEnumerable<string> destination, bool showDialog, bool registerHistory)
			=> MoveItemsAsync(source.Select(item => item.FromStorageItem()
				?? throw new InvalidOperationException("A storage item could not be converted for moving.")), destination, showDialog, registerHistory);

		public Task<ReturnResult> MoveItemAsync(IStorageItem source, string destination, bool showDialog, bool registerHistory)
			=> MoveItemAsync(source.FromStorageItem()
				?? throw new InvalidOperationException("The storage item could not be converted for moving."), destination, showDialog, registerHistory);

		public async Task<ReturnResult> MoveItemsAsync(IEnumerable<IStorageItemWithPath> source, IEnumerable<string> destination, bool showDialog, bool registerHistory)
			=> (await MoveItemsWithCompletionAsync(source, destination, showDialog, registerHistory)).Result;

		private async Task<(ReturnResult Result, bool IsCompleted)> MoveItemsWithCompletionAsync(IEnumerable<IStorageItemWithPath> source, IEnumerable<string> destination, bool showDialog, bool registerHistory)
		{
			source = await source.ToListAsync();
			destination = await destination.ToListAsync();

			var returnStatus = ReturnResult.InProgress;

			var banner = StatusCenterHelper.AddCard_Move(
				returnStatus,
				source,
				destination);

			banner.ProgressEventSource.ProgressChanged += (s, e) =>
			{
				var newStatus = e.Status!.Value.ToStatus();
				returnStatus = newStatus == ReturnResult.Success || returnStatus < ReturnResult.Failed ? newStatus : returnStatus;
			};

			var token = banner.CancellationToken;

			var (collisions, cancelOperation, itemsResult) = await GetCollisions(FilesystemOperationType.Move, source, destination, showDialog);

			if (cancelOperation)
			{
				_statusCenterViewModel.RemoveItem(banner);

				return (ReturnResult.Cancelled, false);
			}

			itemManipulationModel?.ClearSelection();

			var moveResult = await filesystemOperations.MoveItemsAsync((IList<IStorageItemWithPath>)source, (IList<string>)destination, collisions, banner.ProgressEventSource, token);
			var history = moveResult.History;

			if (moveResult.FailureStatus is { } failureStatus)
			{
				returnStatus = failureStatus.ToStatus();
				banner.Progress.ReportStatus(failureStatus);
			}
			else if (returnStatus == ReturnResult.InProgress || returnStatus == ReturnResult.Success)
				banner.Progress.ReportStatus(FileSystemStatusCode.Success);

			await Task.Yield();

			if (registerHistory &&
				history?.Destination is { } historyDestinations &&
				source.Any((item) => !string.IsNullOrWhiteSpace(item.Path)))
			{
				foreach (var (histSrcItem, histDestItem) in history.Source.Zip(historyDestinations).ToList())
				{
					foreach (var conflictItem in itemsResult)
					{
						if (!string.IsNullOrEmpty(conflictItem.CustomName) && conflictItem.SourcePath == histSrcItem.Path)
						{
							var renameHistory = await filesystemOperations.RenameAsync(histDestItem, conflictItem.CustomName, NameCollisionOption.FailIfExists, banner.ProgressEventSource, token);
							if (renameHistory?.Destination is { Count: > 0 } renameDestinations)
								historyDestinations[history.Source.IndexOf(histSrcItem)] = renameDestinations[0];
						}
					}
				}

				App.HistoryWrapper.AddHistory(history);
			}

			// Execute removal tasks concurrently in background
			_ = jumpListService.RemoveFoldersAsync(source.Select(x => x.Path));

			var itemsCount = banner.TotalItemsCount;

			_statusCenterViewModel.RemoveItem(banner);

			StatusCenterHelper.AddCard_Move(
				token.IsCancellationRequested ? ReturnResult.Cancelled : returnStatus,
				source,
				destination,
				itemsCount);

			return (returnStatus, moveResult.AllItemsTransferred && !token.IsCancellationRequested);
		}

		public Task<ReturnResult> MoveItemAsync(IStorageItemWithPath source, string destination, bool showDialog, bool registerHistory)
			=> MoveItemsAsync(source.CreateEnumerable(), destination.CreateEnumerable(), showDialog, registerHistory);

		public async Task<ReturnResult> MoveItemsFromClipboard(DataPackageView packageView, string destination, bool showDialog, bool registerHistory)
			=> (await MoveItemsFromClipboardAsync(packageView, destination, showDialog, registerHistory)).Result;

		private async Task<(ReturnResult Result, bool IsCompleted)> MoveItemsFromClipboardAsync(DataPackageView packageView, string destination, bool showDialog, bool registerHistory)
		{
			if (!HasDraggedStorageItems(packageView))
			{
				// Happens if you copy some text and then you Ctrl+V in Files
				return (ReturnResult.BadArgumentException, false);
			}

			var (source, isSourceComplete) = await GetDraggedStorageItemsAsync(packageView);

			var destinations = await GetPasteDestinationsAsync(source, destination);
			if (destinations is null)
				return (ReturnResult.Failed, false);

			var (returnStatus, isCompleted) = await MoveItemsWithCompletionAsync(source, destinations, showDialog, registerHistory);

			return (returnStatus, isCompleted && isSourceComplete);
		}

		/// <summary>
		/// Gets the destination of each pasted item, or null when the name of a Recycle Bin item can't be found.
		/// </summary>
		private async Task<List<string>?> GetPasteDestinationsAsync(IEnumerable<IStorageItemWithPath> source, string destination)
		{
			var destinations = new List<string>();
			List<ShellFileItem>? binItems = null;
			foreach (var item in source)
			{
				var name = item.Name;
				if (StorageTrashBinService.IsUnderTrashBin(item.Path))
				{
					binItems ??= await StorageTrashBinService.GetAllRecycleBinFoldersAsync();
					if (binItems.IsEmpty())
						return null;

					name = binItems.FirstOrDefault(x => string.Equals(x.RecyclePath, item.Path, StringComparison.OrdinalIgnoreCase))?.FileName ?? item.Name;
				}

				destinations.Add(PathNormalization.Combine(destination, name));
			}

			return destinations;
		}

		public Task<ReturnResult> RenameAsync(IStorageItem source, string newName, NameCollisionOption collision, bool registerHistory, bool showExtensionDialog = true)
			=> RenameAsync(source.FromStorageItem()
				?? throw new InvalidOperationException("The storage item could not be converted for renaming."), newName, collision, registerHistory, showExtensionDialog);

		public async Task<ReturnResult> RenameAsync(IStorageItemWithPath source, string newName, NameCollisionOption collision, bool registerHistory, bool showExtensionDialog = true)
		{
			var returnStatus = ReturnResult.InProgress;
			var progress = new Progress<StatusCenterItemProgressModel>();
			progress.ProgressChanged += (s, e) => returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			if (!IsValidForFilename(newName))
			{
				await DialogDisplayHelper.ShowDialogAsync(
					Strings.ErrorDialogThisActionCannotBeDone.GetLocalizedResource(),
					Strings.ErrorDialogNameNotAllowed.GetLocalizedResource());
				return ReturnResult.Failed;
			}

			IStorageHistory? history = null;

			switch (source.ItemType)
			{
				case FilesystemItemType.Directory:
					history = await filesystemOperations.RenameAsync(source, newName, collision, progress, cancellationToken);
					break;

				// Prompt user when extension has changed, not when file name has changed
				case FilesystemItemType.File:
					if
					(
						showExtensionDialog &&
						!Path.GetExtension(source.Path).Equals(Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase) &&
						UserSettingsService.FoldersSettingsService.ShowFileExtensionWarning
					)
					{
						var yesSelected = await DialogDisplayHelper.ShowDialogAsync(Strings.Rename.GetLocalizedResource(), Strings.RenameFileDialogText.GetLocalizedResource(), Strings.Yes.GetLocalizedResource(), Strings.No.GetLocalizedResource());
						if (yesSelected)
						{
							history = await filesystemOperations.RenameAsync(source, newName, collision, progress, cancellationToken);
							break;
						}

						break;
					}

					history = await filesystemOperations.RenameAsync(source, newName, collision, progress, cancellationToken);
					break;

				default:
					history = await filesystemOperations.RenameAsync(source, newName, collision, progress, cancellationToken);
					break;
			}

			if (registerHistory && !string.IsNullOrWhiteSpace(source.Path))
			{
				App.HistoryWrapper.AddHistory(history);
			}

			_ = jumpListService.RemoveFolderAsync(source.Path); // Remove items from jump list

			await Task.Yield();
			return returnStatus;
		}

		public async Task<ReturnResult> CreateShortcutFromClipboard(DataPackageView packageView, string destination, bool showDialog, bool registerHistory)
		{
			if (!HasDraggedStorageItems(packageView))
			{
				// Happens if you copy some text and then you Ctrl+V in Files
				return ReturnResult.BadArgumentException;
			}

			var source = await GetDraggedStorageItems(packageView);

			var returnStatus = ReturnResult.InProgress;
			var progress = new Progress<StatusCenterItemProgressModel>();
			progress.ProgressChanged += (s, e) => returnStatus = returnStatus < ReturnResult.Failed ? e.Status!.Value.ToStatus() : returnStatus;

			source = source.Where(x => !string.IsNullOrEmpty(x.Path));

			var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var dest = source.Select(x => GetAvailablePath(Path.Combine(destination, FilesystemHelpers.GetShortcutNamingPreference(x.Name)), reservedPaths));
			source = await source.ToListAsync();
			dest = await dest.ToListAsync();

			var history = await filesystemOperations.CreateShortcutItemsAsync((IList<IStorageItemWithPath>)source, (IList<string>)dest, progress, cancellationToken);

			if (registerHistory)
			{
				App.HistoryWrapper.AddHistory(history);
			}

			await Task.Yield();
			return returnStatus;
		}

		public async Task<ReturnResult> RecycleItemsFromClipboard(DataPackageView packageView, string destination, DeleteConfirmationPolicies showDialog, bool registerHistory)
		{
			if (!HasDraggedStorageItems(packageView))
			{
				// Happens if you copy some text and then you Ctrl+V in Files
				return ReturnResult.BadArgumentException;
			}

			var source = await GetDraggedStorageItems(packageView);
			ReturnResult returnStatus = ReturnResult.InProgress;

			source = source.Where(x => !StorageTrashBinService.IsUnderTrashBin(x.Path)); // Can't recycle items already in recyclebin
			returnStatus = await DeleteItemsAsync(source, showDialog, false, registerHistory);

			return returnStatus;
		}
		public static bool IsValidForFilename(string name)
			=> !string.IsNullOrWhiteSpace(name) && !ContainsRestrictedCharacters(name) && !ContainsRestrictedFileName(name);

		private static async Task<bool> FtpFileExistsAsync(string path)
		{
			try
			{
				var normalizedPath = path.Replace('\\', '/');
				var parentPath = PathNormalization.GetParentDir(normalizedPath);
				if (string.IsNullOrEmpty(parentPath) || parentPath.Length + 1 >= normalizedPath.Length)
					return false;

				if (await FtpStorageFolder.FromPathAsync(parentPath) is not FtpStorageFolder parent)
					return false;

				var fileName = normalizedPath[(parentPath.Length + 1)..];
				return await parent.GetFileAsync(fileName) is not null;
			}
			catch
			{
				return false;
			}
		}

		private static async Task<(List<FileNameConflictResolveOptionType> collisions, bool cancelOperation, IEnumerable<IFileSystemDialogConflictItemViewModel>)> GetCollisions(FilesystemOperationType operationType, IEnumerable<IStorageItemWithPath> source, IEnumerable<string> destination, bool forceDialog)
		{
			var nonConflictingItems = new List<BaseFileSystemDialogItemViewModel>();
			var conflictingItems = new List<BaseFileSystemDialogItemViewModel>();
			var sourceItems = new List<FileSystemDialogConflictItemViewModel>();

			foreach (var (src, dest) in source.Zip(destination))
			{
				string itemPathOrName = string.IsNullOrEmpty(src.Path) ? src.Name : src.Path;
				var incomingItem = new FileSystemDialogConflictItemViewModel
				{
					ConflictResolveOption = FileNameConflictResolveOptionType.None,
					SourcePath = itemPathOrName,
					DestinationPath = dest,
					DestinationDisplayName = Path.GetFileName(dest)
				};

				sourceItems.Add(incomingItem);

				// Assume GenerateNewName when source and destination are the same
				if (string.IsNullOrEmpty(src.Path) || src.Path != dest)
				{
					// Same item names in both directories
					if (StorageHelpers.Exists(dest) ||
						(FtpHelpers.IsFtpPath(dest) &&
						await FtpFileExistsAsync(dest)))
					{
						incomingItem.ConflictResolveOption = FileNameConflictResolveOptionType.GenerateNewName;
						conflictingItems.Add(incomingItem);
						continue;
					}
				}

				nonConflictingItems.Add(incomingItem);
			}

			IEnumerable<IFileSystemDialogConflictItemViewModel>? itemsResult = null;

			bool mustResolveConflicts = conflictingItems.Count > 0;
			if (mustResolveConflicts || forceDialog)
			{
				var dialogService = Ioc.Default.GetRequiredService<IDialogService>();

				var dialogViewModel = FileSystemDialogViewModel.GetDialogViewModel(
					new() { ConflictsExist = mustResolveConflicts },
					(false, false),
					operationType,
					nonConflictingItems,
					conflictingItems);

				var result = await dialogService.ShowDialogAsync(dialogViewModel);
				itemsResult = dialogViewModel.GetItemsResult();
				if (mustResolveConflicts) // If there were conflicts, result buttons are different
				{
					if (result != DialogResult.Primary) // Operation was cancelled
					{
						return ([], true, itemsResult);
					}
				}
			}

			var newCollisions = itemsResult is null
				? sourceItems.Select(_ => FileNameConflictResolveOptionType.GenerateNewName).ToList()
				: sourceItems.Select(x => x.ConflictResolveOption).ToList();

			return (newCollisions, false, itemsResult ?? new List<IFileSystemDialogConflictItemViewModel>());
		}

		public static bool HasDraggedStorageItems(DataPackageView packageView)
		{
			return packageView is not null && (packageView.Contains(StandardDataFormats.StorageItems) || packageView.Contains("FileDrop"));
		}

		public static async Task<IEnumerable<IStorageItemWithPath>> GetDraggedStorageItems(DataPackageView packageView)
			=> (await GetDraggedStorageItemsAsync(packageView)).Items;

		private static async Task<(IEnumerable<IStorageItemWithPath> Items, bool IsComplete)> GetDraggedStorageItemsAsync(DataPackageView packageView)
		{
			var itemsList = new List<IStorageItemWithPath>();
			var hasVirtualItems = false;
			var isComplete = true;

			if (packageView.Contains(StandardDataFormats.StorageItems))
			{
				try
				{
					var source = await packageView.GetStorageItemsAsync();
					itemsList.AddRange(source.Select(item => item.FromStorageItem()
						?? throw new InvalidOperationException("A dragged storage item could not be converted.")));
				}
				catch (Exception ex) when ((uint)ex.HResult == 0x80040064 || (uint)ex.HResult == 0x8004006A)
				{
					hasVirtualItems = true;
				}
				catch (Exception ex) when ((uint)ex.HResult == 0x80070490) // ERROR_NOT_FOUND
				{
					// The source app's storage items provider failed, so the FileDrop list below is used instead
					if (!packageView.Contains("FileDrop"))
					{
						App.Logger.LogWarning(ex, ex.Message);
						return (itemsList, false);
					}
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, ex.Message);
					return (itemsList, false);
				}
			}

			if (hasVirtualItems && !packageView.Contains("FileContents"))
				isComplete = false;

			// workaround for pasting folders from remote desktop (#12318)
			try
			{
				if (hasVirtualItems && packageView.Contains("FileContents"))
				{
					var dataObject = ShellDataObject.GetClipboard();
					if (dataObject is null)
						return (itemsList, false);

					var descriptors = ShellDataObject.GetFileDescriptors(dataObject);
					if (descriptors is null)
					{
						isComplete = false;
						descriptors = [];
					}

					for (var ii = 0; ii < descriptors.Count; ii++)
					{
						var descriptor = descriptors[ii];
						if (descriptor.Attributes.HasFlag(FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_DIRECTORY))
							itemsList.Add(new VirtualStorageFolder(descriptor.Name).FromStorageItem()!);
						else if (ShellDataObject.TryGetFileContents(dataObject, ii, out var stream, out var medium))
						{
							var streamContent = new ComStreamWrapper(stream!, medium);
							itemsList.Add(new VirtualStorageFile(streamContent, descriptor.Name).FromStorageItem()!);
						}
						else
						{
							isComplete = false;
						}
					}
				}
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, ex.Message);
				isComplete = false;
			}

			// workaround for GetStorageItemsAsync() bug that only yields 16 items at most
			// https://learn.microsoft.com/windows/win32/shell/clipboard#cf_hdrop
			if (packageView.Contains("FileDrop"))
			{
				var fileDropData = await SafetyExtensions.IgnoreExceptions(
					() => packageView.GetDataAsync("FileDrop").AsTask());
				if (fileDropData is not IRandomAccessStream stream)
				{
					isComplete = false;
				}
				else
				{
					stream.Seek(0);

					byte[]? dropBytes = null;
					int bytesRead = 0;
					try
					{
						dropBytes = new byte[stream.Size];
						await stream.AsStreamForRead().ReadExactlyAsync(dropBytes);
						bytesRead = dropBytes.Length;
					}
					catch (Exception ex) when (ex is COMException or EndOfStreamException)
					{
					}

					if (bytesRead <= 0)
					{
						isComplete = false;
					}
					else
					{
						IntPtr dropStructPointer = Marshal.AllocHGlobal(dropBytes!.Length);

						try
						{
							Marshal.Copy(dropBytes, 0, dropStructPointer, dropBytes.Length);
							HDROP dropStructHandle = new(dropStructPointer);

							var itemPaths = new List<string>();
							uint filesCount = PInvoke.DragQueryFile(dropStructHandle, uint.MaxValue, Span<char>.Empty);
							for (uint i = 0; i < filesCount; i++)
							{
								uint charsNeeded = PInvoke.DragQueryFile(dropStructHandle, i, Span<char>.Empty);
								uint bufferSpaceRequired = charsNeeded + 1; // include space for terminating null character
								char[] buffer = new char[bufferSpaceRequired];
								uint charsCopied = PInvoke.DragQueryFile(dropStructHandle, i, buffer);

								if (charsCopied > 0)
								{
									string path = new(buffer, 0, (int)charsCopied);
									itemPaths.Add(Path.GetFullPath(path));
								}
								else
								{
									isComplete = false;
								}
							}

							foreach (var path in itemPaths)
							{
								var isDirectory = Win32Helper.HasFileAttribute(path, FileAttributes.Directory);
								itemsList.Add(StorageHelpers.FromPathAndType(path, isDirectory ? FilesystemItemType.Directory : FilesystemItemType.File));
							}
						}
						finally
						{
							Marshal.FreeHGlobal(dropStructPointer);
						}
					}
				}
			}

			// Items without a path, such as virtual files, can share a name and are kept
			var paths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			itemsList = itemsList.Where(x => string.IsNullOrEmpty(x.Path) || IsNewItem(x.Path)).ToList();
			return (itemsList, isComplete && itemsList.Count > 0);

			// Paths that differ only in letter case are the same item, unless they are separate files in a case-sensitive folder
			bool IsNewItem(string path)
			{
				if (!paths.TryGetValue(path, out var listedPaths))
				{
					paths[path] = [path];
					return true;
				}

				if (listedPaths.Contains(path) || Win32Helper.GetFileFRN(path) is not { } id || listedPaths.Any(x => Win32Helper.GetFileFRN(x) is not { } otherId || otherId == id))
					return false;

				listedPaths.Add(path);
				return true;
			}
		}

		public static string FilterRestrictedCharacters(string input)
		{
			int invalidCharIndex;
			while ((invalidCharIndex = input.IndexOfAny(RestrictedCharacters)) >= 0)
			{
				input = input.Remove(invalidCharIndex, 1);
			}
			return input;
		}

		public static bool ContainsRestrictedCharacters(string input)
		{
			return input.IndexOfAny(RestrictedCharacters) >= 0;
		}

		public static bool ContainsRestrictedFileName(string input)
		{
			foreach (string name in RestrictedFileNames)
			{
				if (input.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (input.Length == name.Length || input[name.Length] == '.'))
					return true;
			}

			return false;
		}


		/// <summary>
		/// Gets the path, or the first "name (n).ext" variant of it, that isn't used by an existing item or by <paramref name="reservedPaths"/>.
		/// </summary>
		public static string GetAvailablePath(string path, ISet<string>? reservedPaths = null)
		{
			var directory = Path.GetDirectoryName(path) ?? string.Empty;
			var name = Path.GetFileNameWithoutExtension(path);
			var extension = Path.GetExtension(path);
			var candidate = path;

			for (var attempt = 2; Path.Exists(candidate) || reservedPaths?.Contains(candidate) is true; attempt++)
				candidate = Path.Combine(directory, $"{name} ({attempt}){extension}");

			reservedPaths?.Add(candidate);
			return candidate;
		}

		/// <summary>
		/// Gets the shortcut naming template from File Explorer
		/// </summary>
		public static string GetShortcutNamingPreference(string? itemName)
		{
			var keyName = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\NamingTemplates";
			var value = Registry.GetValue(keyName, "ShortcutNameTemplate", null);

			if (value is null)
				return string.Format(Strings.ShortcutCreateNewSuffix.GetLocalizedResource(), itemName) + ".lnk";
			else
			{
				// Trim the quotes and the "%s" from the string
				value = value?.ToString()?.TrimStart(['"', '%', 's']);
				value = value?.ToString()?.TrimEnd(['"']);

				return itemName + value;
			}
		}


		public void Dispose()
		{
			filesystemOperations?.Dispose();

			// SUPPRESS: Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS8625
			associatedInstance = null;
			filesystemOperations = null;
		}
	}
}
