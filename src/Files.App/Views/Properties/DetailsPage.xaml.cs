// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Dialogs;
using Files.App.ViewModels.Properties;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;

namespace Files.App.Views.Properties
{
	public sealed partial class DetailsPage : BasePropertiesPage
	{
		private readonly DispatcherQueueTimer _updateDateDisplayTimer;

		public DetailsPage()
		{
			InitializeComponent();
			NavigationCacheMode = NavigationCacheMode.Required;

			_updateDateDisplayTimer = DispatcherQueue.CreateTimer();
			_updateDateDisplayTimer.Interval = TimeSpan.FromSeconds(1);
			_updateDateDisplayTimer.Tick += UpdateDateDisplayTimer_Tick;
			_updateDateDisplayTimer.Start();
		}

		protected override Task LoadPropertiesAsync()
			=> Task.WhenAll(base.LoadPropertiesAsync(), LoadDetailsAsync());

		private async Task LoadDetailsAsync()
		{
			if (BaseProperties is IFileProperties fileProps)
			{
				try
				{
					Stopwatch stopwatch = Stopwatch.StartNew();
					await fileProps.GetSystemFilePropertiesAsync();
					stopwatch.Stop();
					Debug.WriteLine($"System file properties were obtained in {stopwatch.ElapsedMilliseconds} milliseconds");
				}
				finally
				{
					ViewModel.IsPropertiesLoaded = true;
				}
			}
		}

		public override async Task<bool> SaveChangesAsync()
		{
			IsSaveCanceled = false;

			while (true)
			{
				using DynamicDialog dialog = DynamicDialogFactory.GetFor_PropertySaveErrorDialog();
				try
				{
					if (BaseProperties is IFileProperties fileProps)
					{
						await fileProps.SyncPropertyChangesAsync();
					}
					return true;
				}
				catch
				{
					await dialog.TryShowAsync();
					switch (dialog.DynamicResult)
					{
						case DynamicDialogResult.Primary:
							break;

						case DynamicDialogResult.Secondary:
							return true;

						case DynamicDialogResult.Cancel:
							IsSaveCanceled = true;
							return false;
					}
				}
			}
		}

		private async void ClearPropertiesConfirmation_Click(object sender, RoutedEventArgs e)
		{
			ClearPropertiesFlyout.Hide();
			if (BaseProperties is IFileProperties fileProps)
			{
				await fileProps.ClearPropertiesAsync();
			}
		}

		private void UpdateDateDisplayTimer_Tick(object sender, object e)
		{
			if (App.AppModel.PropertiesWindowCount == 0)
				return;

			ViewModel.PropertySections.ForEach(section => section.ForEach(property =>
			{
				if (property.Value is DateTimeOffset)
					property.UpdateValueText();
			}));
		}

		public override void Dispose()
		{
			_updateDateDisplayTimer.Stop();
		}
	}
}
