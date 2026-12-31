// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class LayoutTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(LayoutTests));
			var subFolderPath = Path.Combine(testFolderPath, "lay-0Folder", "lay-Sub");
			Directory.CreateDirectory(subFolderPath);
			File.WriteAllText(Path.Combine(testFolderPath, "lay-a.txt"), "a");
			File.WriteAllText(Path.Combine(testFolderPath, "lay-b.txt"), "b");
			File.WriteAllText(Path.Combine(testFolderPath, "lay-0Folder", "lay-child-1.txt"), "1");
			File.WriteAllText(Path.Combine(testFolderPath, "lay-0Folder", "lay-child-2.txt"), "2");
			File.WriteAllText(Path.Combine(subFolderPath, "lay-deep.txt"), "deep");
		}

		// The layout is saved for the test folder only, which is deleted
		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		/// <summary>
		/// Tests switching the same folder through Details, List, Cards and Grid, which must all show
		/// the same items, each with a row shape not seen in an earlier layout (so a switch that does
		/// nothing fails), then Columns, where each opened folder adds a column with its items.
		/// </summary>
		[TestMethod]
		public void TestLayouts()
		{
			TestHelper.NavigateToPath(testFolderPath);
			string[] items = ["lay-0Folder", "lay-a.txt", "lay-b.txt"];
			var seenRowSizes = new List<Size>();

			foreach (var (key, layout) in new[] { (VIRTUAL_KEY.VK_1, "Details"), (VIRTUAL_KEY.VK_2, "List"), (VIRTUAL_KEY.VK_3, "Cards"), (VIRTUAL_KEY.VK_4, "Grid") })
			{
				TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, key);
				TestHelper.WaitForItemNames("lay-", items, $"The {layout} layout");

				var rowSize = Size.Empty;
				TestHelper.WaitForCondition(() =>
				{
					rowSize = TestHelper.GetItemRows("lay-a.txt").Single(row => row.Name == "lay-a.txt").Row.Size;
					return !seenRowSizes.Contains(rowSize);
				}, () => $"The {layout} layout: the row of 'lay-a.txt' to take a new shape (it is {rowSize.Width}x{rowSize.Height}; earlier layouts: {string.Join(", ", seenRowSizes.Select(size => $"{size.Width}x{size.Height}"))})");
				seenRowSizes.Add(rowSize);
			}

			// Columns: opening a folder adds a column with its items
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_5);
			TestHelper.WaitForItemNames("lay-", items, "The Columns layout");

			TestHelper.ClickElementByName("lay-0Folder");
			TestHelper.WaitForItemNames("lay-", [.. items, "lay-Sub", "lay-child-1.txt", "lay-child-2.txt"], "Columns after opening 'lay-0Folder'");

			TestHelper.ClickElementByName("lay-Sub");
			TestHelper.WaitForItemNames("lay-", [.. items, "lay-Sub", "lay-child-1.txt", "lay-child-2.txt", "lay-deep.txt"], "Columns after opening 'lay-Sub'");
		}
	}
}
