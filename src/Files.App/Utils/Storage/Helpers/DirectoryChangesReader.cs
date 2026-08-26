// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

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
		private readonly SafeFileHandle directoryHandle;
		private readonly bool watchSubtree;
		private readonly FILE_NOTIFY_CHANGE notifyFilters;
		private readonly ChangesReadCallback onChangesRead;
		private readonly Action onReadFailed;
		private readonly AutoResetEvent readCompleted = new(false);
		private readonly byte* buffer;
		private readonly NativeOverlapped* overlapped;
		private RegisteredWaitHandle? registeredWait;
		private System.Threading.Timer? retryTimer;
		private int retries;
		private WIN32_ERROR startError;
		private bool isReadPending;
		private bool isInCallback;
		private bool isStopped;
		private bool isReleased;

		/// <summary>
		/// Called with the bytes of the change records read, or with an empty span when more changes occurred than the buffer can hold.
		/// </summary>
		public delegate void ChangesReadCallback(ReadOnlySpan<byte> changes);

		/// <param name="directoryHandle">A handle opened with FILE_FLAG_OVERLAPPED; the reader closes it when stopped.</param>
		public DirectoryChangesReader(SafeFileHandle directoryHandle, bool watchSubtree, FILE_NOTIFY_CHANGE notifyFilters, ChangesReadCallback onChangesRead, Action onReadFailed)
		{
			this.directoryHandle = directoryHandle;
			this.watchSubtree = watchSubtree;
			this.notifyFilters = notifyFilters;
			this.onChangesRead = onChangesRead;
			this.onReadFailed = onReadFailed;

			buffer = (byte*)NativeMemory.Alloc(BufferSize);
			overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
			overlapped->EventHandle = readCompleted.SafeWaitHandle.DangerousGetHandle();
		}

		public void Start()
		{
			lock (gate)
			{
				if (isStopped || registeredWait is not null)
					return;

				registeredWait = ThreadPool.RegisterWaitForSingleObject(readCompleted, OnReadCompleted, null, Timeout.Infinite, false);
				StartRead();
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
					PInvoke.CancelIoEx(directoryHandle, overlapped);
				else if (!isInCallback)
					Release();
			}
		}

		private void OnReadCompleted(object? state, bool timedOut)
		{
			uint length = 0;
			WIN32_ERROR error;
			lock (gate)
			{
				isReadPending = false;
				if (isStopped)
				{
					Release();
					return;
				}

				error = startError;
				if (error == WIN32_ERROR.ERROR_SUCCESS)
				{
					if (!PInvoke.GetOverlappedResult(directoryHandle, in *overlapped, out length, false))
						error = (WIN32_ERROR)Marshal.GetLastPInvokeError();
					else if (length > BufferSize)
						error = WIN32_ERROR.ERROR_INVALID_DATA;
				}

				// Lost notifications are an empty batch, not a failed read.
				if (error is WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_NOTIFY_ENUM_DIR)
				{
					retries = 0;
					isInCallback = true;
				}
				else if (retries < 2 && error is WIN32_ERROR.ERROR_RETRY or WIN32_ERROR.ERROR_BUSY or WIN32_ERROR.ERROR_NETWORK_BUSY
					or WIN32_ERROR.ERROR_SEM_TIMEOUT or WIN32_ERROR.ERROR_TIMEOUT or WIN32_ERROR.ERROR_NO_SYSTEM_RESOURCES)
				{
					// Retry only the read. Reloading the folder would repeatedly list slow shares.
					retryTimer ??= new System.Threading.Timer(RetryRead);
					retryTimer.Change(250 << retries++, Timeout.Infinite);
					return;
				}
				else
				{
					Release();
				}
			}

			if (error is not (WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_NOTIFY_ENUM_DIR))
			{
				App.Logger.LogWarning("Directory watcher stopped with error {ErrorCode}.", error);
				onReadFailed();
				return;
			}

			// Handled outside the lock, so that stopping never waits for the changes to be handled
			try
			{
				onChangesRead(error == WIN32_ERROR.ERROR_SUCCESS ? new ReadOnlySpan<byte>(buffer, (int)length) : ReadOnlySpan<byte>.Empty);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to handle the changes of a watched folder.");
			}

			lock (gate)
			{
				isInCallback = false;
				if (isStopped)
					Release();
				else
					StartRead();
			}
		}

		private void RetryRead(object? state)
		{
			lock (gate)
			{
				if (!isStopped)
					StartRead();
			}
		}

		private void StartRead()
		{
			overlapped->InternalLow = IntPtr.Zero;
			overlapped->InternalHigh = IntPtr.Zero;

			isReadPending = PInvoke.ReadDirectoryChanges(
				(HANDLE)directoryHandle.DangerousGetHandle(),
				buffer,
				BufferSize,
				watchSubtree,
				notifyFilters,
				null,
				overlapped,
				null);

			// Deliver immediate errors through the same path as an overlapped completion.
			startError = isReadPending ? WIN32_ERROR.ERROR_SUCCESS : (WIN32_ERROR)Marshal.GetLastPInvokeError();
			if (!isReadPending)
				readCompleted.Set();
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
			retryTimer?.Dispose();
			directoryHandle.Dispose();
			readCompleted.Dispose();
			NativeMemory.Free(buffer);
			NativeMemory.Free(overlapped);
		}
	}
}
