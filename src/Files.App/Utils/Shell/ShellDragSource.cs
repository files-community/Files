// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.System;
using static Files.App.Helpers.Win32Helper;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Ole;
using Windows.Win32.System.SystemServices;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Files.App.Utils.Shell
{
	/// <summary>
	/// Starts drags of file system items through the shell, with the same data and drag loop as File Explorer.
	/// </summary>
	internal static partial class ShellDragSource
	{
		private const uint KeyCheckIntervalMs = 50;
		// Targets such as File Explorer read the items on their own thread right after the drop; later calls only report the result
		private const uint KeepAliveMs = 15_000;
		// Undocumented drag helper message that makes the drag window redraw the target's drop description
		private const uint WM_INVALIDATEDRAGIMAGE = PInvoke.WM_USER + 3;
		private static int isDragging;

		/// <summary>Gets the file system paths of items the shell can drag, or null if any item cannot be dragged that way.</summary>
		public static string[]? GetPaths(IReadOnlyList<ListedItem> items)
		{
			var paths = new string[items.Count];
			for (int index = 0; index < items.Count; index++)
			{
				var item = items[index];
				if (item.IsRecycleBinItem || item.ItemPath is not { } itemPath ||
					SafetyExtensions.IgnoreExceptions(() =>
					{
						using var shellItem = new ShellItem(itemPath);
						return shellItem.FileSystemPath;
					}) is not { } path)
					return null;

				paths[index] = path;
			}

			return paths.Length is 0 ? null : paths;
		}

		/// <summary>Starts a mouse drag on its own STA thread; <paramref name="completed"/> runs on the UI thread once the drag's buttons are released.</summary>
		/// <remarks>Must be called on the UI thread, while the button that starts the drag is held.</remarks>
		public static bool TryStart(string[] paths, bool rightButton, Action completed)
		{
			// Touch and pen drags hold no mouse button and stay with WinUI
			if (!IsKeyDown(GetVirtualKey(rightButton)))
				return false;

			// One drag at a time, also while a cancelled drag waits for its buttons to be released
			if (Interlocked.Exchange(ref isDragging, 1) != 0)
				return true;

			var dispatcherQueue = MainWindow.Instance.DispatcherQueue;
			var hwnd = new HWND(MainWindow.Instance.WindowHandle);
			uint uiThreadId = PInvoke.GetCurrentThreadId();

			// The drag loop runs on its own thread, so the UI thread stays free for Files' own drop targets
			_ = STATask.Run(() => Run(paths, rightButton, hwnd, uiThreadId, () =>
			{
				Volatile.Write(ref isDragging, 0);
				dispatcherQueue.TryEnqueue(() => completed());
			}), App.Logger);
			return true;
		}

		private static unsafe void Run(string[] paths, bool rightButton, HWND hwnd, uint uiThreadId, Action end)
		{
			uint dragThreadId = PInvoke.GetCurrentThreadId();
			bool attached = false, dropped = false;
			InputHooks hooks = default;
			IDataObject? dataObject = null;

			// The target's drop menu runs on the UI thread, so it must not share input with this thread
			void EndGesture()
			{
				hooks.Dispose();
				if (attached)
					PInvoke.AttachThreadInput(dragThreadId, uiThreadId, false);
				attached = false;
			}

			try
			{
				dataObject = ShellDataObject.CreateWithFileList(paths);
				SetDragImage(dataObject);

				nuint timer = 0;
				var hr = HRESULT.S_OK;
				try
				{
					// Sharing the UI thread's input state lets the drag loop take the mouse capture
					attached = PInvoke.AttachThreadInput(dragThreadId, uiThreadId, true);
					hooks = InputHooks.Install();
					timer = PInvoke.SetTimer(HWND.Null, 0, KeyCheckIntervalMs, null);

					// The button may have been released while the data was prepared
					if (IsKeyDown(GetVirtualKey(rightButton)))
					{
						var dropSource = new DropSource(rightButton, dataObject, () =>
						{
							EndGesture();
							dropped = true;
							end();
						});

						// Targets move items themselves; the source never deletes anything
						hr = PInvoke.SHDoDragDrop(hwnd, dataObject, dropSource, DropSource.AllEffects, out _);
						if (hr.Failed)
							App.Logger.LogDebug("The shell drag failed with 0x{HResult:X8}.", hr.Value);
					}
				}
				finally
				{
					PInvoke.KillTimer(HWND.Null, timer);
					EndGesture();
				}

				if (hr == DropSource.DRAGDROP_S_DROP)
					KeepServing();
			}
			finally
			{
				// After a cancel, the release of the buttons must not reach Files as a click or a context menu
				if (!dropped)
				{
					for (int wait = 0; wait < 600 && (IsKeyDown((int)VirtualKey.LeftButton) || IsKeyDown((int)VirtualKey.RightButton)); wait++)
						Thread.Sleep((int)KeyCheckIntervalMs);

					end();
				}

				if (dataObject is not null)
					((ComObject)(object)dataObject).FinalRelease();
			}
		}

		private static unsafe void KeepServing()
		{
			nuint timer = PInvoke.SetTimer(HWND.Null, 0, KeepAliveMs, null);
			if (timer is 0)
				return;

			try
			{
				while (PInvoke.GetMessage(out MSG msg, HWND.Null, 0, 0).Value > 0 &&
					!(msg.hwnd.IsNull && msg.message == PInvoke.WM_TIMER && msg.wParam.Value == timer))
				{
					PInvoke.TranslateMessage(msg);
					PInvoke.DispatchMessage(msg);
				}
			}
			finally
			{
				PInvoke.KillTimer(HWND.Null, timer);
			}
		}

		// The window has no image of its own to give, so the shell renders the items like File Explorer's drags
		private static unsafe void SetDragImage(IDataObject dataObject)
		{
			IDragSourceHelper2? helper = null;
			HWND window = default;
			try
			{
				if (PInvoke.CoCreateInstance(CLSID.CLSID_DragDropHelper, null, CLSCTX.CLSCTX_INPROC_SERVER, out helper).Failed)
					return;

				fixed (char* className = "Static")
					window = PInvoke.CreateWindowEx(0, className, default, WINDOW_STYLE.WS_POPUP, 0, 0, 0, 0, HWND.Null, HMENU.Null, PInvoke.GetModuleHandle(default(PCWSTR)));

				helper!.SetFlags((uint)DSH_FLAGS.DSH_ALLOWDROPDESCRIPTIONTEXT);
				helper.InitializeFromWindow(window, null, dataObject);
			}
			catch (Exception ex)
			{
				App.Logger.LogDebug(ex, "Failed to set the drag image.");
			}
			finally
			{
				if (!window.IsNull)
					PInvoke.DestroyWindow(window);

				if (helper is not null)
					((ComObject)(object)helper).FinalRelease();
			}
		}

		private static int GetVirtualKey(bool rightButton)
		{
			// GetAsyncKeyState reads the physical buttons
			bool swapped = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) != 0;
			return (int)(rightButton != swapped ? VirtualKey.RightButton : VirtualKey.LeftButton);
		}

		// This thread gets no mouse or key messages (mouse-in-pointer is on, and keys go to the UI thread), so hooks feed the drag loop
		private unsafe struct InputHooks : IDisposable
		{
			// The hooks run on the drag thread that installed them
			[ThreadStatic]
			private static bool escapePressed;

			private HHOOK mouseHook;
			private HHOOK keyboardHook;

			public static bool EscapePressed => escapePressed;

			public static InputHooks Install()
			{
				escapePressed = false;
				var module = new HINSTANCE(PInvoke.GetModuleHandle(default(PCWSTR)).Value);
				return new InputHooks
				{
					keyboardHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &OnKey, module, 0),
					mouseHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, &OnMouse, module, 0),
				};
			}

			[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
			private static LRESULT OnKey(int code, WPARAM wParam, LPARAM lParam)
			{
				if (code >= 0 && (uint)wParam.Value is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN && ((KBDLLHOOKSTRUCT*)lParam.Value)->vkCode == (uint)VirtualKey.Escape)
					escapePressed = true;

				return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
			}

			[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
			private static LRESULT OnMouse(int code, WPARAM wParam, LPARAM lParam)
			{
				if (code >= 0 && (uint)wParam.Value is PInvoke.WM_MOUSEMOVE or PInvoke.WM_LBUTTONDOWN or PInvoke.WM_LBUTTONUP or PInvoke.WM_RBUTTONDOWN or PInvoke.WM_RBUTTONUP)
				{
					// The drag loop's capture window, never another window of the UI thread
					var capture = PInvoke.GetCapture();
					if (!capture.IsNull && PInvoke.GetWindowThreadProcessId(capture, null) == PInvoke.GetCurrentThreadId())
					{
						var point = ((MSLLHOOKSTRUCT*)lParam.Value)->pt;
						PInvoke.ScreenToClient(capture, ref point);

						// The button flags as they are after this event
						uint keys = 0;
						if (IsKeyDown(GetVirtualKey(false)))
							keys |= (uint)MODIFIERKEYS_FLAGS.MK_LBUTTON;
						if (IsKeyDown(GetVirtualKey(true)))
							keys |= (uint)MODIFIERKEYS_FLAGS.MK_RBUTTON;
						if (IsKeyDown((int)VirtualKey.Shift))
							keys |= (uint)MODIFIERKEYS_FLAGS.MK_SHIFT;
						if (IsKeyDown((int)VirtualKey.Control))
							keys |= (uint)MODIFIERKEYS_FLAGS.MK_CONTROL;

						var position = (nint)(ushort)point.X | ((nint)(ushort)point.Y << 16);
						PInvoke.PostMessage(capture, (uint)wParam.Value, new WPARAM(keys), new LPARAM(position));
					}
				}

				return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
			}

			public void Dispose()
			{
				PInvoke.UnhookWindowsHookEx(mouseHook);
				PInvoke.UnhookWindowsHookEx(keyboardHook);
				mouseHook = default;
				keyboardHook = default;
			}
		}

		[GeneratedComClass]
		private sealed partial class DropSource : IDropSource
		{
			public const DROPEFFECT AllEffects = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE | DROPEFFECT.DROPEFFECT_LINK;

			public static readonly HRESULT DRAGDROP_S_DROP = new(0x00040100);
			private static readonly HRESULT DRAGDROP_S_CANCEL = new(0x00040101);
			private static readonly HRESULT DRAGDROP_S_USEDEFAULTCURSORS = new(0x00040102);

			private readonly int dragKey;
			private readonly int otherKey;
			private readonly IDataObject dataObject;
			private readonly Action onDrop;

			public DropSource(bool rightButton, IDataObject dataObject, Action onDrop)
			{
				dragKey = GetVirtualKey(rightButton);
				otherKey = GetVirtualKey(!rightButton);
				this.dataObject = dataObject;
				this.onDrop = onDrop;
			}

			// grfKeyState misses input that goes to the UI thread, so the physical state is read
			public HRESULT QueryContinueDrag(BOOL fEscapePressed, MODIFIERKEYS_FLAGS grfKeyState)
			{
				// Like File Explorer, Esc or pressing the other button cancels
				if (InputHooks.EscapePressed || IsKeyDown(otherKey))
					return DRAGDROP_S_CANCEL;

				if (IsKeyDown(dragKey))
					return HRESULT.S_OK;

				onDrop();
				return DRAGDROP_S_DROP;
			}

			// Like the shell's own drag source, so the layered image redraws the target's drop description ("IsShowingLayered" and "DragWindow" are the drag helper's own formats)
			public HRESULT GiveFeedback(DROPEFFECT dwEffect)
			{
				if (ShellDataObject.GetUInt32(dataObject, "IsShowingLayered") is 0)
					return DRAGDROP_S_USEDEFAULTCURSORS;

				if (ShellDataObject.GetUInt32(dataObject, "DragWindow") is var window and not 0)
					PInvoke.PostMessage(new HWND((nint)window), WM_INVALIDATEDRAGIMAGE, default, default);

				// The layered image shows the effect, so the cursor stays an arrow
				PInvoke.SetCursor(PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW));
				return HRESULT.S_OK;
			}
		}
	}
}
