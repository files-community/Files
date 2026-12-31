using Files.App.Utils.Terminal;

namespace Files.App.Data.Models
{
	public partial class TerminalModel : ObservableObject
	{
		private bool _isActive;

		public TerminalModel(string id, ShellProfile profile)
			=> (Id, Profile) = (id, profile);

		public string Id { get; }
		public ShellProfile Profile { get; }
		public string Name => Profile.Name;

		public bool IsActive
		{
			get => _isActive;
			set => SetProperty(ref _isActive, value);
		}

		public event EventHandler? Closing;

		public void Close() => Closing?.Invoke(this, EventArgs.Empty);
	}
}
