// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml.Media.Animation;
using WinRT;

namespace Files.App.Controls;

public partial class PropertiesViewExpander : Expander
{
	private ToggleButton? headerButton;
	private Border? contentBorder;
	private long? checkedToken;
	private long? expandedToken;
	private long directionToken;
	private long cornerRadiusToken;

	[GeneratedDependencyProperty]
	public partial IconElement? HeaderIcon { get; set; }

	public PropertiesViewExpander()
	{
		DefaultStyleKey = typeof(PropertiesViewExpander);
		Loaded += OnLoaded;
		Unloaded += OnUnloaded;
	}

	[DynamicWindowsRuntimeCast(typeof(ToggleButton))]
	[DynamicWindowsRuntimeCast(typeof(Border))]
	protected override void OnApplyTemplate()
	{
		DetachHandlers();
		base.OnApplyTemplate();

		headerButton = GetTemplateChild("ExpanderHeader") as ToggleButton;
		contentBorder = GetTemplateChild("ExpanderContent") as Border;
		UpdateHeaderIcon();
		UpdateHeader();
		UpdateAnimationOffsets();

		if (IsLoaded)
			AttachHandlers();
	}

	partial void OnHeaderIconPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateHeaderIcon();

	private void UpdateHeaderIcon()
	{
		VisualStateManager.GoToState(this, HeaderIcon is null ? "HeaderIconCollapsed" : "HeaderIconVisible", false);
	}

	private void OnLoaded(object sender, RoutedEventArgs e)
	{
		UpdateHeader();
		UpdateAnimationOffsets();
		AttachHandlers();
	}

	private void OnUnloaded(object sender, RoutedEventArgs e) => DetachHandlers();

	private void AttachHandlers()
	{
		if (expandedToken.HasValue)
			return;

		expandedToken = RegisterPropertyChangedCallback(IsExpandedProperty, OnHeaderPropertyChanged);
		directionToken = RegisterPropertyChangedCallback(ExpandDirectionProperty, OnHeaderPropertyChanged);
		cornerRadiusToken = RegisterPropertyChangedCallback(CornerRadiusProperty, OnHeaderPropertyChanged);
		checkedToken = headerButton?.RegisterPropertyChangedCallback(ToggleButton.IsCheckedProperty, OnHeaderCheckedChanged);
		if (contentBorder is not null)
			contentBorder.SizeChanged += OnContentSizeChanged;
	}

	private void DetachHandlers()
	{
		if (expandedToken is not long token)
			return;

		UnregisterPropertyChangedCallback(IsExpandedProperty, token);
		UnregisterPropertyChangedCallback(ExpandDirectionProperty, directionToken);
		UnregisterPropertyChangedCallback(CornerRadiusProperty, cornerRadiusToken);
		if (checkedToken is long checkedId)
			headerButton?.UnregisterPropertyChangedCallback(ToggleButton.IsCheckedProperty, checkedId);
		if (contentBorder is not null)
			contentBorder.SizeChanged -= OnContentSizeChanged;

		expandedToken = null;
		checkedToken = null;
	}

	private void OnHeaderCheckedChanged(DependencyObject sender, DependencyProperty property)
	{
		if (headerButton?.IsChecked is bool value && IsExpanded != value)
			IsExpanded = value;
	}

	private void OnHeaderPropertyChanged(DependencyObject sender, DependencyProperty property) => UpdateHeader();

	private void UpdateHeader()
	{
		var radius = CornerRadius;
		var top = new CornerRadius(radius.TopLeft, radius.TopRight, 0, 0);
		var bottom = new CornerRadius(0, 0, radius.BottomRight, radius.BottomLeft);
		bool up = ExpandDirection == ExpandDirection.Up;

		if (headerButton is not null)
		{
			headerButton.IsChecked = IsExpanded;
			headerButton.CornerRadius = !IsExpanded ? radius : up ? bottom : top;
		}

		if (contentBorder is not null)
			contentBorder.CornerRadius = up ? top : bottom;
	}

	private void OnContentSizeChanged(object sender, SizeChangedEventArgs e) => UpdateAnimationOffsets();

	[DynamicWindowsRuntimeCast(typeof(DoubleKeyFrame))]
	private void UpdateAnimationOffsets()
	{
		var settings = TemplateSettings;
		if (GetTemplateChild("ExpandUpOffset") is DoubleKeyFrame expandUp)
			expandUp.Value = settings.ContentHeight;
		if (GetTemplateChild("CollapseDownOffset") is DoubleKeyFrame collapseDown)
			collapseDown.Value = settings.ContentHeight;
		if (GetTemplateChild("ExpandDownOffset") is DoubleKeyFrame expandDown)
			expandDown.Value = settings.NegativeContentHeight;
		if (GetTemplateChild("CollapseUpOffset") is DoubleKeyFrame collapseUp)
			collapseUp.Value = settings.NegativeContentHeight;
	}
}
