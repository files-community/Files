// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class TabTests
	{
		private static string testFolderPath;
		private int initialTabCount;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(TabTests));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "tab-First"));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "tab-Second"));
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		// The app always has a tab, but the tab strip can be briefly missing from the UI tree
		[TestInitialize]
		public void Initialize()
			=> TestHelper.WaitForCondition(() => (initialTabCount = GetTabCount()) > 0, "the tab strip");

		/// <summary>
		/// Closes the tabs a failed test left open, back to the count at its start. The last tab is
		/// never closed, since that would close the app.
		/// </summary>
		[TestCleanup]
		public void Cleanup()
		{
			while (GetTabCount() is var count && count > initialTabCount && count > 1)
			{
				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_W);
				WaitForTabCount(count - 1, "Closing a tab the test left open");
			}
		}

		/// <summary>
		/// Tests new, duplicate, close and reopen tab: the tab count after each step, and that
		/// each tab keeps its own folder when switching between them.
		/// </summary>
		[TestMethod]
		public void TestTabs()
		{
			var firstPath = Path.Combine(testFolderPath, "tab-First");
			var secondPath = Path.Combine(testFolderPath, "tab-Second");
			TestHelper.NavigateToPath(firstPath);

			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_T);
			WaitForTabCount(initialTabCount + 1, "New tab");
			TestHelper.NavigateToPath(secondPath);

			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_K);
			WaitForTabCount(initialTabCount + 2, "Duplicate tab");
			WaitForTabsOf("tab-Second", 2, "Duplicate tab");

			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_W);
			WaitForTabCount(initialTabCount + 1, "Close tab");
			WaitForTabsOf("tab-Second", 1, "Close tab");

			// Reopen from the other tab, so a duplicate of the current tab can't pass as the reopened one
			SelectTab("tab-First");
			TestHelper.WaitForCurrentPath(firstPath, "Switching to the first tab");
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_T);
			WaitForTabCount(initialTabCount + 2, "Reopen closed tab");
			WaitForTabsOf("tab-Second", 2, "Reopen closed tab");
			TestHelper.WaitForCurrentPath(secondPath, "The reopened tab");

			// Each tab keeps its own folder
			SelectTab("tab-First");
			TestHelper.WaitForCurrentPath(firstPath, "Switching to the first tab");
			SelectTab("tab-Second");
			TestHelper.WaitForCurrentPath(secondPath, "Switching to the second tab");

			// Close the tabs this test opened
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_W);
			WaitForTabCount(initialTabCount + 1, "Closing the reopened tab");
			SelectTab("tab-Second");
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_W);
			WaitForTabCount(initialTabCount, "Closing the new tab");
			TestHelper.WaitForCurrentPath(firstPath, "The remaining tab");
		}

		/// <summary>
		/// Clicks the first tab whose header shows the folder name. The breadcrumb bar shows the same
		/// name, so the tab is found among the tab items rather than by name alone.
		/// </summary>
		private static void SelectTab(string folderName)
			=> TestHelper.WaitForCondition(() =>
			{
				TestHelper.GetElementsOfType("TabItem").First(tab => tab.Text.Contains(folderName, StringComparison.OrdinalIgnoreCase)).Click();
				return true;
			}, $"the tab of '{folderName}'");

		/// <summary>
		/// Waits until this many tabs show the folder, which tells a duplicated or reopened tab from
		/// the one it came from.
		/// </summary>
		private static void WaitForTabsOf(string folderName, int expected, string description)
			=> TestHelper.WaitForCondition(() => CountTabsOf(folderName) == expected, () => $"{description}: {expected} tabs of '{folderName}' (there are {CountTabsOf(folderName)})");

		private static int CountTabsOf(string folderName)
			=> TestHelper.GetElementsOfType("TabItem").Count(tab => tab.Text.Contains(folderName, StringComparison.OrdinalIgnoreCase));

		private static int GetTabCount()
			=> TestHelper.GetElementsOfType("TabItem").Count;

		private static void WaitForTabCount(int expected, string description)
			=> TestHelper.WaitForCondition(() => GetTabCount() == expected, () => $"{description}: {expected} tabs (there are {GetTabCount()})");
	}
}
