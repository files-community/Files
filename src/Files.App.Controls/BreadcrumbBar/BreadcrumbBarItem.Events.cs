// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinRT;

namespace Files.App.Controls
{
	public partial class BreadcrumbBarItem
	{
		private void ItemChevronButton_Click(object sender, RoutedEventArgs e)
		{
			FlyoutBase.ShowAttachedFlyout(_itemChevronButton);
		}

		private void ItemChevronButton_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (e.Key == VirtualKey.Down)
				FlyoutBase.ShowAttachedFlyout(_itemChevronButton);
		}

		private void ItemChevronButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			// Stop bubbling so the BreadcrumbBarItem's RightTapped doesn't open a context menu over the chevron.
			e.Handled = true;
		}

		private void ItemContentButton_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (e.Key == VirtualKey.Down)
				FlyoutBase.ShowAttachedFlyout(_itemChevronButton);
		}

		[DynamicWindowsRuntimeCast(typeof(MenuFlyout))]
		private void ChevronDropDownMenuFlyout_Opening(object? sender, object e)
		{
			if (_ownerRef is null ||
				_ownerRef.TryGetTarget(out var breadcrumbBar) is false ||
				sender is not MenuFlyout flyout)
				return;

			breadcrumbBar.RaiseItemDropDownFlyoutOpening(this, flyout);
		}

		private void ChevronDropDownMenuFlyout_Opened(object? sender, object e)
		{
			VisualStateManager.GoToState(this, "ChevronNormalOn", true);

			// A menu opened with the pointer focuses its first item without a focus visual, so the first Down key would skip that item
			if (_itemChevronDropDownMenuFlyout.Items.FirstOrDefault() is { } firstItem)
			{
				firstItem.PreviewKeyDown += FirstFlyoutItem_PreviewKeyDown;
				firstItem.PointerEntered += (_, _) => firstItem.PreviewKeyDown -= FirstFlyoutItem_PreviewKeyDown;
			}
		}

		[DynamicWindowsRuntimeCast(typeof(MenuFlyoutItemBase))]
		private void FirstFlyoutItem_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (sender is not MenuFlyoutItemBase item)
				return;

			item.PreviewKeyDown -= FirstFlyoutItem_PreviewKeyDown;

			if (e.Key is VirtualKey.Down && item.FocusState is FocusState.Pointer)
				e.Handled = item.Focus(FocusState.Keyboard);
		}

		[DynamicWindowsRuntimeCast(typeof(MenuFlyout))]
		private void ChevronDropDownMenuFlyout_Closed(object? sender, object e)
		{
			if (_ownerRef is null ||
				_ownerRef.TryGetTarget(out var breadcrumbBar) is false ||
				sender is not MenuFlyout flyout)
				return;

			breadcrumbBar.RaiseItemDropDownFlyoutClosed(this, flyout);

			VisualStateManager.GoToState(this, "ChevronNormalOff", true);
			VisualStateManager.GoToState(this, "PointerNormal", true);
		}
	}
}
