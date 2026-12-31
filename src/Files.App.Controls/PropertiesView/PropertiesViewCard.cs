// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using WinRT;

namespace Files.App.Controls;

[TemplatePart(Name = ActionIconPresenterHolderName, Type = typeof(Viewbox))]
[TemplatePart(Name = HeaderPresenterName, Type = typeof(ContentPresenter))]
[TemplatePart(Name = ContentPresenterName, Type = typeof(ContentPresenter))]
[TemplatePart(Name = RootBorderName, Type = typeof(Border))]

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
	private const string ContentPresenterName = "PART_ContentPresenter";
	private const string RootBorderName = "PART_RootBorder";
	private const string RightAlignedToggleSwitchTemplateKey = "RightAlignedToggleSwitchTemplate";

	private long? contentPropertyChangedToken;
	private VisualStateGroup? contentAlignmentStates;
	private ControlTemplate? rightAlignedToggleSwitchTemplate;
	private ToggleSwitch? rightAlignedToggleSwitch;
	private long toggleSwitchTemplateChangedToken;
	private Storyboard? toggleSwitchTemplateOverride;

	public PropertiesViewCard()
	{
		DefaultStyleKey = typeof(PropertiesViewCard);
		ActionIcon = new FontIcon { Glyph = "\uE96F" , MirroredWhenRightToLeft = true };
		Loaded += OnLoaded;
		Unloaded += OnUnloaded;
	}

	protected override void OnApplyTemplate()
	{
		DisableButtonInteraction();
		IsEnabledChanged -= OnIsEnabledChanged;
		DetachContentAlignmentStates();

		if (contentPropertyChangedToken is long token)
			UnregisterPropertyChangedCallback(ContentProperty, token);

		base.OnApplyTemplate();

		UpdateActionIcon();
		UpdateHeader();
		UpdateContent();
		UpdateClickInteraction();
		UpdateCommonState(false);
		SetAccessibleContentName();

		contentPropertyChangedToken = RegisterPropertyChangedCallback(ContentProperty, OnContentChanged);
		IsEnabledChanged += OnIsEnabledChanged;

		if (IsLoaded)
			AttachContentAlignmentStates();
	}

	protected override AutomationPeer OnCreateAutomationPeer()
	{
		return new PropertiesViewCardAutomationPeer(this);
	}

	protected override void OnPointerPressed(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerPressed(e);
	}

	protected override void OnPointerReleased(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerReleased(e);
	}

	protected override void OnPointerEntered(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerEntered(e);
	}

	protected override void OnPointerExited(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerExited(e);
	}

	protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerCaptureLost(e);
	}

	protected override void OnPointerCanceled(PointerRoutedEventArgs e)
	{
		if (IsClickEnabled)
			base.OnPointerCanceled(e);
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
		IsTabStop = true;
	}

	private void DisableButtonInteraction()
	{
		IsTabStop = false;

		if (IsEnabled)
			VisualStateManager.GoToState(this, NormalStateName, false);
	}

	private void OnContentChanged(DependencyObject sender, DependencyProperty property)
	{
		UpdateContent();
		UpdateToggleSwitchTemplate();
		SetAccessibleContentName();
	}

	private void OnLoaded(object sender, RoutedEventArgs e) => AttachContentAlignmentStates();

	private void OnUnloaded(object sender, RoutedEventArgs e) => DetachContentAlignmentStates();

	[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
	[DynamicWindowsRuntimeCast(typeof(ControlTemplate))]
	private void AttachContentAlignmentStates()
	{
		if (contentAlignmentStates is not null ||
			GetTemplateChild(RootBorderName) is not FrameworkElement root ||
			!root.Resources.TryGetValue(RightAlignedToggleSwitchTemplateKey, out var resource) ||
			resource is not ControlTemplate template)
		{
			return;
		}

		foreach (var group in VisualStateManager.GetVisualStateGroups(root))
		{
			if (group.Name != ContentAlignmentStatesName)
				continue;

			contentAlignmentStates = group;
			rightAlignedToggleSwitchTemplate = template;
			group.CurrentStateChanged += OnContentAlignmentStateChanged;
			UpdateToggleSwitchTemplate();
			break;
		}
	}

	private void DetachContentAlignmentStates()
	{
		if (contentAlignmentStates is not null)
			contentAlignmentStates.CurrentStateChanged -= OnContentAlignmentStateChanged;

		contentAlignmentStates = null;
		rightAlignedToggleSwitchTemplate = null;
		UpdateToggleSwitchTemplate();
	}

	private void OnContentAlignmentStateChanged(object sender, VisualStateChangedEventArgs e) => UpdateToggleSwitchTemplate();

	[DynamicWindowsRuntimeCast(typeof(ToggleSwitch))]
	private void UpdateToggleSwitchTemplate()
	{
		rightAlignedToggleSwitch?.UnregisterPropertyChangedCallback(TemplateProperty, toggleSwitchTemplateChangedToken);
		rightAlignedToggleSwitch = null;
		toggleSwitchTemplateOverride?.Stop();
		toggleSwitchTemplateOverride = null;

		if (contentAlignmentStates?.CurrentState?.Name != RightStateName ||
			Content is not ToggleSwitch toggleSwitch ||
			rightAlignedToggleSwitchTemplate is null)
		{
			return;
		}

		// Animation precedence preserves the switch's original template value and bindings.
		var animation = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.Zero };
		animation.KeyFrames.Add(new DiscreteObjectKeyFrame { Value = rightAlignedToggleSwitchTemplate });
		Storyboard.SetTarget(animation, toggleSwitch);
		Storyboard.SetTargetProperty(animation, nameof(Template));

		var storyboard = new Storyboard();
		storyboard.Children.Add(animation);
		toggleSwitchTemplateOverride = storyboard;
		storyboard.Begin();
		rightAlignedToggleSwitch = toggleSwitch;
		toggleSwitchTemplateChangedToken = toggleSwitch.RegisterPropertyChangedCallback(TemplateProperty, OnToggleSwitchTemplateChanged);
	}

	private void OnToggleSwitchTemplateChanged(DependencyObject sender, DependencyProperty property)
	{
		if (rightAlignedToggleSwitch is not { } toggleSwitch || toggleSwitch.Template == rightAlignedToggleSwitchTemplate)
			return;

		DispatcherQueue.TryEnqueue(() =>
		{
			if (rightAlignedToggleSwitch == toggleSwitch && toggleSwitch.Template != rightAlignedToggleSwitchTemplate)
				UpdateToggleSwitchTemplate();
		});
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

	[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
	private void UpdateContent()
	{
		if (GetTemplateChild(ContentPresenterName) is FrameworkElement presenter)
			presenter.Visibility = IsNullOrEmptyString(Content) ? Visibility.Collapsed : Visibility.Visible;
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
