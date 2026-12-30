// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Storage;
using Windows.System;
using WinRT;

namespace Files.App.ViewModels.Layouts
{
	/// <summary>
	/// Represents ViewModel for <see cref="BaseLayoutPage"/>.
	/// </summary>
	public sealed partial class BaseLayoutViewModel : IDisposable
	{
		private ICommandManager Commands { get; } = Ioc.Default.GetRequiredService<ICommandManager>();
		private ILogger? Logger { get; } = Ioc.Default.GetRequiredService<ILogger<App>>();

		private readonly IShellPage _associatedInstance;

		private readonly ItemManipulationModel _itemManipulationModel;

		private (string? Path, Task<string> Name) _dragCaptionFolderName;

		public ICommand CreateNewFileCommand { get; private set; }

		public ICommand ItemPointerPressedCommand { get; private set; }

		public ICommand PointerWheelChangedCommand { get; private set; }

		public ICommand DragOverCommand { get; private set; }

		public ICommand DropCommand { get; private set; }

		public BaseLayoutViewModel(IShellPage associatedInstance, ItemManipulationModel itemManipulationModel)
		{
			_associatedInstance = associatedInstance;
			_itemManipulationModel = itemManipulationModel;

			CreateNewFileCommand = new RelayCommand<ShellNewEntry?>(CreateNewFile);
			ItemPointerPressedCommand = new AsyncRelayCommand<PointerRoutedEventArgs>(ItemPointerPressedAsync);
			PointerWheelChangedCommand = new RelayCommand<PointerRoutedEventArgs>(PointerWheelChanged);
			DragOverCommand = new AsyncRelayCommand<DragEventArgs>(DragOverAsync);
			DropCommand = new AsyncRelayCommand<DragEventArgs>(DropAsync);
		}

		private void CreateNewFile(ShellNewEntry? f)
		{
			_ = UIFilesystemHelpers.CreateFileFromDialogResultTypeAsync(AddItemDialogItemType.File, f, _associatedInstance);
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private async Task ItemPointerPressedAsync(PointerRoutedEventArgs? e)
		{
			if (e is null)
				return;

			// If a folder item was clicked, disable middle mouse click to scroll to cancel the mouse scrolling state and re-enable it
			if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed &&
				e.OriginalSource is FrameworkElement { DataContext: ListedItem Item } &&
				Item.PrimaryItemAttribute == StorageItemTypes.Folder)
			{
				var contentPage = _associatedInstance.SlimContentPage
					?? throw new InvalidOperationException("The shell page does not have an active content page.");
				contentPage.IsMiddleClickToScrollEnabled = false;
				contentPage.IsMiddleClickToScrollEnabled = true;

				if (Item.IsShortcut)
				{
					var targetPath = ((e.OriginalSource as FrameworkElement)?.DataContext as IShortcutItem)?.TargetPath;
					await NavigationHelpers.OpenPathInNewTab(!string.IsNullOrEmpty(targetPath) ? targetPath : Item.GetRequiredPath());
				}
				else
					await NavigationHelpers.OpenPathInNewTab(Item.ItemPath);
			}
		}

		private void PointerWheelChanged(PointerRoutedEventArgs? e)
		{
			if (e is null)
				return;

			if (e.KeyModifiers is VirtualKeyModifiers.Control &&
				_associatedInstance.IsCurrentInstance)
			{
				int delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;

				// Mouse wheel down
				if (delta < 0)
					Commands.LayoutDecreaseSize.ExecuteAsync();
				// Mouse wheel up
				else if (delta > 0)
					Commands.LayoutIncreaseSize.ExecuteAsync();

				e.Handled = true;
			}
		}

		// Drag over is raised on every pointer move, so the name is looked up once per folder and off the UI thread
		private Task<string> GetDragCaptionFolderNameAsync(string workingDirectory)
		{
			if (_dragCaptionFolderName.Path != workingDirectory)
			{
				_dragCaptionFolderName = (workingDirectory, Path.IsPathFullyQualified(workingDirectory)
					? Task.Run(() => StatusCenterHelper.GetDirectoryDisplayName(workingDirectory))
					: Task.FromResult(Path.GetFileName(workingDirectory)));
			}

			return _dragCaptionFolderName.Name;
		}

		public async Task DragOverAsync(DragEventArgs? e)
		{
			if (e is null)
				return;

			ShellDropMenu.TrackDragOver(e);

			var deferral = e.GetDeferral();

			if (_associatedInstance.InstanceViewModel.IsPageTypeSearchResults)
			{
				e.AcceptedOperation = DataPackageOperation.None;
				deferral.Complete();

				return;
			}

			// Check if ShellViewModel is initialized to prevent race condition
			if (_associatedInstance.ShellViewModel is null)
			{
				e.AcceptedOperation = DataPackageOperation.None;
				deferral.Complete();
				return;
			}

			if (FilesystemHelpers.HasDraggedStorageItems(e.DataView))
			{
				e.Handled = true;

				var workingDirectoryPath = _associatedInstance.ShellViewModel.WorkingDirectory
					?? throw new InvalidOperationException("The shell page does not have a working directory.");
				var workingDirectory = workingDirectoryPath.TrimPath()!;
				var folderName = Path.IsPathRooted(workingDirectory) && Path.GetPathRoot(workingDirectory) == workingDirectory ? Path.GetPathRoot(workingDirectory) : await GetDragCaptionFolderNameAsync(workingDirectory);

				if (e.DataView.Contains(StandardDataFormats.Uri) && await TryGetUriAsync(e.DataView) is { } uri)
				{
					if (GitHelpers.IsValidRepoUrl(uri.ToString()))
					{
						e.DragUIOverride.IsCaptionVisible = true;
						e.DragUIOverride.Caption = string.Format(Strings.CloneToFolderCaptionText.GetLocalizedResource(), folderName);
						e.AcceptedOperation = DataPackageOperation.Copy;
						deferral.Complete();
						return;
					}
				}

				var draggedItems = await FilesystemHelpers.GetDraggedStorageItems(e.DataView);

				// As long as one file doesn't already belong to this folder, and this folder isn't one of the dragged items or inside one
				if (_associatedInstance.InstanceViewModel.IsPageTypeSearchResults ||
					draggedItems.Any() && (draggedItems.AreItemsAlreadyInFolder(workingDirectoryPath) || draggedItems.ContainsDestinationOrAncestor(workingDirectoryPath)))
				{
					e.AcceptedOperation = DataPackageOperation.None;
				}
				else if (!draggedItems.Any())
				{
					e.AcceptedOperation = DataPackageOperation.None;
				}
				else
				{
					try
					{
						e.DragUIOverride.IsCaptionVisible = true;
						if (e.DataView.Properties.TryGetValue("Files_ActionBinder", out var actionBinder) && actionBinder is "Files_ShelfBinder")
						{
							e.DragUIOverride.Caption = string.Format(Strings.LinkToFolderCaptionText.GetLocalizedResource(), folderName);
							e.AcceptedOperation = DataPackageOperation.Link;
						}
						else if (workingDirectory.StartsWith(Constants.UserEnvironmentPaths.RecycleBinPath, StringComparison.Ordinal))
						{
							e.DragUIOverride.Caption = string.Format(Strings.MoveToFolderCaptionText.GetLocalizedResource(), folderName);
							// Some applications such as Edge can't raise the drop event by the Move flag (#14008), so we set the Copy flag as well.
							e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
						}
						else if (e.Modifiers.HasFlag(DragDropModifiers.Alt) || e.Modifiers.HasFlag(DragDropModifiers.Control | DragDropModifiers.Shift))
						{
							e.DragUIOverride.Caption = string.Format(Strings.LinkToFolderCaptionText.GetLocalizedResource(), folderName);
							e.AcceptedOperation = DataPackageOperation.Link;
						}
						else if (e.Modifiers.HasFlag(DragDropModifiers.Control))
						{
							e.DragUIOverride.Caption = string.Format(Strings.CopyToFolderCaptionText.GetLocalizedResource(), folderName);
							e.AcceptedOperation = DataPackageOperation.Copy;
						}
						else if (e.Modifiers.HasFlag(DragDropModifiers.Shift))
						{
							e.DragUIOverride.Caption = string.Format(Strings.MoveToFolderCaptionText.GetLocalizedResource(), folderName);
							// Some applications such as Edge can't raise the drop event by the Move flag (#14008), so we set the Copy flag as well.
							e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
						}
						else if (draggedItems.Any(x =>
							x.Item is ZipStorageFile ||
							x.Item is ZipStorageFolder) ||
							ZipStorageFolder.IsZipPath(workingDirectory))
						{
							e.DragUIOverride.Caption = string.Format(Strings.CopyToFolderCaptionText.GetLocalizedResource(), folderName);
							e.AcceptedOperation = DataPackageOperation.Copy;
						}
						else if (draggedItems.AreItemsInSameDrive(workingDirectoryPath))
						{
							e.DragUIOverride.Caption = string.Format(Strings.MoveToFolderCaptionText.GetLocalizedResource(), folderName);
							// Some applications such as Edge can't raise the drop event by the Move flag (#14008), so we set the Copy flag as well.
							e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
						}
						else
						{
							e.DragUIOverride.Caption = string.Format(Strings.CopyToFolderCaptionText.GetLocalizedResource(), folderName);
							e.AcceptedOperation = DataPackageOperation.Copy;
						}

						_itemManipulationModel.ClearSelection();
					}
					catch (COMException ex) when (ex.Message.Contains("RPC server is unavailable"))
					{
						Logger?.LogDebug(ex, ex.Message);
					}
				}
			}

			deferral.Complete();
		}

		[DynamicWindowsRuntimeCast(typeof(UIElement))]
		public async Task DropAsync(DragEventArgs? e)
		{
			if (e is null)
				return;

			if (e.DataView is null)
			{
				e.AcceptedOperation = DataPackageOperation.None;
				return;
			}

			e.Handled = true;
			if (e.DataView.Contains(StandardDataFormats.Uri) && await TryGetUriAsync(e.DataView) is { } uri)
			{
				if (GitHelpers.IsValidRepoUrl(uri.ToString()))
				{
					Commands.GitClone.Execute(uri.ToString());
					return;
				}
			}

			// Check if ShellViewModel is initialized to prevent race condition
			if (_associatedInstance.ShellViewModel is null)
			{
				e.AcceptedOperation = DataPackageOperation.None;
				return;
			}

			var deferral = e.GetDeferral();
			try
			{
				if (!FilesystemHelpers.HasDraggedStorageItems(e.DataView))
					return;
				var workingDirectoryPath = _associatedInstance.ShellViewModel.WorkingDirectory
					?? throw new InvalidOperationException("The shell page does not have a working directory.");

				if (await ShellDropMenu.TryShowAsync(e, workingDirectoryPath))
					return;

				if (e.DataView.Properties.TryGetValue("Files_ActionBinder", out var actionBinder) && actionBinder is "Files_ShelfBinder")
				{
					if (e.OriginalSource is not UIElement uiElement)
						return;

					var pwd = workingDirectoryPath.TrimPath();
					var folderName = Path.IsPathRooted(pwd) && Path.GetPathRoot(pwd) == pwd ? Path.GetPathRoot(pwd) : Path.GetFileName(pwd);
					var menuFlyout = new MenuFlyout()
					{
						Items =
						{
							new MenuFlyoutItem() { Text = string.Format(Strings.CopyToFolderCaptionText.GetLocalizedResource(), folderName), Command = new AsyncRelayCommand(async ct =>
								await _associatedInstance.FilesystemHelpers.PerformOperationTypeAsync(DataPackageOperation.Copy, e.DataView, workingDirectoryPath, false, true)) },
							new MenuFlyoutItem() { Text = string.Format(Strings.MoveToFolderCaptionText.GetLocalizedResource(), folderName), Command = new AsyncRelayCommand(async ct =>
								await _associatedInstance.FilesystemHelpers.PerformOperationTypeAsync(DataPackageOperation.Move, e.DataView, workingDirectoryPath, false, true)) },
							new MenuFlyoutItem() { Text = string.Format(Strings.LinkToFolderCaptionText.GetLocalizedResource(), folderName), Command = new AsyncRelayCommand(async ct =>
								await _associatedInstance.FilesystemHelpers.PerformOperationTypeAsync(DataPackageOperation.Link, e.DataView, workingDirectoryPath, false, true)) }
						}
					};

					menuFlyout.ShowAt(uiElement, e.GetPosition(uiElement));
				}
				else
				{
					await _associatedInstance.FilesystemHelpers.PerformOperationTypeAsync(e.AcceptedOperation, e.DataView, workingDirectoryPath, false, true);
					await _associatedInstance.RefreshIfNoWatcherExistsAsync();
				}
			}
			finally
			{
				deferral.Complete();
			}
		}

		// Dragged data can carry a malformed URI or advertise one it can't deliver; GetUriAsync throws for both.
		private static async Task<Uri?> TryGetUriAsync(DataPackageView dataView)
		{
			try
			{
				return await dataView.GetUriAsync();
			}
			catch (Exception ex) when (ex is UriFormatException or COMException)
			{
				return null;
			}
		}

		public void Dispose()
		{
		}
	}
}
