using Microsoft.Terminal.Control;
using Microsoft.Terminal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
using Windows.System;
using Windows.UI.Text;
using TerminalCursorStyle = Microsoft.Terminal.Core.CursorStyle;

namespace Files.App.Utils.Terminal
{
	internal sealed partial class TerminalControlSettings : IControlSettings
	{
		private readonly TerminalColors _colors;

		public TerminalControlSettings(TerminalTheme theme, TerminalOptions options, string commandline, string startingDirectory, Guid sessionId)
		{
			_colors = theme.Colors;
			AdjustIndistinguishableColors = AdjustTextMode.Automatic;
			CursorHeight = 25;
			CursorShape = options.CursorStyle switch
			{
				Files.App.Utils.Terminal.CursorStyle.Bar => TerminalCursorStyle.Bar,
				Files.App.Utils.Terminal.CursorStyle.Underline => TerminalCursorStyle.Underscore,
				_ => TerminalCursorStyle.Vintage
			};
			Opacity = 1;
			UseAcrylic = false;
			HistorySize = checked((int)options.ScrollBackLimit);
			InitialCols = 80;
			InitialRows = 30;
			WordDelimiters = options.WordSeparator;
			FontFace = options.FontFamily;
			FontSize = options.FontSize;
			FontWeight = new FontWeight { Weight = checked((ushort)options.FontWeight) };
			Padding = $"{options.Padding}, {options.Padding}, {options.Padding}, {options.Padding}";
			ScrollState = options.ScrollBarStyle switch
			{
				Files.App.Utils.Terminal.ScrollBarStyle.Hidden => ScrollbarState.Hidden,
				Files.App.Utils.Terminal.ScrollBarStyle.Visible => ScrollbarState.Always,
				_ => ScrollbarState.Visible
			};
			Commandline = commandline;
			StartingDirectory = startingDirectory;
			SessionId = sessionId;
		}

		public void GetColorTable(out Color[] table)
		{
			table =
			[
				ParseColor(_colors.Black),
				ParseColor(_colors.Red),
				ParseColor(_colors.Green),
				ParseColor(_colors.Yellow),
				ParseColor(_colors.Blue),
				ParseColor(_colors.Magenta),
				ParseColor(_colors.Cyan),
				ParseColor(_colors.White),
				ParseColor(_colors.BrightBlack),
				ParseColor(_colors.BrightRed),
				ParseColor(_colors.BrightGreen),
				ParseColor(_colors.BrightYellow),
				ParseColor(_colors.BrightBlue),
				ParseColor(_colors.BrightMagenta),
				ParseColor(_colors.BrightCyan),
				ParseColor(_colors.BrightWhite)
			];
		}

		public Color CursorColor => ParseColor(_colors.Cursor);
		public Color DefaultForeground => ParseColor(_colors.Foreground);
		public Color DefaultBackground => ParseColor(_colors.Background);
		public Color SelectionBackground => ParseColor(_colors.Selection);

		public AdjustTextMode AdjustIndistinguishableColors { get; set; }
		public uint CursorHeight { get; set; }
		public TerminalCursorStyle CursorShape { get; set; }
		public bool IntenseIsBold { get; set; }
		public bool IntenseIsBright { get; set; } = true;

		public string BackgroundImage { get; set; } = string.Empty;
		public HorizontalAlignment BackgroundImageHorizontalAlignment { get; set; } = HorizontalAlignment.Center;
		public float BackgroundImageOpacity { get; set; } = 1;
		public Stretch BackgroundImageStretchMode { get; set; } = Stretch.UniformToFill;
		public VerticalAlignment BackgroundImageVerticalAlignment { get; set; } = VerticalAlignment.Center;
		public float Opacity { get; set; } = 1;
		public string PixelShaderImagePath { get; set; } = string.Empty;
		public string PixelShaderPath { get; set; } = string.Empty;
		public bool RetroTerminalEffect { get; set; }
		public bool UseAcrylic { get; set; }

		public bool AllowKittyKeyboardMode { get; set; } = true;
		public bool AllowVtChecksumReport { get; set; }
		public bool AllowVtClipboardWrite { get; set; } = true;
		public bool AltGrAliasing { get; set; } = true;
		public string AnswerbackMessage { get; set; } = string.Empty;
		public bool AutoMarkPrompts { get; set; }
		public bool DetectURLs { get; set; } = true;
		public bool ForceVTInput { get; set; }
		public int HistorySize { get; set; }
		public int InitialCols { get; set; }
		public int InitialRows { get; set; }
		public bool RainbowSuggestions { get; set; } = true;
		public bool SnapOnInput { get; set; } = true;
		public Color? StartingTabColor { get; set; }
		public string StartingTitle { get; set; } = string.Empty;
		public bool SuppressApplicationTitle { get; set; }
		public Color? TabColor { get; set; }
		public bool TrimBlockSelection { get; set; } = true;
		public string WordDelimiters { get; set; } = string.Empty;

		public AmbiguousWidth AmbiguousWidth { get; set; } = AmbiguousWidth.Narrow;
		public TextAntialiasingMode AntialiasingMode { get; set; } = TextAntialiasingMode.Grayscale;
		public string CellHeight { get; set; } = string.Empty;
		public string CellWidth { get; set; } = string.Empty;
		public string Commandline { get; set; } = string.Empty;
		public CopyFormat CopyFormatting { get; set; } = CopyFormat.None;
		public bool CopyOnSelect { get; set; }
		public DefaultInputScope DefaultInputScope { get; set; } = DefaultInputScope.Default;
		public bool DisablePartialInvalidation { get; set; }
		public string DragDropDelimiter { get; set; } = " ";
		public bool EnableBuiltinGlyphs { get; set; } = true;
		public bool EnableColorGlyphs { get; set; } = true;
		public bool EnableUnfocusedAcrylic { get; set; }
		public bool FocusFollowMouse { get; set; }
		public IDictionary<string, float> FontAxes { get; set; } = new Dictionary<string, float>();
		public string FontFace { get; set; } = "Consolas";
		public IDictionary<string, float> FontFeatures { get; set; } = new Dictionary<string, float>();
		public float FontSize { get; set; } = 13;
		public FontWeight FontWeight { get; set; } = new FontWeight { Weight = 400 };
		public GraphicsAPI GraphicsAPI { get; set; } = GraphicsAPI.Automatic;
		public string Padding { get; set; } = "12, 12, 12, 12";
		public PathTranslationStyle PathTranslationStyle { get; set; } = PathTranslationStyle.None;
		public bool RepositionCursorWithMouse { get; set; }
		public bool RightClickContextMenu { get; set; }
		public ScrollbarState ScrollState { get; set; } = ScrollbarState.Hidden;
		public bool ScrollToChangeOpacity { get; set; } = true;
		public bool ScrollToZoom { get; set; } = true;
		public Guid SessionId { get; set; } = Guid.NewGuid();
		public bool ShowMarks { get; set; }
		public bool SoftwareRendering { get; set; }
		public string StartingDirectory { get; set; } = string.Empty;
		public TextMeasurement TextMeasurement { get; set; } = TextMeasurement.Graphemes;
		public bool UseBackgroundImageForWindow { get; set; }

		private static Color ParseColor(string value)
		{
			if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
			{
				var components = value[5..^1].Split(',');
				if (components.Length != 4)
					throw new FormatException($"Invalid terminal color: {value}");

				return new Color(
					byte.Parse(components[0].Trim(), CultureInfo.InvariantCulture),
					byte.Parse(components[1].Trim(), CultureInfo.InvariantCulture),
					byte.Parse(components[2].Trim(), CultureInfo.InvariantCulture),
					(byte)Math.Round(float.Parse(components[3].Trim(), CultureInfo.InvariantCulture) * byte.MaxValue));
			}

			if (value.StartsWith('#'))
			{
				var hex = value.AsSpan(1);
				if (hex.Length == 6)
				{
					return new Color(
						byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.Parse(hex.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.Parse(hex.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.MaxValue);
				}

				if (hex.Length == 8)
				{
					return new Color(
						byte.Parse(hex.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.Parse(hex.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.Parse(hex.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
						byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
				}
			}

			throw new FormatException($"Invalid terminal color: {value}");
		}
	}

	internal sealed partial class TerminalKeyBindings(TermControl terminalControl) : IKeyBindings
	{
		private const int VirtualKeyC = 67;
		private const int VirtualKeyV = 86;

		private TermControl? _terminalControl = terminalControl;

		public void Detach() => _terminalControl = null;

		public bool TryKeyChord(KeyChord keyChord)
		{
			var terminalControl = _terminalControl;
			if (terminalControl is null)
				return false;

			return keyChord.Vkey switch
			{
				VirtualKeyC => HandleCopy(terminalControl, keyChord.Modifiers),
				VirtualKeyV => HandlePaste(terminalControl, keyChord.Modifiers),
				_ => false
			};
		}

		public bool IsKeyChordExplicitlyUnbound(KeyChord keyChord) => false;

		private static bool HandleCopy(TermControl terminalControl, VirtualKeyModifiers modifiers)
		{
			var control = VirtualKeyModifiers.Control;
			var controlShift = control | VirtualKeyModifiers.Shift;
			var dismissSelection = modifiers switch
			{
				var value when value == control => true,
				var value when value == controlShift => false,
				_ => (bool?)null
			};

			if (dismissSelection is null || string.IsNullOrEmpty(terminalControl.SelectedText(trimTrailingWhitespace: false)))
				return false;

			terminalControl.CopySelectionToClipboard(
				dismissSelection.Value,
				singleLine: false,
				withControlSequences: false,
				formats: CopyFormat.None);

			return true;
		}

		private static bool HandlePaste(TermControl terminalControl, VirtualKeyModifiers modifiers)
		{
			if (modifiers == VirtualKeyModifiers.Control ||
				modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift))
			{
				terminalControl.PasteTextFromClipboard();
				return true;
			}

			return false;
		}
	}
}
