// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml.Shapes;
using WinRT;

namespace Files.App.Controls;

public enum PropertiesViewCheckBoxLayout
{
	VerticalLeft,
	VerticalRight,
	Horizontal,
}

public sealed partial class PropertiesViewCheckBox : CheckBox
{
	private long? cornerRadiusToken;

	public PropertiesViewCheckBox()
	{
		DefaultStyleKey = typeof(PropertiesViewCheckBox);
		Loaded += OnLoaded;
		Unloaded += OnUnloaded;
	}

	[GeneratedDependencyProperty(DefaultValue = PropertiesViewCheckBoxLayout.VerticalLeft)]
	public partial PropertiesViewCheckBoxLayout Layout { get; set; }

	protected override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		UpdateLayoutState();
		UpdateCornerRadius();
	}

	partial void OnLayoutPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateLayoutState();

	private void UpdateLayoutState()
	{
		VisualStateManager.GoToState(this, Layout.ToString(), false);
	}

	private void OnLoaded(object sender, RoutedEventArgs e)
	{
		cornerRadiusToken ??= RegisterPropertyChangedCallback(CornerRadiusProperty, OnCornerRadiusChanged);
		UpdateCornerRadius();
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		if (cornerRadiusToken is long token)
			UnregisterPropertyChangedCallback(CornerRadiusProperty, token);

		cornerRadiusToken = null;
	}

	private void OnCornerRadiusChanged(DependencyObject sender, DependencyProperty property) => UpdateCornerRadius();

	[DynamicWindowsRuntimeCast(typeof(Rectangle))]
	private void UpdateCornerRadius()
	{
		if (GetTemplateChild("NormalRectangle") is Rectangle rectangle)
		{
			rectangle.RadiusX = CornerRadius.TopLeft;
			rectangle.RadiusY = CornerRadius.BottomRight;
		}
	}
}
