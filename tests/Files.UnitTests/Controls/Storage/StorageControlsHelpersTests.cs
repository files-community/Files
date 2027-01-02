// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Files.UnitTests.Controls.Storage
{
	[TestClass]
	public sealed class StorageControlsHelpersTests
	{
		[TestMethod]
		[DataRow(5d, 0d)]
		[DataRow(10d, 0d)]
		[DataRow(30d, 25d)]
		[DataRow(90d, 100d)]
		[DataRow(95d, 100d)]
		public void DoubleToPercentage_NormalizesAndClampsToRange(double value, double expected)
		{
			var actual = StorageControlsHelpers.DoubleToPercentage(value, 10, 90);

			Assert.AreEqual(expected, actual);
		}

		[TestMethod]
		[DataRow(0d, 0d)]
		[DataRow(25d, 50d)]
		[DataRow(100d, 200d)]
		public void PercentageToValue_ScalesFromZero(double percentage, double expected)
		{
			var actual = StorageControlsHelpers.PercentageToValue(percentage, 0, 200);

			Assert.AreEqual(expected, actual);
		}

		[TestMethod]
		[DataRow(-1d, true, 0d)]
		[DataRow(1d, false, 4d)]
		[DataRow(1d, true, 7d)]
		[DataRow(3d, true, 8d)]
		public void CalculateInterpolatedValue_ClampsAndInterpolatesBarHeight(double percent, bool useEasing, double expected)
		{
			var height = StorageControlsHelpers.CalculateInterpolatedValue(0, percent, 2, 0, 8, useEasing);

			Assert.AreEqual(expected, height);
		}

		[TestMethod]
		[DataRow(97d, 8d)]
		[DataRow(99d, 1d)]
		[DataRow(101d, 0d)]
		public void GetThicknessTransition_TapersRingStrokeAtEndOfRange(double percent, double expected)
		{
			var thickness = StorageControlsHelpers.GetThicknessTransition(98, percent, 100, 8, 0, useEasing: true);

			Assert.AreEqual(expected, thickness);
		}

		[TestMethod]
		[DataRow(90d, 98d, 97d)]
		[DataRow(360d, 344d, 346d)]
		public void GetAdjustedAngle_EasesTowardsEitherEndOfTheGap(double start, double end, double expected)
		{
			var angle = StorageControlsHelpers.GetAdjustedAngle(0, 1, 2, start, end, valueAngle: 0, useEasing: true);

			Assert.AreEqual(expected, angle);
		}

		[TestMethod]
		[DataRow(0d, 2d)]
		[DataRow(10d, 0d)]
		public void GapThicknessToAngle_ReturnsZeroForMissingRadiusOrGap(double radius, double thickness)
		{
			Assert.AreEqual(0d, StorageControlsHelpers.GapThicknessToAngle(radius, thickness));
		}

		[TestMethod]
		public void GapThicknessToAngle_HalvesTheAngleWhenRadiusDoubles()
		{
			var angle = StorageControlsHelpers.GapThicknessToAngle(20, 2);
			var largerRingAngle = StorageControlsHelpers.GapThicknessToAngle(40, 2);

			Assert.IsGreaterThan(0d, angle);
			Assert.AreEqual(angle / 2, largerRingAngle, 1e-10);
		}

		[TestMethod]
		[DataRow(-450d, 270d)]
		[DataRow(-360d, 0d)]
		[DataRow(0d, 0d)]
		[DataRow(450d, 90d)]
		public void CalculateModulus_WrapsRingAnglesToOneTurn(double angle, double expected)
		{
			Assert.AreEqual(expected, StorageControlsHelpers.CalculateModulus(angle, 360));
		}

		[TestMethod]
		[DataRow(-90d, 270d, true)]
		[DataRow(360d, 0d, true)]
		[DataRow(0d, 359d, false)]
		[DataRow(90d, 90d, false)]
		public void IsFullCircle_RequiresOneCompleteTurn(double start, double end, bool expected)
		{
			Assert.AreEqual(expected, StorageControlsHelpers.IsFullCircle(start, end));
		}

		[TestMethod]
		[DataRow(-10d, 10d)]
		[DataRow(0d, 10d)]
		[DataRow(50d, 60d)]
		[DataRow(100d, 110d)]
		[DataRow(120d, 110d)]
		public void PercentageToValue_AccountsForMinimumAndClamps(double percentage, double expected)
		{
			Assert.AreEqual(expected, StorageControlsHelpers.PercentageToValue(percentage, 10, 110));
		}

		[TestMethod]
		[DataRow(-80d)]
		[DataRow(-30d)]
		[DataRow(20d)]
		public void PercentageConversion_RoundTripsAcrossZero(double value)
		{
			var percent = StorageControlsHelpers.DoubleToPercentage(value, -80, 20);
			Assert.AreEqual(value, StorageControlsHelpers.PercentageToValue(percent, -80, 20));
		}

		[TestMethod]
		public void DoubleToPercentage_EmptyRangeReturnsZero()
		{
			Assert.AreEqual(0d, StorageControlsHelpers.DoubleToPercentage(10, 10, 10));
		}

		[TestMethod]
		[DataRow(1d, 33.33d)]
		[DataRow(2d, 66.67d)]
		public void DoubleToPercentage_RoundsToTwoDecimalPlaces(double value, double expected)
		{
			Assert.AreEqual(expected, StorageControlsHelpers.DoubleToPercentage(value, 0, 3));
		}

		[TestMethod]
		[DataRow(0d, 90d)]
		[DataRow(0.5d, 180d)]
		[DataRow(1d, 270d)]
		public void GetInterpolatedAngle_UsesStartAngleAsOffset(double fraction, double expected)
		{
			Assert.AreEqual(expected, StorageControlsHelpers.GetInterpolatedAngle(90, 270, fraction));
		}

		[TestMethod]
		public void CalculateModulus_NegativeDivisorStillReturnsPositiveRemainder()
		{
			Assert.AreEqual(270d, StorageControlsHelpers.CalculateModulus(-90, -360));
		}

		[TestMethod]
		[DataRow(0d, 0d, 0d)]
		[DataRow(0.25d, 0.125d, 0.578125d)]
		[DataRow(0.75d, 0.875d, 0.984375d)]
		[DataRow(1d, 1d, 1d)]
		public void EasingFunctions_MapUnitInterval(double fraction, double easeInOut, double easeOut)
		{
			Assert.AreEqual(easeInOut, StorageControlsHelpers.EasingInOutFunction(fraction));
			Assert.AreEqual(easeOut, StorageControlsHelpers.EaseOutCubic(fraction));
		}
	}
}
