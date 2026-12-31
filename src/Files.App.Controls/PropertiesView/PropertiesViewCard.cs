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
	private double wrapThreshold;
	private double rightThreshold;
	private ControlTemplate? rightAlignedToggleSwitchTemplate;
	private ToggleSwitch? rightAlignedToggleSwitch;
	private long toggleSwitchTemplateChangedToken;
	private Storyboard? toggleSwitchTemplateOverride;
	private Storyboard? toggleSwitchSpacingOverride;
	private Storyboard? textBoxMarginOverride;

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
		StopToggleSwitchSpacingOverride();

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
		UpdateTextBoxMargin();
		SetAccessibleContentName();
	}

	private void OnLoaded(object sender, RoutedEventArgs e)
	{
		UpdateToggleSwitchSpacing();
		AttachContentAlignmentStates();
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		DetachContentAlignmentStates();
		StopToggleSwitchSpacingOverride();
	}

	[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
	[DynamicWindowsRuntimeCast(typeof(ControlTemplate))]
	private void AttachContentAlignmentStates()
	{
		if (contentAlignmentStates is not null ||
			GetTemplateChild(RootBorderName) is not FrameworkElement root ||
			!root.Resources.TryGetValue("WrapThreshold", out var wrap) || wrap is not double wrapWidth ||
			!root.Resources.TryGetValue("RightThreshold", out var right) || right is not double rightWidth)
		{
			return;
		}

		foreach (var group in VisualStateManager.GetVisualStateGroups(root))
		{
			if (group.Name != ContentAlignmentStatesName)
				continue;

			contentAlignmentStates = group;
			wrapThreshold = wrapWidth;
			rightThreshold = rightWidth;
			if (root.Resources.TryGetValue(RightAlignedToggleSwitchTemplateKey, out var resource))
				rightAlignedToggleSwitchTemplate = resource as ControlTemplate;

			SizeChanged += OnSizeChanged;
			UpdateContentAlignmentState();
			group.CurrentStateChanged += OnContentAlignmentStateChanged;
			OnContentAlignmentChanged();
			break;
		}
	}

	private void DetachContentAlignmentStates()
	{
		SizeChanged -= OnSizeChanged;
		if (contentAlignmentStates is not null)
			contentAlignmentStates.CurrentStateChanged -= OnContentAlignmentStateChanged;

		contentAlignmentStates = null;
		rightAlignedToggleSwitchTemplate = null;
		UpdateToggleSwitchTemplate();
		UpdateTextBoxMargin();
	}

	partial void OnOrientationPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignmentState();

	private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateContentAlignmentState();

	private void UpdateContentAlignmentState()
	{
		if (contentAlignmentStates is null)
			return;

		var state = Orientation == Orientation.Vertical || ActualWidth < wrapThreshold
			? WrappedStateName
			: ActualWidth < rightThreshold ? RightStateName : LeftStateName;

		VisualStateManager.GoToState(this, state, false);
	}

	private void OnContentAlignmentStateChanged(object sender, VisualStateChangedEventArgs e) => OnContentAlignmentChanged();

	private void OnContentAlignmentChanged()
	{
		UpdateContentAlignment();
		UpdateToggleSwitchTemplate();
		UpdateTextBoxMargin();
	}

	partial void OnLeftBreakpointHorizontalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	partial void OnLeftBreakpointVerticalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	partial void OnRightBreakpointHorizontalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	partial void OnRightBreakpointVerticalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	partial void OnWrappedBreakpointHorizontalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	partial void OnWrappedBreakpointVerticalContentAlignmentPropertyChanged(DependencyPropertyChangedEventArgs e) => UpdateContentAlignment();

	[DynamicWindowsRuntimeCast(typeof(ContentPresenter))]
	private void UpdateContentAlignment()
	{
		if (contentAlignmentStates is null || GetTemplateChild(ContentPresenterName) is not ContentPresenter presenter)
			return;

		(presenter.HorizontalContentAlignment, presenter.VerticalContentAlignment) = contentAlignmentStates.CurrentState?.Name switch
		{
			WrappedStateName => (WrappedBreakpointHorizontalContentAlignment, WrappedBreakpointVerticalContentAlignment),
			RightStateName => (RightBreakpointHorizontalContentAlignment, RightBreakpointVerticalContentAlignment),
			_ => (LeftBreakpointHorizontalContentAlignment, LeftBreakpointVerticalContentAlignment),
		};
	}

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

	[DynamicWindowsRuntimeCast(typeof(TextBox))]
	private void UpdateTextBoxMargin()
	{
		textBoxMarginOverride?.Stop();
		textBoxMarginOverride = null;

		if (contentAlignmentStates?.CurrentState?.Name != WrappedStateName ||
			Content is not TextBox textBox ||
			textBox.Margin.Left >= 0)
		{
			return;
		}

		// Animation precedence avoids overwriting the TextBox's ThemeResource Margin binding.
		var margin = textBox.Margin;
		var animation = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.Zero };
		animation.KeyFrames.Add(new DiscreteObjectKeyFrame { Value = new Thickness(0, margin.Top, margin.Right, margin.Bottom) });
		Storyboard.SetTarget(animation, textBox);
		Storyboard.SetTargetProperty(animation, nameof(Margin));

		var storyboard = new Storyboard();
		storyboard.Children.Add(animation);
		textBoxMarginOverride = storyboard;
		storyboard.Begin();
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

		UpdateToggleSwitchSpacing();
	}

	private void StopToggleSwitchSpacingOverride()
	{
		toggleSwitchSpacingOverride?.Stop();
		toggleSwitchSpacingOverride = null;
	}

	[DynamicWindowsRuntimeCast(typeof(ToggleSwitch))]
	[DynamicWindowsRuntimeCast(typeof(Border))]
	[DynamicWindowsRuntimeCast(typeof(ContentPresenter))]
	private void UpdateToggleSwitchSpacing()
	{
		StopToggleSwitchSpacingOverride();

		if (Content is not ToggleSwitch ||
			GetTemplateChild(RootBorderName) is not Border rootBorder ||
			GetTemplateChild(ContentPresenterName) is not ContentPresenter presenter)
		{
			return;
		}

		// Match the 48px row height of PropertiesViewCheckBox without overwriting template bindings.
		var padding = rootBorder.Padding;
		var margin = presenter.Margin;
		var paddingAnimation = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.Zero };
		paddingAnimation.KeyFrames.Add(new DiscreteObjectKeyFrame { Value = new Thickness(padding.Left, 4, padding.Right, 4) });
		Storyboard.SetTarget(paddingAnimation, rootBorder);
		Storyboard.SetTargetProperty(paddingAnimation, nameof(Border.Padding));

		var marginAnimation = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.Zero };
		marginAnimation.KeyFrames.Add(new DiscreteObjectKeyFrame { Value = new Thickness(margin.Left, 0, margin.Right, 0) });
		Storyboard.SetTarget(marginAnimation, presenter);
		Storyboard.SetTargetProperty(marginAnimation, nameof(FrameworkElement.Margin));

		var storyboard = new Storyboard();
		storyboard.Children.Add(paddingAnimation);
		storyboard.Children.Add(marginAnimation);
		toggleSwitchSpacingOverride = storyboard;
		storyboard.Begin();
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
