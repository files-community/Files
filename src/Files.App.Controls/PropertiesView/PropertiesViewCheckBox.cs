// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.WinUI;

namespace Files.App.Controls;

public enum PropertiesViewCheckBoxLayout
{
	VerticalLeft,
	VerticalRight,
	Horizontal,
}

public sealed partial class PropertiesViewCheckBox : CheckBox
{
	public PropertiesViewCheckBox()
	{
		DefaultStyleKey = typeof(PropertiesViewCheckBox);
	}

	[GeneratedDependencyProperty(DefaultValue = PropertiesViewCheckBoxLayout.VerticalLeft)]
	public partial PropertiesViewCheckBoxLayout Layout { get; set; }
}
