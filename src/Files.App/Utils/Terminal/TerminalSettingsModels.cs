using System.Diagnostics.CodeAnalysis;

namespace Files.App.Utils.Terminal
{
	public class TerminalTheme
	{
		public TerminalTheme()
		{
		}

		public TerminalTheme(TerminalTheme other)
		{
			Id = other.Id;
			Name = other.Name;
			Author = other.Author;
			Colors = new TerminalColors(other.Colors);
		}

		public Guid Id { get; set; }
		public required string Name { get; set; }
		public required string Author { get; set; }
		public required TerminalColors Colors { get; set; }

		public override bool Equals(object? obj)
		{
			if (obj is TerminalTheme other)
			{
				return Equals(other.Name, Name)
					&& Equals(other.Author, Author)
					&& Equals(other.Colors, Colors);
			}

			return false;
		}

		public override int GetHashCode() => HashCode.Combine(Name, Author, Colors);
	}

	public class TerminalColors
	{
		public required string Foreground { get; set; }
		public required string Background { get; set; }
		public required string Cursor { get; set; }
		public required string Selection { get; set; }
		public required string Black { get; set; }
		public required string Red { get; set; }
		public required string Green { get; set; }
		public required string Yellow { get; set; }
		public required string Blue { get; set; }
		public required string Magenta { get; set; }
		public required string Cyan { get; set; }
		public required string White { get; set; }
		public required string BrightBlack { get; set; }
		public required string BrightRed { get; set; }
		public required string BrightGreen { get; set; }
		public required string BrightYellow { get; set; }
		public required string BrightBlue { get; set; }
		public required string BrightMagenta { get; set; }
		public required string BrightCyan { get; set; }
		public required string BrightWhite { get; set; }

		public TerminalColors()
		{
		}

		[SetsRequiredMembers]
		public TerminalColors(TerminalColors other)
		{
			Foreground = other.Foreground;
			Background = other.Background;
			Cursor = other.Cursor;
			Selection = other.Selection;
			Black = other.Black;
			Red = other.Red;
			Green = other.Green;
			Yellow = other.Yellow;
			Blue = other.Blue;
			Magenta = other.Magenta;
			Cyan = other.Cyan;
			White = other.White;
			BrightBlack = other.BrightBlack;
			BrightRed = other.BrightRed;
			BrightGreen = other.BrightGreen;
			BrightYellow = other.BrightYellow;
			BrightBlue = other.BrightBlue;
			BrightMagenta = other.BrightMagenta;
			BrightCyan = other.BrightCyan;
			BrightWhite = other.BrightWhite;
		}

		public override bool Equals(object? obj)
		{
			if (obj is TerminalColors other)
			{
				return other.Foreground.Equals(Foreground)
					&& other.Background.Equals(Background)
					&& other.Cursor.Equals(Cursor)
					&& other.Selection.Equals(Selection)
					&& other.Black.Equals(Black)
					&& other.Red.Equals(Red)
					&& other.Green.Equals(Green)
					&& other.Yellow.Equals(Yellow)
					&& other.Blue.Equals(Blue)
					&& other.Magenta.Equals(Magenta)
					&& other.Cyan.Equals(Cyan)
					&& other.White.Equals(White)
					&& other.BrightBlack.Equals(BrightBlack)
					&& other.BrightRed.Equals(BrightRed)
					&& other.BrightGreen.Equals(BrightGreen)
					&& other.BrightYellow.Equals(BrightYellow)
					&& other.BrightBlue.Equals(BrightBlue)
					&& other.BrightMagenta.Equals(BrightMagenta)
					&& other.BrightCyan.Equals(BrightCyan)
					&& other.BrightWhite.Equals(BrightWhite);
			}

			return false;
		}

		public override int GetHashCode() =>
			HashCode.Combine(
				HashCode.Combine(Foreground, Background, Cursor, Selection),
				HashCode.Combine(Black, Red, Green, Yellow, Blue, Magenta, Cyan, White),
				HashCode.Combine(BrightBlack, BrightRed, BrightGreen, BrightYellow, BrightBlue, BrightMagenta, BrightCyan, BrightWhite));
	}

	public class ShellProfile
	{
		public Guid Id { get; set; }
		public required string Name { get; set; }
		public required string Arguments { get; set; }
		public required string Location { get; set; }
		public Dictionary<string, string> EnvironmentVariables { get; set; } = new();
		public Guid TerminalThemeId { get; set; }
	}

	public class TerminalOptions
	{
		public required string FontFamily { get; set; }
		public int FontSize { get; set; }
		public int FontWeight { get; set; }
		public CursorStyle CursorStyle { get; set; }
		public ScrollBarStyle ScrollBarStyle { get; set; }
		public int Padding { get; set; }
		public uint ScrollBackLimit { get; set; }
		public required string WordSeparator { get; set; }
	}

	public enum CursorStyle
	{
		Block,
		Underline,
		Bar
	}

	public enum ScrollBarStyle
	{
		Hidden,
		AutoHiding,
		Visible
	}
}
