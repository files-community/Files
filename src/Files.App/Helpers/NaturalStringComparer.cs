// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Globalization;

namespace Files.App.Helpers
{
	// Credit: https://github.com/GihanSoft/NaturalStringComparer
	public sealed class NaturalStringComparer
	{
		public static IComparer<object?> GetForProcessor()
		{
			return new NaturalComparer(StringComparison.CurrentCultureIgnoreCase);
		}

		/// <summary>
		/// Provides functionality to compare and sort strings in a natural (human-readable) order.
		/// </summary>
		/// <remarks>
		/// This class implements string comparison that respects the natural numeric order in strings,
		/// such as "file10" being ordered after "file2".
		/// It is designed to handle cases where alphanumeric sorting is required.
		/// </remarks>
		private sealed class NaturalComparer : IComparer<object?>, IComparer<string?>, IComparer<ReadOnlyMemory<char>>
		{
			private readonly StringComparison stringComparison;

			public NaturalComparer(StringComparison stringComparison = StringComparison.Ordinal)
			{
				this.stringComparison = stringComparison;
			}

			public int Compare(object? x, object? y)
			{
				if (x == y) return 0;
				if (x == null) return -1;
				if (y == null) return 1;

				return x switch
				{
					string x1 when y is string y1 => Compare(x1.AsSpan(), y1.AsSpan(), stringComparison),
					IComparable comparable => comparable.CompareTo(y),
					_ => StringComparer.FromComparison(stringComparison).Compare(x, y)
				};
			}

			public int Compare(string? x, string? y)
			{
				if (ReferenceEquals(x, y)) return 0;
				if (x is null) return -1;
				if (y is null) return 1;

				return Compare(x.AsSpan(), y.AsSpan(), stringComparison);
			}

			public int Compare(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
			{
				return Compare(x, y, stringComparison);
			}

			public int Compare(ReadOnlyMemory<char> x, ReadOnlyMemory<char> y)
			{
				return Compare(x.Span, y.Span, stringComparison);
			}

			public static int Compare(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison stringComparison)
			{
				// The whole name is compared, so "ch.1.5" comes before "ch.10" and "v1.9.1" before "v1.10"
				var compareInfo = CultureInfo.CurrentCulture.CompareInfo;
				var xIndex = 0;
				var yIndex = 0;

				while (true)
				{
					// Hyphens and apostrophes are ignored at first, so "1.txt" comes before "1-1.txt" and "coop" before "co-op"
					while (xIndex < x.Length && IsIgnorable(x[xIndex]))
						xIndex++;
					while (yIndex < y.Length && IsIgnorable(y[yIndex]))
						yIndex++;

					if (xIndex >= x.Length || yIndex >= y.Length)
						break;

					var xChar = x[xIndex];
					var yChar = y[yIndex];

					if (char.IsDigit(xChar) && char.IsDigit(yChar))
					{
						GetNumber(x.Slice(xIndex), out var xNumber);
						GetNumber(y.Slice(yIndex), out var yNumber);

						var compareResult = CompareNumValues(xNumber, yNumber);
						if (compareResult != 0) return compareResult;

						xIndex += xNumber.Length;
						yIndex += yNumber.Length;
						continue;
					}

					// Identical characters always compare equal, skip the expensive culture-aware comparison
					if (xChar != yChar)
					{
						var charCompareResult = CompareChars(x.Slice(xIndex, 1), y.Slice(yIndex, 1), compareInfo);
						if (charCompareResult != 0) return charCompareResult;
					}

					xIndex++;
					yIndex++;
				}

				// The name that ends first comes first, e.g. "ch" before "ch.1"
				var remainingCompare = (x.Length - xIndex).CompareTo(y.Length - yIndex);
				if (remainingCompare != 0) return remainingCompare;

				// Names that only differ by ignored characters, e.g. "ab" before "a-b"
				var lengthCompare = x.Length.CompareTo(y.Length);
				if (lengthCompare != 0) return lengthCompare;

				// Names that only differ by accents, e.g. "ecole" before "École"
				return compareInfo.Compare(x, y, CompareOptions.IgnoreCase);
			}

			private static int CompareChars(ReadOnlySpan<char> x, ReadOnlySpan<char> y, CompareInfo compareInfo)
			{
				// Symbols come first, then digits, then letters, then emoji
				var xKind = GetCharKind(x[0]);
				var yKind = GetCharKind(y[0]);
				if (xKind != yKind) return xKind.CompareTo(yKind);

				// Emoji are made of two chars that have no meaning for the culture on their own
				if (xKind == CharKind.Emoji)
					return x[0].CompareTo(y[0]);

				if (xKind == CharKind.Symbol)
				{
					var symbolCompare = GetSymbolRank(x[0]).CompareTo(GetSymbolRank(y[0]));
					if (symbolCompare != 0) return symbolCompare;
				}

				// Some cultures order CJK before Latin, unlike File Explorer
				if (IsCjk(x[0]) != IsCjk(y[0]))
					return IsCjk(x[0]) ? 1 : -1;

				// Accents and case only decide between names that are otherwise equal
				return compareInfo.Compare(x, y, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
			}

			// Symbols are ordered like in Windows: punctuation, currency signs, math signs, then the others
			private const string PunctuationOrder = " !\"#$%&()*,./:;?@[\\]^_`{|}~";
			private const string MathOrder = "+<=>";

			private static int GetSymbolRank(char c)
			{
				var index = PunctuationOrder.IndexOf(c);
				if (index >= 0) return index;

				if (char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol)
					return PunctuationOrder.Length;

				index = MathOrder.IndexOf(c);
				if (index >= 0) return PunctuationOrder.Length + 1 + index;

				// Other math signs such as "±" come right after them
				return PunctuationOrder.Length + 1 + MathOrder.Length + (char.GetUnicodeCategory(c) == UnicodeCategory.MathSymbol ? 0 : 1);
			}

			private enum CharKind { Symbol, Digit, Letter, Emoji }

			private static CharKind GetCharKind(char c)
				=> char.IsDigit(c) ? CharKind.Digit : char.IsLetter(c) ? CharKind.Letter : char.IsSurrogate(c) ? CharKind.Emoji : CharKind.Symbol;

			private static bool IsIgnorable(char c)
				=> c is '-' or '\'';

			private static bool IsCjk(char c)
				=> c is (>= '\u3040' and <= '\u312F') or (>= '\u3400' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7A3');

			private static ReadOnlySpan<char> GetNumber(ReadOnlySpan<char> span, out ReadOnlySpan<char> number)
			{
				var i = 0;
				while (i < span.Length && char.IsDigit(span[i]))
				{
					i++;
				}

				number = span.Slice(0, i);
				return span.Slice(i);
			}

			private static int CompareNumValues(ReadOnlySpan<char> numValue1, ReadOnlySpan<char> numValue2)
			{
				var num1AsSpan = numValue1.TrimStart('0');
				var num2AsSpan = numValue2.TrimStart('0');

				if (num1AsSpan.Length < num2AsSpan.Length) return -1;

				if (num1AsSpan.Length > num2AsSpan.Length) return 1;

				var compareResult = num1AsSpan.CompareTo(num2AsSpan, StringComparison.Ordinal);

				if (compareResult != 0) return Math.Sign(compareResult);

				if (numValue2.Length == numValue1.Length) return compareResult;

				return numValue2.Length < numValue1.Length ? -1 : 1; // "033" < "33" == true
			}
		}
	}
}
