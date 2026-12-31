// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.UITests.Dialogs
{
	public sealed partial class PropertiesGeneralPage : Page
	{
		// Matches PropertiesViewCardWrapThreshold inside the expander's 24px side padding.
		private const double HeaderWrapThreshold = 360;
		private readonly GridLength wideLabelWidth;

		public PropertiesGeneralPage()
		{
			InitializeComponent();
			wideLabelWidth = (GridLength)Resources["PropertiesGeneralLabelWidth"];
		}

		private void HeaderGrid_SizeChanged(object sender, SizeChangedEventArgs e)
		{
			var innerWidth = e.NewSize.Width - HeaderGrid.Padding.Left - HeaderGrid.Padding.Right;
			var isNarrow = innerWidth < HeaderWrapThreshold;

			HeaderIconColumn.Width = isNarrow ? GridLength.Auto : wideLabelWidth;
			HeaderGrid.ColumnSpacing = isNarrow ? HeaderGrid.Padding.Left : 0;
			HeaderNameTextBox.Margin = isNarrow ? new Thickness(0) : new Thickness(-12, 0, 0, 0);
		}
	}
}
