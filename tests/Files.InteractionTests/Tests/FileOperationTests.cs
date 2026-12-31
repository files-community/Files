// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class FileOperationTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
			=> testFolderPath = TestHelper.CreateTestFolder(nameof(FileOperationTests));

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
			=> TestHelper.SendEscKey();

		/// <summary>
		/// Tests copy, paste over existing names, cut and delete with undo on several files at once,
		/// checking the files on disk by hash after each step.
		/// </summary>
		[TestMethod]
		public void TestCopyCutDeleteAndRestore()
		{
			var originalsPath = Path.Combine(testFolderPath, "Originals");
			var copyTargetPath = Path.Combine(testFolderPath, "ops-CopyTarget");
			var moveTargetPath = Path.Combine(testFolderPath, "ops-MoveTarget");
			Directory.CreateDirectory(originalsPath);
			Directory.CreateDirectory(copyTargetPath);
			Directory.CreateDirectory(moveTargetPath);
			foreach (var name in new[] { "ops-a.bin", "ops-b.bin", "ops-c.bin" })
			{
				TestHelper.WriteTestFile(Path.Combine(testFolderPath, name), 256 * 1024);
				File.Copy(Path.Combine(testFolderPath, name), Path.Combine(originalsPath, name));
			}

			// Copy two files into a folder
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.SelectItems("ops-a.bin", "ops-b.bin");
			TestHelper.CopyOrCutSelection(VIRTUAL_KEY.VK_C, "Copying two files");
			PasteInto(copyTargetPath);
			AssertFiles(copyTargetPath, "ops-a.bin", "ops-b.bin");

			// Pasting them again asks about the conflicting names; cancelling leaves the folder as it was.
			// One copy is changed first, so replacing it with the original can't pass as cancelling
			var changedPath = Path.Combine(copyTargetPath, "ops-a.bin");
			TestHelper.WriteTestFile(changedPath, 256 * 1024);
			var changedHash = TestHelper.GetFileHash(changedPath);
			TestHelper.Paste();
			TestHelper.WaitForElementByName("Conflicting file names");
			TestHelper.SendEscKey();
			TestHelper.WaitUntilElementGoneByName("Conflicting file names");
			Assert.IsFalse(TestHelper.ElementExistsByName("Conflicting file names", 0), "Escape did not close the conflicting file names dialog.");

			// A paste that went ahead anyway would write its copies after the dialog closed, so the folder is watched for a moment
			var watchUntil = DateTime.UtcNow + TimeSpan.FromSeconds(3);
			do
			{
				Assert.AreEqual(changedHash, TestHelper.GetFileHash(changedPath), "Cancelling the paste replaced 'ops-a.bin'.");
				CollectionAssert.AreEqual(new[] { "ops-a.bin", "ops-b.bin" }, Directory.GetFiles(copyTargetPath).Select(Path.GetFileName).Order().ToArray(), "Cancelling the paste changed the files in the folder.");
				Thread.Sleep(250);
			}
			while (DateTime.UtcNow < watchUntil);

			// Cut moves the file: gone from the source, identical in the target
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.SelectItems("ops-c.bin");
			TestHelper.CopyOrCutSelection(VIRTUAL_KEY.VK_X, "Cutting a file");
			PasteInto(moveTargetPath);
			AssertFiles(moveTargetPath, "ops-c.bin");
			Assert.IsFalse(File.Exists(Path.Combine(testFolderPath, "ops-c.bin")), "Cut and paste left the source file in place.");

			// Delete sends both files to the Recycle Bin; undo restores them unchanged
			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.SelectItems("ops-a.bin", "ops-b.bin");
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_DELETE);
			TestHelper.InvokeDialogPrimaryButton("Delete");
			TestHelper.WaitForCondition(() => !File.Exists(Path.Combine(testFolderPath, "ops-a.bin")) && !File.Exists(Path.Combine(testFolderPath, "ops-b.bin")),
				"the deleted files to leave the folder");
			TestHelper.WaitForCondition(() => !TestHelper.ElementExistsByName("ops-a.bin", 0), "the deleted file to leave the file list");

			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_Z);
			AssertFiles(testFolderPath, "ops-a.bin", "ops-b.bin");
			TestHelper.WaitForElementByName("ops-a.bin");
		}

		/// <summary>
		/// Opens the folder and pastes into it.
		/// </summary>
		private static void PasteInto(string folderPath)
		{
			TestHelper.NavigateToPath(folderPath);
			TestHelper.Paste();
		}

		/// <summary>
		/// Asserts that the folder holds exactly these files, each identical to its original.
		/// </summary>
		private static void AssertFiles(string folderPath, params string[] names)
		{
			foreach (var name in names)
			{
				var path = Path.Combine(folderPath, name);
				TestHelper.WaitForCondition(() => File.Exists(path), $"'{name}' in '{Path.GetFileName(folderPath)}'");
				Assert.AreEqual(TestHelper.GetFileHash(Path.Combine(testFolderPath, "Originals", name)), TestHelper.GetFileHash(path), $"'{name}' in '{Path.GetFileName(folderPath)}' differs from the original.");
			}

			var actual = Directory.GetFiles(folderPath).Select(Path.GetFileName).Order().ToArray();
			CollectionAssert.AreEqual(names.Order().ToArray(), actual, $"'{Path.GetFileName(folderPath)}' holds other files than expected.");
		}
	}
}
