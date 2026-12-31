// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinRT;

namespace Files.App.Controls;

[TemplatePart(Name = ActionIconPresenterHolderName, Type = typeof(Viewbox))]
[TemplatePart(Name = HeaderPresenterName, Type = typeof(ContentPresenter))]

[TemplateVisualState(Name = NormalStateName, GroupName = CommonStatesName)]
[TemplateVisualState(Name = PointerOverStateName, GroupName = CommonStatesName)]
[TemplateVisualState(Name = PressedStateName, GroupName = CommonStatesName)]
[TemplateVisualState(Name = DisabledStateName, GroupName = CommonStatesName)]

[TemplateVisualState(Name = RightStateName, GroupName = ContentAlignmentStatesName)]
[TemplateVisualState(Name = WrappedStateName, GroupName = ContentAlignmentStatesName)]
[TemplateVisualState(Name = LeftStateName, GroupName = ContentAlignmentStatesName)]
public partial class PropertiesViewCard : Button
{
	private const string CommonStatesName = "CommonStates";
	private const string NormalStateName = "Normal";
	private const string PointerOverStateName = "PointerOver";
	private const string PressedStateName = "Pressed";
	private const string DisabledStateName = "Disabled";
	private const string ContentAlignmentStatesName = "ContentAlignmentStates";
	private const string RightStateName = "Right";
	private const string WrappedStateName = "Wrapped";
	private const string LeftStateName = "Left";
	private const string ActionIconPresenterHolderName = "PART_ActionIconPresenterHolder";
	private const string HeaderPresenterName = "PART_HeaderPresenter";

	private long? contentPropertyChangedToken;

	public PropertiesViewCard()
	{
		DefaultStyleKey = typeof(PropertiesViewCard);
		ActionIcon = new FontIcon { Glyph = "\uE96F" , MirroredWhenRightToLeft = true };
	}

	protected override void OnApplyTemplate()
	{
		DisableButtonInteraction();
		IsEnabledChanged -= OnIsEnabledChanged;

		if (contentPropertyChangedToken is long token)
			UnregisterPropertyChangedCallback(ContentProperty, token);

		base.OnApplyTemplate();

		UpdateActionIcon();
		UpdateHeader();
		UpdateClickInteraction();
		UpdateCommonState(false);
		SetAccessibleContentName();

		contentPropertyChangedToken = RegisterPropertyChangedCallback(ContentProperty, OnContentChanged);
		IsEnabledChanged += OnIsEnabledChanged;
	}

	protected override AutomationPeer OnCreateAutomationPeer()
	{
		return new PropertiesViewCardAutomationPeer(this);
	}

	protected override void OnPointerPressed(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerPressed(e);
		VisualStateManager.GoToState(this, PressedStateName, true);
	}

	protected override void OnPointerReleased(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerReleased(e);
		VisualStateManager.GoToState(this, NormalStateName, true);
	}

	protected override void OnPointerEntered(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerEntered(e);
		VisualStateManager.GoToState(this, PointerOverStateName, true);
	}

	protected override void OnPointerExited(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerExited(e);
		VisualStateManager.GoToState(this, NormalStateName, true);
	}

	protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerCaptureLost(e);
		VisualStateManager.GoToState(this, NormalStateName, true);
	}

	protected override void OnPointerCanceled(PointerRoutedEventArgs e)
	{
		if (!IsClickEnabled)
			return;

		base.OnPointerCanceled(e);
		VisualStateManager.GoToState(this, NormalStateName, true);
	}

	protected override void OnKeyDown(KeyRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnKeyDown(e);
	}

	protected override void OnKeyUp(KeyRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnKeyUp(e);
	}

	partial void OnActionIconChanged(IconElement? newValue)
	{
		UpdateActionIcon();
	}

	partial void OnHeaderChanged(object? newValue)
	{
		UpdateHeader();
		SetAccessibleContentName();
	}

	partial void OnIsActionIconVisibleChanged(bool newValue)
	{
		UpdateActionIcon();
	}

	partial void OnIsClickEnabledChanged(bool newValue)
	{
		UpdateClickInteraction();
		UpdateActionIcon();
	}

	private void UpdateClickInteraction()
	{
		if (IsClickEnabled)
			EnableButtonInteraction();
		else
			DisableButtonInteraction();
	}

	private void EnableButtonInteraction()
	{
		DisableButtonInteraction();
		IsTabStop = true;
		PreviewKeyDown += Control_PreviewKeyDown;
		PreviewKeyUp += Control_PreviewKeyUp;
	}

	private void DisableButtonInteraction()
	{
		IsTabStop = false;
		PreviewKeyDown -= Control_PreviewKeyDown;
		PreviewKeyUp -= Control_PreviewKeyUp;

		if (IsEnabled)
			VisualStateManager.GoToState(this, NormalStateName, false);
	}

	private void Control_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA &&
			XamlRoot is not null &&
			ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), this))
		{
			VisualStateManager.GoToState(this, PressedStateName, true);
		}
	}

	private void Control_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA)
			VisualStateManager.GoToState(this, NormalStateName, true);
	}

	private void OnContentChanged(DependencyObject sender, DependencyProperty property)
	{
		SetAccessibleContentName();
	}

	private void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
	{
		UpdateCommonState(true);
	}

	private void UpdateCommonState(bool useTransitions)
	{
		VisualStateManager.GoToState(this, IsEnabled ? NormalStateName : DisabledStateName, useTransitions);
	}

	[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
	private void UpdateActionIcon()
	{
		if (GetTemplateChild(ActionIconPresenterHolderName) is FrameworkElement presenter)
			presenter.Visibility = IsClickEnabled && IsActionIconVisible && ActionIcon is not null
				? Visibility.Visible
				: Visibility.Collapsed;
	}

	[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
	private void UpdateHeader()
	{
		if (GetTemplateChild(HeaderPresenterName) is FrameworkElement presenter)
			presenter.Visibility = IsNullOrEmptyString(Header) ? Visibility.Collapsed : Visibility.Visible;
	}

	[DynamicWindowsRuntimeCast(typeof(UIElement))]
	[DynamicWindowsRuntimeCast(typeof(ButtonBase))]
	[DynamicWindowsRuntimeCast(typeof(TextBlock))]
	private void SetAccessibleContentName()
	{
		if (Header is not string { Length: > 0 } header ||
			Content is not UIElement element ||
			element is ButtonBase or TextBlock ||
			!string.IsNullOrEmpty(AutomationProperties.GetName(element)))
		{
			return;
		}

		AutomationProperties.SetName(element, header);
	}

	private static bool IsNullOrEmptyString(object? value)
	{
		return value is null or "";
	}
}
