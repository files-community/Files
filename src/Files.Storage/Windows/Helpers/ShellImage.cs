// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Extensions;
using Files.Shared.Helpers;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Shell;

namespace Files.Storage;

public static class ShellImage
{
	private static readonly ConcurrentDictionary<(string File, int Index, int Size), IconFileInfo> _iconCache = new();
	private static readonly Lock _iconLock = new();
	private static readonly Lock _iconOverlayLock = new();
	private static int GetImageListForSize(int size) => size switch
	{
		<= 16 => 1,
		<= 32 => 0,
		<= 48 => 2,
		_ => 4,
	};

	/// <summary>Extracts an icon resource. The caller owns the returned handle.</summary>
	public static SafeHandle ExtractIconHandle(string file, int index, uint size, out HRESULT result)
	{
		result = PInvoke.SHDefExtractIcon(file, -index, 0, out var large, out var small, size);
		using var smallIcon = small;
		return large;
	}

	public static IList<IconFileInfo> ExtractSelectedIconsFromDLL(string file, IList<int> indexes, int iconSize = 48)
	{
		var iconsList = new List<IconFileInfo>();

		foreach (int index in indexes)
		{
			if (_iconCache.TryGetValue((file, index, iconSize), out var iconInfo))
			{
				iconsList.Add(iconInfo);
			}
			else
			{
				using var icon = ExtractIconHandle(file, index, Convert.ToUInt32(iconSize), out var result);
				if (result == HRESULT.S_OK)
				{
					using var image = GetBitmapFromHIcon(icon);
					if (image is null)
						continue;
					byte[] bitmapData = (byte[])(new ImageConverter().ConvertTo(image, typeof(byte[])) ?? Array.Empty<byte>());
					iconInfo = new IconFileInfo(bitmapData, index);
					_iconCache[(file, index, iconSize)] = iconInfo;
					iconsList.Add(iconInfo);
				}
			}
		}

		return iconsList;
	}

	/// <summary>Returns the icon overlay for a file or folder.</summary>
	public static unsafe byte[]? GetIconOverlay(string? path, int size, bool isDirectory, ShellPidl? folderPidl = null)
	{
		if (string.IsNullOrEmpty(path))
			return null;

		SHFILEINFOW shFileInfo = default;
		const SHGFI_FLAGS flags = SHGFI_FLAGS.SHGFI_OVERLAYINDEX | SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_SYSICONINDEX | SHGFI_FLAGS.SHGFI_ICONLOCATION;
		byte[]? overlayData = null;

		try
		{
			nuint result = 0;
			if (folderPidl is not null && SafetyExtensions.IgnoreExceptions(() => OpenRelative(folderPidl, path, true, item => item.PIDL.GetBytes())) is { } pidl)
			{
				fixed (byte* pidlPtr = pidl)
					result = PInvoke.SHGetFileInfo((PCWSTR)(char*)pidlPtr, 0, &shFileInfo, (uint)sizeof(SHFILEINFOW), flags | SHGFI_FLAGS.SHGFI_PIDL);
			}

			if (result is 0)
				result = PInvoke.SHGetFileInfo(path, isDirectory ? FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_DIRECTORY : 0, ref shFileInfo, flags);
			if (result is 0)
				return null;

			PInvoke.DestroyIcon(shFileInfo.hIcon);

			lock (_iconOverlayLock)
			{
				if (PInvoke.SHGetImageList<IImageList>(GetImageListForSize(size), out var imageList).Failed)
					return null;

				var overlayIdx = shFileInfo.iIcon >> 24;
				if (overlayIdx != 0)
				{
					imageList.GetOverlayImage(overlayIdx, out int overlayImage).ThrowOnFailure();
					imageList.GetIcon(overlayImage, 1, out var overlayHandle).ThrowOnFailure();
					using var hOverlay = overlayHandle;

					if (!hOverlay.IsClosed && !hOverlay.IsInvalid)
					{
						using var image = GetBitmapFromHIcon(hOverlay);
						if (image is null)
							return null;
						overlayData = (byte[]?)new ImageConverter().ConvertTo(image, typeof(byte[]));
					}
				}
			}
		}
		catch (Exception)
		{
			return null;
		}

		return overlayData;
	}

	/// <summary>Returns an icon, or a thumbnail when available and permitted by the options.</summary>
	public static unsafe byte[]? GetIcon(
		string? path,
		int size,
		bool isFolder,
		IconOptions iconOptions,
		ShellPidl? folderPidl = null)
	{
		if (string.IsNullOrWhiteSpace(path))
			return null;

		// On a share, opening the item costs server opens, so it isn't opened to ask for a thumbnail its type can't have.
		// Local items are always asked, as a cloud provider can give thumbnails to any type in its folders
		if (!isFolder && IsNetworkPath(path) && !CanHaveThumbnail(path))
		{
			if (iconOptions.HasFlag(IconOptions.ReturnThumbnailOnly))
				return null;

			iconOptions |= IconOptions.ReturnIconOnly;
		}

		byte[]? iconData = null;

		// Attempt to get file icon/thumbnail using IShellItemImageFactory GetImage
		using var shellItem = (folderPidl is null ? null : SafetyExtensions.IgnoreExceptions(() => OpenRelative(folderPidl, path, iconOptions.HasFlag(IconOptions.ReturnIconOnly), item => ShellItem.Open(item.IShellItem))))
			?? SafetyExtensions.IgnoreExceptions(() => ShellPath.Open(path));

		if (shellItem is not null && shellItem.IShellItem is IShellItemImageFactory shellFactory)
		{
			var flags = SIIGBF.SIIGBF_BIGGERSIZEOK;

			if (iconOptions.HasFlag(IconOptions.ReturnIconOnly))
				flags |= SIIGBF.SIIGBF_ICONONLY;

			if (iconOptions.HasFlag(IconOptions.ReturnThumbnailOnly))
				flags |= SIIGBF.SIIGBF_THUMBNAILONLY;

			if (iconOptions.HasFlag(IconOptions.ReturnOnlyIfCached))
				flags |= SIIGBF.SIIGBF_INCACHEONLY;

			HBITMAP hbitmap = default;
			var hres = shellFactory.GetImage(new(size, size), flags, &hbitmap);
			try
			{
				if (hres == HRESULT.S_OK)
				{
					using var image = GetBitmapFromHBitmap(hbitmap);
					if (image is not null)
						iconData = (byte[]?)new ImageConverter().ConvertTo(image, typeof(byte[]));
				}
			}
			finally
			{
				if (!hbitmap.IsNull)
					PInvoke.DeleteObject(hbitmap);
			}
		}

		if (iconData is not null || iconOptions.HasFlag(IconOptions.ReturnThumbnailOnly))
			return iconData;
		else
		{
			SHFILEINFOW shfi = default;
			const SHGFI_FLAGS flags = SHGFI_FLAGS.SHGFI_OVERLAYINDEX | SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_SYSICONINDEX | SHGFI_FLAGS.SHGFI_ICONLOCATION | SHGFI_FLAGS.SHGFI_USEFILEATTRIBUTES;

			// Cannot access file, use file attributes
			var ret = PInvoke.SHGetFileInfo(path, isFolder ? FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_DIRECTORY : 0, ref shfi, flags);
			if (ret is 0)
				return iconData;

			PInvoke.DestroyIcon(shfi.hIcon);

			var imageListSize = GetImageListForSize(size);

			lock (_iconLock)
			{
				if (PInvoke.SHGetImageList<IImageList>(imageListSize, out var imageList).Failed)
					return iconData;

				if (iconData is null)
				{
					var iconIdx = shfi.iIcon & 0xFFFFFF;
					if (iconIdx != 0)
					{
						// Could not fetch thumbnail, load simple icon
						imageList.GetIcon(iconIdx, 1, out var iconHandle).ThrowOnFailure();
						using var hIcon = iconHandle;
						if (!hIcon.IsClosed && !hIcon.IsInvalid)
						{
							using (var image = GetBitmapFromHIcon(hIcon))
							{
								if (image is not null)
									iconData = (byte[]?)new ImageConverter().ConvertTo(image, typeof(byte[]));
							}
						}
					}
					else if (isFolder)
					{
						// Could not icon, load generic icon
						iconData = ExtractSelectedIconsFromDLL(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "imageres.dll"), [2], size).FirstOrDefault()?.IconData;
					}
					else
					{
						// Could not icon, load generic icon
						iconData = ExtractSelectedIconsFromDLL(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shell32.dll"), [1], size).FirstOrDefault()?.IconData;
					}
				}
			}

			return iconData;
		}
	}

	// The handler interfaces the shell asks a file type for a thumbnail: IThumbnailProvider, then IExtractImage
	private static readonly string[] _thumbnailHandlerIids = ["{e357fccd-a995-4576-b01f-234630154e96}", "{BB2E617C-0920-11d1-9A0B-00C04FC2D6C1}"];

	// A type with a handler is remembered, and one without is checked again after five minutes so a handler installed meanwhile is seen;
	// past 512 types all are dropped
	private static readonly ConcurrentDictionary<string, long> _thumbnailHandlerLookups = new(StringComparer.OrdinalIgnoreCase);
	private const long NoThumbnailHandlerLifetimeMs = 5 * 60 * 1000;

	/// <summary>
	/// Returns whether a file can have a thumbnail: a shortcut shows its target's, and other files need a thumbnail handler registered for their type.
	/// A file without an extension is always asked, as there is no type to check.
	/// </summary>
	private static bool CanHaveThumbnail(string path)
	{
		var extension = Path.GetExtension(path);
		if (string.IsNullOrEmpty(extension) || FileExtensionHelpers.IsShortcutOrUrlFile(extension))
			return true;

		// The value is when the answer expires, which for a type with a handler is never
		if (_thumbnailHandlerLookups.TryGetValue(extension, out var expiresAt) && Environment.TickCount64 < expiresAt)
			return expiresAt is long.MaxValue;

		// A lookup that failed for another reason than a missing handler isn't kept, and the item is asked
		bool? found = false;
		foreach (var iid in _thumbnailHandlerIids)
		{
			found = HasShellExtension(extension, iid);
			if (found is not false)
				break;
		}

		if (found is { } result)
		{
			if (_thumbnailHandlerLookups.Count > 512)
				_thumbnailHandlerLookups.Clear();

			_thumbnailHandlerLookups[extension] = result ? long.MaxValue : Environment.TickCount64 + NoThumbnailHandlerLifetimeMs;
		}

		return found ?? true;
	}

	/// <summary>Returns whether a shell extension is registered for the type, or null when the lookup failed.</summary>
	private static unsafe bool? HasShellExtension(string extension, string handlerIid)
	{
		uint cchOutput = 0;
		HRESULT result;
		fixed (char* pszAssoc = extension, pszExtra = handlerIid)
		{
			// A registered handler is returned as its CLSID; only its length is asked for, as the CLSID itself isn't needed
			result = PInvoke.AssocQueryString(ASSOCF.ASSOCF_INIT_DEFAULTTOSTAR, ASSOCSTR.ASSOCSTR_SHELLEXTENSION, new PWSTR(pszAssoc), new PWSTR(pszExtra), default, &cchOutput);
		}

		if (cchOutput > 1)
			return true;

		// Nothing registered gives HRESULT_FROM_WIN32 of ERROR_NO_ASSOCIATION, or of ERROR_FILE_NOT_FOUND for a missing key
		return result.Value is unchecked((int)0x80070483) or unchecked((int)0x80070002) ? false : null;
	}

	/// <summary>Returns whether the path is on a network share; MTP device paths (\\?\) are not.</summary>
	public static bool IsNetworkPath(string path)
	{
		if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
			return false;

		try
		{
			return path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(path).DriveType is DriveType.Network;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>Returns whether an item can be resolved relative to its folder, or needs its full path.</summary>
	public static bool CanBindRelative(string path)
	{
		if (path.Length >= 260
			|| !Path.IsPathFullyQualified(path)
			|| path.StartsWith(@"\\?\", StringComparison.Ordinal)
			|| path.StartsWith(@"\\SHELL\", StringComparison.Ordinal)
			|| path.Contains("::{", StringComparison.Ordinal)
			|| path.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
			|| path.Contains(".library-ms", StringComparison.OrdinalIgnoreCase))
			return false;

		var parentPath = Path.GetDirectoryName(path);
		return !string.IsNullOrEmpty(parentPath) && !string.IsNullOrEmpty(Path.GetFileName(path))
			&& !parentPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Any(segment => FileExtensionHelpers.IsZipFile(Path.GetExtension(segment)));
	}

	// Icon and overlay requests on shares supply the item's attributes
	private static T OpenRelative<T>(ShellPidl folderPidl, string path, bool iconOnly, Func<ShellItem, T> use)
	{
		using var folder = new ShellItem(folderPidl);
		using var item = new ShellItem(folder, Path.GetFileName(path), iconOnly && IsNetworkPath(path) ? path : null);
		return use(item);
	}

	public static Bitmap? GetBitmapFromHBitmap(HBITMAP hBitmap)
	{
		try
		{
			Bitmap bmp = Image.FromHbitmap((IntPtr)hBitmap);
			if (Image.GetPixelFormatSize(bmp.PixelFormat) < 32)
				return bmp;

			Rectangle bmBounds = new Rectangle(0, 0, bmp.Width, bmp.Height);
			var bmpData = bmp.LockBits(bmBounds, ImageLockMode.ReadOnly, bmp.PixelFormat);

			if (IsAlphaBitmap(bmpData))
			{
				var alpha = GetAlphaBitmapFromBitmapData(bmpData);

				bmp.UnlockBits(bmpData);
				bmp.Dispose();

				return alpha;
			}

			bmp.UnlockBits(bmpData);

			return bmp;
		}
		catch
		{
			return null;
		}
	}

	public static Bitmap? GetBitmapFromHIcon(SafeHandle iconHandle)
	{
		if (iconHandle.IsInvalid || iconHandle.IsClosed)
			return null;

		try
		{
			using var icon = (Icon)Icon.FromHandle(iconHandle.DangerousGetHandle()).Clone();
			return icon.ToBitmap();
		}
		catch
		{
			return null;
		}
	}

	private static Bitmap GetAlphaBitmapFromBitmapData(BitmapData bmpData)
	{
		using var tmp = new Bitmap(bmpData.Width, bmpData.Height, bmpData.Stride, PixelFormat.Format32bppArgb, bmpData.Scan0);
		Bitmap clone = new Bitmap(tmp.Width, tmp.Height, tmp.PixelFormat);

		using (Graphics gr = Graphics.FromImage(clone))
		{
			gr.DrawImage(tmp, new Rectangle(0, 0, clone.Width, clone.Height));
		}

		return clone;
	}

	private static bool IsAlphaBitmap(BitmapData bmpData)
	{
		for (int y = 0; y <= bmpData.Height - 1; y++)
		{
			for (int x = 0; x <= bmpData.Width - 1; x++)
			{
				Color pixelColor = Color.FromArgb(
					Marshal.ReadInt32(bmpData.Scan0, (bmpData.Stride * y) + (4 * x)));

				if (pixelColor.A < 255)
					return true;
			}
		}

		return false;
	}
}
