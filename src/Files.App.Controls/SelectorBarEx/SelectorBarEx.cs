// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WinRT;

namespace Files.App.Controls
{
	public partial class SelectorBarEx : SelectorBar
	{
		private const double ScrollStep = 64;
		private const double ScrollButtonWidth = 32;
		private const double WheelDeltaPerNotch = 120;
		private const double ScrollTolerance = 0.5;

		private ItemsView? _itemsView;
		private ScrollView? _scrollView;
		private RepeatButton? _scrollBackwardButton;
		private RepeatButton? _scrollForwardButton;
		private Border? _scrollBackwardDivider;
		private Border? _scrollForwardDivider;
		private long? _scrollViewChangedToken;
		private bool _bringIntoViewQueued;

		public SelectorBarEx()
		{
			DefaultStyleKey = typeof(SelectorBarEx);
			Loaded += OnLoaded;
			Unloaded += OnUnloaded;
		}

		[DynamicWindowsRuntimeCast(typeof(ItemsView))]
		[DynamicWindowsRuntimeCast(typeof(RepeatButton))]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		protected override void OnApplyTemplate()
		{
			DetachHandlers();
			base.OnApplyTemplate();

			_itemsView = GetTemplateChild("PART_ItemsView") as ItemsView;
			_scrollBackwardButton = GetTemplateChild("ScrollBackwardButton") as RepeatButton;
			_scrollForwardButton = GetTemplateChild("ScrollForwardButton") as RepeatButton;
			_scrollBackwardDivider = GetTemplateChild("ScrollBackwardDivider") as Border;
			_scrollForwardDivider = GetTemplateChild("ScrollForwardDivider") as Border;

			if (IsLoaded)
				AttachHandlers();
		}

		private void OnLoaded(object sender, RoutedEventArgs e)
		{
			AttachHandlers();
		}

		private void OnUnloaded(object sender, RoutedEventArgs e)
		{
			DetachHandlers();
			UpdateScrollButtons();
		}

		private void AttachHandlers()
		{
			if (_itemsView is null || _scrollViewChangedToken.HasValue)
				return;

			_scrollViewChangedToken = _itemsView.RegisterPropertyChangedCallback(ItemsView.ScrollViewProperty, OnScrollViewChanged);
			if (_scrollBackwardButton is not null)
				_scrollBackwardButton.Click += OnScrollBackward;
			if (_scrollForwardButton is not null)
				_scrollForwardButton.Click += OnScrollForward;
			SizeChanged += OnSizeChanged;
			PointerWheelChanged += OnPointerWheelChanged;
			SelectionChanged += OnSelectionChanged;
			ConnectScrollView();
		}

		private void DetachHandlers()
		{
			if (_itemsView is null || _scrollViewChangedToken is not long token)
				return;

			_itemsView.UnregisterPropertyChangedCallback(ItemsView.ScrollViewProperty, token);
			_scrollViewChangedToken = null;
			if (_scrollBackwardButton is not null)
				_scrollBackwardButton.Click -= OnScrollBackward;
			if (_scrollForwardButton is not null)
				_scrollForwardButton.Click -= OnScrollForward;
			SizeChanged -= OnSizeChanged;
			PointerWheelChanged -= OnPointerWheelChanged;
			SelectionChanged -= OnSelectionChanged;
			DisconnectScrollView();
		}

		private void OnScrollViewChanged(DependencyObject sender, DependencyProperty property)
		{
			ConnectScrollView();
		}

		private void ConnectScrollView()
		{
			DisconnectScrollView();

			_scrollView = _itemsView?.ScrollView;
			if (_scrollView is not null)
			{
				_scrollView.ContentOrientation = ScrollingContentOrientation.Horizontal;
				_scrollView.HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden;
				_scrollView.VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden;
				_scrollView.IgnoredInputKinds |= ScrollingInputKinds.MouseWheel;
				_scrollView.SizeChanged += OnSizeChanged;
				_scrollView.ExtentChanged += OnScrollViewUpdated;
				_scrollView.ViewChanged += OnScrollViewUpdated;
				QueueBringSelectedItemIntoView();
			}

			UpdateScrollButtons();
		}

		private void DisconnectScrollView()
		{
			if (_scrollView is null)
				return;

			_scrollView.SizeChanged -= OnSizeChanged;
			_scrollView.ExtentChanged -= OnScrollViewUpdated;
			_scrollView.ViewChanged -= OnScrollViewUpdated;
			_scrollView = null;
			if (_itemsView is not null)
				_itemsView.Clip = null;
		}

		private void OnSizeChanged(object sender, SizeChangedEventArgs e)
		{
			UpdateScrollButtons();
		}

		private void OnScrollViewUpdated(ScrollView sender, object e)
		{
			UpdateScrollButtons();
		}

		private void UpdateScrollButtons()
		{
			bool overflows = _scrollView is not null && _scrollView.ScrollableWidth > ScrollTolerance;
			bool showBackward = overflows && CanScroll(-1);
			bool showForward = overflows && CanScroll(1);

			UpdateScrollButton(_scrollBackwardButton, _scrollBackwardDivider, showBackward);
			UpdateScrollButton(_scrollForwardButton, _scrollForwardDivider, showForward);
			UpdateItemsViewClip(showBackward, showForward);
		}

		private static void UpdateScrollButton(RepeatButton? button, Border? divider, bool visible)
		{
			var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
			if (button is not null)
				button.Visibility = visibility;
			if (divider is not null)
				divider.Visibility = visibility;
		}

		private void UpdateItemsViewClip(bool showBackward, bool showForward)
		{
			if (_itemsView is null)
				return;

			if (!showBackward && !showForward)
			{
				_itemsView.Clip = null;
				return;
			}

			double width = _itemsView.ActualWidth;
			double height = _itemsView.ActualHeight;
			if (width <= 0 || height <= 0)
				return;

			// Clip under overlaid buttons so toggling them never resizes ItemsView or causes layout oscillation.
			double leftInset = showBackward ? ScrollButtonWidth : 0;
			double rightInset = showForward ? ScrollButtonWidth : 0;
			double clipWidth = Math.Max(0, width - leftInset - rightInset);

			_itemsView.Clip = new RectangleGeometry
			{
				Rect = new Rect(leftInset, 0, clipWidth, height)
			};
		}

		private bool CanScroll(double delta)
		{
			return _scrollView is not null && (delta < 0
			? _scrollView.HorizontalOffset > ScrollTolerance
			: _scrollView.ScrollableWidth - _scrollView.HorizontalOffset > ScrollTolerance);
		}

		private bool ScrollHorizontally(double delta)
		{
			if (delta == 0 || _scrollView is null || !CanScroll(delta))
				return false;

			double target = Math.Clamp(_scrollView.HorizontalOffset + delta, 0, _scrollView.ScrollableWidth);
			return _scrollView.ScrollTo(target, 0) >= 0;
		}

		private void OnScrollBackward(object sender, RoutedEventArgs e)
		{
			ScrollHorizontally(-ScrollStep);
		}

		private void OnScrollForward(object sender, RoutedEventArgs e)
		{
			ScrollHorizontally(ScrollStep);
		}

		private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
		{
			var properties = e.GetCurrentPoint(this).Properties;
			double direction = properties.IsHorizontalMouseWheel && FlowDirection == FlowDirection.LeftToRight ? 1 : -1;
			e.Handled = ScrollHorizontally(direction * properties.MouseWheelDelta / WheelDeltaPerNotch * ScrollStep);
		}

		private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
		{
			QueueBringSelectedItemIntoView();
		}

		private void QueueBringSelectedItemIntoView()
		{
			// ItemsView may need to realize the selected item and update its layout.
			if (!_bringIntoViewQueued && _scrollView is not null && SelectedItem is not null)
				_bringIntoViewQueued = DispatcherQueue.TryEnqueue(BringSelectedItemIntoView);
		}

		private void BringSelectedItemIntoView()
		{
			_bringIntoViewQueued = false;
			if (_scrollView is not null && _itemsView is not null && SelectedItem is { } item)
			{
				int index = Items.IndexOf(item);
				if (index >= 0)
					_itemsView.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = true });
			}
		}
	}
}
