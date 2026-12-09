// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text;
using WinRT;

namespace Files.App.Dialogs
{
	public sealed partial class DecompressArchiveDialog : ContentDialog
	{
		private FrameworkElement RootAppElement
		{
			[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
			get => (FrameworkElement)MainWindow.Instance.Content;
		}

		public DecompressArchiveDialogViewModel? ViewModel
		{
			get => DataContext as DecompressArchiveDialogViewModel;
			set => DataContext = value;
		}

		public DecompressArchiveDialog()
		{
			InitializeComponent();
		}

		private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			if (ViewModel is not { IsArchiveEncrypted: true })
				return;

			// The dialog stays open until the password opens the archive, so nothing is extracted with a wrong one
			var password = new DisposableArray(Encoding.UTF8.GetBytes(Password.Password));
			var deferral = args.GetDeferral();
			ViewModel.IsWrongPassword = false;
			try
			{
				if (await ViewModel.IsPasswordCorrectAsync(password))
				{
					ViewModel.PrimaryButtonClickCommand.Execute(password);
				}
				else
				{
					args.Cancel = true;
					ViewModel.IsWrongPassword = true;
					password.Dispose();
				}
			}
			finally
			{
				deferral.Complete();
			}
		}

		private void DestinationFolderPath_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
		{
			if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
			{
				ViewModel?.UpdateSuggestions(sender.Text);
			}
		}
	}
}
