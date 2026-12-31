// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using OpenQA.Selenium;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class SortAndGroupTests
	{
		private static string testFolderPath;

		// The eight orders all differ, so each sort command and direction change shows a new order:
		// name 1234 (descending 4321), date 1243 (3421), size 1324 (4231), type 1342 (2431). The
		// extensions aren't registered, so Windows names their types "AAA File" and so on.
		private static readonly (string Name, int Size, DateTime Modified)[] files =
		[
			("sort-1.aaa", 1000, new(2020, 1, 1)),
			("sort-2.ddd", 3000, new(2020, 1, 2)),
			("sort-3.bbb", 2000, new(2020, 1, 4)),
			("sort-4.ccc", 4000, new(2020, 1, 3)),
		];

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(SortAndGroupTests));
			foreach (var (name, size, modified) in files)
			{
				var path = Path.Combine(testFolderPath, name);
				File.WriteAllBytes(path, new byte[size]);
				File.SetLastWriteTime(path, modified);
			}
		}

		// Sorting and grouping are saved for the test folder only, which is deleted
		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		/// <summary>
		/// Tests sorting by name, date modified, size and type in both directions against the order
		/// computed from the files on disk, then grouping by type against the expected group headers.
		/// </summary>
		[TestMethod]
		public void TestSortAndGroup()
		{
			TestHelper.NavigateToPath(testFolderPath);

			// Name ascending is the folder's default order, so it goes last, after an order that differs from it
			var orders = new Dictionary<string, IEnumerable<string>>
			{
				["Sort items by date modified"] = files.OrderBy(file => file.Modified).Select(file => file.Name),
				["Sort items by size"] = files.OrderBy(file => file.Size).Select(file => file.Name),
				["Sort items by type"] = files.OrderBy(file => Path.GetExtension(file.Name)).Select(file => file.Name),
				["Sort items by name"] = files.OrderBy(file => file.Name).Select(file => file.Name),
			};

			Assert.AreEqual(8, orders.Values.SelectMany(order => new[] { string.Join(",", order), string.Join(",", order.Reverse()) }).Distinct().Count(), "The test files don't give eight different orders.");

			foreach (var (command, ascending) in orders)
			{
				TestHelper.RunCommand(command);
				TestHelper.RunCommand("Sort items in ascending order");
				TestHelper.WaitForItemNames("sort-", ascending, $"{command} ascending");
				TestHelper.RunCommand("Sort items in descending order");
				TestHelper.WaitForItemNames("sort-", ascending.Reverse(), $"{command} descending");
			}

			// Group headers follow the type names, in both directions (ascending is the default, so it goes last)
			TestHelper.RunCommand("Group items by type");
			string[] expectedGroups = ["AAA File", "BBB File", "CCC File", "DDD File"];
			TestHelper.RunCommand("Sort groups in descending order");
			WaitForGroups([.. Enumerable.Reverse(expectedGroups)]);
			TestHelper.RunCommand("Sort groups in ascending order");
			WaitForGroups(expectedGroups);
		}

		private static void WaitForGroups(string[] expectedGroups)
			=> TestHelper.WaitForCondition(() => GetGroupNames().SequenceEqual(expectedGroups),
				() => $"the groups [{string.Join(", ", expectedGroups)}] (the file area shows [{string.Join(", ", GetGroupNames())}])");

		private static List<string> GetGroupNames()
		{
			var names = new List<string>();
			foreach (var group in TestHelper.GetElementsOfType("Group"))
			{
				try
				{
					if (group.Text.EndsWith(" File", StringComparison.Ordinal))
						names.Add(group.Text);
				}
				catch (WebDriverException)
				{
					// Recycled between enumeration and read
				}
			}

			return names;
		}
	}
}
