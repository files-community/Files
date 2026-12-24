// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Win32;
using Windows.Win32.System.Com;
using Windows.Win32.System.WinRT;
using Windows.Win32.UI.Shell;

namespace Files.App.Data.Items
{
	public sealed partial class WidgetFolderCardItem : WidgetCardItem, IWidgetCardItem<IWindowsStorable>, IDisposable
	{
		// Properties

		public string? AutomationProperties { get; set; }

		public new IWindowsStorable Item { get; private set; }

		public string? Text { get; set; }

		public bool IsPinned { get; set; }

		private BitmapImage? _Thumbnail;
		public BitmapImage? Thumbnail { get => _Thumbnail; set => SetProperty(ref _Thumbnail, value); }
		private bool _isDisposed;

		// Constructor

		public WidgetFolderCardItem(IWindowsStorable item, string text, string path, bool isPinned)
		{
			AutomationProperties = text;
			Item = item;
			Text = text;
			IsPinned = isPinned;
			Path = path;
		}

		// Methods

		public async Task LoadCardThumbnailAsync()
		{
			if (_isDisposed || string.IsNullOrEmpty(Path))
				return;

			var thumbnailSize = (int)(Constants.ShellIconSizes.Large * App.AppModel.AppWindowDPI);
			// Ensure thumbnail size is at least 1 to prevent layout errors
			thumbnailSize = Math.Max(1, thumbnailSize);
			var hr = PInvoke.RoGetAgileReference(AgileReferenceOptions.AGILEREFERENCE_DEFAULT, typeof(IShellItem).GUID, Item.ThisPtr, out IAgileReference shellItemReference);
			if (hr.ThrowIfFailedOnDebug().Failed)
				return;

			var rawThumbnailData = await STATask.RunPooled(() =>
			{
				if (shellItemReference.Resolve(out IShellItem shellItem).ThrowIfFailedOnDebug().Failed)
					return null;

				using var folder = new WindowsFolder(shellItem);
				folder.TryGetThumbnail(thumbnailSize, SIIGBF.SIIGBF_ICONONLY, out var data);
				return data;
			}, App.Logger);
			if (_isDisposed || rawThumbnailData is null)
				return;

			var thumbnail = await rawThumbnailData.ToBitmapAsync();
			if (!_isDisposed)
				Thumbnail = thumbnail;
		}

		/// <summary>
		/// Reloads the icon by path like the sidebar does, so it reflects the current state even when another app changed it.
		/// </summary>
		public async Task ReloadCardThumbnailAsync()
		{
			if (_isDisposed || Path is not { Length: > 0 } path)
				return;

			await SafetyExtensions.IgnoreExceptions(async () =>
			{
				var iconData = await FileThumbnailHelper.GetIconAsync(path, Constants.ShellIconSizes.Large, true, IconOptions.ReturnIconOnly | IconOptions.SkipSizeSnapping);
				if (iconData is null)
					return;

				// The icon request can complete off the UI thread, and the image must be created on it
				await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(async () =>
				{
					var thumbnail = await iconData.ToBitmapAsync();
					if (thumbnail is not null && !_isDisposed)
						Thumbnail = thumbnail;
				});
			}, App.Logger);
		}

		public void Dispose()
		{
			_isDisposed = true;
			Item.Dispose();
		}
	}
}
