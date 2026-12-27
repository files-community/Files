// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using Windows.Win32;
using static Files.App.Helpers.Win32PInvoke;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Reads the changes of a folder without holding a thread while it waits.
	/// </summary>
	/// <remarks>
	/// The read buffer and its <see cref="NativeOverlapped"/> are in native memory, which is freed only once no read is in progress.
	/// </remarks>
	internal sealed unsafe class DirectoryChangesReader
	{
		private const int BufferSize = 4096;

		private readonly Lock gate = new();
		private readonly IntPtr directoryHandle;
		private readonly bool watchSubtree;
		private readonly uint notifyFilters;
		private readonly ChangesReadCallback onChangesRead;
		private readonly AutoResetEvent readCompleted = new(false);
		private readonly byte* buffer;
		private readonly NativeOverlapped* overlapped;
		private RegisteredWaitHandle? registeredWait;
		private bool isReadPending;
		private bool isInCallback;
		private bool isStopped;
		private bool isReleased;

		/// <summary>
		/// Called with the bytes of the change records read, or with an empty span when more changes occurred than the buffer can hold.
		/// </summary>
		public delegate void ChangesReadCallback(ReadOnlySpan<byte> changes);

		/// <param name="directoryHandle">A handle opened with FILE_FLAG_OVERLAPPED; the reader closes it when stopped.</param>
		public DirectoryChangesReader(IntPtr directoryHandle, bool watchSubtree, uint notifyFilters, ChangesReadCallback onChangesRead)
		{
			this.directoryHandle = directoryHandle;
			this.watchSubtree = watchSubtree;
			this.notifyFilters = notifyFilters;
			this.onChangesRead = onChangesRead;

			buffer = (byte*)NativeMemory.Alloc(BufferSize);
			overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
			overlapped->EventHandle = readCompleted.SafeWaitHandle.DangerousGetHandle();
		}

		/// <summary>
		/// Starts the first read. Returns false when the folder can't be read, in which case the reader is already stopped.
		/// </summary>
		public bool Start()
		{
			lock (gate)
			{
				if (isStopped)
					return false;

				registeredWait = ThreadPool.RegisterWaitForSingleObject(readCompleted, OnReadCompleted, null, Timeout.Infinite, false);
				if (!TryStartRead())
				{
					Release();
					return false;
				}

				return true;
			}
		}

		/// <summary>
		/// Cancels the read in progress, then closes the folder handle and frees the buffer once the read has ended.
		/// </summary>
		public void Stop()
		{
			lock (gate)
			{
				if (isStopped)
					return;

				isStopped = true;

				// The buffer is freed when the cancelled read completes, or when the changes read have been handled
				if (isReadPending)
					CancelIoEx(directoryHandle, (IntPtr)overlapped);
				else if (!isInCallback)
					Release();
			}
		}

		private void OnReadCompleted(object? state, bool timedOut)
		{
			int length;
			lock (gate)
			{
				isReadPending = false;
				if (isStopped)
				{
					Release();
					return;
				}

				isInCallback = true;

				// Nothing is returned when more changes occurred than the buffer can hold
				length = Math.Min((int)overlapped->InternalHigh, BufferSize);
			}

			// Handled outside the lock, so that stopping never waits for the changes to be handled
			try
			{
				onChangesRead(new ReadOnlySpan<byte>(buffer, length));
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to handle the changes of a watched folder.");
			}

			lock (gate)
			{
				isInCallback = false;
				if (isStopped || !TryStartRead())
					Release();
			}
		}

		private bool TryStartRead()
		{
			overlapped->InternalLow = IntPtr.Zero;
			overlapped->InternalHigh = IntPtr.Zero;

			isReadPending = PInvoke.ReadDirectoryChanges(
				new Windows.Win32.Foundation.HANDLE(directoryHandle),
				buffer,
				BufferSize,
				watchSubtree,
				(Windows.Win32.Storage.FileSystem.FILE_NOTIFY_CHANGE)notifyFilters,
				null,
				overlapped,
				null);

			return isReadPending;
		}

		// Called under the gate once no read is pending and no changes are being handled
		private void Release()
		{
			if (isReleased)
				return;

			isReleased = true;
			isStopped = true;
			registeredWait?.Unregister(null);
			registeredWait = null;
			CloseHandle(directoryHandle);
			readCompleted.Dispose();
			NativeMemory.Free(buffer);
			NativeMemory.Free(overlapped);
		}
	}
}
