// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using System.IO;
using System.Windows.Input;

namespace Files.App.ViewModels.Properties
{
	public sealed partial class HashesViewModel : ObservableObject, IDisposable
	{
		private ICommonDialogService CommonDialogService { get; } = Ioc.Default.GetRequiredService<ICommonDialogService>();
		private IUserSettingsService UserSettingsService { get; } = Ioc.Default.GetRequiredService<IUserSettingsService>();

		private readonly AppWindow _appWindow;

		private HashInfoItem? _selectedItem;
		public HashInfoItem? SelectedItem
		{
			get => _selectedItem;
			set => SetProperty(ref _selectedItem, value);
		}

		public ObservableCollection<HashInfoItem> Hashes { get; set; }

		public Dictionary<string, bool> ShowHashes { get; private set; }

		public ICommand ToggleIsEnabledCommand { get; private set; }
		public ICommand CompareFileCommand { get; private set; }

		private ListedItem _item;

		private CancellationTokenSource _cancellationTokenSource;

		private string? _hashInput;
		public string? HashInput
		{
			get => _hashInput;
			set
			{
				SetProperty(ref _hashInput, value);

				OnHashInputTextChanged();
				OnPropertyChanged(nameof(IsInfoBarOpen));
			}
		}

		private InfoBarSeverity _infoBarSeverity;
		public InfoBarSeverity InfoBarSeverity
		{
			get => _infoBarSeverity;
			set => SetProperty(ref _infoBarSeverity, value);
		}

		private string? _infoBarTitle;
		public string? InfoBarTitle
		{
			get => _infoBarTitle;
			set => SetProperty(ref _infoBarTitle, value);
		}

		public bool IsInfoBarOpen
			=> !string.IsNullOrEmpty(HashInput);

		public HashesViewModel(ListedItem item, AppWindow appWindow, CancellationToken windowClosedToken)
		{
			ToggleIsEnabledCommand = new RelayCommand<string>(ToggleIsEnabled);

			_item = item;
			_appWindow = appWindow;
			// Changing the tab cancels it through Dispose, closing the window doesn't
			_cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(windowClosedToken);

			Hashes =
			[
				new() { Algorithm = "CRC32" },
				new() { Algorithm = "MD5" },
				new() { Algorithm = "SHA1" },
				new() { Algorithm = "SHA256" },
				new() { Algorithm = "SHA384" },
				new() { Algorithm = "SHA512" },
			];

			ShowHashes = UserSettingsService.GeneralSettingsService.ShowHashesDictionary ?? [];
			// Default settings
			ShowHashes.TryAdd("CRC32", true);
			ShowHashes.TryAdd("MD5", true);
			ShowHashes.TryAdd("SHA1", true);
			ShowHashes.TryAdd("SHA256", true);
			ShowHashes.TryAdd("SHA384", false);
			ShowHashes.TryAdd("SHA512", false);

			Hashes.Where(x => ShowHashes[x.Algorithm]).ForEach(x => ToggleIsEnabledCommand.Execute(x.Algorithm));

			CompareFileCommand = new RelayCommand(async () => await OnCompareFileAsync());
		}

		private void ToggleIsEnabled(string? algorithm)
		{
			var hashInfoItem = Hashes.First(x => x.Algorithm == algorithm);
			hashInfoItem.IsEnabled = !hashInfoItem.IsEnabled;

			if (ShowHashes[hashInfoItem.Algorithm] != hashInfoItem.IsEnabled)
			{
				ShowHashes[hashInfoItem.Algorithm] = hashInfoItem.IsEnabled;
				UserSettingsService.GeneralSettingsService.ShowHashesDictionary = ShowHashes;
			}

			if (hashInfoItem.IsEnabled)
				_ = CalculateHashAsync(hashInfoItem);
		}

		private async Task CalculateHashAsync(HashInfoItem hashInfoItem)
		{
			// Don't calculate hashes for online files
			if (_item.SyncStatusUI.SyncStatus is CloudDriveSyncStatus.FileOnline or CloudDriveSyncStatus.FolderOnline)
			{
				hashInfoItem.HashValue = Strings.CalculationOnlineFileHashError.GetLocalizedResource();
				return;
			}

			if (hashInfoItem.HashValue is null && !hashInfoItem.IsCalculating)
			{
				hashInfoItem.IsCalculating = true;

				await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(async () =>
				{
					try
					{
						var itemPath = _item.GetRequiredPath();
						hashInfoItem.HashValue = await CalculateFileHashAsync(itemPath, hashInfoItem.Algorithm, _cancellationTokenSource.Token);
						hashInfoItem.IsCalculated = true;

						// The hash to compare can be entered before this one is calculated
						OnHashInputTextChanged();
					}
					catch (OperationCanceledException)
					{
						// not an error
					}
					catch (IOException)
					{
						// File is currently open
						hashInfoItem.HashValue = Strings.CalculationErrorFileIsOpen.GetLocalizedResource();
					}
					catch (Exception)
					{
						hashInfoItem.HashValue = Strings.CalculationError.GetLocalizedResource();
					}
					finally
					{
						hashInfoItem.IsCalculating = false;
					}
				});
			}
		}

		public string FindMatchingAlgorithm(string? hash)
		{
			hash = hash?.Trim();
			if (string.IsNullOrEmpty(hash))
				return string.Empty;

			return Hashes.FirstOrDefault(h => h.HashValue?.Equals(hash, StringComparison.OrdinalIgnoreCase) == true)?.Algorithm ?? string.Empty;
		}

		private static async Task<string> CalculateFileHashAsync(string filePath, string algorithm, CancellationToken cancellationToken)
		{
			await using var stream = File.OpenRead(filePath);

			return algorithm switch
			{
				"CRC32" => await ChecksumHelpers.CreateCRC32(stream, cancellationToken),
				"MD5" => await ChecksumHelpers.CreateMD5(stream, cancellationToken),
				"SHA1" => await ChecksumHelpers.CreateSHA1(stream, cancellationToken),
				"SHA256" => await ChecksumHelpers.CreateSHA256(stream, cancellationToken),
				"SHA384" => await ChecksumHelpers.CreateSHA384(stream, cancellationToken),
				"SHA512" => await ChecksumHelpers.CreateSHA512(stream, cancellationToken),
				_ => throw new InvalidOperationException($"The hash algorithm '{algorithm}' is not supported.")
			};
		}

		private void OnHashInputTextChanged()
		{
			string matchingAlgorithm = FindMatchingAlgorithm(HashInput);

			InfoBarSeverity = string.IsNullOrEmpty(matchingAlgorithm)
				? InfoBarSeverity.Error
				: InfoBarSeverity.Success;

			InfoBarTitle = string.IsNullOrEmpty(matchingAlgorithm)
				? Strings.HashesDoNotMatch.GetLocalizedResource()
				: string.Format(Strings.HashesMatch.GetLocalizedResource(), matchingAlgorithm);
		}

		private async Task OnCompareFileAsync()
		{
			var hWnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(_appWindow.Id);

			var result = CommonDialogService.Open_FileOpenDialog(
				hWnd,
				false,
				[],
				Environment.SpecialFolder.Desktop,
				out var filePath);

			if (!result || filePath is null)
			{
				HashInput = string.Empty;
				return;
			}

			try
			{
				// This hash of the current file isn't calculated yet if it's hidden
				await CalculateHashAsync(Hashes.First(x => x.Algorithm == "SHA256"));

				HashInput = await CalculateFileHashAsync(filePath, "SHA256", _cancellationTokenSource.Token);
			}
			catch (OperationCanceledException)
			{
				// The window was closed
			}
		}

		public void Dispose()
		{
			_cancellationTokenSource.Cancel();
		}
	}
}
