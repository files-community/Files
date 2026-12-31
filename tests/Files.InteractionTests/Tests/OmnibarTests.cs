// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using System;
using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class OmnibarTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(OmnibarTests));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "omni-Alpha"));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "omni-Beta"));
			File.WriteAllText(Path.Combine(testFolderPath, "omni-Beta", "omni-needle.txt"), "find me");
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
			=> TestHelper.SendEscKey();

		/// <summary>
		/// Tests the Omnibar's modes: a typed path opens that folder, a path suggestion opens the
		/// suggested folder, a missing path shows an error and stays put, search finds a file in a
		/// subfolder, the command palette runs a command, and Escape leaves the edit box.
		/// </summary>
		[TestMethod]
		public void TestOmnibar()
		{
			// A full path opens the folder with its items
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.WaitForItemNames("omni-", ["omni-Alpha", "omni-Beta"], "Opening the typed path");

			// A partial path suggests only the matching folder; picking it opens it
			var pathBox = TestHelper.OpenOmnibar(Path.Combine(testFolderPath, "omni-Al"), VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_L);
			TestHelper.WaitForCondition(() => GetSuggestions() is { Length: 1 } suggestions && suggestions[0].Contains("omni-Alpha", StringComparison.OrdinalIgnoreCase),
				() => $"only 'omni-Alpha' to be suggested (suggested: {string.Join(", ", GetSuggestions())})");
			pathBox.SendKeys(Keys.Down + Keys.Enter);
			TestHelper.WaitForCurrentPath(Path.Combine(testFolderPath, "omni-Alpha"), "Picking the suggestion");

			// A path that doesn't exist shows an error and keeps the typed path for fixing
			TestHelper.NavigateToPath(testFolderPath);
			var missingPath = Path.Combine(testFolderPath, "omni-Missing");
			TestHelper.OpenOmnibar(missingPath, VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_L).SendKeys(Keys.Enter);
			TestHelper.WaitForElementByName("Invalid item");
			TestHelper.SendEscKey();
			TestHelper.WaitUntilElementGoneByName("Invalid item");
			Assert.IsFalse(TestHelper.ElementExistsByName("Invalid item", 0), "Escape did not close the invalid path error.");
			TestHelper.WaitForCondition(() => TestHelper.GetElementById("PART_TextBox").Text == missingPath, "the path box to keep the missing path");

			// Escape leaves the edit box, showing the folder that is still open. The box stays in the
			// UI tree, so leaving it is seen as it losing focus. A first Escape only closes the
			// suggestions if they are open, so it's pressed until the box loses focus
			TestHelper.WaitForCondition(() =>
			{
				if (!TestHelper.HasKeyboardFocus("PART_TextBox"))
					return true;
				TestHelper.GetElementById("PART_TextBox").SendKeys(Keys.Escape);
				return false;
			}, "Escape to close the path box");
			TestHelper.WaitForCurrentPath(testFolderPath, "Escape in the path box");

			// Search finds the file in a subfolder
			TestHelper.OpenOmnibar("omni-needle", VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_F).SendKeys(Keys.Enter);
			TestHelper.WaitForItemNames("omni-", ["omni-needle.txt"], "The search results");

			// The command palette runs a command by name
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.RunCommand("Create new folder");
			TestHelper.SetTextById("CreateItemDialogNameTextBox", "omni-FromPalette");
			TestHelper.InvokeDialogPrimaryButton("Create");
			TestHelper.WaitForCondition(() => Directory.Exists(Path.Combine(testFolderPath, "omni-FromPalette")), "the command palette's new folder on disk");
		}

		private static string[] GetSuggestions()
			=> [.. TestHelper.GetElementById("PART_SuggestionsListView").FindElements(MobileBy.TagName("ListItem")).Select(item => item.Text)];
	}
}
