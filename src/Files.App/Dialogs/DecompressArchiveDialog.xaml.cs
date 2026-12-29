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

		public DecompressArchiveDialog()
		{
			InitializeComponent();

			// Escape or closing the dialog stops the password check
			Closing += (_, _) => ViewModel?.CancelPasswordCheck();
			PreviewKeyDown += (_, e) =>
			{
				if (e.Key is VirtualKey.Escape)
					ViewModel?.CancelPasswordCheck();
			};
		}

		[DynamicWindowsRuntimeCast(typeof(Button))]
		protected override void OnApplyTemplate()
		{
			base.OnApplyTemplate();

			// The dialog doesn't respond to its buttons while the password is checked
			if (GetTemplateChild("SecondaryButton") is Button cancelButton)
				cancelButton.Click += (_, _) => ViewModel?.CancelPasswordCheck();
		}

		private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			if (ViewModel is not { IsArchiveEncrypted: true })
				return;

			// The dialog stays open until the password opens the archive, so nothing is extracted with a wrong one
			var password = new DisposableArray(Encoding.UTF8.GetBytes(Password.Password));
			var deferral = args.GetDeferral();
			try
			{
				if (await ViewModel.CheckPasswordAsync(password))
				{
					ViewModel.PrimaryButtonClickCommand.Execute(password);
					return;
				}

				args.Cancel = true;
				password.Dispose();
			}
			finally
			{
				deferral.Complete();
			}

			// A check that was canceled closes the dialog
			if (!ViewModel.IsWrongPassword)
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
