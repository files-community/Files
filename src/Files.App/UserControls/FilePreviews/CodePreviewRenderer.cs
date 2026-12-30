// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using ColorCode;
using ColorCode.Parsing;
using ColorCode.Styling;
using ColorCode.WinUI.Common;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System.Text;
using Windows.UI.Text;

namespace Files.App.UserControls.FilePreviews
{
	/// <summary>
	/// Renders highlighted code the same way as ColorCode's RichTextBlockFormatter, but with one run per stretch of same-styled text
	/// and one brush per colour, instead of a span, a run and a brush for every token, which made the preview pane freeze on large files.
	/// </summary>
	internal static class CodePreviewRenderer
	{
		public static void Render(InlineCollection inlines, string sourceCode, ILanguage language, ILanguageParser parser, ElementTheme theme)
		{
			var styles = theme == ElementTheme.Dark ? StyleDictionary.DefaultDark : StyleDictionary.DefaultLight;
			var brushes = new Dictionary<string, SolidColorBrush>();
			var text = new StringBuilder();
			(string? Foreground, bool Italic, bool Bold)? currentStyle = null;

			parser.Parse(sourceCode, language, (parsedSourceCode, scopes) =>
			{
				var insertions = new List<(int Index, Scope? Scope)>();
				foreach (var scope in scopes)
					AddInsertions(scope, insertions);

				var offset = 0;
				Scope? previousScope = null;

				// OrderBy is a stable sort, as ColorCode's own
				foreach (var insertion in insertions.OrderBy(x => x.Index))
				{
					Append(parsedSourceCode[offset..insertion.Index], previousScope);
					offset = insertion.Index;
					previousScope = insertion.Scope;
				}

				var remaining = parsedSourceCode[offset..];
				if (remaining != "\r")
					Append(remaining, null);
			});

			Flush();

			void Append(string segment, Scope? scope)
			{
				if (segment.Length == 0)
					return;

				var style = GetStyle(scope);
				if (style != currentStyle)
				{
					Flush();
					currentStyle = style;
				}

				text.Append(segment);
			}

			(string? Foreground, bool Italic, bool Bold) GetStyle(Scope? scope)
			{
				if (scope is null || !styles.Contains(scope.Name))
					return (null, false, false);

				var style = styles[scope.Name];
				return (string.IsNullOrWhiteSpace(style.Foreground) ? null : style.Foreground, style.Italic, style.Bold);
			}

			void Flush()
			{
				if (currentStyle is not { } style || text.Length == 0)
					return;

				var run = new Run { Text = text.ToString() };
				if (style.Foreground is not null)
					run.Foreground = GetBrush(style.Foreground);
				if (style.Italic)
					run.FontStyle = FontStyle.Italic;
				if (style.Bold)
					run.FontWeight = FontWeights.Bold;

				inlines.Add(run);
				text.Clear();
			}

			SolidColorBrush GetBrush(string hex)
			{
				if (!brushes.TryGetValue(hex, out var brush))
				{
					// ColorCode's own conversion, which also accepts its malformed values such as "#FF#E6E6E6"
					brush = hex.GetSolidColorBrush();
					brushes[hex] = brush;
				}

				return brush;
			}
		}

		private static void AddInsertions(Scope scope, List<(int Index, Scope? Scope)> insertions)
		{
			insertions.Add((scope.Index, scope));

			foreach (var child in scope.Children)
				AddInsertions(child, insertions);

			insertions.Add((scope.Index + scope.Length, null));
		}
	}
}
