// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class SelectionTests
	{
		private const int FileCount = 2000;
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(SelectionTests));
			for (var i = 1; i <= FileCount; i++)
				File.WriteAllText(Path.Combine(testFolderPath, $"sel-{i:D4}.txt"), string.Empty);
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestInitialize]
		public void Initialize()
		{
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.WaitForCondition(() => TestHelper.GetStatusBarCount("DirectoryItemCount") == FileCount, $"the folder to list {FileCount} items");
		}

		[TestCleanup]
		public void Cleanup()
			=> TestHelper.SendEscKey();

		/// <summary>
		/// Tests select all, Ctrl-click, Shift range and invert selection against the status bar count
		/// and the selection state of the rows themselves.
		/// </summary>
		[TestMethod]
		public void TestSelection()
		{
			TestHelper.ClickElementByName("sel-0001.txt");
			TestHelper.WaitForSelectedCount(1, "A click");

			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_A);
			TestHelper.WaitForSelectedCount(FileCount, "Select all");

			// Shift range from a clicked row; another row than the first click, so the two clicks
			// can't count as a double click that opens the file
			TestHelper.ClickElementByName("sel-0002.txt");
			TestHelper.ClickElementByName("sel-0011.txt", "shift");
			TestHelper.WaitForSelectedCount(10, "A Shift range of 10 rows");
			AssertSelectedRows(i => i is >= 2 and <= 11, "The Shift range");

			// Ctrl-click removes one row and adds another, so the count stays 10
			TestHelper.ClickElementByName("sel-0005.txt", "ctrl");
			TestHelper.ClickElementByName("sel-0015.txt", "ctrl");
			static bool IsPicked(int i) => i is >= 2 and <= 11 && i != 5 || i == 15;
			AssertSelectedRows(IsPicked, "Ctrl-clicking one row off and one on");
			TestHelper.WaitForSelectedCount(10, "Ctrl-clicking one row off and one on");

			TestHelper.RunCommand("Invert selected items");
			TestHelper.WaitForSelectedCount(FileCount - 10, "Invert selection");
			AssertSelectedRows(i => !IsPicked(i), "The inverted selection");

			TestHelper.RunCommand("Clear selected items");
			TestHelper.WaitForSelectedCount(0, "Clear selection");
		}

		/// <summary>
		/// Tests that the selection matches the files after rows are recycled by going far away
		/// and back: no selection carried over to other files, none lost. The selection checkboxes
		/// are hidden from UI Automation, so the rows' own selection state is checked.
		/// </summary>
		[TestMethod]
		public void TestSelectionOnRecycledRows()
		{
			TestHelper.ClickElementByName("sel-0001.txt");
			TestHelper.ClickElementByName("sel-0003.txt", "ctrl");
			TestHelper.ClickElementByName("sel-0006.txt", "ctrl");
			TestHelper.WaitForSelectedCount(3, "Ctrl-clicking three rows");

			// Go to the far end and back with Ctrl+End and Ctrl+Home, which move the focus but not the selection, so the rows are reused for other files and then for these
			for (var i = 0; i < 2; i++)
			{
				MoveFocusUntilShown(VIRTUAL_KEY.VK_END, $"sel-{FileCount:D4}.txt");
				AssertSelectedRows(IsCtrlPicked, "After going to the end");

				MoveFocusUntilShown(VIRTUAL_KEY.VK_HOME, "sel-0001.txt");
				AssertSelectedRows(IsCtrlPicked, "After going back");
			}

			TestHelper.WaitForSelectedCount(3, "Going to the end and back");
		}

		private static bool IsCtrlPicked(int i)
			=> i is 1 or 3 or 6;

		/// <summary>
		/// Checks each visible row's selection state against the expected state for its file number.
		/// </summary>
		private static void AssertSelectedRows(Func<int, bool> isExpectedSelected, string description)
		{
			string wrongRows = null;
			TestHelper.WaitForCondition(() =>
			{
				var rows = TestHelper.GetItemRows("sel-");
				var wrong = rows.Where(row => isExpectedSelected(int.Parse(row.Name[4..8])) != TestHelper.IsSelected(row.Row)).Select(row => row.Name).ToList();
				wrongRows = string.Join(", ", wrong);
				return rows.Count > 15 && wrong.Count == 0;
			}, () => $"{description}: every visible row to have the expected selection (wrong: {wrongRows})");
		}

		/// <summary>
		/// Presses Ctrl and the key in the file list until the item is shown.
		/// </summary>
		private static void MoveFocusUntilShown(VIRTUAL_KEY key, string name)
			=> TestHelper.WaitForCondition(() =>
			{
				if (TestHelper.GetItemNames(name).Count > 0)
					return true;

				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, key);
				return false;
			}, $"'{name}' to come into view");
	}
}
