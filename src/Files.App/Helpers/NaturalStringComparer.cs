// Copyright (c) Files Community
// Licensed under the MIT License.

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Globalization;

namespace Files.App.Helpers
{
	/// <summary>
	/// Compares text in the same order as File Explorer, e.g. "file2" before "file10".
	/// </summary>
	public sealed class NaturalStringComparer : IComparer<object?>
	{
		private const COMPARE_STRING_FLAGS CompareFlags = COMPARE_STRING_FLAGS.NORM_IGNORECASE | COMPARE_STRING_FLAGS.SORT_DIGITSASNUMBERS;

		private static readonly NaturalStringComparer comparer = new();

		public static IComparer<object?> GetForProcessor()
			=> comparer;

		/// <summary>
		/// Gets a key that is compared instead of the text, so Windows analyzes each text only once when sorting many items.
		/// </summary>
		public static unsafe byte[]? GetSortKey(string? text)
		{
			if (string.IsNullOrEmpty(text))
				return text is null ? null : [];

			Span<byte> buffer = stackalloc byte[1024];
			fixed (char* source = text)
			{
				var length = MapSortKey(source, text.Length, buffer);
				if (length > 0)
					return buffer[..length].ToArray();

				// The key of a long text doesn't fit in the buffer
				var key = new byte[MapSortKey(source, text.Length, [])];
				MapSortKey(source, text.Length, key);
				return key;
			}
		}

		public int Compare(object? x, object? y)
		{
			return (x, y) switch
			{
				(byte[] xKey, byte[] yKey) => xKey.AsSpan().SequenceCompareTo(yKey),
				(string xText, string yText) => CompareText(xText, yText),
				_ => (x is not null).CompareTo(y is not null),
			};
		}

		// The size of a sort key is in bytes, even though the parameter is a string
		private static unsafe int MapSortKey(char* source, int sourceLength, Span<byte> destination)
		{
			fixed (byte* key = destination)
				return PInvoke.LCMapStringEx(default(PCWSTR), PInvoke.LCMAP_SORTKEY | (uint)CompareFlags, source, sourceLength, (char*)key, destination.Length, null, null, default);
		}

		private static unsafe int CompareText(string x, string y)
		{
			fixed (char* xText = x, yText = y)
				return PInvoke.CompareStringEx(default(PCWSTR), CompareFlags, xText, x.Length, yText, y.Length, null, null, default) - COMPARESTRING_RESULT.CSTR_EQUAL;
		}
	}
}
