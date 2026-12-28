// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Helpers.ContextFlyouts;
using Files.App.ViewModels.Layouts;
using Files.App.ViewModels.Settings;
using Files.App.Views.Settings;
using Files.Shared.Helpers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Windows.Input;
using Windows.Storage;

namespace Files.App.Data.Factories
{
	/// <summary>
	/// Represents a factory to generate a list for layout pages.
	/// </summary>
	public static class ContentPageContextFlyoutFactory
	{
		private const string SortByGroup = "ContextMenuSortBy";
		private const string SortDirectionGroup = "ContextMenuSortDirection";
		private const string GroupByGroup = "ContextMenuGroupBy";
		private const string GroupDirectionGroup = "ContextMenuGroupDirection";

		// Dependency injections

		private static readonly IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private static readonly IModifiableCommandManager ModifiableCommands = Ioc.Default.GetRequiredService<IModifiableCommandManager>();
		private static readonly IAddItemService AddItemService = Ioc.Default.GetRequiredService<IAddItemService>();
		private static readonly ICommandManager Commands = Ioc.Default.GetRequiredService<ICommandManager>();
		private static IStorageArchiveService StorageArchiveService { get; } = Ioc.Default.GetRequiredService<IStorageArchiveService>();

		public static List<ContextMenuFlyoutItemViewModel> GetItemContextCommandsWithoutShellItems(CurrentInstanceViewModel currentInstanceViewModel, List<ListedItem> selectedItems, BaseLayoutViewModel commandsViewModel, bool shiftPressed, SelectedItemsPropertiesViewModel? selectedItemsPropertiesViewModel, ShellViewModel? itemViewModel = null)
		{
			var menuItemsList = GetBaseItemMenuItems(commandsViewModel: commandsViewModel, selectedItems: selectedItems, selectedItemsPropertiesViewModel: selectedItemsPropertiesViewModel, currentInstanceViewModel: currentInstanceViewModel, itemViewModel: itemViewModel);
			menuItemsList = Filter(items: menuItemsList, shiftPressed: shiftPressed, currentInstanceViewModel: currentInstanceViewModel, selectedItems: selectedItems, removeOverflowMenu: false);
			return menuItemsList;
		}

		public static Task<ShellContextMenuResult> GetItemContextShellCommandsAsync(string? workingDir, List<ListedItem> selectedItems, bool shiftPressed, bool showOpenMenu, CancellationToken cancellationToken)
		{
			return ShellContextFlyoutFactory.GetShellContextmenuAsync(shiftPressed: shiftPressed, showOpenMenu: showOpenMenu, workingDirectory: workingDir, selectedItems: selectedItems, cancellationToken: cancellationToken);
		}

		public static List<ContextMenuFlyoutItemViewModel> Filter(List<ContextMenuFlyoutItemViewModel> items, List<ListedItem> selectedItems, bool shiftPressed, CurrentInstanceViewModel currentInstanceViewModel, bool removeOverflowMenu = true)
		{
			items = items.Where(x => Check(item: x, currentInstanceViewModel: currentInstanceViewModel, selectedItems: selectedItems)).ToList();
			items.ForEach(x => x.Items = x.Items?.Where(y => Check(item: y, currentInstanceViewModel: currentInstanceViewModel, selectedItems: selectedItems)).ToList());

			var overflow = items.FirstOrDefault(x => x.ID == "ItemOverflow");
			if (overflow is not null)
			{
				var overflowMenuItems = overflow.Items
					?? throw new InvalidOperationException("The overflow menu has not been initialized.");

				if (!shiftPressed) // items with ShowOnShift to overflow menu
				{
					var overflowItems = items.Where(x => x.ShowOnShift).ToList();

					// Adds a separator between items already there and the new ones
					if (overflowMenuItems.Count != 0 && overflowItems.Count > 0 && overflowMenuItems.Last().ItemType != ContextMenuFlyoutItemType.Separator)
						overflowMenuItems.Add(new ContextMenuFlyoutItemViewModel { ItemType = ContextMenuFlyoutItemType.Separator });

					items = items.Except(overflowItems).ToList();
					overflowMenuItems.AddRange(overflowItems);
				}

				// remove the overflow if it has no child items
				if (overflowMenuItems.Count == 0 && removeOverflowMenu)
					items.Remove(overflow);
			}

			return items;
		}

		private static bool Check(ContextMenuFlyoutItemViewModel item, CurrentInstanceViewModel currentInstanceViewModel, List<ListedItem> selectedItems)
		{
			return
				(item.ShowInRecycleBin || !currentInstanceViewModel.IsPageTypeRecycleBin) &&
				(item.ShowInSearchPage || !currentInstanceViewModel.IsPageTypeSearchResults) &&
				(item.ShowInFtpPage || !currentInstanceViewModel.IsPageTypeFtp) &&
				(item.ShowInZipPage || !currentInstanceViewModel.IsPageTypeZipFolder) &&
				(!item.SingleItemOnly || selectedItems.Count == 1) &&
				item.ShowItem;
		}

		public static List<ContextMenuFlyoutItemViewModel> GetBaseItemMenuItems(
			BaseLayoutViewModel commandsViewModel,
			SelectedItemsPropertiesViewModel? selectedItemsPropertiesViewModel,
			List<ListedItem> selectedItems,
			CurrentInstanceViewModel currentInstanceViewModel,
			ShellViewModel? itemViewModel = null)
		{
			bool itemsSelected = itemViewModel is null;
			bool canDecompress = selectedItems.Any() && selectedItems.All(x => x.IsArchive)
				|| selectedItems.All(x => x.PrimaryItemAttribute == StorageItemTypes.File && FileExtensionHelpers.IsZipFile(x.FileExtension));
			bool canCompress = !canDecompress || selectedItems.Count > 1;
			bool showOpenItemWith = selectedItems.Count == 1 && selectedItems.All(
				i => (i.PrimaryItemAttribute == StorageItemTypes.File && !i.IsShortcut && !i.IsExecutable) || (i.PrimaryItemAttribute == StorageItemTypes.Folder && i.IsArchive));
			bool areAllItemsFolders = selectedItems.All(i => i.PrimaryItemAttribute == StorageItemTypes.Folder);
			bool isFirstFileExecutable = FileExtensionHelpers.IsExecutableFile(selectedItems.FirstOrDefault()?.FileExtension);
			string newArchiveName =
				Path.GetFileName(selectedItems.Count is 1 ? selectedItems[0].ItemPath : Path.GetDirectoryName(selectedItems[0].ItemPath))
				?? string.Empty;

			bool isDriveRoot = itemViewModel?.CurrentFolder is not null && (itemViewModel.CurrentFolder.ItemPath == Path.GetPathRoot(itemViewModel.CurrentFolder.ItemPath));

			// Each pin check asks the Start menu, so check each item once and only when the option is shown
			bool showPinToStart = false, showUnpinFromStart = false;
			if (UserSettingsService.GeneralSettingsService.ShowPinToStart &&
				selectedItems.All(x => x.PrimaryItemAttribute == StorageItemTypes.Folder || x.IsExecutable || (x is IShortcutItem shortcutItem && FileExtensionHelpers.IsExecutableFile(shortcutItem.TargetPath))))
			{
				showPinToStart = showUnpinFromStart = true;
				foreach (var item in selectedItems)
				{
					if (item.IsItemPinnedToStart)
						showPinToStart = false;
					else
						showUnpinFromStart = false;

					if (!showPinToStart && !showUnpinFromStart)
						break;
				}
			}

			return new List<ContextMenuFlyoutItemViewModel>()
			{
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CloseActivePane)
				{
					IsVisible = !itemsSelected && Commands.CloseActivePane.IsExecutable,
				}.Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					ShowItem = !itemsSelected && Commands.CloseActivePane.IsExecutable
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.Layout.GetLocalizedResource(),
					Glyph = "\uE8A9",
					ShowItem = !itemsSelected,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					Items =
					[
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutDetails)
						{
							IsToggle = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutCards)
						{
							IsToggle = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutList)
						{
							IsToggle = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutGrid)
						{
							IsToggle = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutColumns)
						{
							IsToggle = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.LayoutAdaptive)
						{
							IsToggle = true
						}.Build(),
					],
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.SortBy.GetLocalizedResource(),
					ThemedIconModel = new ThemedIconModel()
					{
						ThemedIconStyle = "App.ThemedIcons.Sorting",
					},
					ShowItem = !itemsSelected,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					Items =
					[
						.. GetSortMenuItems(currentInstanceViewModel.FolderSettings, itemViewModel, SortByGroup),
						new ContextMenuFlyoutItemViewModel
						{
							ItemType = ContextMenuFlyoutItemType.Separator,
							ShowInRecycleBin = true,
							ShowInSearchPage = true,
							ShowInFtpPage = true,
							ShowInZipPage = true,
						},
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SortAscending)
						{
							RadioGroup = SortDirectionGroup
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SortDescending)
						{
							RadioGroup = SortDirectionGroup
						}.Build(),
					],
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.GroupBy.GetLocalizedResource(),
					Glyph = "\uF168",
					ShowItem = !itemsSelected,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					Items =
					[
						.. GetGroupMenuItems(currentInstanceViewModel.FolderSettings, itemViewModel, GroupByGroup),
						new ContextMenuFlyoutItemViewModel
						{
							ItemType = ContextMenuFlyoutItemType.Separator,
							ShowInRecycleBin = true,
							ShowInSearchPage = true,
							ShowInFtpPage = true,
							ShowInZipPage = true,
						},
						new ContextMenuFlyoutItemViewModelBuilder(Commands.GroupAscending)
						{
							RadioGroup = GroupDirectionGroup,
							IsVisible = true
						}.Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.GroupDescending)
						{
							RadioGroup = GroupDirectionGroup,
							IsVisible = true
						}.Build(),
					],
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RefreshItems)
				{
					IsVisible = !itemsSelected,
				}.Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					ShowItem = !itemsSelected
				},
				new ContextMenuFlyoutItemViewModel()
				{
					ThemedIconModel = new ThemedIconModel()
					{
						ThemedIconStyle = Commands.AddItem.Glyph.ThemedIconStyle
					},
					Text = Commands.AddItem.Label,
					Items = GetNewItemItems(commandsViewModel, currentInstanceViewModel.CanCreateFileInPage),
					ShowItem = !itemsSelected,
					ShowInFtpPage = true
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.EmptyRecycleBin)
				{
					IsVisible = currentInstanceViewModel.IsPageTypeRecycleBin && !itemsSelected,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RestoreAllRecycleBin)
				{
					IsVisible = currentInstanceViewModel.IsPageTypeRecycleBin && !itemsSelected,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RestoreRecycleBin)
				{
					IsVisible = currentInstanceViewModel.IsPageTypeRecycleBin && itemsSelected,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenItem).Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenItemWithApplicationPicker)
				{
					Tag = "OpenWith",
				}.Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					// TODO add back text and icon when https://github.com/microsoft/microsoft-ui-xaml/issues/9409 is resolved
					//Text = "OpenWith".GetLocalizedResource(),
					//ThemedIconModel = new ThemedIconModel()
					//{
					//	ThemedIconStyle = "ColorIconOpenWith"
					//},
					Tag = "OpenWithOverflow",
					IsHidden = true,
					CollapseLabel = true,
					Items = [
						new()
						{
							Text = "Placeholder",
							ShowInSearchPage = true,
						}
					],
					ShowInSearchPage = true,
					ShowItem = itemsSelected && showOpenItemWith
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenFileLocation).Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenInNewTab)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowOpenInNewTab && Commands.OpenInNewTab.IsExecutable
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenInNewWindow)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowOpenInNewWindow && Commands.OpenInNewWindow.IsExecutable
				}.Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.OpenInNewPane.GetLocalizedResource(),
					ShowItem = UserSettingsService.GeneralSettingsService.ShowOpenInNewPane && itemsSelected && areAllItemsFolders && !currentInstanceViewModel.IsPageTypeRecycleBin && Commands.OpenInNewPane.IsExecutable,
					IsEnabled = Commands.OpenInNewPane.IsExecutable,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					Items =
					[
						new ContextMenuFlyoutItemViewModel()
						{
							Text = Strings.SplitPaneVertically.GetLocalizedResource(),
							ThemedIconModel = new() { ThemedIconStyle = "App.ThemedIcons.OpenInPaneVertical" },
							Command = Commands.OpenInNewPane,
							CommandParameter = ShellPaneArrangement.Vertical,
							ShowInSearchPage = true,
							ShowInFtpPage = true,
							ShowInZipPage = true,
						},
						new ContextMenuFlyoutItemViewModel()
						{
							Text = Strings.SplitPaneHorizontally.GetLocalizedResource(),
							ThemedIconModel = new() { ThemedIconStyle = "App.ThemedIcons.OpenInPaneHorizontal" },
							Command = Commands.OpenInNewPane,
							CommandParameter = ShellPaneArrangement.Horizontal,
							ShowInSearchPage = true,
							ShowInFtpPage = true,
							ShowInZipPage = true,
						},
					]
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenInOtherPane)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowOpenInNewPane && itemsSelected && areAllItemsFolders && !currentInstanceViewModel.IsPageTypeRecycleBin && Commands.OpenInOtherPane.IsExecutable
				}.Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.BaseLayoutItemContextFlyoutSetAsText.GetLocalizedResource(),
					ShowItem = itemsSelected && (selectedItemsPropertiesViewModel?.IsCompatibleToSetAsWindowsWallpaper ?? false),
					ShowInSearchPage = true,
					Items =
					[
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SetAsWallpaperBackground).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SetAsLockscreenBackground).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SetAsSlideshowBackground).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.SetAsAppBackground).Build(),
					]
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RotateLeft)
				{
					IsVisible = !currentInstanceViewModel.IsPageTypeRecycleBin
								&& !currentInstanceViewModel.IsPageTypeZipFolder
								&& (selectedItemsPropertiesViewModel?.IsCompatibleToSetAsWindowsWallpaper ?? false)
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RotateRight)
				{
					IsVisible = !currentInstanceViewModel.IsPageTypeRecycleBin
								&& !currentInstanceViewModel.IsPageTypeZipFolder
								&& (selectedItemsPropertiesViewModel?.IsCompatibleToSetAsWindowsWallpaper ?? false)
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RunAsAdmin).Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.RunAsAnotherUser).Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					ShowItem = itemsSelected
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CutItem)
				{
					IsPrimary = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CopyItem)
				{
					IsPrimary = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.PasteItemToSelection)
				{
					IsPrimary = true,
					IsVisible = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.PasteItemAsShortcut)
				{
					IsVisible = !itemsSelected && Commands.PasteItemAsShortcut.IsExecutable,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CopyItemPath)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowCopyPath
						&& itemsSelected
						&&!currentInstanceViewModel.IsPageTypeRecycleBin,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CreateFolderWithSelection)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowCreateFolderWithSelection && itemsSelected
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CreateShortcut)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowCreateShortcut
						&& itemsSelected
						&& (!selectedItems.FirstOrDefault()?.IsShortcut ?? false)
						&& !currentInstanceViewModel.IsPageTypeRecycleBin,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CreateAlternateDataStream)
				{
					IsVisible = UserSettingsService.GeneralSettingsService.ShowCreateAlternateDataStream &&
						Commands.CreateAlternateDataStream.IsExecutable,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.Rename)
				{
					IsPrimary = true,
					IsVisible = itemsSelected
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.ShareItem)
				{
					IsPrimary = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(ModifiableCommands.DeleteItem)
				{
					IsVisible = itemsSelected,
					IsPrimary = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(ModifiableCommands.OpenProperties)
				{
					IsPrimary = true,
					IsVisible = ModifiableCommands.OpenProperties.IsExecutable
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenParentFolder).Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.PinFolderToSidebar)
				{
					IsVisible = Commands.PinFolderToSidebar.IsExecutable && UserSettingsService.GeneralSettingsService.ShowPinnedSection && UserSettingsService.GeneralSettingsService.ShowPinToSideBar,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.UnpinFolderFromSidebar)
				{
					IsVisible = Commands.UnpinFolderFromSidebar.IsExecutable && UserSettingsService.GeneralSettingsService.ShowPinnedSection && UserSettingsService.GeneralSettingsService.ShowPinToSideBar,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.PinToStart)
				{
					IsVisible = showPinToStart,
					ShowOnShift = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.UnpinFromStart)
				{
					IsVisible = showUnpinFromStart,
					ShowOnShift = true,
				}.Build(),
				new ContextMenuFlyoutItemViewModel
				{
					Text = Strings.Compress.GetLocalizedResource(),
					ShowInSearchPage = true,
					ThemedIconModel = new ThemedIconModel()
					{
						ThemedIconStyle = "App.ThemedIcons.Zip",
					},
					Items =
					[
						new ContextMenuFlyoutItemViewModelBuilder(Commands.CompressIntoArchive).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.CompressIntoZip).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.CompressIntoSevenZip).Build(),
					],
					ShowItem = UserSettingsService.GeneralSettingsService.ShowCompressionOptions && itemsSelected && StorageArchiveService.CanCompress(selectedItems)
				},
				new ContextMenuFlyoutItemViewModel
				{
					Text = Strings.Extract.GetLocalizedResource(),
					ShowInSearchPage = true,
					ThemedIconModel = new ThemedIconModel()
					{
						ThemedIconStyle = "App.ThemedIcons.Zip",
					},
					Items =
					[
						new ContextMenuFlyoutItemViewModelBuilder(Commands.DecompressArchive).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.DecompressArchiveHereSmart).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.DecompressArchiveHere).Build(),
						new ContextMenuFlyoutItemViewModelBuilder(Commands.DecompressArchiveToChildFolder).Build(),
					],
					ShowItem = UserSettingsService.GeneralSettingsService.ShowCompressionOptions && StorageArchiveService.CanDecompress(selectedItems)
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.FlattenFolder).Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.SendTo.GetLocalizedResource(),
					Tag = "SendTo",
					CollapseLabel = true,
					ShowInSearchPage = true,
					ShowItem = itemsSelected && UserSettingsService.GeneralSettingsService.ShowSendToMenu
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.SendTo.GetLocalizedResource(),
					Tag = "SendToOverflow",
					IsHidden = true,
					CollapseLabel = true,
					Items = [
						new()
						{
							Text = "Placeholder",
							ShowInSearchPage = true,
						}
					],
					ShowInSearchPage = true,
					ShowItem = itemsSelected && UserSettingsService.GeneralSettingsService.ShowSendToMenu
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.TurnOnBitLocker.GetLocalizedResource(),
					Tag = "TurnOnBitLockerPlaceholder",
					CollapseLabel = true,
					IsEnabled = false,
					ShowItem = isDriveRoot
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.ManageBitLocker.GetLocalizedResource(),
					Tag = "ManageBitLockerPlaceholder",
					CollapseLabel = true,
					ShowItem = isDriveRoot,
					IsEnabled = false
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.EditInNotepad).Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					ShowItem = (!itemsSelected && Commands.OpenTerminal.IsExecutable && UserSettingsService.GeneralSettingsService.ShowOpenTerminal) ||
						(areAllItemsFolders && Commands.OpenTerminal.IsExecutable && UserSettingsService.GeneralSettingsService.ShowOpenTerminal) ||
						Commands.OpenStorageSense.IsExecutable ||
						Commands.FormatDrive.IsExecutable
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenTerminal)
				{
					IsVisible = (!itemsSelected || areAllItemsFolders) &&
						Commands.OpenTerminal.IsExecutable &&
						UserSettingsService.GeneralSettingsService.ShowOpenTerminal
				}.Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.OpenStorageSense).Build(),
				new ContextMenuFlyoutItemViewModelBuilder(Commands.FormatDrive).Build(),
				// Shell extensions are not available on the FTP server or in the archive,
				// but following items are intentionally added because icons in the context menu will not appear
				// unless there is at least one menu item with an icon that is not an ThemedIconModel. (#12943)
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					Tag = "OverflowSeparator",
					ShowInFtpPage = true,
					ShowInZipPage = true,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
				},
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.Loading.GetLocalizedResource(),
					Glyph = "\xE712",
					Items = [],
					ID = "ItemOverflow",
					Tag = "ItemOverflow",
					ShowInFtpPage = true,
					ShowInZipPage = true,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
					IsEnabled = false
				},
			}.Where(x => x.ShowItem).ToList();
		}

		public static List<ContextMenuFlyoutItemViewModel> GetNewItemItems(BaseLayoutViewModel commandsViewModel, bool canCreateFileInPage)
		{
			var list = new List<ContextMenuFlyoutItemViewModel>()
			{
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CreateFolder).Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					Text = Strings.File.GetLocalizedResource(),
					Glyph = "\uE7C3",
					Command = commandsViewModel.CreateNewFileCommand,
					ShowInFtpPage = true,
					ShowInZipPage = true,
					IsEnabled = canCreateFileInPage
				},
				new ContextMenuFlyoutItemViewModelBuilder(Commands.CreateShortcutFromDialog).Build(),
				new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
				}
			};

			if (canCreateFileInPage)
			{
				var cachedNewContextMenuEntries = AddItemService.GetEntries();
				cachedNewContextMenuEntries?.ForEach(i =>
				{
					if (i.IconData is { Length: > 0 })
					{
						// loading the bitmaps takes a while, so this caches them
						byte[] bitmapData = i.IconData;
						using var ms = new MemoryStream(bitmapData);
						var bitmap = new BitmapImage();
						_ = bitmap.SetSourceAsync(ms.AsRandomAccessStream());
						list.Add(new ContextMenuFlyoutItemViewModel()
						{
							Text = i.Name,
							BitmapIcon = bitmap,
							Command = commandsViewModel.CreateNewFileCommand,
							CommandParameter = i,
						});
					}
					else
					{
						list.Add(new ContextMenuFlyoutItemViewModel()
						{
							Text = i.Name,
							Glyph = "\xE7C3",
							Command = commandsViewModel.CreateNewFileCommand,
							CommandParameter = i,
						});
					}
				});
			}

			return list;
		}

		/// <summary>
		/// Gets the items of the sort menus for the specified folder, shared by the context menu and the toolbar.
		/// </summary>
		/// <param name="radioGroup">Must differ between menus, since radio groups are shared across menus.</param>
		public static List<ContextMenuFlyoutItemViewModel> GetSortMenuItems(LayoutPreferencesManager folderSettings, ShellViewModel? shellViewModel, string radioGroup)
			=> GetOptionMenuItems(LayoutSortGroupOptions.GetSortOptions(folderSettings, shellViewModel), option => LayoutSortGroupOptions.SortBy(folderSettings, option.PropertyId!), radioGroup, isGroup: false);

		/// <summary>
		/// Gets the items of the group menus for the specified folder, shared by the context menu and the toolbar.
		/// </summary>
		/// <param name="radioGroup">Must differ between menus, since radio groups are shared across menus.</param>
		public static List<ContextMenuFlyoutItemViewModel> GetGroupMenuItems(LayoutPreferencesManager folderSettings, ShellViewModel? shellViewModel, string radioGroup)
			=> GetOptionMenuItems(LayoutSortGroupOptions.GetGroupOptions(folderSettings, shellViewModel), option => LayoutSortGroupOptions.GroupBy(folderSettings, option.PropertyId!, option.DateUnit), radioGroup, isGroup: true);

		private static List<ContextMenuFlyoutItemViewModel> GetOptionMenuItems(IReadOnlyList<LayoutSortGroupOption> options, Action<LayoutSortGroupOption> selectOption, string radioGroup, bool isGroup)
		{
			return [.. options.Select(option => CreateOptionMenuItem(option, selectOption, radioGroup, () => ShowOptionPicker(options, selectOption, isGroup)))];
		}

		/// <summary>
		/// Opens the window that chooses from all options, including the ones the menu leaves out.
		/// </summary>
		private static void ShowOptionPicker(IReadOnlyList<LayoutSortGroupOption> options, Action<LayoutSortGroupOption> selectOption, bool isGroup)
		{
			var choices = new List<(LayoutPropertyChoice Choice, LayoutSortGroupOption Option)>();
			foreach (var option in options.SelectMany(option => option.Items ?? new[] { option }).Where(option => !option.IsSeparator))
			{
				if (option.Items is not { } dateUnits)
				{
					AddChoice(option, option.BuiltInCommand?.Code is CommandCodes.GroupByNone ? Strings.None.GetLocalizedResource() : option.Label);
					continue;
				}

				foreach (var dateUnit in dateUnits)
				{
					var labels = dateUnit.PropertyId is { } id ? LayoutSortGroupOptions.GetDateUnitLabels(id) : null;
					var label = dateUnit.DateUnit switch
					{
						GroupByDateUnit.Day => labels?.Day,
						GroupByDateUnit.Month => labels?.Month,
						GroupByDateUnit.Year => labels?.Year,
						_ => null,
					};
					AddChoice(dateUnit, label?.GetLocalizedResource() ?? $"{option.Label} ({dateUnit.Label})");
				}
			}

			var (title, description, searchPlaceholder) = isGroup
				? (Strings.ChooseGrouping, Strings.ChooseGroupingDescription, Strings.SearchGroupingCategories)
				: (Strings.ChooseSorting, Strings.ChooseSortingDescription, Strings.SearchSortingCategories);
			var noneChoice = choices.FirstOrDefault(choice => choice.Option.BuiltInCommand?.Code is CommandCodes.GroupByNone).Choice;
			var picker = new LayoutPropertyPickerViewModel(
				title.GetLocalizedResource(),
				description.GetLocalizedResource(),
				searchPlaceholder.GetLocalizedResource(),
				choices.Select(choice => choice.Choice).Where(choice => !ReferenceEquals(choice, noneChoice)),
				choices.FirstOrDefault(choice => choice.Option.IsChecked).Choice,
				noneChoice);

			picker.Selected += (_, selectedChoice) =>
			{
				var option = choices.First(choice => ReferenceEquals(choice.Choice, selectedChoice)).Option;
				if (option.BuiltInCommand is { } command)
					command.Execute(null);
				else
					selectOption(option);
			};

			ColumnCustomizationWindow.Show(picker);

			void AddChoice(LayoutSortGroupOption option, string label)
				=> choices.Add((new(label, null, option.PropertyId ?? string.Empty, option.DateUnit) { ColumnId = option.PropertyId ?? DetailsLayoutColumnIds.Name }, option));
		}

		private static ContextMenuFlyoutItemViewModel CreateOptionMenuItem(LayoutSortGroupOption option, Action<LayoutSortGroupOption> selectOption, string radioGroup, Action showOptionPicker)
		{
			if (option.IsSeparator)
			{
				return new ContextMenuFlyoutItemViewModel()
				{
					ItemType = ContextMenuFlyoutItemType.Separator,
					ShowInRecycleBin = true,
					ShowInSearchPage = true,
					ShowInFtpPage = true,
					ShowInZipPage = true,
				};
			}

			if (option.BuiltInCommand is { } command)
			{
				var commandItem = new ContextMenuFlyoutItemViewModelBuilder(command) { RadioGroup = radioGroup }.Build();
				commandItem.Text = option.Label;
				return commandItem;
			}

			var item = new ContextMenuFlyoutItemViewModel()
			{
				Text = option.Label,
				ShowInRecycleBin = true,
				ShowInSearchPage = true,
				ShowInFtpPage = true,
				ShowInZipPage = true,
			};

			if (option.Items is not null)
			{
				item.Command = new RelayCommand(showOptionPicker);
			}
			else if (option.PropertyId is not null)
			{
				item.ItemType = ContextMenuFlyoutItemType.Radio;
				item.GroupName = radioGroup;
				item.IsChecked = option.IsChecked;
				item.Command = new RelayCommand(() => selectOption(option));
			}

			return item;
		}
	}
}
