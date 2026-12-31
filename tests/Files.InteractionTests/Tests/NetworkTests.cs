// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class NetworkTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
		{
			testFolderPath = TestHelper.CreateTestFolder(nameof(NetworkTests));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "net-0Sub"));
			Directory.CreateDirectory(Path.Combine(testFolderPath, "Copies"));
			TestHelper.WriteTestFile(Path.Combine(testFolderPath, "net-a.bin"), 512 * 1024);
			File.WriteAllText(Path.Combine(testFolderPath, "net-b.txt"), "over the network");
		}

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		/// <summary>
		/// Tests the test folder opened over the \\localhost\C$ share: it lists the same items as the
		/// local folder, and a file copied from it is identical to the original.
		/// </summary>
		[TestMethod]
		public void TestLocalhostShare()
		{
			var sharePath = $@"\\localhost\{testFolderPath[0]}${testFolderPath[2..]}";
			if (!Directory.Exists(sharePath))
			{
				// The administrative share is expected on the hosted CI runners; elsewhere it can be turned off
				var message = $"The share '{sharePath}' can't be reached from this machine.";
				if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
					Assert.Fail(message);
				Assert.Inconclusive(message);
			}

			TestHelper.NavigateToPath(sharePath);
			TestHelper.WaitForItemNames("net-", ["net-0Sub", "net-a.bin", "net-b.txt"], "The share");

			TestHelper.SelectItems("net-a.bin");
			TestHelper.CopyOrCutSelection(VIRTUAL_KEY.VK_C, "Copying from the share");
			TestHelper.NavigateToPath(Path.Combine(testFolderPath, "Copies"));
			TestHelper.Paste();

			var copyPath = Path.Combine(testFolderPath, "Copies", "net-a.bin");
			TestHelper.WaitForCondition(() => File.Exists(copyPath), "the file copied from the share");
			Assert.AreEqual(TestHelper.GetFileHash(Path.Combine(testFolderPath, "net-a.bin")), TestHelper.GetFileHash(copyPath), "The file copied from the share differs from the original.");
		}
	}
}
