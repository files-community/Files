// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls;
using Files.App.Controls.Primitives;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using System;
using System.Linq;
using System.Threading.Tasks;
using WinRT;

namespace Files.UITests.Controls.Storage
{
	[TestClass]
	public sealed class StorageControlsTests
	{
		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_ShowsOnlyTheFilledOrEmptySegmentAtEndpoints()
		{
			var bar = new StorageBar { Padding = new Thickness(0), Width = 240, Value = 50 };
			var template = Mount(bar);
			var fill = (Border)template.FindName("PART_ValueBar");
			var track = (Border)template.FindName("PART_TrackBar");

			bar.Value = bar.Minimum;
			App.Root.UpdateLayout();
			Assert.AreEqual(Visibility.Collapsed, fill.Visibility);
			Assert.AreEqual(bar.ActualWidth, track.ActualWidth, 1);

			bar.Value = bar.Maximum;
			App.Root.UpdateLayout();
			Assert.AreEqual(Visibility.Collapsed, track.Visibility);
			Assert.AreEqual(bar.ActualWidth, fill.ActualWidth, 1);

			bar.Value = 50;
			App.Root.UpdateLayout();
			Assert.AreEqual(Visibility.Visible, fill.Visibility);
			Assert.AreEqual(Visibility.Visible, track.Visibility);
			Assert.AreEqual(bar.ActualWidth / 2, fill.ActualWidth, 1);
		}

		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_RecalculatesFillOnResize()
		{
			var bar = new StorageBar { Padding = new Thickness(0), Width = 240, Minimum = 10, Maximum = 90, Value = 30 };
			var fill = (Border)Mount(bar).FindName("PART_ValueBar");
			Assert.AreEqual(25d, bar.Percent);
			Assert.AreEqual(60d, fill.ActualWidth, 1);

			bar.Width = 160;
			App.Root.UpdateLayout();
			Assert.AreEqual(40d, fill.ActualWidth, 1);
		}

		[UITestMethod]
		[DataRow(BarShapes.Round, 4d)]
		[DataRow(BarShapes.Soft, 2d)]
		[DataRow(BarShapes.Flat, 0d)]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_AppliesCornerRadiusForShape(BarShapes shape, double radius)
		{
			var bar = new StorageBar { BarShape = shape, Width = 240, Value = 50 };
			var fill = (Border)Mount(bar).FindName("PART_ValueBar");
			bar.ValueBarHeight = 8;
			App.Root.UpdateLayout();
			Assert.AreEqual(8d, fill.ActualHeight, 1);
			Assert.AreEqual(new CornerRadius(radius), fill.CornerRadius);
		}

		[UITestMethod]
		public void StorageRing_SwitchesStrokesAtEndpoints()
		{
			var ring = new StorageRing { Width = 80, Height = 80, Value = 50 };
			var template = Mount(ring);
			var fill = (RingShape)template.FindName("PART_ValueRingShape");
			var track = (RingShape)template.FindName("PART_TrackRingShape");

			ring.Value = ring.Minimum;
			Assert.AreEqual(0d, fill.StrokeThickness);
			Assert.IsGreaterThan(0d, track.StrokeThickness);

			ring.Value = ring.Maximum;
			Assert.IsGreaterThan(0d, fill.StrokeThickness);
			Assert.AreEqual(0d, track.StrokeThickness);

			ring.Value = 50;
			Assert.AreEqual(ring.ValueRingThickness, fill.StrokeThickness);
			Assert.AreEqual(ring.TrackRingThickness, track.StrokeThickness);
		}

		[UITestMethod]
		[DataRow(0d, 360d, 90d, 270d)]
		[DataRow(-90d, 90d, -45d, 45d)]
		public void StorageRing_MapsRangeToArc(double start, double end, double first, double second)
		{
			var ring = new StorageRing
			{
				Width = 80,
				Height = 80,
				MinAngle = start,
				MaxAngle = end,
				Minimum = 10,
				Maximum = 90,
				Value = 30,
			};
			var fill = (RingShape)Mount(ring).FindName("PART_ValueRingShape");
			Assert.AreEqual(25d, ring.Percent);
			Assert.AreEqual(start, fill.StartAngle);
			Assert.AreEqual(first, fill.EndAngle);

			ring.Value = 70;
			App.Root.UpdateLayout();
			Assert.AreEqual(75d, ring.Percent);
			Assert.AreEqual(second, fill.EndAngle);
			Assert.IsNotNull(fill.Data);
		}

		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_UpdatesShapeAfterTemplateApplication()
		{
			var bar = new StorageBar { ValueBarHeight = 8, BarShape = BarShapes.Round };
			var fill = (Border)Mount(bar).FindName("PART_ValueBar");
			bar.BarShape = BarShapes.Flat;
			Assert.AreEqual(new CornerRadius(0), fill.CornerRadius);
		}

		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_UpdatesFillWhenRangeChanges()
		{
			var bar = new StorageBar { Width = 200, Padding = new Thickness(0), Maximum = 100, Value = 50 };
			var fill = (Border)Mount(bar).FindName("PART_ValueBar");
			bar.Maximum = 200;
			App.Root.UpdateLayout();
			Assert.AreEqual(25d, bar.Percent);
			Assert.AreEqual(50d, fill.ActualWidth, 1);

			bar.Minimum = -100;
			App.Root.UpdateLayout();
			Assert.AreEqual(50d, bar.Percent);
			Assert.AreEqual(100d, fill.ActualWidth, 1);
		}

		[UITestMethod]
		public void StorageRing_UpdatesArcWhenRangeChanges()
		{
			var ring = new StorageRing { Maximum = 100, Value = 50 };
			var fill = (RingShape)Mount(ring).FindName("PART_ValueRingShape");
			ring.Maximum = 200;
			Assert.AreEqual(25d, ring.Percent);
			Assert.AreEqual(90d, fill.EndAngle);

			ring.Minimum = -100;
			Assert.AreEqual(50d, ring.Percent);
			Assert.AreEqual(180d, fill.EndAngle);
		}

		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_ShowsEmptyTrackAndRecoversFromEmptyRange()
		{
			var bar = new StorageBar { Width = 200, Minimum = 10, Maximum = 10, Value = 10 };
			var fill = (Border)Mount(bar).FindName("PART_ValueBar");
			Assert.AreEqual(0d, bar.Percent);
			Assert.AreEqual(Visibility.Collapsed, fill.Visibility);

			bar.Maximum = 110;
			bar.Value = 60;
			App.Root.UpdateLayout();
			Assert.AreEqual(50d, bar.Percent);
			Assert.AreEqual(Visibility.Visible, fill.Visibility);
		}

		[UITestMethod]
		public void StorageRing_UpdatesStrokeAndSizeAfterLayout()
		{
			var ring = new StorageRing { Width = 80, Height = 80, Value = 50 };
			var template = Mount(ring);
			var fill = (RingShape)template.FindName("PART_ValueRingShape");
			var track = (RingShape)template.FindName("PART_TrackRingShape");
			var initialWidth = fill.ActualWidth;

			ring.ValueRingThickness = 6;
			ring.TrackRingThickness = 3;
			ring.Width = 48;
			App.Root.UpdateLayout();
			Assert.AreEqual(6d, fill.StrokeThickness);
			Assert.AreEqual(3d, track.StrokeThickness);
			Assert.IsGreaterThan(0d, fill.ActualWidth);
			Assert.IsLessThan(initialWidth, fill.ActualWidth);
		}

		[UITestMethod]
		public void StorageRing_UsesAnEmptyArcForAnEmptyRange()
		{
			var ring = new StorageRing { Minimum = 10, Maximum = 10, Value = 10 };
			var fill = (RingShape)Mount(ring).FindName("PART_ValueRingShape");
			Assert.AreEqual(0d, ring.Percent);
			Assert.AreEqual(0d, ring.ValueAngle);
			Assert.AreEqual(0d, fill.StrokeThickness);
		}

		[UITestMethod]
		[DynamicWindowsRuntimeCast(typeof(Border))]
		public void StorageBar_TapersOnlyTheShortSegmentNearEndpoints()
		{
			var bar = new StorageBar { Width = 240, Value = 1, ValueBarHeight = 8, TrackBarHeight = 4 };
			var template = Mount(bar);
			var fill = (Border)template.FindName("PART_ValueBar");
			var track = (Border)template.FindName("PART_TrackBar");
			Assert.IsGreaterThan(0d, fill.Height);
			Assert.IsLessThan(bar.ValueBarHeight, fill.Height);
			Assert.AreEqual(bar.TrackBarHeight, track.Height);

			bar.Value = 99;
			Assert.AreEqual(bar.ValueBarHeight, fill.Height);
			Assert.IsGreaterThan(0d, track.Height);
			Assert.IsLessThan(bar.TrackBarHeight, track.Height);
		}

		[UITestMethod]
		public void StorageRing_RecalculatesArcWhenAnglesChange()
		{
			var ring = new StorageRing { Width = 80, Height = 80, Value = 50 };
			var fill = (RingShape)Mount(ring).FindName("PART_ValueRingShape");
			ring.MinAngle = -90;
			ring.MaxAngle = 180;
			Assert.AreEqual(-90d, fill.StartAngle);
			Assert.AreEqual(45d, fill.EndAngle);
		}

		[UITestMethod]
		public void StorageBar_UpdatesStateWhenThresholdsChange()
		{
			var bar = new StorageBar { Value = 50 };
			var states = GetControlStates(Mount(bar));
			Assert.AreEqual("Safe", states.CurrentState.Name);
			bar.PercentCaution = 50;
			Assert.AreEqual("Caution", states.CurrentState.Name);
			bar.PercentCritical = 50;
			Assert.AreEqual("Critical", states.CurrentState.Name);
		}

		[UITestMethod]
		public void StorageRing_UpdatesStateWhenThresholdsChange()
		{
			var ring = new StorageRing { Value = 50 };
			var states = GetControlStates(Mount(ring));
			Assert.AreEqual("Safe", states.CurrentState.Name);
			ring.PercentCaution = 50;
			Assert.AreEqual("Caution", states.CurrentState.Name);
			ring.PercentCritical = 50;
			Assert.AreEqual("Critical", states.CurrentState.Name);
		}

		[UITestMethod]
		public Task StorageBar_RespondsAfterReload() => VerifyReloadAsync(new StorageBar());

		[UITestMethod]
		public Task StorageRing_RespondsAfterReload() => VerifyReloadAsync(new StorageRing());

		private static async Task VerifyReloadAsync(RangeBase control)
		{
			var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			control.Unloaded += (_, _) => unloaded.TrySetResult();
			Mount(control);
			App.Root.Children.Remove(control);
			await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(3));

			var states = GetControlStates(Mount(control));
			await SetEnabledAsync(control, false);
			Assert.AreEqual("Disabled", states.CurrentState.Name);
		}

		[UITestMethod]
		public Task StorageBar_UpdatesWarningStates() =>
			VerifyWarningStatesAsync(new StorageBar { PercentCaution = 60, PercentCritical = 80 });

		[UITestMethod]
		public Task StorageRing_UpdatesWarningStates() =>
			VerifyWarningStatesAsync(new StorageRing { PercentCaution = 60, PercentCritical = 80 });

		private static async Task VerifyWarningStatesAsync(RangeBase control)
		{
			var states = GetControlStates(Mount(control));

			control.Value = 59;
			Assert.AreEqual("Safe", states.CurrentState.Name);
			control.Value = 60;
			Assert.AreEqual("Caution", states.CurrentState.Name);
			control.Value = 80;
			Assert.AreEqual("Critical", states.CurrentState.Name);

			await SetEnabledAsync(control, false);
			Assert.AreEqual("Disabled", states.CurrentState.Name);
			control.Value = 10;
			Assert.AreEqual("Disabled", states.CurrentState.Name);
			await SetEnabledAsync(control, true);
			Assert.AreEqual("Safe", states.CurrentState.Name);
		}

		private static VisualStateGroup GetControlStates(FrameworkElement template) =>
			VisualStateManager.GetVisualStateGroups(template).Single(group => group.Name == "ControlStates");

		private static async Task SetEnabledAsync(RangeBase control, bool enabled)
		{
			var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			control.IsEnabledChanged += (_, _) => changed.TrySetResult();
			control.IsEnabled = enabled;
			await changed.Task.WaitAsync(TimeSpan.FromSeconds(3));
		}

		[DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private static FrameworkElement Mount(RangeBase control)
		{
			App.Root.Children.Clear();
			App.Root.Children.Add(control);
			App.Root.UpdateLayout();
			Assert.IsGreaterThan(0d, control.ActualWidth);
			return (FrameworkElement)VisualTreeHelper.GetChild(control, 0);
		}
	}
}
