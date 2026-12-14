// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text;
using Windows.System;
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

		private CancellationTokenSource? passwordCheckCancellation;

		public DecompressArchiveDialog()
		{
			InitializeComponent();

			// Escape or closing the dialog stops the password check
			Closing += (_, _) => passwordCheckCancellation?.Cancel();
			PreviewKeyDown += (_, e) =>
			{
				if (e.Key is VirtualKey.Escape)
					passwordCheckCancellation?.Cancel();
			};
		}

		[DynamicWindowsRuntimeCast(typeof(Button))]
		protected override void OnApplyTemplate()
		{
			base.OnApplyTemplate();

			// The dialog doesn't respond to its buttons while the password is checked
			if (GetTemplateChild("SecondaryButton") is Button cancelButton)
				cancelButton.Click += (_, _) => passwordCheckCancellation?.Cancel();
		}

		private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			if (ViewModel is not { IsArchiveEncrypted: true })
				return;

			// The dialog stays open until the password opens the archive, so nothing is extracted with a wrong one
			var password = new DisposableArray(Encoding.UTF8.GetBytes(Password.Password));
			var deferral = args.GetDeferral();
			using var cancellation = passwordCheckCancellation = new CancellationTokenSource();
			ViewModel.IsWrongPassword = false;
			ViewModel.IsPasswordCheckIndeterminate = true;
			ViewModel.PasswordCheckProgress = 0;
			ViewModel.IsCheckingPassword = true;
			var progress = new Progress<double>(percent =>
			{
				ViewModel.IsPasswordCheckIndeterminate = false;
				ViewModel.PasswordCheckProgress = percent;
			});
			try
			{
				if (await ViewModel.IsPasswordCorrectAsync(password, cancellation.Token, progress) && !cancellation.IsCancellationRequested)
				{
					ViewModel.PrimaryButtonClickCommand.Execute(password);
				}
				else
				{
					args.Cancel = true;
					ViewModel.IsWrongPassword = !cancellation.IsCancellationRequested;
					password.Dispose();
				}
			}
			finally
			{
				ViewModel.IsCheckingPassword = false;
				passwordCheckCancellation = null;
				deferral.Complete();
			}

			if (cancellation.IsCancellationRequested)
				Hide();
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
