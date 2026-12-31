// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Threading;

namespace Files.App.Services.SizeProvider
{
	public sealed partial class CachedSizeProvider : ISizeProvider
	{
		private readonly ConcurrentDictionary<string, ulong> sizes = new();

		// Folders of this drive are sized in request order by a few low priority threads, user requests first
		private const int MaxWorkers = 4;

		// Subfolders of a network folder sized at once for a user request, with a limit on the extra threads across requests
		private const int MaxSubfoldersAtOnce = 4;
		private const int MaxSubfolderThreads = 12;
		private int subfolderThreadCount;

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

				// A user request never waits for a running scan or for another user request
				if (isUserRequested ? idleWorkerCount < userRequests.Count : idleWorkerCount is 0 && workerCount < MaxWorkers)
				{
					workerCount++;
					startWorker = true;
				}
			}

			if (startWorker)
				StartThread(ProcessRequests);

			return request.Completion.Task;
		}

		private static Thread StartThread(ThreadStart start)
		{
			var thread = new Thread(start) { IsBackground = true, Name = "Folder size" };
			thread.Start();
			return thread;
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
					Calculate(request, isUserRequested);
					request.Completion.TrySetResult();
				}
				catch (Exception ex)
				{
					request.Completion.TrySetException(ex);
				}
			}
		}

		private void Calculate(SizeRequest request, bool isUserRequested)
		{
			if (request.IsCancelled)
				return;

			var stopwatch = Stopwatch.StartNew();
			ulong sizeSoFar = 0;
			var isCancelled = false;
			var progressLock = new Lock();
			var walksSubfoldersAtOnce = isUserRequested && DriveHelpers.IsNetworkStorageItem(request.Path);

			var size = CalculateFolder(request.Path, 0);

			// A cancelled total is partial, so it is neither kept nor shown
			if (IsStopped())
				return;

			sizes[request.Path] = size;
			RaiseSizeChanged(request.Path, size, SizeChangedValueState.Final);

			bool IsStopped() => Volatile.Read(ref isCancelled) || request.IsCancelled;

			ulong CalculateFolder(string path, int level)
			{
				if (string.IsNullOrEmpty(path) || IsStopped())
					return 0;

				using var hFile = FindFirstFileEx(path, out var findData);
				if (hFile.IsInvalid)
					return 0;

				ulong size = 0;
				List<string>? subfolders = walksSubfoldersAtOnce && level is 0 ? [] : null;
				do
				{
					if (IsStopped())
						break;

					if (((FileAttributes)findData.dwFileAttributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
						// Skip symbolic links and junctions
						continue;

					if (((FileAttributes)findData.dwFileAttributes & FileAttributes.Directory) != FileAttributes.Directory)
					{
						var fileSize = (ulong)findData.GetSize();
						size += fileSize;
						Interlocked.Add(ref sizeSoFar, fileSize);
					}
					else
					{
						string fileName = findData.cFileName.ToString();
						if (fileName is not "." and not "..")
						{
							var folderPath = Path.Combine(path, fileName);
							if (subfolders is not null)
							{
								subfolders.Add(folderPath);
								continue;
							}

							var folderSize = CalculateFolder(folderPath, level + 1);
							if (IsStopped())
								break;

							size += folderSize;
							if (level <= 3)
								sizes[folderPath] = folderSize;
						}
					}

					if (stopwatch.ElapsedMilliseconds > 500 && !IsStopped())
					{
						lock (progressLock)
						{
							// Limit updates to every 0.5 seconds
							if (stopwatch.ElapsedMilliseconds > 500)
							{
								stopwatch.Restart();
								RaiseSizeChanged(request.Path, Interlocked.Read(ref sizeSoFar), SizeChangedValueState.Intermediate);
							}
						}
					}
				} while (PInvoke.FindNextFile(hFile, out findData));

				if (subfolders is { Count: > 0 } && !IsStopped())
					size += CalculateSubfolders(subfolders, level + 1);

				return size;
			}

			ulong CalculateSubfolders(List<string> subfolders, int level)
			{
				ulong size = 0;
				var next = -1;
				ExceptionDispatchInfo? error = null;

				var threads = new List<Thread>(MaxSubfoldersAtOnce - 1);
				var reserved = 0;
				try
				{
					for (var i = 1; i < Math.Min(MaxSubfoldersAtOnce, subfolders.Count); i++)
					{
						if (Interlocked.Increment(ref subfolderThreadCount) > MaxSubfolderThreads)
						{
							Interlocked.Decrement(ref subfolderThreadCount);
							break;
						}

						reserved++;
						threads.Add(StartThread(CalculateNext));
					}

					CalculateNext();
				}
				finally
				{
					threads.ForEach(x => x.Join());
					Interlocked.Add(ref subfolderThreadCount, -reserved);
				}

				error?.Throw();
				return size;

				void CalculateNext()
				{
					try
					{
						int index;
						while (!IsStopped() && (index = Interlocked.Increment(ref next)) < subfolders.Count)
						{
							var folderSize = CalculateFolder(subfolders[index], level);
							if (IsStopped())
								return;

							Interlocked.Add(ref size, folderSize);
							sizes[subfolders[index]] = folderSize;
						}
					}
					catch (Exception ex)
					{
						Volatile.Write(ref isCancelled, true);
						Interlocked.CompareExchange(ref error, ExceptionDispatchInfo.Capture(ex), null);
					}
				}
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
