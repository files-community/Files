// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.Utils.Terminal;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace Files.App.UserControls
{
	public sealed partial class TerminalPane : UserControl
	{
		public MainPageViewModel? MainPageViewModel
		{
			get => (MainPageViewModel)GetValue(MainPageViewModelProperty);
			set => SetValue(MainPageViewModelProperty, value);
		}

		public static readonly DependencyProperty MainPageViewModelProperty =
			DependencyProperty.Register(nameof(MainPageViewModel), typeof(MainPageViewModel), typeof(TerminalPane), new PropertyMetadata(null));

		private const double DefaultSidebarWidth = 200;
		private const double CollapsedSidebarWidth = 44;

		private bool _isSidebarExpanded = true;
		private double _expandedSidebarWidth = DefaultSidebarWidth;

		public TerminalPane()
		{
			InitializeComponent();
			Loaded += TerminalPane_Loaded;
			Unloaded += TerminalPane_Unloaded;
		}

		private void TerminalPane_Loaded(object sender, RoutedEventArgs e)
		{
			if (MainPageViewModel is not { } viewModel)
				return;

			viewModel.GetTerminalFolder = GetTerminalFolderAsync;
			viewModel.SetTerminalFolder = SetTerminalFolder;
		}

		private void TerminalPane_Unloaded(object sender, RoutedEventArgs e)
		{
			if (MainPageViewModel is not { } viewModel)
				return;

			viewModel.GetTerminalFolder = null;
			viewModel.SetTerminalFolder = null;
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private TerminalView? GetActiveTerminalView()
		{
			if (MainPageViewModel?.ActiveTerminal is { } session &&
				TerminalHost.ContainerFromItem(session) is FrameworkElement container &&
				container.FindDescendant<TerminalView>() is { } view)
				return view;

			App.Logger.LogWarning("Cannot sync the terminal folder because the active terminal view is unavailable.");
			return null;
		}

		private Task<string?> GetTerminalFolderAsync()
			=> GetActiveTerminalView()?.GetTerminalFolder() ?? Task.FromResult<string?>(null);

		private void SetTerminalFolder(string folder)
			=> GetActiveTerminalView()?.SetTerminalFolder(folder);

		private void TerminalProfile_ItemClick(object sender, ItemClickEventArgs e)
		{
			MainPageViewModel?.TerminalAddCommand.Execute((ShellProfile)e.ClickedItem);
		}

		[DynamicWindowsRuntimeCast(typeof(Button))]
		private void TerminalListItemClose_Click(object sender, RoutedEventArgs e)
		{
			MainPageViewModel?.TerminalCloseCommand.Execute(((Button)sender).Tag?.ToString());
		}

		private void TerminalSidebarToggle_Click(object sender, RoutedEventArgs e)
		{
			if (_isSidebarExpanded)
				CollapseSidebar();
			else
				ExpandSidebar();
		}

		private void CollapseSidebar()
		{
			_expandedSidebarWidth = SidebarColumn.ActualWidth > 0 ? SidebarColumn.ActualWidth : DefaultSidebarWidth;
			_isSidebarExpanded = false;
			SidebarColumn.MinWidth = 0;
			SidebarColumn.Width = new GridLength(CollapsedSidebarWidth);
			VisualStateManager.GoToState(this, "CollapsedState", true);
		}

		private void ExpandSidebar()
		{
			_isSidebarExpanded = true;
			SidebarColumn.MinWidth = 120;
			SidebarColumn.Width = new GridLength(_expandedSidebarWidth);
			VisualStateManager.GoToState(this, "ExpandedState", true);
		}
	}
}
