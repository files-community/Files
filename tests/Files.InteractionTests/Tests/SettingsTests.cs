// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class SettingsTests
	{
		private const string ToggleName = "Show extensions for known file types";

		// The settings navigation items use their text as automation ID; each page is told by an
		// element of its content
		private static readonly (string Page, string Content)[] settingsPages =
		[
			("General", "Language"),
			("Appearance", "Theme"),
			("Layout", "Layout type"),
			("Files & folders", ToggleName),
			("Actions", "Add command"),
			("Tags", "New tag"),
			("Developer tools", "Configure the \"Open IDE\" button on the status bar"),
			("Advanced", "Export settings"),
			("About", "Documentation"),
		];

		// The toggle's value before the test changed it, while it may still need to be put back
		private bool? toggleToRestore;

		[TestCleanup]
		public void Cleanup()
		{
			TestHelper.SendEscKey();

			try
			{
				// A failed test must not leave the toggle changed for the next tests
				if (toggleToRestore is { } wasOn)
				{
					if (!TestHelper.ElementExistsById("General", 0))
						OpenSettings();
					OpenPage("Files & folders");
					SetToggle(wasOn);
				}
			}
			finally
			{
				// Nor the Settings tab open
				if (TestHelper.ElementExistsById("General", 0))
					CloseSettings();
			}
		}

		// TODO: Check Settings for accessibility errors with AxeHelper again once https://github.com/CommunityToolkit/Windows/issues/430 is resolved

		/// <summary>
		/// Tests that every settings page opens, and that a changed toggle keeps its new value after
		/// Settings is closed and opened again. The toggle is put back afterwards.
		/// </summary>
		[TestMethod]
		public void TestSettingsPagesAndToggle()
		{
			OpenSettings();
			foreach (var (page, content) in settingsPages)
			{
				OpenPage(page);
				TestHelper.WaitForCondition(() => TestHelper.ElementExistsByName(content, 0), $"the settings page '{page}' to show '{content}'");
			}

			OpenPage("Files & folders");
			var wasOn = IsToggleOn();
			toggleToRestore = wasOn;
			SetToggle(!wasOn);

			CloseSettings();
			OpenSettings();
			OpenPage("Files & folders");
			Assert.AreEqual(!wasOn, IsToggleOn(), $"'{ToggleName}' lost its new value after reopening Settings.");

			// Put back and checked here, so a failure shows in this test; otherwise the cleanup does it
			SetToggle(wasOn);
			toggleToRestore = null;
			CloseSettings();
		}

		/// <summary>
		/// Opens Settings with Ctrl+comma, which opens it in a new tab, so closing that tab can't
		/// close the app.
		/// </summary>
		private static void OpenSettings()
		{
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_OEM_COMMA);
			TestHelper.GetElementById("General");
		}

		private static void CloseSettings()
		{
			// Clicking a settings toggle can leave no element focused, and then the app ignores its hotkeys;
			// clicking a page in the settings sidebar puts the focus back
			OpenPage("General");
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_W);
			TestHelper.WaitUntilElementGoneById("General");
			Assert.IsFalse(TestHelper.ElementExistsById("General", 0), "Settings did not close.");
		}

		// The main sidebar has a "Tags" item too; the settings one is the rightmost
		private static void OpenPage(string automationId)
		{
			OpenQA.Selenium.Appium.AppiumElement GetPage()
				=> SessionManager.Session.FindElements(OpenQA.Selenium.Appium.MobileBy.AccessibilityId(automationId)).OrderBy(element => element.Location.X).Last();

			TestHelper.WaitForCondition(() =>
			{
				if (!TestHelper.IsSelected(GetPage()))
					GetPage().Click();
				return TestHelper.IsSelected(GetPage());
			}, $"the settings page '{automationId}' to open");
		}

		// The settings card shows the same text, so the switch is found by its control type
		private static OpenQA.Selenium.Appium.AppiumElement GetToggle()
			=> SessionManager.Session.FindElement(OpenQA.Selenium.Appium.MobileBy.XPath($"//Button[@Name='{ToggleName}']"));

		private static bool IsToggleOn()
			=> TestHelper.IsToggledOn(GetToggle());

		/// <summary>
		/// Clicks the toggle if it isn't at the value yet, then waits until it shows the value.
		/// </summary>
		private static void SetToggle(bool on)
		{
			if (IsToggleOn() != on)
				GetToggle().Click();
			TestHelper.WaitForCondition(() => IsToggleOn() == on, $"'{ToggleName}' to be {(on ? "on" : "off")}");
		}
	}
}
