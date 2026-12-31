// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Files.InteractionTests.Tests
{
	// The toolbar Share command drives ShareItemHelpers.ShareItemsAsync, which crashed under Native AOT.
	[TestClass]
	public sealed class ShareTests
	{
		private static string testFolderPath;

		[ClassInitialize]
		public static void ClassInitialize(TestContext _)
			=> testFolderPath = TestHelper.CreateTestFolder(nameof(ShareTests));

		[ClassCleanup]
		public static void ClassCleanup()
			=> TestHelper.DeleteTestFolder(testFolderPath);

		[TestCleanup]
		public void Cleanup()
		{
			TestHelper.SendEscKey();
		}

		[TestMethod]
		public void TestShareFromToolbar()
		{
			var fileName = CreateTestFile();

			// Select the file so the toolbar's Share command becomes executable
			TestHelper.InvokeButtonByName(fileName);
			TestHelper.InvokeButtonById("InnerNavigationToolbarShareButton");

			Assert.IsTrue(TryCloseShareSheet(out var seenWindows), $"The share window did not open after invoking Share. Foreground windows seen: {seenWindows}");

			Assert.IsTrue(TestHelper.ElementExistsByName(fileName, 10000),
				"Files crashed or stopped responding after invoking Share.");
		}

		private static string CreateTestFile()
		{
			TestHelper.NavigateToPath(testFolderPath);

			var fileName = $"Share {DateTime.UtcNow:yyyyMMddHHmmssfff}.txt";

			TestHelper.InvokeButtonById("InnerNavigationToolbarNewButton");
			TestHelper.InvokeButtonById("File");
			TestHelper.SetTextById("CreateItemDialogNameTextBox", fileName);
			TestHelper.InvokeDialogPrimaryButton("Create");

			// Wait for the dialog to fully close before touching the new item (its name matches the text box)
			TestHelper.WaitUntilElementGoneById("CreateItemDialogNameTextBox");
			TestHelper.WaitForElementByName(fileName);

			return fileName;
		}

		private const uint WM_CLOSE = 0x0010;

		// The share sheet is out-of-process, so it can't be seen via the app's UIA session; instead it's
		// detected as the foreground window and dismissed with WM_CLOSE. Only Explorer's share window is
		// closed, so another app that comes to the front is left alone.
		private static bool TryCloseShareSheet(out string seenWindows)
		{
			HWND shareSheet = default;
			var seen = new HashSet<string>();
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
			while (DateTime.UtcNow < deadline)
			{
				var foreground = PInvoke.GetForegroundWindow();
				var classNameBuffer = new char[256];
				int classNameLength = PInvoke.GetClassName(foreground, classNameBuffer);
				var className = new string(classNameBuffer, 0, classNameLength);
				var processName = GetProcessName(foreground);
				seen.Add($"{className} ({processName})");

				if (!foreground.IsNull && className == "ApplicationFrameWindow" && string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase))
				{
					shareSheet = foreground;
					break;
				}

				Thread.Sleep(200);
			}

			seenWindows = string.Join(", ", seen);
			if (shareSheet.IsNull)
				return false;

			// Let the sheet finish opening before dismissing it, otherwise WM_CLOSE cancels it mid-open
			Thread.Sleep(700);
			PInvoke.PostMessage(shareSheet, WM_CLOSE, default, default);
			return true;
		}

		private static string GetProcessName(HWND window)
		{
			PInvoke.GetWindowThreadProcessId(window, out var processId);
			try
			{
				using var process = System.Diagnostics.Process.GetProcessById((int)processId);
				return process.ProcessName;
			}
			catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
			{
				// No window, or its process already exited
				return "<none>";
			}
		}
	}
}
