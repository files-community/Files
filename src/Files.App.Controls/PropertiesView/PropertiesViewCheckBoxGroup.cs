// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using WinRT;

namespace Files.App.Controls;

public sealed partial class PropertiesViewCheckBoxGroup : ItemsControl
{
	private PropertiesViewCheckBoxLayout layout;

	public PropertiesViewCheckBoxGroup()
	{
		DefaultStyleKey = typeof(PropertiesViewCheckBoxGroup);
		SizeChanged += OnSizeChanged;
	}

	protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
	{
		base.PrepareContainerForItemOverride(element, item);
		UpdatePanelOrientation();
		UpdateItemLayout(element);
	}

	private void OnSizeChanged(object sender, SizeChangedEventArgs e)
	{
		var newLayout = e.NewSize.Width switch
		{
			>= 520 => PropertiesViewCheckBoxLayout.Horizontal,
			> 360 => PropertiesViewCheckBoxLayout.VerticalRight,
			_ => PropertiesViewCheckBoxLayout.VerticalLeft,
		};

		if (layout == newLayout)
			return;

		layout = newLayout;
		UpdatePanelOrientation();

		for (var index = 0; index < Items.Count; index++)
		{
			if (ContainerFromIndex(index) is { } container)
				UpdateItemLayout(container);
		}
	}

	[DynamicWindowsRuntimeCast(typeof(StackPanel))]
	private void UpdatePanelOrientation()
	{
		if (ItemsPanelRoot is StackPanel panel)
			panel.Orientation = layout == PropertiesViewCheckBoxLayout.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
	}

	[DynamicWindowsRuntimeCast(typeof(PropertiesViewCheckBox))]
	[DynamicWindowsRuntimeCast(typeof(PropertiesViewItemSeparator))]
	private void UpdateItemLayout(DependencyObject element)
	{
		if (element is PropertiesViewCheckBox checkBox)
			checkBox.Layout = layout;
		else if (element is PropertiesViewItemSeparator separator)
			separator.Orientation = layout == PropertiesViewCheckBoxLayout.Horizontal ? Orientation.Vertical : Orientation.Horizontal;
	}
}
