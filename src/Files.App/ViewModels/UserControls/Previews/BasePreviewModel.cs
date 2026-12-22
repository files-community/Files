// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Buffers;
using System.IO;
using System.Text;
using Files.App.ViewModels.Properties;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using UtfUnknown;

namespace Files.App.ViewModels.Previews
{
	public abstract partial class BasePreviewModel : ObservableObject
	{
		private readonly IUserSettingsService userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();

		public ListedItem Item { get; }

		protected BaseStorageFile PreviewFile
			=> Item.ItemFile ?? throw new InvalidOperationException("The preview file has not been loaded.");

		private BitmapImage? fileImage;
		public BitmapImage? FileImage
		{
			get => fileImage;
			protected set => SetProperty(ref fileImage, value);
		}

		public List<FileProperty>? DetailsFromPreview { get; set; }

		/// <summary>
		/// This is cancelled when the user has selected another file or closed the pane.
		/// </summary>
		public CancellationTokenSource LoadCancelledTokenSource { get; } = new CancellationTokenSource();

		public BasePreviewModel(ListedItem item) : base()
			=> Item = item;

		public delegate void LoadedEventHandler(object? sender, EventArgs e);

		public static Task LoadDetailsOnlyAsync(ListedItem item, List<FileProperty>? details = null)
		{
			var temp = new DetailsOnlyPreviewModel(item) { DetailsFromPreview = details };
			return temp.LoadAsync();
		}

		public static async Task<string> ReadFileAsTextAsync(BaseStorageFile file)
		{
			using var inputStream = await file.OpenReadAsync()
				?? throw new IOException("The file could not be opened for reading.");
			using var buffer = new MemoryStream();

			// Previews only show the start of the text, so the rest of a large file isn't read
			const int maxLength = 10 * 1024 * 1024;
			var stream = inputStream.AsStreamForRead();
			var chunk = new byte[81920];
			int read;
			while (buffer.Length < maxLength && (read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, maxLength - buffer.Length)))) > 0)
				buffer.Write(chunk, 0, read);

			// A UTF-8 character that was cut at the limit is left out, UTF-16 and UTF-32 text is identified by its byte order mark
			if (buffer.Length == maxLength && buffer.GetBuffer()[0] is not (0xFF or 0xFE))
			{
				var end = maxLength - 1;
				while (end > maxLength - 4 && (buffer.GetBuffer()[end] & 0xC0) == 0x80)
					end--;

				if (Rune.DecodeFromUtf8(buffer.GetBuffer().AsSpan(end, maxLength - end), out _, out _) is OperationStatus.NeedMoreData)
					buffer.SetLength(end);
			}

			try
			{
				return Decode(new UTF8Encoding(false, true));
			}
			catch (DecoderFallbackException)
			{
				// Text that is clearly mostly UTF-8 has only its invalid bytes replaced
				int invalid = 0, valid = 0;
				var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
				while (bytes.IndexOfAnyExceptInRange((byte)0, (byte)127) is >= 0 and var index)
				{
					if (Rune.DecodeFromUtf8(bytes[index..], out _, out var consumed) is OperationStatus.Done)
						valid++;
					else
						invalid++;

					bytes = bytes[(index + consumed)..];
				}

				if (valid >= invalid * 4)
					return Decode(Encoding.UTF8);

				// The encoding is detected from the first part of the text that isn't ASCII, an ASCII result is inconclusive as such bytes are present
				var start = buffer.GetBuffer().AsSpan(0, (int)buffer.Length).IndexOfAnyExceptInRange((byte)0, (byte)127);
				var detected = CharsetDetector.DetectFromBytes(buffer.GetBuffer(), start, (int)Math.Min(buffer.Length - start, 64 * 1024)).Detected;
				if (detected is { Confidence: >= 0.5f, Encoding: { } encoding } && encoding.CodePage is not 20127)
				{
					// Windows-1252 has all the characters of ISO-8859-1 and is what such text is usually saved as
					return Decode(encoding.CodePage is 28591 ? Encoding.GetEncoding(1252) : encoding);
				}

				return Decode(invalid <= valid ? Encoding.UTF8 : Encoding.GetEncoding(0));
			}

			string Decode(Encoding encoding)
			{
				buffer.Position = 0;
				using var reader = new StreamReader(buffer, encoding, true, leaveOpen: true);
				return reader.ReadToEnd();
			}
		}

		/// <summary>
		/// Call this function when you are ready to load the preview and details.
		/// Override if you need custom loading code.
		/// </summary>
		/// <returns>The task to run</returns>
		public virtual async Task LoadAsync()
		{
			List<FileProperty> detailsFull = [];

			if (Item.ItemFile is null)
			{
				var itemPath = Item.ItemPath!;
				var rootItem = await FilesystemTasks.WrapNullable(() => DriveHelpers.GetRootFromPathAsync(itemPath));
				Item.ItemFile = await StorageFileExtensions.DangerousGetFileFromPathAsync(itemPath, rootItem.Result);
			}

			await Task.Run(async () =>
			{
				DetailsFromPreview = await LoadPreviewAndDetailsAsync();
				if (userSettingsService.InfoPaneSettingsService.SelectedTab == InfoPaneTabs.Details)
				{
					// Add the details from the preview function, then the system file properties
					DetailsFromPreview?.ForEach(i => detailsFull.Add(i));
					List<FileProperty>? props = await GetSystemFilePropertiesAsync();
					if (props is not null)
						detailsFull.AddRange(props);
				}
			});

			Item.FileDetails = new System.Collections.ObjectModel.ObservableCollection<FileProperty>(detailsFull);
		}

		/// <summary>
		/// Override this and place the code to load the file preview here.
		/// You can return details that may have been obtained while loading the preview (eg. word count).
		/// This details will be displayed *before* the system file properties.
		/// If there are none, return an empty list.
		/// </summary>
		/// <returns>A list of details</returns>
		public async virtual Task<List<FileProperty>> LoadPreviewAndDetailsAsync()
		{
			var result = await FileThumbnailHelper.GetIconAsync(
				Item.ItemPath,
				Constants.ShellIconSizes.Jumbo,
				false,
				IconOptions.None);

			if (result is not null)
				await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(async () => FileImage = await result.ToBitmapAsync());
			else
				FileImage ??= await MainWindow.Instance.DispatcherQueue.EnqueueOrInvokeAsync(() => new BitmapImage());

			return [];
		}

		/// <summary>
		/// Override this if the preview control needs to handle the unloaded event.
		/// </summary>
		/// <param name="sender"></param>
		/// <param name="e"></param>
		public virtual void PreviewControlBase_Unloaded(object? sender, RoutedEventArgs e)
			=> LoadCancelledTokenSource.Cancel();

		protected static FileProperty GetFileProperty(string nameResource, object? value)
			=> new() { NameResource = nameResource, Value = value };

		private async Task<List<FileProperty>?> GetSystemFilePropertiesAsync()
		{
			if (Item.IsShortcut)
				return null;
			if (Item.ItemFile is null)
				throw new InvalidOperationException("The preview item could not be opened as a file.");

			var list = await FileProperty.RetrieveAndInitializePropertiesAsync(Item.ItemFile, forPreviewPane: true);

			var address = list.Find(x => x.ID is "address")
				?? throw new InvalidDataException("The preview property definition is missing the address field.");
			var latitude = list.Find(x => x.Property is "System.GPS.LatitudeDecimal")
				?? throw new InvalidDataException("The preview property definition is missing the latitude field.");
			var longitude = list.Find(x => x.Property is "System.GPS.LongitudeDecimal")
				?? throw new InvalidDataException("The preview property definition is missing the longitude field.");
			address.Value = await LocationHelpers.GetAddressFromCoordinatesAsync(
				(double?)latitude.Value,
				(double?)longitude.Value);

			// Adds the value for the file tag
			var fileTag = list.FirstOrDefault(x => x.ID is "filetag")
				?? throw new InvalidDataException("The preview property definition is missing the file tag field.");
			fileTag.Value = Item.FileTagsUI is not null
				? string.Join(',', Item.FileTagsUI.Select(x => x.Name))
				: null;

			return list.Where(i => i.ValueText is not null).ToList();
		}

		private sealed partial class DetailsOnlyPreviewModel : BasePreviewModel
		{
			public DetailsOnlyPreviewModel(ListedItem item) : base(item) { }

			public override Task<List<FileProperty>> LoadPreviewAndDetailsAsync() => Task.FromResult(DetailsFromPreview ?? []);
		}
	}
}
