// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Files.App.UserControls.TabBar
{
	/// <summary>
	/// Represents item for <see cref="TabBar"/>.
	/// </summary>
	public sealed partial class TabBarItem : ObservableObject, ITabBarItem, IDisposable
	{
		public Frame? ContentFrame { get; private set; }

		public event EventHandler<TabBarItemParameter>? ContentChanged;

		private IconSource? _IconSource;
		public IconSource? IconSource
		{
			get => _IconSource;
			set => SetProperty(ref _IconSource, value);
		}

		private string? _Header;
		public string? Header
		{
			get => _Header;
			set => SetProperty(ref _Header, value);
		}

		private string? _Description = null;
		public string? Description
		{
			get => _Description;
			set => SetProperty(ref _Description, value);
		}

		private string? _ToolTipText;
		public string? ToolTipText
		{
			get => _ToolTipText;
			set => SetProperty(ref _ToolTipText, value);
		}

		private bool _AllowStorageItemDrop;
		public bool AllowStorageItemDrop
		{
			get => _AllowStorageItemDrop;
			set => SetProperty(ref _AllowStorageItemDrop, value);
		}

		private TabBarItemParameter? _NavigationArguments;
		private bool _ContentPending;

		/// <summary>
		/// Gets or sets a value indicating whether the page waits until the tab is first shown or selected.
		/// </summary>
		public bool LoadContentOnDemand { get; set; }

		public TabBarItemParameter? NavigationParameter
		{
			get => _NavigationArguments;
			set
			{
				if (value != _NavigationArguments)
				{
					_NavigationArguments = value;
					_ContentPending = false;
					if (_NavigationArguments is not null)
					{
						if (LoadContentOnDemand && ContentFrame?.Content is null)
							_ContentPending = true;
						else
							ContentFrame?.Navigate(_NavigationArguments.InitialPageType, _NavigationArguments.NavigationParameter, new SuppressNavigationTransitionInfo());
					}
					else
					{
						if (ContentFrame is not null)
							ContentFrame.Content = null;
					}
				}
			}
		}

		public ITabBarItemContent? TabItemContent
			=> ContentFrame?.Content as ITabBarItemContent;

		public TabBarItem()
		{
			ContentFrame = new()
			{
				CacheSize = 0,
				IsNavigationStackEnabled = false,
			};

			ContentFrame.Navigated += ContentFrame_Navigated;
			ContentFrame.Loaded += ContentFrame_Loaded;
		}

		/// <summary>
		/// Creates the page if it is still waiting, and returns it.
		/// </summary>
		public ITabBarItemContent? EnsureContent()
		{
			if (_ContentPending && _NavigationArguments is not null && ContentFrame is not null)
			{
				_ContentPending = false;
				ContentFrame.Navigate(_NavigationArguments.InitialPageType, _NavigationArguments.NavigationParameter, new SuppressNavigationTransitionInfo());
			}

			return TabItemContent;
		}

		private void ContentFrame_Loaded(object sender, RoutedEventArgs e)
		{
			EnsureContent();
		}

		public void Unload()
		{
			ContentChanged -= NavigationHelpers.Control_ContentChanged;

			Dispose();
		}

		private void ContentFrame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
		{
			if (TabItemContent is not null)
				TabItemContent.ContentChanged += TabItemContent_ContentChanged;
		}

		private void TabItemContent_ContentChanged(object? sender, TabBarItemParameter e)
		{
			_NavigationArguments = e;
			ContentChanged?.Invoke(this, e);
		}

		public void Dispose()
		{
			var content = TabItemContent;
			if (content is not null)
			{
				content.ContentChanged -= TabItemContent_ContentChanged;
				content.Dispose();
			}

			var frame = ContentFrame;
			if (frame is not null)
			{
				frame.Navigated -= ContentFrame_Navigated;
				frame.Loaded -= ContentFrame_Loaded;
				frame.Content = null;
				ContentFrame = null;
				OnPropertyChanged(nameof(ContentFrame));
			}
		}
	}
}
