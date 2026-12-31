// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class TagTests
	{
		// One of the tags the app comes with
		private const string TagName = "Work";

		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(TagTests));
			foreach (var name in new[] { "tag-1.txt", "tag-2.txt", "tag-3.txt" })
				File.WriteAllText(Path.Combine(testFolderPath, name), name);
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
			=> TestHelper.SendEscKey();

		/// <summary>
		/// Tests tagging two of three files at once: the tag shows on exactly those rows and a tag
		/// search finds exactly those files. Then the tag moves to the third file: it leaves the first
		/// two rows and the search finds only the third.
		/// </summary>
		[TestMethod]
		public void TestAddAndRemoveTag()
		{
			try
			{
				ToggleTag("tag-1.txt", "tag-2.txt");
				WaitForTaggedRows("tag-1.txt", "tag-2.txt");
				SearchTag();
				TestHelper.WaitForItemNames("tag-", ["tag-1.txt", "tag-2.txt"], $"The '{TagName}' tag search");

				// The third file is the proof that the search ran after the tag was removed
				ToggleTag("tag-1.txt", "tag-2.txt");
				ToggleTag("tag-3.txt");
				WaitForTaggedRows("tag-3.txt");
				SearchTag();
				TestHelper.WaitForItemNames("tag-", ["tag-3.txt"], $"The '{TagName}' tag search after moving the tag");
			}
			finally
			{
				// The app's tag database keeps the tags after the files are deleted
				foreach (var name in new[] { "tag-1.txt", "tag-2.txt", "tag-3.txt" })
				{
					TestHelper.NavigateToPath(testFolderPath);
					if (HasTag(name))
						ToggleTag(name);
				}
			}
		}

		/// <summary>
		/// Selects the files and toggles the tag from the Edit tags submenu of their context menu.
		/// </summary>
		private static void ToggleTag(params string[] names)
		{
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.SelectItems(names);
			TestHelper.InvokeItemContextMenuCommand(names[0], "Edit tags", TagName);
		}

		/// <summary>
		/// Waits until exactly these rows of the test folder show the tag.
		/// </summary>
		private static void WaitForTaggedRows(params string[] names)
		{
			string[] all = ["tag-1.txt", "tag-2.txt", "tag-3.txt"];
			TestHelper.WaitForCondition(() => all.All(name => HasTag(name) == names.Contains(name)),
				() => $"the '{TagName}' tag on exactly [{string.Join(", ", names)}] (tagged: [{string.Join(", ", all.Where(HasTag))}])");
		}

		/// <summary>
		/// Searches the test folder for the tag.
		/// </summary>
		private static void SearchTag()
		{
			TestHelper.OpenOmnibar($"tag:{TagName}", VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_F).SendKeys(OpenQA.Selenium.Keys.Enter);
		}

		/// <summary>
		/// Returns whether the row shows the tag pill.
		/// </summary>
		private static bool HasTag(string itemName)
			=> TestHelper.GetRowTexts(itemName).Contains(TagName);
	}
}
