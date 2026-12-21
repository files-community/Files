// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.Controls;
using Files.App.Helpers.Application;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using WinRT;

namespace Files.App.Helpers
{
	public static class UIHelpers
	{
		public static event PropertyChangedEventHandler? PropertyChanged;

		public static void RunAfterNextRender(this FrameworkElement element, Action action)
		{
			if (!element.IsLoaded)
				return;

			var canceled = false;
			element.Unloaded += OnUnloaded;
			CompositionTarget.Rendered += OnRendered;

			void OnUnloaded(object sender, RoutedEventArgs e)
			{
				canceled = true;
				element.Unloaded -= OnUnloaded;
				CompositionTarget.Rendered -= OnRendered;
			}

			void OnRendered(object? sender, RenderedEventArgs e)
			{
				CompositionTarget.Rendered -= OnRendered;
				// Keep the deferred work outside the rendering callback itself.
				if (!element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
				{
					element.Unloaded -= OnUnloaded;
					if (!canceled && element.IsLoaded)
						action();
				}))
				{
					element.Unloaded -= OnUnloaded;
				}
			}
		}

		/// <summary>
		/// True if a user-editable text input currently owns keyboard focus within the given XamlRoot.
		/// Used to gate code that programmatically reassigns focus on a background-completion
		/// callback (e.g. folder-load done), so the user's typing isn't yanked away.
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		[DynamicWindowsRuntimeCast(typeof(RichEditBox))]
		[DynamicWindowsRuntimeCast(typeof(PasswordBox))]
		[DynamicWindowsRuntimeCast(typeof(AutoSuggestBox))]
		[DynamicWindowsRuntimeCast(typeof(Frame))]
		public static bool IsTextInputFocused(XamlRoot? xamlRoot)
		{
			if (xamlRoot is null)
				return false;

			if (FocusManager.GetFocusedElement(xamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox)
				return true;

			// The Omnibar holds an internal focus DP that stays true while its suggestion popup is
			// open (the popup root sits outside the omnibar's visual ancestry, so GetFocusedElement
			// alone misses it). Consult that DP as a fallback.
			try
			{
				var omnibar = (MainWindow.Instance.Content as Frame)?.FindDescendant<Omnibar>();
				return omnibar?.IsFocused == true;
			}
			// Window.Content throws RO_E_CLOSED when the window was closed while a queued
			// focus callback (e.g. tab CurrentInstanceChanged) was still in flight
			catch (COMException)
			{
				return false;
			}
		}

		/// <summary>
		/// Gets the main window's root element, or null once the main window is closed and doesn't wait for running operations.
		/// </summary>
		public static FrameworkElement? RootAppElement
		{
			[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
			get => App.AppModel.IsMainWindowClosed && !IsClosingWhenOperationsFinish ? null : (FrameworkElement)MainWindow.Instance.Content;
		}

		private static ContentDialog? openingDialog;

		/// <summary>
		/// Gets or sets the task that completes once the user has answered the prompt shown when closing with running operations.
		/// </summary>
		public static Task? CloseDecision { get; set; }

		/// <summary>
		/// Gets or sets whether the window is closed but waits for running operations, which can still ask the user.
		/// </summary>
		public static bool IsClosingWhenOperationsFinish { get; set; }

		private static bool canShowDialog = true;
		public static bool CanShowDialog
		{
			get => canShowDialog;
			private set
			{
				if (value == canShowDialog)
					return;
				canShowDialog = value;
				PropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(CanShowDialog)));
			}
		}

		/// <summary>
		/// Displays a toast or dialog to indicate the result of
		/// a device ejection operation.
		/// </summary>
		/// <param name="type">Type of drive to eject</param>
		/// <param name="result">Only true implies a successful device ejection</param>
		/// <returns></returns>
		public static async Task ShowDeviceEjectResultAsync(DriveType type, bool result)
		{
			if (type != DriveType.CDRom && result)
			{
				Debug.WriteLine("Device successfully ejected");

				SafetyExtensions.IgnoreExceptions(() =>
				{
					AppToastNotificationHelper.ShowDriveEjectToast();
				});
			}
			else if (!result)
			{
				Debug.WriteLine("Can't eject device");

				await DialogDisplayHelper.ShowDialogAsync(
					Strings.EjectNotificationErrorDialogHeader.GetLocalizedResource(),
					Strings.EjectNotificationErrorDialogBody.GetLocalizedResource());
			}
		}

		/// <summary>
		/// Builds and shows a content dialog on the UI thread, for callers that may run on a background thread.
		/// </summary>
		public static async Task<ContentDialogResult> TryShowAsync(Func<ContentDialog> createDialog)
		{
			if (MainWindow.Instance.DispatcherQueue is { HasThreadAccess: false } dispatcher)
				return await dispatcher.EnqueueOrInvokeAsync(() => TryShowAsync(createDialog));

			return await createDialog().TryShowAsync();
		}

		public static async Task<ContentDialogResult> TryShowAsync(this ContentDialog dialog)
		{
			// A prompt of a running operation is shown once the user has chosen whether to close
			while (CloseDecision is { } closeDecision)
				await closeDecision;

			if (!canShowDialog || (App.AppModel.IsMainWindowClosed && !IsClosingWhenOperationsFinish))
				return ContentDialogResult.None;

			try
			{
				CanShowDialog = false;
				openingDialog = dialog;

				if (App.AppModel.IsMainWindowClosed)
					MainWindow.Instance.AppWindow.Show();

				return await SetContentDialogRoot(dialog).ShowAsync();
			}
			catch // A content dialog is already open
			{
				return ContentDialogResult.None;
			}
			finally
			{
				openingDialog = null;
				CanShowDialog = true;

				// The closed window was kept visible only for this dialog
				if (App.AppModel.IsMainWindowClosed)
					SafetyExtensions.IgnoreExceptions(MainWindow.Instance.AppWindow.Hide);
			}
		}

		[DynamicWindowsRuntimeCast(typeof(ContentDialog))]
		public static async Task<DialogResult> TryShowAsync<TViewModel>(this IDialog<TViewModel> dialog)
			where TViewModel : class, INotifyPropertyChanged
		{
			return (DialogResult)await ((ContentDialog)dialog).TryShowAsync();
		}

		// WINUI3
		private static ContentDialog SetContentDialogRoot(ContentDialog contentDialog)
		{
			if (Windows.Foundation.Metadata.ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 8))
			{
				contentDialog.XamlRoot = MainWindow.Instance.Content.XamlRoot;
			}
			return contentDialog;
		}

		[DynamicWindowsRuntimeCast(typeof(ContentDialog))]
		public static void CloseAllDialogs()
		{
			// A dialog that is still opening isn't among the open popups yet
			openingDialog?.Hide();

			if (MainWindow.Instance?.Content?.XamlRoot == null)
				return;

			var openedDialogs = VisualTreeHelper.GetOpenPopupsForXamlRoot(MainWindow.Instance.Content.XamlRoot);

			foreach (var item in openedDialogs)
				if (item.Child is ContentDialog dialog)
					dialog.Hide();
		}

		private static IEnumerable<IconFileInfo> SidebarIconResources = LoadSidebarIconResources();

		private static IconFileInfo? ShieldIconResource = LoadShieldIconResource();

		private static IconFileInfo? SearchIconResource = LoadSearchIconResource();

		public static IconFileInfo? GetSidebarIconResourceInfo(int index)
		{
			var icons = UIHelpers.SidebarIconResources;
			return icons?.FirstOrDefault(x => x.Index == index);
		}

		public static async Task<BitmapImage?> GetSidebarIconResource(int index)
		{
			var iconInfo = GetSidebarIconResourceInfo(index);

			return iconInfo is not null
				? await iconInfo.IconData.ToBitmapAsync()
				: null;
		}

		public static async Task<BitmapImage?> GetShieldIconResource()
		{
			return ShieldIconResource is not null
				? await ShieldIconResource.IconData.ToBitmapAsync()
				: null;
		}

		public static async Task<BitmapImage?> GetSearchIconResource()
		{
			return SearchIconResource is not null
				? await SearchIconResource.IconData.ToBitmapAsync()
				: null;
		}

		private static IEnumerable<IconFileInfo> LoadSidebarIconResources()
		{
			string imageres = Path.Combine(Constants.UserEnvironmentPaths.SystemRootPath, "System32", "imageres.dll");
			var imageResList = Win32Helper.ExtractSelectedIconsFromDLL(imageres, new List<int>() {
					Constants.ImageRes.RecycleBin,
					Constants.ImageRes.Network,
					Constants.ImageRes.Folder
				}, 32);

			return imageResList;
		}

		private static IconFileInfo? LoadShieldIconResource()
		{
			string imageres = Path.Combine(Constants.UserEnvironmentPaths.SystemRootPath, "System32", "imageres.dll");
			var imageResList = Win32Helper.ExtractSelectedIconsFromDLL(imageres, new List<int>() {
					Constants.ImageRes.ShieldIcon
				}, 16);

			return imageResList.FirstOrDefault();
		}

		private static IconFileInfo? LoadSearchIconResource()
		{
			string imageres = Path.Combine(Constants.UserEnvironmentPaths.SystemRootPath, "System32", "imageres.dll");
			var imageResList = Win32Helper.ExtractSelectedIconsFromDLL(imageres, new List<int>() {
					Constants.ImageRes.SearchIcon
				}, 48);

			return imageResList.FirstOrDefault();
		}

		private static TextBlock? _measureTextBlock;

		/// <summary>
		/// Measures the width of a single line of text in the default control font.
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(FontFamily))]
		public static double MeasureTextWidth(string text, Windows.UI.Text.FontWeight fontWeight)
		{
			_measureTextBlock ??= new()
			{
				FontFamily = (FontFamily)Microsoft.UI.Xaml.Application.Current.Resources["ContentControlThemeFontFamily"],
				FontSize = (double)Microsoft.UI.Xaml.Application.Current.Resources["ControlContentThemeFontSize"],
			};

			_measureTextBlock.FontWeight = fontWeight;
			_measureTextBlock.Text = text;
			_measureTextBlock.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
			return Math.Ceiling(_measureTextBlock.DesiredSize.Width);
		}
	}
}
