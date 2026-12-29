// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO.Enumeration;
using System.Linq;
using System.Text;

namespace Files.Shared.Helpers
{
	/// <summary>
	/// Compares names with a search. The case and the accents are ignored, and the words can be in any order.
	/// </summary>
	public sealed class FileNameMatcher
	{
		private static readonly char[] separators = [' ', '*', '?', '<', '>', '"', '\\'];

		private readonly string expression;
		private readonly string[] words;
		private readonly string[] wordStarts;
		private readonly byte[] literalBytes;
		private readonly bool isWordStartOnly;

		/// <summary>
		/// The longest part of the search without wildcards, which every matching name contains once folded. Empty if there is none.
		/// </summary>
		public string Literal { get; }

		/// <summary>
		/// True if every name that contains <see cref="Literal"/> matches.
		/// </summary>
		public bool IsLiteralOnly { get; }

		/// <param name="query">The text typed by the user.</param>
		/// <param name="pattern">The same text with wildcards, as used to search on the disk.</param>
		/// <param name="matchWordStarts">True to only find the text at the start of a word, like the Windows index: "a" finds "my arm" but not "map".</param>
		public FileNameMatcher(string query, string pattern, bool matchWordStarts)
		{
			query = Fold(query);
			expression = FileSystemName.TranslateWin32Expression(Fold(pattern));
			words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);

			// Other characters can be before the extension: "photo.png" finds "photo 2.png"
			var extensionIndex = query.LastIndexOf('.');
			string[] parts = extensionIndex < 0 ? [query] : [query[..extensionIndex], query[extensionIndex..]];
			Literal = parts.SelectMany(x => x.Split(separators)).Select(x => x.TrimEnd('.')).MaxBy(x => x.Length) ?? string.Empty;
			literalBytes = Encoding.UTF8.GetBytes(Literal);

			// Some languages, like Japanese, don't separate the words
			wordStarts = matchWordStarts ? [.. words
				.Select(x => x.LastIndexOf('.') is > 0 and var index ? x[..index] : x)
				.Where(x => char.IsLetterOrDigit(x[0]) && x[0] < '\u0E00' && x.IndexOfAny(separators) < 0)] : [];
			IsLiteralOnly = Literal == query && wordStarts.Length == 0;
			isWordStartOnly = Literal == query && wordStarts is [var word] && word == query;
		}

		public bool IsMatch(string name)
		{
			if (!Ascii.IsValid(name))
				name = Fold(name);

			return (FileSystemName.MatchesWin32Expression(expression, name) ||
				(words.Length > 1 && words.All(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)))) &&
				wordStarts.All(x => ContainsAtWordStart(name, x));
		}

		/// <summary>
		/// Does the same as the other method, without creating a string when it isn't needed.
		/// </summary>
		/// <param name="name">The folded name, in UTF-8.</param>
		/// <param name="literalIndex">The first position of <see cref="Literal"/> in the name.</param>
		public bool IsMatch(ReadOnlySpan<byte> name, int literalIndex)
		{
			if (IsLiteralOnly)
				return true;

			if (!isWordStartOnly)
				return IsMatch(Encoding.UTF8.GetString(name));

			while (literalIndex > 0)
			{
				Rune.DecodeLastFromUtf8(name[..literalIndex], out var previous, out _);
				if (!previous.IsBmp || !char.IsLetterOrDigit((char)previous.Value))
					return true;

				var nextIndex = name[(literalIndex + 1)..].IndexOf(literalBytes);
				if (nextIndex < 0)
					return false;

				literalIndex += nextIndex + 1;
			}

			return true;
		}

		private static bool ContainsAtWordStart(string name, string word)
		{
			for (var index = 0; (index = name.IndexOf(word, index, StringComparison.OrdinalIgnoreCase)) >= 0; index++)
			{
				if (index == 0 || !char.IsLetterOrDigit(name[index - 1]))
					return true;
			}

			return false;
		}

		/// <summary>
		/// Gets a text in lowercase and without accents.
		/// </summary>
		public static string Fold(string text)
		{
			if (Ascii.IsValid(text))
				return text.ToLowerInvariant();

			try
			{
				var characters = text.Normalize(NormalizationForm.FormD).Where(x => x is < '\u0300' or > '\u036F');
				text = string.Concat(characters).Normalize();
			}
			catch (ArgumentException)
			{
				// NTFS allows names that aren't valid Unicode
			}

			return text.ToLowerInvariant().Replace("œ", "oe").Replace("æ", "ae").Replace("ß", "ss");
		}
	}
}
