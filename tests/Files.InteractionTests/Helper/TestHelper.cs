// Copyright (c) Files Community
// Licensed under the MIT License.

using OpenQA.Selenium.Appium;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Files.InteractionTests.Helper
{
	/// <summary>
	/// Helpers for the interaction tests, which assume:
	/// <list type="bullet">
	/// <item>the app's UI is in English, since elements are found by their English names;</item>
	/// <item>a 1920x1080 screen with the app window maximized, since some checks rely on element sizes;</item>
	/// <item>the system clipboard may be overwritten, since the copy and paste tests use it;</item>
	/// <item>a FilesDev package is installed: SessionManager starts the first of its FilesAppIDs found
	/// on the machine, and there's no setting to pick another app.</item>
	/// </list>
	/// </summary>
	public static class TestHelper
	{
		private static readonly TimeSpan DefaultFindTimeout = TimeSpan.FromSeconds(20);
		private static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromMilliseconds(500);

		/// <summary>
		/// Root folder that holds everything the tests create on disk, kept outside the user
		/// profile so test runs never touch personal folders such as Desktop or Documents.
		/// SessionManager creates it when the test run starts and deletes it when it ends.
		/// </summary>
		public static readonly string TestDataRootPath = @"C:\Temp\Files.InteractionTests";

		public static ICollection<AppiumElement> GetElementsOfType(string elementType)
		{
			try
			{
				return SessionManager.Session.FindElements(MobileBy.TagName(elementType));
			}
			catch (OpenQA.Selenium.WebDriverException)
			{
				// The session can be left pointing at a closed popup window (context menus are
				// top-level windows); re-anchor to the app window and retry
				TryRecoverWindow();
				return SessionManager.Session.FindElements(MobileBy.TagName(elementType));
			}
		}

		/// <summary>
		/// Re-anchors the session to the application's first (main) window after the window the
		/// session was tracking - typically a menu popup - has closed. Only acts when the tracked
		/// window is actually gone: switching windows activates the target, which would light-
		/// dismiss an open context menu.
		/// </summary>
		private static void TryRecoverWindow()
		{
			try
			{
				var handles = SessionManager.Session.WindowHandles;
				if (handles.Count == 0)
					return;

				string currentHandle = null;
				try
				{
					currentHandle = SessionManager.Session.CurrentWindowHandle;
				}
				catch (OpenQA.Selenium.WebDriverException)
				{
					// The tracked window is gone; fall through and re-anchor
				}

				// Only act when the tracked window is actually gone: switching windows activates
				// the target, which would light-dismiss an open context menu. WinAppDriver keeps
				// answering with the stale handle of a closed window, so absence from the list of
				// open windows is the reliable gone-signal.
				if (currentHandle is null || !handles.Contains(currentHandle))
					SessionManager.Session.SwitchTo().Window(handles[0]);
			}
			catch (Exception)
			{
				// Recovery is best-effort; the caller's retry loop reports the real failure
			}
		}

		public static List<AppiumElement> GetElementsOfTypeWithContent(string elementType, string content)
			=> GetItemsWithContent(GetElementsOfType(elementType), content);

		public static List<AppiumElement> GetItemsWithContent(ICollection<AppiumElement> elements, string content)
		{
			List<AppiumElement> elementsToReturn = [];
			foreach (AppiumElement element in elements)
			{
				if (element.Text.Contains(content, StringComparison.OrdinalIgnoreCase))
				{
					elementsToReturn.Add(element);
					continue;
				}
				// Check children if we did not find it in the items name
				foreach (AppiumElement child in element.FindElements(MobileBy.TagName("Text")))
				{
					if (child.Text.Contains(content, StringComparison.OrdinalIgnoreCase))
					{
						elementsToReturn.Add(element);
					}
				}
			}
			return elementsToReturn;
		}

		public static void InvokeButtonByName(string uiaName)
			=> InteractWithRetry(() => FindElementByNameWithRetry(uiaName).Click(), $"click element name '{uiaName}'");

		public static void InvokeButtonById(string uiaName)
			=> InteractWithRetry(() => FindElementByIdWithRetry(uiaName).Click(), $"click element id '{uiaName}'");

		/// <summary>
		/// Retries a UI interaction until it succeeds. An element can be found but momentarily not
		/// interactable (e.g. a toolbar button still disabled while a navigation completes), which
		/// throws rather than waits.
		/// </summary>
		private static void InteractWithRetry(Action interaction, string description)
		{
			Exception lastException = null;
			var deadline = DateTime.UtcNow + DefaultFindTimeout;

			while (DateTime.UtcNow < deadline)
			{
				try
				{
					interaction();
					return;
				}
				catch (OpenQA.Selenium.WebDriverException ex)
				{
					lastException = ex;
					TryRecoverWindow();
					Thread.Sleep(DefaultRetryInterval);
				}
			}

			throw new TimeoutException($"Timed out trying to {description}.", lastException);
		}

		public static void WaitForElementByName(string uiaName)
			=> FindElementByNameWithRetry(uiaName);

		public static AppiumElement GetElementById(string automationId)
			=> FindElementByIdWithRetry(automationId);

		public static AppiumElement GetElementByName(string uiaName)
			=> FindElementByNameWithRetry(uiaName);

		/// <summary>
		/// Opens the item with the given UIA name by selecting it and pressing Enter.
		/// </summary>
		public static void OpenElementByName(string uiaName)
		{
			var element = FindElementByNameWithRetry(uiaName);
			element.Click();
			element.SendKeys(OpenQA.Selenium.Keys.Enter);
		}

		/// <summary>
		/// Navigates the file area to the given path the way a user would: Ctrl+L opens the
		/// Omnibar's path edit box, the path is typed there and submitted with Enter (the Omnibar
		/// navigates only on submit), then the wait ends once the toolbar reports the new folder.
		/// </summary>
		public static void NavigateToPath(string path)
		{
			// Already there - skip the edit-box round trip. Search results in the folder report its path too
			if (PathEquals(GetCurrentPath(), path) && SessionManager.Session.FindElements(MobileBy.XPath("//Text[starts-with(@Name, 'Search results for')]")).Count == 0)
				return;

			var pathBox = OpenOmnibar(path, VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_L);
			pathBox.SendKeys(OpenQA.Selenium.Keys.Enter);

			var deadline = DateTime.UtcNow + DefaultFindTimeout;
			while (DateTime.UtcNow < deadline)
			{
				if (PathEquals(GetCurrentPath(), path))
					return;

				Thread.Sleep(DefaultRetryInterval);
			}

			throw new TimeoutException($"Timed out waiting for the app to navigate to '{path}'.");
		}

		/// <summary>
		/// Opens an Omnibar mode with its shortcut (Ctrl+L path, Ctrl+F search, Ctrl+Shift+P commands)
		/// and types the text into its edit box, without submitting it.
		/// </summary>
		internal static AppiumElement OpenOmnibar(string text, params VIRTUAL_KEY[] keys)
		{
			// A box still focused from the last submit would take the text in its old mode; Escape leaves it
			WaitForCondition(() =>
			{
				if (!HasKeyboardFocus("PART_TextBox"))
					return true;
				SessionManager.Session.FindElement(MobileBy.AccessibilityId("PART_TextBox")).SendKeys(OpenQA.Selenium.Keys.Escape);
				return false;
			}, "the Omnibar to close before opening a mode", 10);
			var deadline = DateTime.UtcNow + DefaultFindTimeout;

			// Re-send the shortcut until the edit box has the focus, since the keystroke is lost when
			// the window does not have input focus yet. The box can stay in the UI tree while not being
			// edited, so being there isn't enough
			while (true)
			{
				SendKeyCombination(keys);

				if (HasKeyboardFocus("PART_TextBox"))
					break;

				if (DateTime.UtcNow > deadline)
					throw new TimeoutException($"Timed out opening the Omnibar to type '{text}'.");

				TryRecoverWindow();
				Thread.Sleep(DefaultRetryInterval);
			}

			return SetTextById("PART_TextBox", text);
		}

		public static bool HasKeyboardFocus(string automationId)
		{
			try
			{
				return SessionManager.Session.FindElement(MobileBy.AccessibilityId(automationId)).GetAttribute("HasKeyboardFocus") == "True";
			}
			catch (OpenQA.Selenium.WebDriverException)
			{
				// Not there (yet)
				return false;
			}
		}

		/// <summary>
		/// Waits until the toolbar shows the given path.
		/// </summary>
		public static void WaitForCurrentPath(string path, string description)
			=> WaitForCondition(() => PathEquals(GetCurrentPath(), path), () => $"{description}: the path '{path}' (the toolbar shows '{GetCurrentPath()}')");

		private static bool PathEquals(string first, string second)
			=> first is not null && second is not null
				&& string.Equals(first.TrimEnd('\\'), second.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Returns the path the toolbar currently displays, or null while it is unavailable.
		/// </summary>
		private static string GetCurrentPath()
		{
			try
			{
				return SessionManager.Session.FindElement(MobileBy.AccessibilityId("CurrentPathGet")).Text;
			}
			catch (OpenQA.Selenium.WebDriverException)
			{
				// The box goes stale while the toolbar rebuilds during navigation
				return null;
			}
		}

		/// <summary>
		/// Returns the first card-shaped button on the Home page in tree order, which is the first
		/// item of the topmost (pinned) widget.
		/// </summary>
		public static AppiumElement GetFirstWidgetCard()
			=> GetWidgetCard(static text => !string.IsNullOrEmpty(text));

		public static void ContextClickElementByName(string uiaName)
			=> InteractWithRetry(() => ContextClickElement(FindElementByNameWithRetry(uiaName)), $"right-click element name '{uiaName}'");

		public static void ContextClickElementById(string automationId)
			=> InteractWithRetry(() => ContextClickElement(FindElementByIdWithRetry(automationId)), $"right-click element id '{automationId}'");

		public static void ContextClickElement(AppiumElement element)
			=> SessionManager.Session.ExecuteScript("windows: click", new Dictionary<string, object>
			{
				["elementId"] = element.Id,
				["button"] = "right",
			});

		/// <summary>
		/// Right-clicks at the given offset from the top left corner of the element.
		/// </summary>
		public static void ContextClickElement(AppiumElement element, int offsetX, int offsetY)
			=> SessionManager.Session.ExecuteScript("windows: click", new Dictionary<string, object>
			{
				["elementId"] = element.Id,
				["x"] = offsetX,
				["y"] = offsetY,
				["button"] = "right",
			});

		/// <summary>
		/// Returns whether an element with the given UIA name exists within the given timeout.
		/// Unlike the other finders, absence is a valid result rather than a failure.
		/// </summary>
		public static bool ElementExistsByName(string uiaName, int timeoutMs)
			=> ElementExists(MobileBy.Name(uiaName), timeoutMs);

		private static bool ElementExists(OpenQA.Selenium.By by, int timeoutMs)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);

			// At least one try, so a zero timeout checks the current state
			do
			{
				try
				{
					SessionManager.Session.FindElement(by);
					return true;
				}
				catch (Exception)
				{
					TryRecoverWindow();
					Thread.Sleep(DefaultRetryInterval);
				}
			}
			while (DateTime.UtcNow < deadline);

			return false;
		}

		/// <summary>
		/// Returns the first card-shaped Home page button whose text contains the given content.
		/// </summary>
		public static AppiumElement GetWidgetCardByName(string content)
			=> GetWidgetCard(text => text.Contains(content, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// Returns the first card-shaped Home page button whose text matches. The size bounds exclude
		/// toolbar buttons (smaller) and the full-width widget expander headers, whose center is empty space.
		/// </summary>
		private static AppiumElement GetWidgetCard(Func<string, bool> textMatches)
		{
			foreach (AppiumElement element in GetElementsOfType("Button"))
			{
				try
				{
					var size = element.Size;
					if (size.Width is >= 100 and <= 400 && size.Height is >= 60 and <= 220 && textMatches(element.Text))
						return element;
				}
				catch (Exception)
				{
					// Stale or unreadable element; keep scanning
				}
			}

			return null;
		}

		public static void SendEscKey()
			=> SendKeyCombination(VIRTUAL_KEY.VK_ESCAPE);

		/// <summary>
		/// Presses the given keys together as one shortcut: held down in order, released in reverse.
		/// </summary>
		internal static void SendKeyCombination(params VIRTUAL_KEY[] keys)
		{
			var actions = new List<object>();
			foreach (var key in keys)
				actions.Add(new Dictionary<string, object> { ["virtualKeyCode"] = (int)key, ["down"] = true });
			for (var i = keys.Length - 1; i >= 0; i--)
				actions.Add(new Dictionary<string, object> { ["virtualKeyCode"] = (int)keys[i], ["down"] = false });

			SessionManager.Session.ExecuteScript("windows: keys", new Dictionary<string, object> { ["actions"] = actions });
		}

		/// <summary>
		/// Returns whether the menu item with the given name is a leaf item, i.e. has no submenu
		/// (no UIA ExpandCollapse pattern).
		/// </summary>
		public static bool IsLeafMenuItem(string uiaName)
		{
			try
			{
				var value = SessionManager.Session.FindElement(MobileBy.Name(uiaName)).GetAttribute("IsExpandCollapsePatternAvailable");
				return string.Equals(value, "False", StringComparison.OrdinalIgnoreCase);
			}
			catch (Exception)
			{
				// WebDriverException when the element vanished or the attribute is unsupported;
				// treat as expandable so the caller proceeds with its normal expansion path
				return false;
			}
		}

		/// <summary>
		/// Returns whether the submenu item with the given name is currently expanded.
		/// </summary>
		public static bool IsMenuItemExpanded(string uiaName)
		{
			try
			{
				var value = SessionManager.Session.FindElement(MobileBy.Name(uiaName)).GetAttribute("ExpandCollapse.ExpandCollapseState");
				return string.Equals(value, "Expanded", StringComparison.OrdinalIgnoreCase) || value == "1";
			}
			catch (Exception)
			{
				// WebDriverException when the element vanished or the attribute is unsupported;
				// treat as collapsed so the caller clicks to expand, its pre-existing behavior
				return false;
			}
		}

		/// <summary>
		/// Returns the names of all currently visible menu items, for assertion messages.
		/// </summary>
		public static string DescribeVisibleMenuItems()
		{
			try
			{
				var names = new List<string>();
				foreach (AppiumElement element in GetElementsOfType("MenuItem"))
				{
					try
					{
						names.Add($"'{element.Text}'");
					}
					catch (Exception)
					{
						// Stale element between enumeration and read
						names.Add("<unreadable>");
					}
				}

				return names.Count > 0 ? string.Join(", ", names) : "<none>";
			}
			catch (Exception)
			{
				// Diagnostics only; never mask the original assertion failure
				return "<unavailable>";
			}
		}

		/// <summary>
		/// Waits until the element with the given automation ID is gone, e.g. a closing dialog.
		/// Interacting with content underneath a dialog that is still fading out fails with
		/// "element is not pointer- or keyboard interactable".
		/// </summary>
		public static void WaitUntilElementGoneById(string automationId)
			=> WaitUntilElementGone(() => SessionManager.Session.FindElement(MobileBy.AccessibilityId(automationId)));

		/// <summary>
		/// Waits until the element with the given UIA name is gone, e.g. an item being deleted.
		/// </summary>
		public static void WaitUntilElementGoneByName(string uiaName)
			=> WaitUntilElementGone(() => SessionManager.Session.FindElement(MobileBy.Name(uiaName)));

		private static void WaitUntilElementGone(Func<AppiumElement> find)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);

			while (DateTime.UtcNow < deadline)
			{
				try
				{
					find();
					Thread.Sleep(200);
				}
				catch (Exception)
				{
					return;
				}
			}
		}

		/// <summary>
		/// Types text into the text box with the given automation ID and verifies the text
		/// actually landed there, retrying until it does. Raw keyboard input can be lost when
		/// focus is not where the sender assumes, so the write is confirmed by reading back.
		/// </summary>
		public static AppiumElement SetTextById(string automationId, string text)
		{
			Exception lastException = null;
			var deadline = DateTime.UtcNow + DefaultFindTimeout;

			while (DateTime.UtcNow < deadline)
			{
				try
				{
					var element = FindElementByIdWithRetry(automationId);
					element.Clear();
					element.SendKeys(text);

					if (element.Text == text)
						return element;
				}
				catch (Exception ex)
				{
					lastException = ex;
				}

				Thread.Sleep(DefaultRetryInterval);
			}

			throw new TimeoutException($"Timed out writing text into element id '{automationId}'.", lastException);
		}

		/// <summary>
		/// Types into the password box with the given automation ID. A password box can't be read
		/// back, so unlike <see cref="SetTextById"/> the write isn't confirmed.
		/// </summary>
		public static void SetPasswordById(string automationId, string password)
			=> InteractWithRetry(() =>
			{
				var element = FindElementByIdWithRetry(automationId);
				element.Clear();
				element.SendKeys(password);
			}, $"type into password box id '{automationId}'");

		/// <summary>
		/// Returns whether an element with the given automation ID exists within the given timeout.
		/// </summary>
		public static bool ElementExistsById(string automationId, int timeoutMs)
			=> ElementExists(MobileBy.AccessibilityId(automationId), timeoutMs);

		/// <summary>
		/// Clicks the primary button of the open ContentDialog. Pressing Enter instead is
		/// unreliable because the default button ignores it while disabled or unfocused.
		/// </summary>
		public static void InvokeDialogPrimaryButton(string fallbackButtonName)
		{
			try
			{
				InvokeButtonById("PrimaryButton");
			}
			catch (TimeoutException)
			{
				InvokeButtonByName(fallbackButtonName);
			}
		}

		/// <summary>
		/// Creates an empty folder for one test class under the test data root and returns its path.
		/// </summary>
		public static string CreateTestFolder(string className)
		{
			var path = Path.Combine(TestDataRootPath, $"IT {className} {DateTime.UtcNow:yyyyMMddHHmmssfff}");
			Directory.CreateDirectory(path);
			return path;
		}

		/// <summary>
		/// Leaves and deletes a folder made by <see cref="CreateTestFolder"/>.
		/// </summary>
		public static void DeleteTestFolder(string path)
		{
			if (!Directory.Exists(path))
				return;

			// Leave the folder before deleting it so the file area is not left on a dead path
			InvokeButtonById("Home");

			try
			{
				Directory.Delete(path, true);
			}
			catch (IOException)
			{
				// The app can briefly keep a change-watcher handle on the folder right after
				// navigating away; the assembly cleanup removes the whole root once the app closed
			}
		}

		/// <summary>
		/// Waits until the given condition holds, failing the test with the description otherwise.
		/// </summary>
		public static void WaitForCondition(Func<bool> condition, string description, int timeoutSeconds = 30)
			=> WaitForCondition(condition, () => description, timeoutSeconds);

		/// <summary>
		/// Waits until the given condition holds. The description is built when the wait fails, so it
		/// can report the state at that time.
		/// </summary>
		public static void WaitForCondition(Func<bool> condition, Func<string> describe, int timeoutSeconds = 30)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);

			while (DateTime.UtcNow < deadline)
			{
				try
				{
					if (condition())
						return;
				}
				catch (Exception)
				{
					// Stale elements and files still being written count as "not yet"
				}

				Thread.Sleep(300);
			}

			string description;
			try
			{
				description = describe();
			}
			catch (Exception ex)
			{
				// Never hide the timeout behind a failure to describe it
				description = $"<description failed: {ex.Message}>";
			}

			Assert.Fail($"Timed out waiting for {description}.");
		}

		/// <summary>
		/// Returns the names of the file area items that start with the given prefix, in display order.
		/// Only realized (visible) rows are returned.
		/// </summary>
		public static List<string> GetItemNames(string prefix)
			=> GetItemRows(prefix).Select(row => row.Name).ToList();

		/// <summary>
		/// Returns the file area rows whose item name starts with the given prefix, in display order.
		/// A row's UIA name is "{name}, File" or "{name}, Folder"; the item name is split off.
		/// </summary>
		public static List<(string Name, AppiumElement Row)> GetItemRows(string prefix)
		{
			var rows = new List<(string, AppiumElement)>();
			foreach (var element in GetElementsOfType("ListItem"))
			{
				try
				{
					var name = element.Text;
					var typeSeparator = name.LastIndexOf(", ", StringComparison.Ordinal);
					if (typeSeparator > 0)
						name = name[..typeSeparator];

					if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
						rows.Add((name, element));
				}
				catch (OpenQA.Selenium.WebDriverException)
				{
					// Row recycled between enumeration and read
				}
			}

			return rows;
		}

		/// <summary>
		/// Returns the texts shown in the item's row, such as its Type column or tag pills.
		/// </summary>
		public static List<string> GetRowTexts(string itemName)
			=> GetItemRows(itemName).Where(row => row.Name == itemName).SelectMany(row => row.Row.FindElements(MobileBy.TagName("Text"))).Select(text => text.Text).ToList();

		/// <summary>
		/// Waits until the file area shows exactly the given item names, in this order.
		/// </summary>
		public static void WaitForItemNames(string prefix, IEnumerable<string> expected, string description)
		{
			var expectedList = expected.ToList();
			WaitForCondition(() => GetItemNames(prefix).SequenceEqual(expectedList, StringComparer.OrdinalIgnoreCase),
				() => $"{description}: [{string.Join(", ", expectedList)}] (the file area shows [{string.Join(", ", GetItemNames(prefix))}])");
		}

		/// <summary>
		/// Returns the number at the start of the status bar text with the given automation ID
		/// (e.g. "2,000 items selected"), or 0 while the text is not shown.
		/// </summary>
		public static int GetStatusBarCount(string automationId)
		{
			try
			{
				var text = SessionManager.Session.FindElement(MobileBy.AccessibilityId(automationId)).Text;
				var digits = new string(text.TakeWhile(c => !char.IsLetter(c)).Where(char.IsDigit).ToArray());
				return digits.Length > 0 ? int.Parse(digits) : 0;
			}
			catch (OpenQA.Selenium.WebDriverException)
			{
				// The text is unloaded while nothing is selected
				return 0;
			}
		}

		/// <summary>
		/// Waits until the status bar reports the given number of selected items.
		/// </summary>
		public static void WaitForSelectedCount(int expected, string description)
			=> WaitForCondition(() => GetStatusBarCount("SelectedItemsCountString") == expected,
				() => $"{description}: {expected} selected items (the status bar shows {GetStatusBarCount("SelectedItemsCountString")})");

		/// <summary>
		/// Left-clicks the element with the given UIA name, holding the given modifier keys
		/// ("shift", "ctrl").
		/// </summary>
		public static void ClickElementByName(string uiaName, params string[] modifierKeys)
			=> InteractWithRetry(() => SessionManager.Session.ExecuteScript("windows: click", new Dictionary<string, object>
			{
				["elementId"] = FindElementByNameWithRetry(uiaName).Id,
				["modifierKeys"] = modifierKeys,
			}), $"click element name '{uiaName}'");

		/// <summary>
		/// Returns whether a file area item is selected (UIA SelectionItem pattern).
		/// </summary>
		public static bool IsSelected(AppiumElement element)
			=> string.Equals(element.GetAttribute("SelectionItem.IsSelected"), "True", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Returns whether a toggle (check box, toggle switch) is on (UIA Toggle pattern).
		/// </summary>
		public static bool IsToggledOn(AppiumElement element)
			=> element.GetAttribute("Toggle.ToggleState") is "1" or "On";

		/// <summary>
		/// Selects the file area items: a click on the first, Ctrl-clicks on the others.
		/// </summary>
		public static void SelectItems(params string[] names)
		{
			ClickElementByName(names[0]);
			foreach (var name in names.Skip(1))
				ClickElementByName(name, "ctrl");
			WaitForSelectedCount(names.Length, $"Selecting {string.Join(", ", names)}");
		}

		/// <summary>
		/// Copies (Ctrl+C) or cuts (Ctrl+X) the selected items and waits until the app has put them on
		/// the clipboard, which it does asynchronously after looking up the files. The clipboard's
		/// sequence number tells that it changed without opening it. The app can miss the change and
		/// leave Paste disabled until the clipboard changes again, so the key is sent again after 5 s;
		/// copying or cutting the same items again does the same.
		/// </summary>
		internal static void CopyOrCutSelection(VIRTUAL_KEY key, string description)
			=> CopyOrCutSelection(() => SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, key), description);

		/// <summary>
		/// Copies or cuts the selected items with the given action, such as a toolbar button, and
		/// waits as above.
		/// </summary>
		public static void CopyOrCutSelection(Action copyOrCut, string description)
		{
			var sequenceNumber = PInvoke.GetClipboardSequenceNumber();
			copyOrCut();
			var sentAt = DateTime.UtcNow;
			WaitForCondition(() =>
			{
				if (PInvoke.GetClipboardSequenceNumber() != sequenceNumber && IsPasteEnabled())
					return true;

				if (DateTime.UtcNow - sentAt > TimeSpan.FromSeconds(5))
				{
					sequenceNumber = PInvoke.GetClipboardSequenceNumber();
					copyOrCut();
					sentAt = DateTime.UtcNow;
				}

				return false;
			}, $"{description}: the clipboard to change and Paste to be enabled");
		}

		/// <summary>
		/// Pastes into the current folder with the toolbar's Paste button, once the app enabled it
		/// (it follows the clipboard's change notification).
		/// </summary>
		public static void Paste()
		{
			WaitForCondition(IsPasteEnabled, "the Paste button to be enabled");
			InvokeButtonById("InnerNavigationToolbarPasteButton");
		}

		private static bool IsPasteEnabled()
			=> SessionManager.Session.FindElement(MobileBy.AccessibilityId("InnerNavigationToolbarPasteButton")).Enabled;

		/// <summary>
		/// Runs an app command from the command palette by its full description (e.g. "Sort items by
		/// size"), which the palette runs when it is submitted as typed.
		/// </summary>
		public static void RunCommand(string description)
		{
			var box = OpenOmnibar(description, VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_P);

			// The suggestions are filtered a moment after typing; once only this command is left, Enter
			// can't run another one that was highlighted before. A command that can't run now is not
			// suggested at all, which fails here instead of submitting nothing.
			WaitForCondition(() => SessionManager.Session.FindElement(MobileBy.AccessibilityId("PART_SuggestionsListView")).FindElements(MobileBy.TagName("ListItem")) is { Count: 1 } items
					&& items[0].FindElements(MobileBy.Name(description)).Count == 1,
				$"the command palette to offer only '{description}'");
			box.SendKeys(OpenQA.Selenium.Keys.Enter);
			WaitUntilElementGoneById("PART_SuggestionsListView");
		}

		/// <summary>
		/// Returns the SHA-256 hash of a file as a hex string, retrying while it is still being written.
		/// </summary>
		public static string GetFileHash(string path)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

			while (true)
			{
				try
				{
					using var stream = File.OpenRead(path);
					return Convert.ToHexString(SHA256.HashData(stream));
				}
				catch (IOException) when (DateTime.UtcNow < deadline)
				{
					Thread.Sleep(300);
				}
			}
		}

		/// <summary>
		/// Asserts that every file under the source folder exists under the target folder with the same hash.
		/// </summary>
		public static void AssertSameFiles(string sourceFolder, string targetFolder, string description)
		{
			foreach (var sourceFile in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
			{
				var relativePath = Path.GetRelativePath(sourceFolder, sourceFile);
				var targetFile = Path.Combine(targetFolder, relativePath);
				WaitForCondition(() => File.Exists(targetFile), $"{description}: '{relativePath}' to exist");
				Assert.AreEqual(GetFileHash(sourceFile), GetFileHash(targetFile), $"{description}: '{relativePath}' differs from the original.");
			}
		}

		/// <summary>
		/// Writes a file of the given size with random content, so a swapped or truncated file
		/// fails a hash check.
		/// </summary>
		public static void WriteTestFile(string path, int size)
		{
			var bytes = new byte[size];
			Random.Shared.NextBytes(bytes);
			File.WriteAllBytes(path, bytes);
		}

		/// <summary>
		/// Invokes a command from a submenu of an item's context menu, reopening the menu when
		/// something (e.g. an async file-area refresh) dismissed it mid-interaction.
		/// </summary>
		public static void InvokeItemContextMenuCommand(string itemName, string subMenuName, string commandName)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

			ContextClickElementByName(itemName);

			while (true)
			{
				if (DateTime.UtcNow > deadline)
					Assert.Fail($"Could not invoke '{commandName}' from the '{subMenuName}' submenu of '{itemName}'.");

				// Reopen the menu when something (e.g. an async refresh) dismissed it
				if (FindMenuItem(subMenuName, 1500) is not { } subMenu)
				{
					ContextClickElementByName(itemName);
					continue;
				}

				try
				{
					// Only click while collapsed; clicking an already-expanded submenu collapses it
					if (!IsMenuItemExpanded(subMenuName))
						subMenu.Click();

					// Menu items only, since a row can show the same text (e.g. a tag pill)
					if (FindMenuItem(commandName, 2000) is { } command)
					{
						command.Click();
						return;
					}
				}
				catch (OpenQA.Selenium.StaleElementReferenceException)
				{
					// The menu was dismissed between finding an item and clicking it, before any input was sent
				}

				// The menu likely got dismissed; close any leftover state and retry
				SendEscKey();
				Thread.Sleep(200);
			}
		}

		private static AppiumElement FindMenuItem(string name, int timeoutMs)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);

			do
			{
				try
				{
					return SessionManager.Session.FindElement(MobileBy.XPath($"//MenuItem[@Name='{name}']"));
				}
				catch (OpenQA.Selenium.WebDriverException)
				{
					TryRecoverWindow();
					Thread.Sleep(200);
				}
			}
			while (DateTime.UtcNow < deadline);

			return null;
		}

		private static AppiumElement FindElementByNameWithRetry(string name)
			=> FindWithRetry(() => SessionManager.Session.FindElement(MobileBy.Name(name)), $"element name '{name}'");

		private static AppiumElement FindElementByIdWithRetry(string id)
			=> FindWithRetry(() => SessionManager.Session.FindElement(MobileBy.AccessibilityId(id)), $"element id '{id}'");

		private static AppiumElement FindWithRetry(Func<AppiumElement> find, string description)
		{
			Exception lastException = null;
			var deadline = DateTime.UtcNow + DefaultFindTimeout;

			while (DateTime.UtcNow < deadline)
			{
				try
				{
					return find();
				}
				catch (Exception ex)
				{
					lastException = ex;
					TryRecoverWindow();
					Thread.Sleep(DefaultRetryInterval);
				}
			}

			throw new TimeoutException($"Timed out waiting for {description}.", lastException);
		}
	}
}