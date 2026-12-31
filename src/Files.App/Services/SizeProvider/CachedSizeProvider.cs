// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.IO;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Threading;

namespace Files.App.Services.SizeProvider
{
	public sealed partial class CachedSizeProvider : ISizeProvider
	{
		private readonly ConcurrentDictionary<string, ulong> sizes = new();

		// Folders of this drive are sized in request order, user requests first; automatic sizing uses up to this many low priority threads
		private const int MaxWorkers = 4;
		// User requests can start up to this many extra workers
		private const int MaxUserWorkers = 4;
		private readonly Queue<SizeRequest> userRequests = new();
		private readonly Queue<SizeRequest> requests = new();
		private readonly object requestsLock = new();
		private CancellationTokenSource clearCTS = new();
		private int workerCount;
		private int idleWorkerCount;

		[ThreadStatic]
		private static bool isInBackgroundMode;

		public event EventHandler<SizeChangedEventArgs>? SizeChanged;

		public Task CleanAsync() => Task.CompletedTask;

		public Task ClearAsync()
		{
			lock (requestsLock)
			{
				clearCTS.Cancel();
				clearCTS = new();
			}

			sizes.Clear();
			return Task.CompletedTask;
		}

		public Task UpdateAsync(string path, CancellationToken cancellationToken, bool isUserRequested = false)
		{
			if (!sizes.ContainsKey(path))
				RaiseSizeChanged(path, 0, SizeChangedValueState.None);

			var startWorker = false;
			SizeRequest request;
			lock (requestsLock)
			{
				request = new(path, cancellationToken, clearCTS.Token);
				(isUserRequested ? userRequests : requests).Enqueue(request);
				if (idleWorkerCount > 0)
					Monitor.Pulse(requestsLock);

				// Starts a worker for a user request when no idle worker is left for it
				if (isUserRequested ? idleWorkerCount < userRequests.Count && workerCount < MaxWorkers + MaxUserWorkers : idleWorkerCount is 0 && workerCount < MaxWorkers)
				{
					workerCount++;
					startWorker = true;
				}
			}

			if (startWorker)
				new Thread(ProcessRequests) { IsBackground = true, Name = "Folder size" }.Start();

			return request.Completion.Task;
		}

		private void ProcessRequests()
		{
			while (true)
			{
				SizeRequest? request;
				var isUserRequested = false;
				lock (requestsLock)
				{
					// Waits briefly for the next folder of the listing before letting the thread end
					while (true)
					{
						if (userRequests.TryDequeue(out request))
						{
							isUserRequested = true;
							break;
						}

						// Workers beyond MaxWorkers are only for user requests, so they end instead of taking automatic ones
						if (workerCount > MaxWorkers)
						{
							workerCount--;
							return;
						}

						if (requests.TryDequeue(out request))
							break;

						idleWorkerCount++;
						var isSignaled = Monitor.Wait(requestsLock, 1000);
						idleWorkerCount--;
						if (!isSignaled && userRequests.Count is 0 && requests.Count is 0)
						{
							workerCount--;
							return;
						}
					}
				}

				try
				{
					// Low CPU and disk priority so automatic sizing never competes with loading the folder
					SetBackgroundMode(!isUserRequested);
					Calculate(request);
					request.Completion.TrySetResult();
				}
				catch (Exception ex)
				{
					request.Completion.TrySetException(ex);
				}
			}
		}

		private void Calculate(SizeRequest request)
		{
			if (request.IsCancelled)
				return;

			var stopwatch = Stopwatch.StartNew();
			ulong sizeSoFar = 0;
			var isCancelled = false;

			var size = CalculateFolder(request.Path, 0);

			// A cancelled total is partial, so it is neither kept nor shown
			if (isCancelled || request.IsCancelled)
				return;

			sizes[request.Path] = size;
			RaiseSizeChanged(request.Path, size, SizeChangedValueState.Final);

			ulong CalculateFolder(string path, int level)
			{
				if (string.IsNullOrEmpty(path))
					return 0;

				using var hFile = FindFirstFileEx(path, out var findData);
				if (hFile.IsInvalid)
					return 0;

				ulong size = 0;
				do
				{
					if (request.IsCancelled)
					{
						isCancelled = true;
						break;
					}

					if (((FileAttributes)findData.dwFileAttributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
						// Skip symbolic links and junctions
						continue;

					if (((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) != FileAttributes.Directory)
					{
						var fileSize = (ulong)findData.GetSize();
						size += fileSize;
						sizeSoFar += fileSize;
					}
					else
					{
						string fileName = findData.cFileName.ToString();
						if (fileName is not "." and not "..")
						{
							var folderPath = Path.Combine(path, fileName);
							var folderSize = CalculateFolder(folderPath, level + 1);
							if (isCancelled || request.IsCancelled)
							{
								isCancelled = true;
								break;
							}

							size += folderSize;
							if (level <= 3)
								sizes[folderPath] = folderSize;
						}
					}

					if (stopwatch.ElapsedMilliseconds > 500 && !request.IsCancelled)
					{
						// Limit updates to every 0.5 seconds to prevent crashes due to frequent updates
						stopwatch.Restart();
						RaiseSizeChanged(request.Path, sizeSoFar, SizeChangedValueState.Intermediate);
					}
				} while (PInvoke.FindNextFile(hFile, out findData));

				return size;
			}
		}

		private static unsafe FindCloseSafeHandle FindFirstFileEx(string path, out WIN32_FIND_DATAW findData)
		{
			WIN32_FIND_DATAW data = default;
			var hFile = PInvoke.FindFirstFileEx($"{path}{Path.DirectorySeparatorChar}*.*", FINDEX_INFO_LEVELS.FindExInfoBasic,
				&data, FINDEX_SEARCH_OPS.FindExSearchNameMatch, FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);
			findData = data;
			return hFile;
		}

		public bool TryGetSize(string path, out ulong size) => sizes.TryGetValue(path, out size);

		public void Dispose()
		{
			lock (requestsLock)
				clearCTS.Cancel();
		}

		private void RaiseSizeChanged(string path, ulong newSize, SizeChangedValueState valueState)
		{
			// Handlers can take locks the UI thread waits on, so they must not run at the scan's low priority
			var wasInBackgroundMode = isInBackgroundMode;
			SetBackgroundMode(false);
			try
			{
				SizeChanged?.Invoke(this, new SizeChangedEventArgs(path, newSize, valueState));
			}
			finally
			{
				SetBackgroundMode(wasInBackgroundMode);
			}
		}

		private static void SetBackgroundMode(bool enable)
		{
			if (enable == isInBackgroundMode)
				return;

			PInvoke.SetThreadPriority(PInvoke.GetCurrentThread(), enable ? THREAD_PRIORITY.THREAD_MODE_BACKGROUND_BEGIN : THREAD_PRIORITY.THREAD_MODE_BACKGROUND_END);
			isInBackgroundMode = enable;
		}

		private sealed class SizeRequest(string path, CancellationToken cancellationToken, CancellationToken clearToken)
		{
			public string Path { get; } = path;

			public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

			public bool IsCancelled => cancellationToken.IsCancellationRequested || clearToken.IsCancellationRequested;
		}
	}
}
