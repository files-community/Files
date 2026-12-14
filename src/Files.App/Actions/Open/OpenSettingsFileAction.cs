// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.System;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class OpenSettingsFileAction : IAction
	{
		public string Label
			=> Strings.EditSettingsFile.GetLocalizedResource();

		public string Description
			=> Strings.EditSettingsFileDescription.GetLocalizedResource();

		public ActionCategory Category
			=> ActionCategory.Open;

		public HotKey HotKey
			=> new(Keys.OemComma, KeyModifiers.CtrlShift);

		public RichGlyph Glyph
			=> new("\uE8DA");

		public static async Task OpenAsync(string fileName)
		{
			var settingsJsonFile = await StorageFile.GetFileFromApplicationUriAsync(new Uri($"ms-appdata:///local/{Constants.LocalSettings.SettingsFolderName}/{fileName}"));
			if (!await Launcher.LaunchFileAsync(settingsJsonFile))
				await ContextMenu.InvokeVerb("open", settingsJsonFile.Path);
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			try
			{
				await OpenAsync(Constants.LocalSettings.UserSettingsFileName);
			}
			catch (Exception ex)
			{
				// Only show the error dialog if no other popups are open
				if (!VisualTreeHelper.GetOpenPopupsForXamlRoot(MainWindow.Instance.Content.XamlRoot).Any())
				{
					var errorDialog = new ContentDialog()
					{
						Title = Strings.FailedToOpenSettingsFile.GetLocalizedResource(),
						Content = ex.Message,
						PrimaryButtonText = Strings.OK.GetLocalizedResource(),
					};

					if (ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 8))
						errorDialog.XamlRoot = MainWindow.Instance.Content.XamlRoot;

					await errorDialog.TryShowAsync();
				}
			}
		}
	}
}
