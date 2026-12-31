// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class ArchiveTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
			=> testFolderPath = TestHelper.CreateTestFolder(nameof(ArchiveTests));

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
		{
			// Close any menu a failed assertion may have left open
			TestHelper.SendEscKey();
		}

		/// <summary>
		/// Tests creating a zip archive from a folder through the context menu and extracting it
		/// back, verifying the round-tripped files match the originals.
		/// </summary>
		[TestMethod]
		public void TestCompressAndExtractZipArchive()
			=> CompressAndExtractRoundTrip("ZipSource", "zip");

		/// <summary>
		/// Tests the same round trip through the 7z format.
		/// </summary>
		[TestMethod]
		public void TestCompressAndExtractSevenZipArchive()
			=> CompressAndExtractRoundTrip("SevenZipSource", "7z");

		/// <summary>
		/// Tests a 7z archive split into volumes and protected with a password through the Create archive
		/// dialog: the volumes are written and 7-Zip extracts identical files from them with the password.
		/// Then a password zip is extracted in the app: a wrong password is rejected, the right one extracts
		/// identical files. The zip run also puts the dialog's remembered options back to their defaults.
		/// </summary>
		[TestMethod]
		public void TestPasswordAndMultiVolumeArchives()
		{
			const string password = "Files-IT-Pass1";

			// More than one 10 MB volume
			var splitSourcePath = Path.Combine(testFolderPath, "SplitSource");
			Directory.CreateDirectory(splitSourcePath);
			TestHelper.WriteTestFile(Path.Combine(splitSourcePath, "split-big.bin"), 12 * 1024 * 1024);
			TestHelper.WriteTestFile(Path.Combine(splitSourcePath, "split-small.bin"), 4096);

			var lockedSourcePath = Path.Combine(testFolderPath, "LockedSource");
			Directory.CreateDirectory(lockedSourcePath);
			TestHelper.WriteTestFile(Path.Combine(lockedSourcePath, "locked-first.bin"), 64 * 1024);
			TestHelper.WriteTestFile(Path.Combine(lockedSourcePath, "locked-second.bin"), 1024);

			TestHelper.NavigateToPath(testFolderPath);

			// Format .7z is the second entry, the 10 MB volume size the second
			try
			{
				CreateArchiveWithDialog("SplitSource", "Split", formatIndex: 1, splitIndex: 1, password);
			}
			catch
			{
				// Only close the dialog if it's still open, so nothing here can hide the original failure
				if (TestHelper.ElementExistsById("FileNameBox", 0))
					TestHelper.SendEscKey();
				throw;
			}

			// Back to the defaults (.zip, no split), which the dialog remembers for the next time
			CreateArchiveWithDialog("LockedSource", "Locked", formatIndex: 0, splitIndex: 0, password);

			// 7-Zip writes the header into the last volume
			var firstVolumePath = Path.Combine(testFolderPath, "Split.7z.001");
			var lastVolumePath = Path.Combine(testFolderPath, "Split.7z.002");
			TestHelper.WaitForCondition(() => File.Exists(lastVolumePath), "the second volume of 'Split.7z'", 60);
			WaitForFileToBeWritten(firstVolumePath);
			WaitForFileToBeWritten(lastVolumePath);

			var lockedArchiveName = "Locked.zip";
			TestHelper.WaitForElementByName(lockedArchiveName);
			WaitForFileToBeWritten(Path.Combine(testFolderPath, lockedArchiveName));

			// Extract here asks for the password; a wrong one keeps the dialog open and shows the
			// error text, which is collapsed (absent from the UIA tree) until then
			TestHelper.InvokeItemContextMenuCommand(lockedArchiveName, "Extract", "Extract here");
			TestHelper.SetPasswordById("Password", "wrong password");
			TestHelper.InvokeDialogPrimaryButton("Extract");
			TestHelper.GetElementById("WrongPasswordMessage");
			Assert.IsFalse(File.Exists(Path.Combine(testFolderPath, "locked-first.bin")), "A wrong password extracted files.");

			TestHelper.SetPasswordById("Password", password);
			TestHelper.InvokeDialogPrimaryButton("Extract");
			TestHelper.WaitUntilElementGoneById("Password");

			// The entries are stored relative to the compressed folder, so they land in the current folder
			TestHelper.AssertSameFiles(lockedSourcePath, testFolderPath, "The password zip");

			// The volumes are checked with 7-Zip itself, since the app does not open .001 files
			var sevenZipPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
			if (!File.Exists(sevenZipPath))
			{
				// The hosted CI runners come with 7-Zip
				var message = $"7-Zip is not installed at '{sevenZipPath}', so the split archive was created but not verified.";
				if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
					Assert.Fail(message);
				Assert.Inconclusive(message);
			}

			// A wrong password must fail, which proves the volumes are really encrypted
			Assert.AreNotEqual(0, RunSevenZip(sevenZipPath, $"t \"{firstVolumePath}\" -pwrong"), "7-Zip read the split archive with a wrong password, so it is not encrypted.");

			var splitOutputPath = Path.Combine(testFolderPath, "SplitOutput");
			Assert.AreEqual(0, RunSevenZip(sevenZipPath, $"x \"{firstVolumePath}\" -o\"{splitOutputPath}\" -p{password} -y"), "7-Zip could not extract the split, password protected archive.");

			TestHelper.AssertSameFiles(splitSourcePath, splitOutputPath, "The split 7z archive");
		}

		/// <summary>
		/// Tests cancelling an extraction from the status center: it stops before every file is written,
		/// and each file it did write matches its original.
		/// </summary>
		[TestMethod]
		public void TestCancelExtraction()
		{
			// Cancelling takes effect between files, so the archive holds many of them: enough that the
			// extraction, which costs mostly per file, is still running when the cancel lands
			const int fileCount = 12000;
			var sourcePath = Path.Combine(testFolderPath, "CancelSource");
			Directory.CreateDirectory(sourcePath);
			for (var i = 0; i < fileCount; i++)
				TestHelper.WriteTestFile(Path.Combine(sourcePath, $"cancel-{i:D5}.bin"), 16 * 1024);

			TestHelper.NavigateToPath(testFolderPath);
			TestHelper.InvokeItemContextMenuCommand("CancelSource", "Compress", "Create CancelSource.zip");
			var archivePath = Path.Combine(testFolderPath, "CancelSource.zip");
			TestHelper.WaitForElementByName("CancelSource.zip");
			WaitForFileToBeWritten(archivePath);

			// Move the originals aside so "Extract to CancelSource\" gets a new, empty folder
			var originalsPath = Path.Combine(testFolderPath, "CancelOriginals");
			Directory.Move(sourcePath, originalsPath);
			var outputPath = sourcePath;
			TestHelper.InvokeItemContextMenuCommand("CancelSource.zip", "Extract", "Extract to CancelSource\\");
			// Cancel is in the card's More options menu, which is only there while the card can be cancelled
			TestHelper.InvokeButtonById("ShowStatusCenterButton");
			TestHelper.InvokeButtonById("MoreOptionsButton");
			TestHelper.InvokeButtonById("CancelItemButton");

			// The card turns into a canceled card once the extraction stopped
			TestHelper.WaitForCondition(() => SessionManager.Session.FindElements(OpenQA.Selenium.Appium.MobileBy.XPath("//*[starts-with(@Name, 'Canceled extracting')]")).Count > 0,
				"the status center to show the canceled extraction");
			TestHelper.SendEscKey();

			// An extraction that went on behind the canceled card would keep adding files, so the folder is watched for a moment
			string[] GetExtractedFiles() => Directory.Exists(outputPath) ? Directory.GetFiles(outputPath, "*", SearchOption.AllDirectories) : [];
			var extractedFiles = GetExtractedFiles();
			Thread.Sleep(3000);
			Assert.AreEqual(extractedFiles.Length, GetExtractedFiles().Length, "Files were still being extracted after the extraction was canceled.");
			Assert.IsTrue(extractedFiles.Length < fileCount, $"The canceled extraction still wrote all {fileCount} files.");
			foreach (var extractedFile in extractedFiles)
				Assert.AreEqual(TestHelper.GetFileHash(Path.Combine(originalsPath, Path.GetFileName(extractedFile))), TestHelper.GetFileHash(extractedFile), $"'{extractedFile}' was left half written.");
		}

		private static void CompressAndExtractRoundTrip(string sourceFolderName, string extension)
		{
			var sourceFolderPath = Path.Combine(testFolderPath, sourceFolderName);
			var archiveName = $"{sourceFolderName}.{extension}";
			var archivePath = Path.Combine(testFolderPath, archiveName);

			// Per-format file names: both formats extract into the shared test folder, so
			// identical names would collide with a replace prompt on the second run.
			// Binary content of different sizes, so the hash check catches truncated or swapped files.
			Directory.CreateDirectory(sourceFolderPath);
			TestHelper.WriteTestFile(Path.Combine(sourceFolderPath, $"{extension}-first.bin"), 300 * 1024);
			TestHelper.WriteTestFile(Path.Combine(sourceFolderPath, $"{extension}-second.bin"), 1024);
			TestHelper.NavigateToPath(testFolderPath);

			// Compress: right-click the folder and pick Compress → Create <name>.<extension>
			TestHelper.InvokeItemContextMenuCommand(sourceFolderName, "Compress", $"Create {archiveName}");

			// The archive lands on disk and shows up in the file area once compression completes
			TestHelper.WaitForCondition(() => File.Exists(archivePath), $"the archive '{archiveName}' to be created");
			TestHelper.WaitForElementByName(archiveName);
			WaitForFileToBeWritten(archivePath);

			// Extract: right-click the archive and pick Extract → Extract here. The originals
			// stay inside the source subfolder, so the extracted files at the folder root are
			// unambiguously the archive's content.
			TestHelper.InvokeItemContextMenuCommand(archiveName, "Extract", "Extract here");

			// A single compressed folder is stored as entries relative to the folder itself, so
			// "Extract here" lands the files directly in the current folder
			foreach (var sourceFile in Directory.GetFiles(sourceFolderPath))
			{
				var extractedFilePath = Path.Combine(testFolderPath, Path.GetFileName(sourceFile));
				TestHelper.WaitForCondition(() => File.Exists(extractedFilePath), $"'{Path.GetFileName(sourceFile)}' to be extracted");
				Assert.AreEqual(TestHelper.GetFileHash(sourceFile), TestHelper.GetFileHash(extractedFilePath), $"The extracted file '{Path.GetFileName(sourceFile)}' does not match the original.");
			}

			// The extracted files also show up in the file area
			TestHelper.WaitForElementByName($"{extension}-first.bin");
		}

		/// <summary>
		/// Compresses a folder through Compress → Create archive, setting the dialog's name, format,
		/// splitting size and password. Format and split are picked by their position in the list,
		/// and checked by the label they show.
		/// </summary>
		private static void CreateArchiveWithDialog(string sourceFolderName, string archiveName, int formatIndex, int splitIndex, string password)
		{
			TestHelper.InvokeItemContextMenuCommand(sourceFolderName, "Compress", "Create archive");
			TestHelper.SetTextById("FileNameBox", archiveName);

			// Splitting can only be set while 7z is picked, and the dialog remembers it for both formats
			SelectComboBoxIndex("FileFormatSelector", 1, ".7z");
			SelectComboBoxIndex("SplittingSizeSelector", splitIndex, splitIndex == 0 ? "split" : "10");
			SelectComboBoxIndex("FileFormatSelector", formatIndex, formatIndex == 0 ? ".zip" : ".7z");

			// The encryption expander holds the password box
			if (!TestHelper.ElementExistsById("PasswordBox", 500))
				TestHelper.InvokeButtonByName("Encryption");
			TestHelper.SetPasswordById("PasswordBox", password);

			TestHelper.InvokeDialogPrimaryButton("Create");
			TestHelper.WaitUntilElementGoneById("FileNameBox");
		}

		/// <summary>
		/// Selects a combo box entry with the keyboard, then checks the combo box shows the expected label.
		/// </summary>
		private static void SelectComboBoxIndex(string automationId, int index, string expectedLabel)
		{
			var comboBox = TestHelper.GetElementById(automationId);
			comboBox.SendKeys(OpenQA.Selenium.Keys.Home);
			for (var i = 0; i < index; i++)
				comboBox.SendKeys(OpenQA.Selenium.Keys.Down);

			TestHelper.WaitForCondition(() => TestHelper.GetElementById(automationId).Text.Contains(expectedLabel, StringComparison.OrdinalIgnoreCase),
				() => $"'{automationId}' to show '{expectedLabel}' (it shows '{TestHelper.GetElementById(automationId).Text}')");
		}

		/// <summary>
		/// Waits until a file the app is writing in the background stops growing and can be opened
		/// without sharing, which fails while the writer still holds it open.
		/// </summary>
		private static void WaitForFileToBeWritten(string path)
		{
			long lastSize = -1;
			TestHelper.WaitForCondition(() =>
			{
				var size = new FileInfo(path).Length;
				var settled = size > 0 && size == lastSize;
				lastSize = size;
				if (!settled)
				{
					Thread.Sleep(700);
					return false;
				}

				using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
				return true;
			}, $"'{Path.GetFileName(path)}' to be completely written", 120);
		}

		/// <summary>
		/// Runs 7-Zip with the given arguments, without its output and progress, and returns its exit code.
		/// </summary>
		private static int RunSevenZip(string sevenZipPath, string arguments)
		{
			using var process = Process.Start(new ProcessStartInfo(sevenZipPath, $"{arguments} -bso0 -bsp0") { CreateNoWindow = true });
			if (!process.WaitForExit(60000))
			{
				process.Kill();
				Assert.Fail($"7-Zip did not finish within 60 seconds: 7z {arguments}");
			}

			return process.ExitCode;
		}
	}
}
