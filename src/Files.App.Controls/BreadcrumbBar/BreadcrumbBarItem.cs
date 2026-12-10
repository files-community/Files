// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinRT;

namespace Files.App.Controls
{
	public partial class BreadcrumbBarItem : ContentControl
	{
		// Constants

		private const string TemplatePartName_ItemContentButton = "PART_ItemContentButton";
		private const string TemplatePartName_ItemChevronButton = "PART_ItemChevronButton";
		private const string TemplatePartName_ItemEllipsisDropDownMenuFlyout = "PART_ItemEllipsisDropDownMenuFlyout";
		private const string TemplatePartName_ItemChevronDropDownMenuFlyout = "PART_ItemChevronDropDownMenuFlyout";

		// Fields

		private WeakReference<BreadcrumbBar>? _ownerRef;

		private Button _itemContentButton = null!;
		private Button _itemChevronButton = null!;
		private MenuFlyout _itemEllipsisDropDownMenuFlyout = null!;
		private MenuFlyout _itemChevronDropDownMenuFlyout = null!;

		// Constructor

		public BreadcrumbBarItem()
		{
			DefaultStyleKey = typeof(BreadcrumbBarItem);
		}

		// Methods

		[DynamicWindowsRuntimeCast(typeof(Button))]
		[DynamicWindowsRuntimeCast(typeof(MenuFlyout))]
		[DynamicWindowsRuntimeCast(typeof(ScaleTransform))]
		protected override void OnApplyTemplate()
		{
			base.OnApplyTemplate();

			_itemContentButton = GetTemplateChild(TemplatePartName_ItemContentButton) as Button
				?? throw new MissingFieldException($"Could not find {TemplatePartName_ItemContentButton} in the given {nameof(BreadcrumbBarItem)}'s style.");
			_itemChevronButton = GetTemplateChild(TemplatePartName_ItemChevronButton) as Button
				?? throw new MissingFieldException($"Could not find {TemplatePartName_ItemChevronButton} in the given {nameof(BreadcrumbBarItem)}'s style.");
			_itemEllipsisDropDownMenuFlyout = GetTemplateChild(TemplatePartName_ItemEllipsisDropDownMenuFlyout) as MenuFlyout
				?? throw new MissingFieldException($"Could not find {TemplatePartName_ItemEllipsisDropDownMenuFlyout} in the given {nameof(BreadcrumbBarItem)}'s style.");
			_itemChevronDropDownMenuFlyout = GetTemplateChild(TemplatePartName_ItemChevronDropDownMenuFlyout) as MenuFlyout
				?? throw new MissingFieldException($"Could not find {TemplatePartName_ItemChevronDropDownMenuFlyout} in the given {nameof(BreadcrumbBarItem)}'s style.");

			if (IsEllipsis || !IsChevronVisible)
				VisualStateManager.GoToState(this, "ChevronCollapsed", true);

			// The chevron points to the left in right to left layouts
			if (FlowDirection is FlowDirection.RightToLeft && GetTemplateChild("ChevronScaleTransform") is ScaleTransform chevronScaleTransform)
				chevronScaleTransform.ScaleX = -1;

			// Handle click event with PointerReleasedEvent to get PointerPoint
			_itemContentButton.AddHandler( // Bypass "IsHandled = true" done in the base class
				PointerReleasedEvent,
				new PointerEventHandler((s, e) =>
				{
					// Skip right-button releases so RightTapped can drive the context menu without also navigating
					if (e.GetCurrentPoint(null).Properties.PointerUpdateKind is PointerUpdateKind.RightButtonReleased)
						return;

					OnItemClicked(e);
					e.Handled = true;
				}),
				handledEventsToo: true);

			_itemContentButton.PreviewKeyDown += ItemContentButton_PreviewKeyDown;
			_itemChevronButton.Click += ItemChevronButton_Click;
			_itemChevronButton.PreviewKeyDown += ItemChevronButton_PreviewKeyDown;
			_itemChevronButton.RightTapped += ItemChevronButton_RightTapped;
			_itemChevronDropDownMenuFlyout.Opening += ChevronDropDownMenuFlyout_Opening;
			_itemChevronDropDownMenuFlyout.Opened += ChevronDropDownMenuFlyout_Opened;
			_itemChevronDropDownMenuFlyout.Closed += ChevronDropDownMenuFlyout_Closed;
		}

		public void OnItemClicked(PointerRoutedEventArgs? pointerRoutedEventArgs = null)
		{
			if (_ownerRef is null ||
				!_ownerRef.TryGetTarget(out var breadcrumbBar))
				return;

			if (IsEllipsis)
			{
				// Clear items in the ellipsis flyout
				_itemEllipsisDropDownMenuFlyout.Items.Clear();

				// Populate items in the ellipsis flyout
				for (int index = 0; index < breadcrumbBar.IndexAfterEllipsis; index++)
				{
					if (breadcrumbBar.TryGetElement(index, out var item) && item?.Content is string text)
					{
						var menuFlyoutItem = new MenuFlyoutItem() { Text = text };
						_itemEllipsisDropDownMenuFlyout.Items.Add(menuFlyoutItem);
						menuFlyoutItem.Click += (sender, e) => breadcrumbBar.RaiseItemClickedEvent(item, pointerRoutedEventArgs);
					}
				}

				// Open the ellipsis flyout
				FlyoutBase.ShowAttachedFlyout(_itemContentButton);
			}
			else
			{
				// Fire a click event
				breadcrumbBar.RaiseItemClickedEvent(this, pointerRoutedEventArgs);
			}
		}

		public void SetOwner(BreadcrumbBar breadcrumbBar)
		{
			_ownerRef = new(breadcrumbBar);
		}
	}
}
