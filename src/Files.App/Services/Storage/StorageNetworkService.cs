// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.WNet;
using Windows.Win32.Security.Credentials;

namespace Files.App.Services
{
	public sealed partial class NetworkService : ObservableObject, INetworkService
	{
		private ICommonDialogService CommonDialogService { get; } = Ioc.Default.GetRequiredService<ICommonDialogService>();


		// Virtual disk path prefixes that don't work with Windows networking APIs
		private readonly static string[] VirtualDiskPrefixes =
		[
			@"\\RaiDrive-",
			@"\\cryptomator-vault\",
			@"\\EgnyteDrive\"
		];


		private ObservableCollection<IFolder> _Computers = [];
		/// <inheritdoc/>
		public ObservableCollection<IFolder> Computers
		{
			get => _Computers;
			private set => SetProperty(ref _Computers, value);
		}

		private ObservableCollection<IFolder> _Shortcuts = [];
		/// <inheritdoc/>
		public ObservableCollection<IFolder> Shortcuts
		{
			get => _Shortcuts;
			private set => SetProperty(ref _Shortcuts, value);
		}

		/// <summary>
		/// Initializes an instance of <see cref="NetworkService"/>.
		/// </summary>
		public NetworkService()
		{
			App.ServerChanged += OnServerChanged;
			var networkItem = new DriveItem()
			{
				DeviceID = "network-folder",
				Text = Strings.Network.GetLocalizedResource(),
				Path = Constants.UserEnvironmentPaths.NetworkFolderPath,
				Type = DriveType.Network,
				ItemType = NavigationControlItemType.Drive,
			};

			networkItem.MenuOptions = new ContextMenuOptions()
			{
				IsLocationItem = true,
				ShowEjectDevice = networkItem.IsRemovable,
				ShowShellItems = true,
				ShowProperties = true,
			};
			lock (_Computers)
				_Computers.Add(networkItem);
		}

		private async void OnServerChanged(object? sender, string name)
		{
			if (name == ServerChangeNames.Network)
				await SafetyExtensions.IgnoreExceptions(() => UpdateShortcutsAsync(false), App.Logger);
		}

		/// <inheritdoc/>
		public Task<IEnumerable<IFolder>> GetComputersAsync() => GetLocationsAsync(false);

		public Task<IEnumerable<IFolder>> GetShortcutsAsync() => GetLocationsAsync(true);

		private static async Task<IEnumerable<IFolder>> GetLocationsAsync(bool shortcuts, bool refresh = true)
		{
			var locations = await SafetyExtensions.IgnoreExceptions(async () => (await Server.LocationService.GetNetworkLocationsAsync(shortcuts, refresh)).ToArray(), App.Logger);
			if (locations is null)
				return [];

			return locations.Select(item => new DriveItem
			{
				Text = item.Name,
				Path = item.Path,
				DeviceID = item.Identity,
				Type = DriveType.Network,
				ItemType = NavigationControlItemType.Drive,
				MenuOptions = new ContextMenuOptions { IsLocationItem = true, ShowShellItems = true, ShowProperties = true },
			}).ToArray();
		}

		/// <inheritdoc/>
		public async Task UpdateComputersAsync()
		{
			var unsortedDrives = new List<IFolder>()
			{
				_Computers.Single(x => x is DriveItem o && o.DeviceID == "network-folder")
			};

			foreach (var item in await GetComputersAsync())
				unsortedDrives.Add(item);

			var orderedDrives =
				unsortedDrives.Cast<DriveItem>()
					.OrderByDescending(o => o.DeviceID == "network-folder")
					.ThenBy(o => o.Text);

			Computers.Clear();

			foreach (var item in orderedDrives)
				Computers.AddIfNotPresent(item);
		}

		/// <inheritdoc/>
		public Task UpdateShortcutsAsync() => UpdateShortcutsAsync(true);

		private async Task UpdateShortcutsAsync(bool refresh)
		{
			var unsortedDrives = new List<IFolder>();

			foreach (var item in await GetLocationsAsync(true, refresh))
				unsortedDrives.Add(item);

			var orderedDrives =
				unsortedDrives.Cast<DriveItem>()
					.OrderBy(o => o.Text);

			Shortcuts.Clear();

			foreach (var item in orderedDrives)
				Shortcuts.AddIfNotPresent(item);
		}

		/// <inheritdoc/>
		public Task<NetworkAvailability?> GetNetworkAvailabilityAsync()
		{
			return STATask.Run<NetworkAvailability?>(() => DetectionAndSharingHelper.GetNetworkAvailability(), App.Logger);
		}

		/// <inheritdoc/>
		public Task OpenNetworkSharingSettingsAsync()
		{
			return STATask.Run(DetectionAndSharingHelper.OpenNetworkSharingSettings, App.Logger);
		}

		/// <inheritdoc/>
		public bool DisconnectNetworkDrive(IFolder drive)
		{
			return
				PInvoke.WNetCancelConnection2W(
					drive.Id.TrimEnd('\\'),
					NET_CONNECT_FLAGS.CONNECT_UPDATE_PROFILE,
					true)
				is WIN32_ERROR.NO_ERROR;
		}

		/// <inheritdoc/>
		public Task OpenMapNetworkDriveDialogAsync()
		{
			return STATask.Run(() =>
			{
				return CommonDialogService.Open_NetworkConnectionDialog(
					MainWindow.Instance.WindowHandle,
					useMostRecentPath: true,
					hideRestoreConnectionCheckBox: false);
			}, App.Logger);
		}

		/// <inheritdoc/>
		public async Task<bool> AuthenticateNetworkShare(string path, CancellationToken cancellationToken)
		{
			if (await Task.Run(() =>
			{
				unsafe
				{
					if (!path.StartsWith(@"\\", StringComparison.Ordinal))
					{
						//  Special handling for network drives
						//  This part will change path from "y:\Download" to "\\192.168.0.1\nfs\Download"
						Span<char> remoteName = stackalloc char[300];
						uint length = (uint)remoteName.Length;
						string lpLocalName = path.Substring(0, 2);

						WIN32_ERROR ret = PInvoke.WNetGetConnection(lpLocalName, remoteName, ref length);

						if (ret == WIN32_ERROR.NO_ERROR)
							path = path.Replace(lpLocalName, remoteName[..(int)length].TrimEnd('\0').ToString());

					}

					// Skip authentication for virtual disk shares
					// These providers create virtual disk paths that don't work with Windows networking APIs
					if (VirtualDiskPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
					{
						return (Skip: true, Result: WIN32_ERROR.NO_ERROR);
					}

					// WNetAddConnection3W only accepts "\\server" or "\\server\share" as lpRemoteName;
					// deeper paths fail (e.g. ERROR_DIRECTORY when the path points to a file such as an archive)
					var shareRootSegments = path.Substring(2).Split('\\', StringSplitOptions.RemoveEmptyEntries);
					if (shareRootSegments.Length > 2)
						path = @"\\" + shareRootSegments[0] + @"\" + shareRootSegments[1];

					// If credentials are saved, this will return NO_ERROR
					fixed (char* lpcPath = path)
					{
						var netRes = new NETRESOURCEW()
						{
							dwType = NET_RESOURCE_TYPE.RESOURCETYPE_DISK,
							lpRemoteName = new PWSTR(lpcPath)
						};

						return (Skip: false, Result: (WIN32_ERROR)PInvoke.WNetAddConnection3W(new(nint.Zero), netRes, null, null, 0));
					}
				}
			}) is not (Skip: false, Result: var res))
			{
				return true;
			}

			if (cancellationToken.IsCancellationRequested) return false;

			if (res == WIN32_ERROR.ERROR_LOGON_FAILURE || res == WIN32_ERROR.ERROR_ACCESS_DENIED)
			{
				var dialog = DynamicDialogFactory.GetFor_CredentialEntryDialog(path);
				await dialog.ShowAsync();
				var credentialsReturned = dialog.ViewModel.AdditionalData as string[];

				if (credentialsReturned is not null && credentialsReturned[1] != null)
				{
					res = await Task.Run(() =>
					{
						unsafe
						{
							fixed (char* lpcPath = path)
							{
								var netRes = new NETRESOURCEW()
								{
									dwType = NET_RESOURCE_TYPE.RESOURCETYPE_DISK,
									lpRemoteName = new PWSTR(lpcPath)
								};

								return (WIN32_ERROR)PInvoke.WNetAddConnection3W(new(nint.Zero), netRes, credentialsReturned[1], credentialsReturned[0], 0);
							}
						}
					});

					if (credentialsReturned[2] == "y" && res == WIN32_ERROR.NO_ERROR)
					{
						var creds = new CREDENTIALW()
						{
							Type = CRED_TYPE.CRED_TYPE_DOMAIN_PASSWORD,
							AttributeCount = 0,
							Persist = CRED_PERSIST.CRED_PERSIST_ENTERPRISE
						};

						unsafe
						{
							fixed (char* lpcTargetName = path.Substring(2))
								creds.TargetName = new(lpcTargetName);

							fixed (char* lpcUserName = credentialsReturned[0])
								creds.UserName = new(lpcUserName);

							byte[] bPassword = Encoding.Unicode.GetBytes(credentialsReturned[1]);
							fixed (byte* lpCredentialBlob = bPassword)
								creds.CredentialBlob = lpCredentialBlob;

							creds.CredentialBlobSize = (uint)bPassword.Length;
						}

						PInvoke.CredWrite(creds, 0);
					}
				}
				else
				{
					return false;
				}
			}

			if (res == WIN32_ERROR.ERROR_LOGON_FAILURE || res == WIN32_ERROR.ERROR_ACCESS_DENIED)
			{
				await DialogDisplayHelper.ShowDialogAsync(Strings.NetworkFolderErrorDialogTitle.GetLocalizedResource(), res.ToString());

				return false;
			}

			// Other results (e.g. ERROR_SESSION_CREDENTIAL_CONFLICT when a connection already exists,
			// or provider errors on unusual paths) don't imply the share is inaccessible through the
			// SMB redirector — proceed and let the enumeration itself surface any failure.
			return true;
		}
	}
}
