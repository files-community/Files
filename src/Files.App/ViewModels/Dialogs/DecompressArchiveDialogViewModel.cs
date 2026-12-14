// Copyright (c) Files Community
// Licensed under the MIT License.

using System.IO;
using System.Text;
using System.Windows.Input;
using Windows.Storage;

namespace Files.App.ViewModels.Dialogs
{
	public sealed partial class DecompressArchiveDialogViewModel : ObservableObject
	{
		// Services
		private ICommonDialogService CommonDialogService { get; } = Ioc.Default.GetRequiredService<ICommonDialogService>();
		private readonly IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();

		// Fields
		private readonly IStorageFile archive;

		// Properties
		public BaseStorageFolder? DestinationFolder { get; private set; }

		private string destinationFolderPath;
		public string DestinationFolderPath
		{
			get => destinationFolderPath;
			set
			{
				if (SetProperty(ref destinationFolderPath, value))
				{
					OnPropertyChanged(nameof(IsDestinationPathValid));
				}
			}
		}

		public bool IsDestinationPathValid
		{
			get
			{
				try
				{
					if (string.IsNullOrWhiteSpace(DestinationFolderPath))
						return false;

					string? parentDir = Path.GetDirectoryName(DestinationFolderPath);
					string finalSegment = Path.GetFileName(DestinationFolderPath);

					// Check parent directory exists
					if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
						return false;

					// Check for invalid characters (IsValidForFilename already does this)
					if (!FilesystemHelpers.IsValidForFilename(finalSegment))
						return false;

					return true;
				}
				catch
				{
					// Catch any exception to prevent crashes
					return false;
				}
			}
		}

		private bool openDestinationFolderOnCompletion;
		public bool OpenDestinationFolderOnCompletion
		{
			get => openDestinationFolderOnCompletion;
			set => SetProperty(ref openDestinationFolderOnCompletion, value);
		}

		private bool isArchiveEncrypted;
		public bool IsArchiveEncrypted
		{
			get => isArchiveEncrypted;
			set => SetProperty(ref isArchiveEncrypted, value);
		}

		private bool isArchiveEncodingUndetermined;
		public bool IsArchiveEncodingUndetermined
		{
			get => isArchiveEncodingUndetermined;
			set => SetProperty(ref isArchiveEncodingUndetermined, value);
		}

		private Encoding? detectedEncoding;
		public Encoding? DetectedEncoding
		{
			get => detectedEncoding;
			set
			{
				SetProperty(ref detectedEncoding, value);
				RefreshEncodingOptions();
			}
		}

		private bool showPathSelection;
		public bool ShowPathSelection
		{
			get => showPathSelection;
			set => SetProperty(ref showPathSelection, value);
		}

		public DisposableArray? Password { get; private set; }

		private bool isWrongPassword;
		public bool IsWrongPassword
		{
			get => isWrongPassword;
			set => SetProperty(ref isWrongPassword, value);
		}

		private bool isCheckingPassword;
		public bool IsCheckingPassword
		{
			get => isCheckingPassword;
			set => SetProperty(ref isCheckingPassword, value);
		}

		private bool isPasswordCheckIndeterminate = true;
		public bool IsPasswordCheckIndeterminate
		{
			get => isPasswordCheckIndeterminate;
			set => SetProperty(ref isPasswordCheckIndeterminate, value);
		}

		private double passwordCheckProgress;
		public double PasswordCheckProgress
		{
			get => passwordCheckProgress;
			set => SetProperty(ref passwordCheckProgress, value);
		}

		public Task<bool> IsPasswordCorrectAsync(DisposableArray password, CancellationToken cancellationToken, IProgress<double>? progress = null)
			=> Ioc.Default.GetRequiredService<IStorageArchiveService>().IsPasswordCorrectAsync(archive.Path, Encoding.UTF8.GetString(password), SelectedEncoding.Encoding, cancellationToken, progress);

		public EncodingItem[] EncodingOptions { get; set; } = EncodingItem.Defaults;

		public EncodingItem SelectedEncoding { get; set; }

		public ObservableCollection<string> PreviousExtractionLocations { get; } = [];

		// Commands
		public IRelayCommand PrimaryButtonClickCommand { get; private set; }
		public ICommand SelectDestinationCommand { get; private set; }
		public ICommand? QuerySubmittedCommand { get; private set; }

		// Constructor
		public DecompressArchiveDialogViewModel(IStorageFile archive)
		{
			this.archive = archive;
			destinationFolderPath = DefaultDestinationFolderPath();
			SelectedEncoding = EncodingOptions[0];

			// Create commands
			SelectDestinationCommand = new AsyncRelayCommand(SelectDestinationAsync);
			PrimaryButtonClickCommand = new RelayCommand<DisposableArray>(password => Password = password);
		}

		// Private Methods
		private string DefaultDestinationFolderPath()
		{
			var directory = Path.GetDirectoryName(archive.Path);
			var fileName = Path.GetFileNameWithoutExtension(archive.Path);
			return string.IsNullOrEmpty(directory) ? fileName : Path.Combine(directory, fileName);
		}

		private async Task SelectDestinationAsync()
		{
			bool result = CommonDialogService.Open_FileOpenDialog(MainWindow.Instance.WindowHandle, true, [], Environment.SpecialFolder.Desktop, out var filePath);
			if (!result)
				return;

			DestinationFolder = await StorageHelpers.ToStorageItem<BaseStorageFolder>(filePath);
			DestinationFolderPath = (DestinationFolder is not null) ? DestinationFolder.Path : DefaultDestinationFolderPath();
		}

		private void RefreshEncodingOptions()
		{
			if (detectedEncoding != null)
			{
				EncodingOptions = EncodingItem.Defaults
				.Prepend(new EncodingItem(
					detectedEncoding,
					string.Format(Strings.EncodingDetected.GetLocalizedResource(), detectedEncoding.EncodingName)
				))
				.ToArray();
			}
			else
			{
				EncodingOptions = EncodingItem.Defaults;
			}
			SelectedEncoding = EncodingOptions[0];
		}

		// Public Methods
		public void UpdateSuggestions(string query)
		{
			var allItems = UserSettingsService.GeneralSettingsService.PreviousArchiveExtractionLocations;
			if (allItems is null)
				return;

			var filtered = allItems
				.Where(item => item.StartsWith(query, StringComparison.OrdinalIgnoreCase))
				.ToList();

			// Only update if results changed to prevent flickering
			if (!filtered.SequenceEqual(PreviousExtractionLocations))
			{
				PreviousExtractionLocations.Clear();
				foreach (var item in filtered)
					PreviousExtractionLocations.Add(item);
			}
		}
	}
}
