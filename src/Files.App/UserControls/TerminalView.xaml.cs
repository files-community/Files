using CommunityToolkit.WinUI;
using Files.App.Utils.Terminal;
using Microsoft.Extensions.Logging;
using Microsoft.Terminal.Control;
using Microsoft.Terminal.TerminalConnection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Files.App.UserControls
{
	public sealed partial class TerminalView : UserControl, IDisposable
	{
		public TerminalModel? Session
		{
			get => (TerminalModel?)GetValue(SessionProperty);
			set => SetValue(SessionProperty, value);
		}

		public static readonly DependencyProperty SessionProperty =
			DependencyProperty.Register(nameof(Session), typeof(TerminalModel), typeof(TerminalView), new PropertyMetadata(null));

		private static readonly Regex TerminalDirectoryPattern = new(
			@"[a-zA-Z]:\\(((?![<>:""\r/\\|?*]).)+((?<![ .])\\)?)*",
			RegexOptions.Compiled);

		private readonly IContentPageContext _context = Ioc.Default.GetRequiredService<IContentPageContext>();
		private readonly MainPageViewModel _mainPageModel = Ioc.Default.GetRequiredService<MainPageViewModel>();

		private ShellProfile? _profile;
		private string? _id;
		private ConptyConnection? _connection;
		private TermControl? _terminalControl;
		private TerminalControlSettings? _settings;
		private TerminalKeyBindings? _keyBindings;
		private bool _isDisposed;

		public TerminalView()
		{
			InitializeComponent();
		}

		private void TerminalView_Loaded(object sender, RoutedEventArgs e)
		{
			if (_isDisposed || _terminalControl is not null)
				return;

			if (Session is not { } session)
			{
				App.Logger.LogError("Cannot initialize a terminal view without a session.");
				return;
			}

			_profile = session.Profile;
			_id = session.Id;
			session.Closing += TerminalSession_Closing;
			InitializeTerminal(_profile);
		}

		private void TerminalSession_Closing(object? sender, EventArgs e) => Dispose();

		private void InitializeTerminal(ShellProfile profile)
		{
			var theme = TerminalDefaults.GetPreInstalledThemes().FirstOrDefault(item => item.Id == profile.TerminalThemeId)
				?? throw new InvalidOperationException($"Terminal theme '{profile.TerminalThemeId}' was not found.");
			var options = TerminalDefaults.GetDefaultTerminalOptions();
			var workingDirectory = _context.Folder?.ItemPath
				?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			var commandline = string.IsNullOrWhiteSpace(profile.Location)
				? profile.Arguments
				: $"\"{profile.Location}\" {profile.Arguments}";
			var sessionId = Guid.NewGuid();
			var windowHandle = (ulong)MainWindow.Instance.WindowHandle;

			_settings = new TerminalControlSettings(theme, options, commandline, workingDirectory, sessionId);
			_connection = new ConptyConnection();
			var connectionSettings = ConptyConnection.CreateSettings(
				cmdline: commandline,
				startingDirectory: workingDirectory,
				startingTitle: profile.Name,
				reloadEnvironmentVariables: false,
				initialEnvironment: string.Empty,
				environmentOverrides: profile.EnvironmentVariables,
				rows: 30,
				columns: 80,
				guid: sessionId,
				profileGuid: profile.Id);
			_connection.Initialize(connectionSettings);
			_connection.ReparentWindow(windowHandle);

			_terminalControl = new TermControl(_settings, _settings, _connection)
			{
				OwningHwnd = windowHandle
			};
			_keyBindings = new TerminalKeyBindings(_terminalControl);
			_terminalControl.KeyBindings(_keyBindings);
			_terminalControl.WriteToClipboard += TerminalControl_WriteToClipboard;
			_terminalControl.PasteFromClipboard += TerminalControl_PasteFromClipboard;
			_terminalControl.CloseTerminalRequested += TerminalControl_CloseTerminalRequested;
			_terminalControl.OpenHyperlink += TerminalControl_OpenHyperlink;

			RootGrid.Background = new SolidColorBrush(ColorHelpers.FromHex(theme.Colors.Background));
			TerminalHost.Children.Add(_terminalControl);
			_terminalControl.Focus(FocusState.Programmatic);
		}

		private void TerminalControl_WriteToClipboard(object sender, WriteToClipboardEventArgs args)
		{
			var data = new DataPackage();
			if (args.Plain is not null)
				data.SetText(args.Plain);
			if (args.Html is not null)
				data.SetHtmlFormat(Encoding.UTF8.GetString(args.Html));
			if (args.Rtf is not null)
				data.SetRtf(Encoding.UTF8.GetString(args.Rtf));

			Clipboard.SetContent(data);
			Clipboard.Flush();
		}

		private async void TerminalControl_PasteFromClipboard(object sender, PasteFromClipboardEventArgs args)
		{
			try
			{
				var content = Clipboard.GetContent();
				if (content.Contains(StandardDataFormats.Text))
				{
					var text = await content.GetTextAsync();
					if (!string.IsNullOrEmpty(text))
						args.HandleClipboardData(text);
				}
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to paste text into the terminal.");
			}
		}

		private void TerminalControl_CloseTerminalRequested(object sender, object args)
		{
			var id = _id;
			if (_isDisposed || id is null)
				return;

			if (!DispatcherQueue.TryEnqueue(() => _mainPageModel.TerminalCloseCommand.Execute(id)))
				App.Logger.LogWarning("Failed to enqueue terminal close on the UI dispatcher.");
		}

		private async void TerminalControl_OpenHyperlink(object sender, OpenHyperlinkEventArgs args)
		{
			if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
				return;

			try
			{
				if (!await Launcher.LaunchUriAsync(uri))
					App.Logger.LogWarning("Windows could not open terminal hyperlink {Uri}.", uri);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to open terminal hyperlink {Uri}.", uri);
			}
		}

		public async Task<string?> GetTerminalFolder()
		{
			if (_profile is null || _connection is null || _terminalControl is null)
				return null;

			var completionSource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
			var outputBuffer = new StringBuilder();
			void OnTerminalOutput(char[] output)
			{
				outputBuffer.Append(output);
				if (outputBuffer.Length > 32768)
					outputBuffer.Remove(0, outputBuffer.Length - 32768);

				var match = TerminalDirectoryPattern.Match(outputBuffer.ToString());
				if (match.Success)
					completionSource.TrySetResult(match.Value);
			}

			_connection.TerminalOutput += OnTerminalOutput;
			try
			{
				var command = _profile.Location.Contains("wsl.exe", StringComparison.OrdinalIgnoreCase)
					? "wslpath -w \"$(pwd)\"\r"
					: "cd .\r";
				_connection.WriteInput(command.ToCharArray());
				return await completionSource.Task.WithTimeoutAsync(TimeSpan.FromSeconds(1));
			}
			finally
			{
				_connection.TerminalOutput -= OnTerminalOutput;
			}
		}

		public void SetTerminalFolder(string folder)
		{
			if (_profile is null || _terminalControl is null || _connection is null)
				return;

			if (folder.Any(char.IsControl))
			{
				App.Logger.LogWarning("Cannot sync a terminal folder containing control characters.");
				return;
			}

			var shell = System.IO.Path.GetFileName(_profile.Location);
			string command;
			if (shell.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase))
			{
				var path = folder.Replace("'", "'\\''");
				command = $"cd -- \"$(wslpath -u '{path}')\"\r";
			}
			else if (shell.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) ||
					 shell.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase))
			{
				var path = folder.Replace("'", "''");
				command = $"Set-Location -LiteralPath '{path}'\r";
			}
			else if (shell.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
			{
				command = $"cd /d {EscapeCommandPromptPath(folder)}\r";
			}
			else
			{
				App.Logger.LogWarning("Cannot sync a terminal folder for unsupported shell {Shell}.", shell);
				return;
			}

			_connection.WriteInput(command.ToCharArray());
		}

		private static string EscapeCommandPromptPath(string path)
		{
			var escaped = new StringBuilder();
			foreach (var character in path)
			{
				if (" ^&|<>()%!".Contains(character))
					escaped.Append('^').Append(character);
				else
					escaped.Append(character);
			}
			return escaped.ToString();
		}

		public void Dispose()
		{
			if (_isDisposed)
				return;

			_isDisposed = true;
			_keyBindings?.Detach();
			if (Session is { } session)
				session.Closing -= TerminalSession_Closing;

			if (_terminalControl is not null)
			{
				_terminalControl.WriteToClipboard -= TerminalControl_WriteToClipboard;
				_terminalControl.PasteFromClipboard -= TerminalControl_PasteFromClipboard;
				_terminalControl.CloseTerminalRequested -= TerminalControl_CloseTerminalRequested;
				_terminalControl.OpenHyperlink -= TerminalControl_OpenHyperlink;
				_terminalControl.Close();
				TerminalHost.Children.Remove(_terminalControl);
				_terminalControl = null;
			}
			else
			{
				_connection?.Close();
			}

			_keyBindings = null;
			_settings = null;
			_connection = null;
		}
	}
}
