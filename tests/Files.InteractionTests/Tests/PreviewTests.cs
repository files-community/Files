// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using OpenQA.Selenium.Appium;
using System;
using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class PreviewTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(PreviewTests));
			var folderPath = Path.Combine(testFolderPath, "prev-0Folder");
			Directory.CreateDirectory(folderPath);
			for (var i = 1; i <= 3; i++)
				File.WriteAllText(Path.Combine(folderPath, $"inner-{i}.txt"), string.Empty);
			File.WriteAllText(Path.Combine(testFolderPath, "prev-a.txt"), "Preview text of A");
			File.WriteAllText(Path.Combine(testFolderPath, "prev-b.txt"), "Preview text of B");

			// A 1x1 PNG
			File.WriteAllBytes(Path.Combine(testFolderPath, "prev-c.png"), Convert.FromBase64String(
				"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="));
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		/// <summary>
		/// Tests the preview pane: a text file shows its text, an image shows a picture, a folder
		/// shows its item count, and after quick selection changes the last selected file is shown.
		/// The pane and its tab are put back as they were.
		/// </summary>
		[TestMethod]
		public void TestPreviewPane()
		{
			TestHelper.NavigateToPath(testFolderPath);
			var paneWasOpen = TestHelper.IsToggledOn(TestHelper.GetElementById("PreviewPane"));
			if (!paneWasOpen)
				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_MENU, VIRTUAL_KEY.VK_I);

			var passed = false;
			try
			{
				GetPaneTab("Preview").Click();

				TestHelper.ClickElementByName("prev-a.txt");
				WaitForText("Preview text of A");

				TestHelper.ClickElementByName("prev-c.png");
				TestHelper.WaitForCondition(ShowsPreviewImage, "the image preview");

				// A folder's preview is its icon; its item count is on the Details tab. The status bar
				// shows "4 items" for the test folder itself
				TestHelper.ClickElementByName("prev-0Folder");
				GetPaneTab("Details").Click();
				WaitForText("3 items");
				GetPaneTab("Preview").Click();

				// Gives the file list the focus back from the pane's tab
				TestHelper.ClickElementByName("prev-0Folder");

				// Two quick steps down from the folder end on prev-b.txt
				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_DOWN);
				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_DOWN);
				WaitForText("Preview text of B");
				Assert.IsFalse(Shows("Preview text of A"), "The preview still shows a file selected before the last one.");
				passed = true;
			}
			finally
			{
				try
				{
					// Details is the pane's default tab
					GetPaneTab("Details").Click();
					if (!paneWasOpen)
						TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_MENU, VIRTUAL_KEY.VK_I);
				}
				catch (Exception) when (!passed)
				{
					// Never hide the test's own failure behind a failure to restore the pane
				}
			}
		}

		// The pane's Details and Preview tabs are radio buttons; the names alone also match other elements
		private static AppiumElement GetPaneTab(string name)
		{
			AppiumElement tab = null;
			TestHelper.WaitForCondition(() => (tab = SessionManager.Session.FindElement(MobileBy.XPath($"//RadioButton[@Name='{name}']"))) is not null, $"the pane's '{name}' tab");
			return tab;
		}

		/// <summary>
		/// Returns whether the preview pane shows a picture. The pane and its parts have no UIA peers,
		/// so its subtree can't be searched on its own; the picture is told from the file area's icons
		/// by where it is: below the pane's tabs and across the pane's center, which is where the Preview
		/// tab starts, since the two tabs are centered together. The 1x1 picture is stretched to the
		/// pane, far larger than any file icon.
		/// </summary>
		private static bool ShowsPreviewImage()
		{
			var tab = SessionManager.Session.FindElement(MobileBy.XPath("//RadioButton[@Name='Preview']"));
			var paneCenterX = tab.Location.X;
			return TestHelper.GetElementsOfType("Image").Any(image => image.Size.Width >= 150 && image.Location.Y > tab.Location.Y
				&& image.Location.X < paneCenterX && image.Location.X + image.Size.Width > paneCenterX);
		}

		private static bool Shows(string text)
			=> SessionManager.Session.FindElements(MobileBy.XPath($"//*[contains(@Name, '{text}')]")).Count > 0;

		private static void WaitForText(string text)
			=> TestHelper.WaitForCondition(() => Shows(text), $"the preview pane to show '{text}'");
	}
}
