// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Win32.Foundation;

namespace Files.App.ViewModels.Properties
{
	public sealed partial class SecurityViewModel : ObservableObject
	{
		private readonly IStorageSecurityService StorageSecurityService = Ioc.Default.GetRequiredService<IStorageSecurityService>();

		private readonly PropertiesPageNavigationParameter _navigationParameter;

		private readonly Window _window;

		private readonly string _path;

		private readonly bool _isFolder;

		public bool DisplayElements { get; private set; }

		public string ErrorMessage { get; private set; }

		private bool _IsPermissionChangeInfoBarOpen;
		public bool IsPermissionChangeInfoBarOpen
		{
			get => _IsPermissionChangeInfoBarOpen;
			set => SetProperty(ref _IsPermissionChangeInfoBarOpen, value);
		}

		private string _PermissionChangeInfoBarMessage = string.Empty;
		public string PermissionChangeInfoBarMessage
		{
			get => _PermissionChangeInfoBarMessage;
			set => SetProperty(ref _PermissionChangeInfoBarMessage, value);
		}

		private bool _IsUnableToChangePermissionsInfoBarOpen;
		public bool IsUnableToChangePermissionsInfoBarOpen
		{
			get => _IsUnableToChangePermissionsInfoBarOpen;
			set => SetProperty(ref _IsUnableToChangePermissionsInfoBarOpen, value);
		}

		public bool CurrentInstanceCanChangePermissions { get; private set; }

		public bool IsAddAccessControlEntryButtonEnabled =>
			AccessControlList is not null &&
			AccessControlList.IsValid &&
			CurrentInstanceCanChangePermissions;

		public bool IsDeleteAccessControlEntryButtonEnabled =>
			AccessControlList is not null &&
			AccessControlList.IsValid &&
			CurrentInstanceCanChangePermissions &&
			SelectedAccessControlEntry is not null &&
			SelectedAccessControlEntry.IsInherited is false;

		public string SelectedItemHeaderText =>
			SelectedAccessControlEntry is null
				? Strings.Permissions.GetLocalizedResource()
				: string.Format(Strings.SecurityPermissionsHeaderText.GetLocalizedResource(), SelectedAccessControlEntry?.Principal.DisplayName);

		private AccessControlList? _AccessControlList;
		public AccessControlList AccessControlList
		{
			get => _AccessControlList
				?? throw new InvalidOperationException("The access control list has not been loaded.");
			set => SetProperty(ref _AccessControlList, value);
		}

		private AccessControlEntry? _SelectedAccessControlEntry;
		public AccessControlEntry? SelectedAccessControlEntry
		{
			get => _SelectedAccessControlEntry;
			set
			{
				// Previous selection
				if (_SelectedAccessControlEntry is not null)
					_SelectedAccessControlEntry.IsSelected = false;

				if (value is not null && SetProperty(ref _SelectedAccessControlEntry, value))
				{
					value.IsSelected = true;

					OnPropertyChanged(nameof(IsDeleteAccessControlEntryButtonEnabled));
					OnPropertyChanged(nameof(SelectedItemHeaderText));
				}
			}
		}

		public IAsyncRelayCommand AddAccessControlEntryCommand { get; set; }
		public IAsyncRelayCommand RemoveAccessControlEntryCommand { get; set; }

		public SecurityViewModel(PropertiesPageNavigationParameter parameter)
		{
			_navigationParameter = parameter;
			_window = parameter.Window
				?? throw new InvalidOperationException("The security page does not have an associated window.");

			switch (parameter.Parameter)
			{
				case ListedItem listedItem:
					_path = listedItem.GetRequiredPath();
					_isFolder = listedItem.PrimaryItemAttribute == StorageItemTypes.Folder && !listedItem.IsShortcut;
					break;
				case DriveItem driveItem:
					_path = driveItem.GetRequiredPath();
					_isFolder = true;
					break;
				default:
					throw new ArgumentException("The security page requires a listed item or drive.", nameof(parameter));
			}
			;

			var error = StorageSecurityService.GetAcl(_path, _isFolder, out var accessControlList);
			AccessControlList = accessControlList
				?? throw new InvalidOperationException("The security service did not return an access control list.");
			_SelectedAccessControlEntry = AccessControlList.AccessControlEntries.FirstOrDefault();

			if (!AccessControlList.IsValid)
			{
				DisplayElements = false;
				ErrorMessage = error is WIN32_ERROR.ERROR_ACCESS_DENIED
					? Strings.SecurityRequireReadPermissions.GetLocalizedResource() + "\r\n" + Strings.SecurityClickAdvancedPermissions.GetLocalizedResource()
					: Strings.SecurityUnableToDisplayPermissions.GetLocalizedResource();
			}
			else
			{
				DisplayElements = true;
				ErrorMessage = string.Empty;

				CurrentInstanceCanChangePermissions = StorageSecurityService.CanWriteAcl(_path, _isFolder);
				IsUnableToChangePermissionsInfoBarOpen = !CurrentInstanceCanChangePermissions;
			}

			AddAccessControlEntryCommand = new AsyncRelayCommand(ExecuteAddAccessControlEntryCommandAsync);
			RemoveAccessControlEntryCommand = new AsyncRelayCommand(ExecuteRemoveAccessControlEntryCommandAsync);
		}

		private async Task ExecuteAddAccessControlEntryCommandAsync()
		{
			// Pick an user or a group with Object Picker UI
			var sid = await FileOperationsHelpers.OpenObjectPickerAsync(FilePropertiesHelpers.GetWindowHandle(_window).ToInt64());
			if (string.IsNullOrEmpty(sid))
				return;

			await MainWindow.Instance.DispatcherQueue.EnqueueAsync(() =>
			{
				// Run Win32API
				var win32Result = StorageSecurityService.AddAce(_path, _isFolder, sid);

				if (win32Result != WIN32_ERROR.ERROR_SUCCESS)
				{
					SetPermissionChangeError(Strings.SecurityFailedToAddAccessControlEntry.GetLocalizedResource(), win32Result);
					return;
				}

				ClearPermissionChangeError();

				// Add a new ACE to the ACL
				var ace = AccessControlEntry.GetDefault(_isFolder, sid);
				AccessControlList.AccessControlEntries.Insert(0, ace);
			});
		}

		private async Task ExecuteRemoveAccessControlEntryCommandAsync()
		{
			var selectedEntry = SelectedAccessControlEntry
				?? throw new InvalidOperationException("No access control entry is selected for removal.");

			await MainWindow.Instance.DispatcherQueue.EnqueueAsync(() =>
			{
				// Get index of the ACE
				var index = AccessControlList.AccessControlEntries.IndexOf(selectedEntry);
				if (index < 0)
					return;

				// Run Win32API
				var win32Result = StorageSecurityService.DeleteAce(_path, (uint)index);

				if (win32Result != WIN32_ERROR.ERROR_SUCCESS)
				{
					SetPermissionChangeError(Strings.SecurityFailedToRemoveAccessControlEntry.GetLocalizedResource(), win32Result);
					return;
				}

				ClearPermissionChangeError();

				// Remove the ACE
				AccessControlList.AccessControlEntries.Remove(selectedEntry);

				if (AccessControlList.AccessControlEntries.Count == 0)
				{
					// The removed entry must not stay selected
					SetProperty(ref _SelectedAccessControlEntry, null, nameof(SelectedAccessControlEntry));
					OnPropertyChanged(nameof(IsDeleteAccessControlEntryButtonEnabled));
					OnPropertyChanged(nameof(SelectedItemHeaderText));
					return;
				}

				// Re-select item
				SelectedAccessControlEntry = AccessControlList.AccessControlEntries.First();
			});
		}

		private void SetPermissionChangeError(string message, WIN32_ERROR error)
		{
			PermissionChangeInfoBarMessage = message + "\r\n\r\n" + error.ToString();
			IsPermissionChangeInfoBarOpen = true;
		}

		private void ClearPermissionChangeError()
		{
			PermissionChangeInfoBarMessage = string.Empty;
			IsPermissionChangeInfoBarOpen = false;
		}
	}
}
