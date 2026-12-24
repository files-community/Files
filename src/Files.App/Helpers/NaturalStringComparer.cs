// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Helpers
{
	// Credit: https://github.com/GihanSoft/NaturalStringComparer
	public sealed class NaturalStringComparer
	{
		public static IComparer<object?> GetForProcessor()
		{
			return new NaturalComparer(StringComparison.CurrentCultureIgnoreCase);
		}

		// Below this many names, building the character table costs more than the comparisons it saves
		private const int MinNamesForCharacterRanks = 1000;

		// Ranks fit in a byte, with 0 left for characters without one
		private const int MaxDistinctCharactersForRanks = byte.MaxValue;

		/// <summary>
		/// Gets the same comparer as <see cref="GetForProcessor()"/>, prepared for sorting the specified names.
		/// </summary>
		/// <remarks>
		/// For large sorts, ranks every character used by the names once, so comparing names doesn't call the culture
		/// comparison for each differing character. Results are identical: the ranks are only used when they agree with
		/// the culture comparison for every pair of these characters. The ranks use the current culture, so sort on the
		/// thread that gets the comparer.
		/// </remarks>
		public static IComparer<object?> GetForProcessor(int count, IEnumerable<string?> names)
			=> GetNameComparer(count, names);

		// The concrete type lets callers compare names without an interface call
		internal static NaturalComparer GetNameComparer(int count, IEnumerable<string?> names)
		{
			const StringComparison stringComparison = StringComparison.CurrentCultureIgnoreCase;

			return new NaturalComparer(stringComparison, count >= MinNamesForCharacterRanks ? GetCharacterRanks(count, names, stringComparison) : null);
		}

		private static byte[]? GetCharacterRanks(int count, IEnumerable<string?> names, StringComparison stringComparison)
		{
			// 64 KB keeps the table off the large object heap; it first marks the characters in use
			var ranks = new byte[char.MaxValue + 1];
			var characters = new List<char>();
			foreach (var name in names)
			{
				if (name is null)
					continue;

				foreach (var c in name)
				{
					if (ranks[c] != 0)
						continue;

					ranks[c] = 1;
					characters.Add(c);

					// The pairwise check below must cost less than the comparisons it saves
					if (characters.Count > MaxDistinctCharactersForRanks || (long)characters.Count * (characters.Count - 1) / 2 > count)
						return null;
				}
			}

			var texts = characters.Select(c => c.ToString()).ToArray();
			var order = Enumerable.Range(0, texts.Length).ToArray();
			try
			{
				Array.Sort(order, (a, b) => string.Compare(texts[a], texts[b], stringComparison));
			}
			catch (InvalidOperationException)
			{
				// An inconsistent culture order can't be ranked
				return null;
			}

			// Characters the culture treats as equal share a rank
			byte rank = 0;
			for (var i = 0; i < order.Length; i++)
			{
				if (i == 0 || string.Compare(texts[order[i - 1]], texts[order[i]], stringComparison) != 0)
					rank++;

				ranks[characters[order[i]]] = rank;
			}

			// Only use the ranks if they give the culture comparison's result for every pair
			for (var i = 0; i < texts.Length; i++)
			{
				for (var j = i + 1; j < texts.Length; j++)
				{
					if (Math.Sign(string.Compare(texts[i], texts[j], stringComparison)) != Math.Sign(ranks[characters[i]] - ranks[characters[j]]))
						return null;
				}
			}

			return ranks;
		}
		/// <summary>
		/// Provides functionality to compare and sort strings in a natural (human-readable) order.
		/// </summary>
		/// <remarks>
		/// This class implements string comparison that respects the natural numeric order in strings,
		/// such as "file10" being ordered after "file2".
		/// It is designed to handle cases where alphanumeric sorting is required.
		/// </remarks>
		internal sealed class NaturalComparer : IComparer<object?>, IComparer<string?>, IComparer<ReadOnlyMemory<char>>
		{
			private readonly StringComparison stringComparison;

			// Culture order of every character in the names being sorted, or null to ask the culture each time
			private readonly byte[]? characterRanks;

			public NaturalComparer(StringComparison stringComparison = StringComparison.Ordinal, byte[]? characterRanks = null)
			{
				this.stringComparison = stringComparison;
				this.characterRanks = characterRanks;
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

			public int Compare(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison stringComparison)
			{
				// Handle file extensions specially
				int xExtPos = GetExtensionPosition(x);
				int yExtPos = GetExtensionPosition(y);

				// If both have extensions, compare the names first
				if (xExtPos >= 0 && yExtPos >= 0)
				{
					var xName = x.Slice(0, xExtPos);
					var yName = y.Slice(0, yExtPos);

					int nameCompare = CompareWithoutExtension(xName, yName, stringComparison);
					if (nameCompare != 0)
						return nameCompare;

					// If names match, compare extensions
					return x.Slice(xExtPos).CompareTo(y.Slice(yExtPos), stringComparison);
				}

				// Original comparison logic for non-extension cases
				return CompareWithoutExtension(x, y, stringComparison);
			}

			private int CompareWithoutExtension(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison stringComparison)
			{
				var length = Math.Min(x.Length, y.Length);

				for (var i = 0; i < length; i++)
				{
					while (i < x.Length && i < y.Length && IsIgnorableSeparator(x, i) && IsIgnorableSeparator(y, i))
						i++;

					if (i >= x.Length || i >= y.Length) break;

					if (char.IsDigit(x[i]) && char.IsDigit(y[i]))
					{
						var xOut = GetNumber(x.Slice(i), out var xNumAsSpan);
						var yOut = GetNumber(y.Slice(i), out var yNumAsSpan);

						var compareResult = CompareNumValues(xNumAsSpan, yNumAsSpan);

						if (compareResult != 0) return compareResult;

						i = -1;
						length = Math.Min(xOut.Length, yOut.Length);

						x = xOut;
						y = yOut;
						continue;
					}

					// Identical characters always compare equal, skip the expensive culture-aware comparison
					if (x[i] == y[i])
						continue;

					// Some cultures order CJK before Latin, unlike File Explorer
					if (IsCjk(x[i]) != IsCjk(y[i]))
						return IsCjk(x[i]) ? 1 : -1;

					var charCompareResult = characterRanks is { } ranks && ranks[x[i]] != 0 && ranks[y[i]] != 0
						? ranks[x[i]] - ranks[y[i]]
						: x.Slice(i, 1).CompareTo(y.Slice(i, 1), stringComparison);
					if (charCompareResult != 0) return charCompareResult;
				}

				return x.Length.CompareTo(y.Length);
			}

			private static bool IsCjk(char c)
				=> c is (>= '\u3040' and <= '\u312F') or (>= '\u3400' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7A3');

			private static int GetExtensionPosition(ReadOnlySpan<char> text)
			{
				// Find the last period that's not at the beginning
				for (int i = text.Length - 1; i > 0; i--)
				{
					if (text[i] == '.')
						return i;
				}
				return -1;
			}

			private static bool IsIgnorableSeparator(ReadOnlySpan<char> span, int index)
			{
				if (span[index] != '-' && span[index] != '_') return false;

				// Check bounds before accessing span[index + 1] or span[index - 1]
				if (index == 0) return span.Length > 1 && char.IsLetterOrDigit(span[index + 1]);
				if (index == span.Length - 1) return span.Length > 1 && char.IsLetterOrDigit(span[index - 1]);

				return char.IsLetterOrDigit(span[index - 1]) && char.IsLetterOrDigit(span[index + 1]);
			}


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
