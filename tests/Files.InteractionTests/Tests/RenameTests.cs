// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using System.IO;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class RenameTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(RenameTests));
			File.WriteAllText(Path.Combine(testFolderPath, "ren-file.txt"), "rename me");
			File.WriteAllText(Path.Combine(testFolderPath, "ren-taken.txt"), "already here");
			File.WriteAllText(Path.Combine(testFolderPath, "ren-type.txt"), "change my type");
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
			=> TestHelper.SendEscKey();

		/// <summary>
		/// Tests renaming in the file area: the name is changed on disk and in the list, an invalid
		/// character is refused with a hint, a taken name gets a number added without touching the
		/// other file, and an extension change updates the item's type.
		/// </summary>
		[TestMethod]
		public void TestRename()
		{
			TestHelper.NavigateToPath(testFolderPath);

			// F2 selects the name without the extension, so typing keeps ".txt"
			var renameBox = StartRename("ren-file.txt");
			renameBox.SendKeys("ren-renamed" + Keys.Enter);
			TestHelper.WaitForCondition(() => File.Exists(Path.Combine(testFolderPath, "ren-renamed.txt")) && !File.Exists(Path.Combine(testFolderPath, "ren-file.txt")),
				"'ren-file.txt' to be renamed to 'ren-renamed.txt' on disk");
			TestHelper.WaitForItemNames("ren-", ["ren-renamed.txt", "ren-taken.txt", "ren-type.txt"], "After the rename");

			// A character Windows doesn't allow is dropped while typing, with a hint that the next
			// valid keystroke hides again, so the '?' is typed last
			renameBox = StartRename("ren-renamed.txt");
			renameBox.SendKeys("ren-bad?");
			TestHelper.GetElementById("FileNameTeachingTip");
			TestHelper.WaitForCondition(() => TestHelper.GetElementById("ItemNameTextBox").Text == "ren-bad.txt", "the '?' to be dropped from the typed name");
			TestHelper.SendEscKey();
			TestHelper.WaitUntilElementGoneById("ItemNameTextBox");
			Assert.IsFalse(TestHelper.ElementExistsById("ItemNameTextBox", 0), "Escape did not close the rename box.");
			Assert.IsTrue(File.Exists(Path.Combine(testFolderPath, "ren-renamed.txt")), "Cancelling the rename still changed the name.");

			// A taken name gets a number added, since the shell numbers the name on a clash (FOF_RENAMEONCOLLISION
			// in FileOperationsHelpers), and leaves the other file as it was
			StartRename("ren-renamed.txt");
			TestHelper.SetTextById("ItemNameTextBox", "ren-taken.txt").SendKeys(Keys.Enter);
			TestHelper.WaitForCondition(() => File.Exists(Path.Combine(testFolderPath, "ren-taken (2).txt")), "'ren-renamed.txt' to be renamed to 'ren-taken (2).txt'");
			TestHelper.WaitForItemNames("ren-", ["ren-taken (2).txt", "ren-taken.txt", "ren-type.txt"], "After the clashing rename");
			Assert.AreEqual("rename me", File.ReadAllText(Path.Combine(testFolderPath, "ren-taken (2).txt")), "The clashing rename changed the renamed file.");
			Assert.AreEqual("already here", File.ReadAllText(Path.Combine(testFolderPath, "ren-taken.txt")), "The clashing rename replaced the other file.");

			// Changing the extension asks for confirmation, then the Type column follows the new
			// extension (an unregistered one, which Windows calls "<EXTENSION> File")
			StartRename("ren-type.txt");
			TestHelper.SetTextById("ItemNameTextBox", "ren-type.zzq").SendKeys(Keys.Enter);
			TestHelper.InvokeDialogPrimaryButton("Yes");
			TestHelper.WaitForCondition(() => File.Exists(Path.Combine(testFolderPath, "ren-type.zzq")), "'ren-type.txt' to be renamed to 'ren-type.zzq'");
			TestHelper.WaitForCondition(() => TestHelper.GetRowTexts("ren-type.zzq").Contains("ZZQ File"),
				() => $"the Type column of 'ren-type.zzq' to show 'ZZQ File' (the row shows {string.Join(", ", TestHelper.GetRowTexts("ren-type.zzq"))})");
		}

		/// <summary>
		/// Selects the item and presses F2, returning the inline name box.
		/// </summary>
		private static AppiumElement StartRename(string name)
		{
			TestHelper.ClickElementByName(name);
			TestHelper.WaitForSelectedCount(1, $"Selecting '{name}'");
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_F2);
			return TestHelper.GetElementById("ItemNameTextBox");
		}
	}
}
