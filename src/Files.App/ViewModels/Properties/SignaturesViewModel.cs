// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Utils.Signatures;
using Microsoft.UI.Windowing;
using Windows.Win32.Foundation;

namespace Files.App.ViewModels.Properties
{
	public sealed partial class SignaturesViewModel : ObservableObject, IDisposable
	{
		private CancellationTokenSource _cancellationTokenSource;

		public ObservableCollection<SignatureInfoItem> Signatures { get; set; }

		private bool _isLoading = true;
		public bool IsLoading
		{
			get => _isLoading;
			private set
			{
				if (SetProperty(ref _isLoading, value))
					OnPropertyChanged(nameof(NoSignatureFound));
			}
		}

		public bool NoSignatureFound => !IsLoading && Signatures.Count == 0;

		public SignaturesViewModel(ListedItem item, AppWindow appWindow)
		{
			_cancellationTokenSource = new();
			Signatures = new();
			var hWnd = new HWND(Microsoft.UI.Win32Interop.GetWindowFromWindowId(appWindow.Id));
			Signatures.CollectionChanged += (s, e) => OnPropertyChanged(nameof(NoSignatureFound));
			_ = SafetyExtensions.IgnoreExceptions(() => LoadSignaturesAsync(item.ItemPath!, hWnd), App.Logger);
		}

		private async Task LoadSignaturesAsync(string path, HWND hWnd)
		{
			try
			{
				var token = _cancellationTokenSource.Token;
				var signatures = await Task.Run(() => DigitalSignaturesUtil.GetItemSignatures(path, hWnd, token));
				if (token.IsCancellationRequested)
					return;

				foreach (var signature in signatures)
					Signatures.Add(signature);
			}
			finally
			{
				IsLoading = false;
			}
		}

		public void Dispose()
		{
			_cancellationTokenSource.Cancel();
		}
	}
}
