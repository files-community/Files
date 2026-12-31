// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Windows.Storage;
using Windows.System.Power;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace Files.App.Server;

/// <summary>
/// Opens the name index of a drive when it's searched, and closes it when it hasn't been used for a while.
/// </summary>
internal static class NameIndexCatalog
{
	private const int maxUnsavedFolderCount = 2000;

	private static readonly TimeSpan closeDelay = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan maxUpdateTime = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan maintenanceInterval = TimeSpan.FromMinutes(30);

	// The changes made by another system aren't always in the journal
	private static readonly TimeSpan maxIndexAge = TimeSpan.FromDays(7);
	private static readonly TimeSpan maxUnusedTime = TimeSpan.FromDays(30);

	private static readonly ConcurrentDictionary<string, IndexedDrive> drives = new(StringComparer.OrdinalIgnoreCase);
	private static Timer? maintenanceTimer;

	private static string FolderPath => ApplicationData.Current.LocalCacheFolder.Path;

	/// <summary>
	/// Keeps the existing indexes up to date, since the journal of a drive only contains the latest changes.
	/// </summary>
	internal static void Initialize()
		=> maintenanceTimer ??= new(_ => Maintain(), null, TimeSpan.FromMinutes(1), maintenanceInterval);

	internal static void Stop()
		=> maintenanceTimer?.Dispose();

	/// <summary>
	/// Loads the index of the drive of a folder, or builds it if it's missing, before it's searched.
	/// </summary>
	internal static void Prepare(string folder)
		=> GetDrive(Path.GetPathRoot(folder))?.OpenAsync(isSearch: true);

	/// <summary>
	/// Searches in the up to date index of the drive of a folder. If it's missing, it's built in the background for the next searches.
	/// </summary>
	/// <returns>The result, or null if there is no index and the disk has to be read instead.</returns>
	internal static T? Search<T>(string folder, Func<FileNameIndex, T?> search, CancellationToken token) where T : class
		=> GetDrive(Path.GetPathRoot(folder))?.Search(search, token);

	/// <summary>
	/// Deletes the indexes when the setting is turned off.
	/// </summary>
	internal static void DeleteAll()
	{
		foreach (var drive in drives.Values)
			drive.Close();

		foreach (var filePath in Directory.GetFiles(FolderPath, "NameIndex?.bin*"))
			SafetyExtensions.IgnoreExceptions(() => File.Delete(filePath), Program.Logger);
	}

	private static IndexedDrive? GetDrive(string? root)
	{
		// An index built as administrator would contain names that the user isn't allowed to see
		if (root is not [_, ':', '\\'] || !ServerHost.UseSearchIndex || Environment.IsPrivilegedProcess)
			return null;

		var drive = drives.GetOrAdd(root, x => new(x.ToUpperInvariant()));
		return drive.IsSupported ? drive : null;
	}

	private static void Maintain()
	{
		try
		{
			foreach (var filePath in Directory.GetFiles(FolderPath, "NameIndex?.bin"))
			{
				if (DateTime.UtcNow - File.GetLastWriteTimeUtc(filePath) > maxUnusedTime)
					File.Delete(filePath);
				else
					GetDrive($@"{Path.GetFileNameWithoutExtension(filePath)[^1]}:\")?.Maintain();
			}
		}
		catch (Exception ex)
		{
			Program.Logger.LogWarning(ex, "Failed to update the name indexes");
		}
	}

	private sealed class IndexedDrive
	{
		private readonly string root;
		private readonly string filePath;
		private readonly int threadCount;
		private readonly Lock stateLock = new();
		private readonly Lock saveLock = new();
		private readonly Timer closeTimer;
		private FileNameIndex? index;
		private Task<FileNameIndex?>? openTask;
		private bool isBuilding;
		private bool hasBuildFailed;
		private DateTime savedBuildDate;

		// The date of the file is the last time the index was used
		private DateTime LastUse => File.Exists(filePath) ? File.GetLastWriteTimeUtc(filePath) : DateTime.UtcNow;

		internal bool IsSupported { get; }

		internal IndexedDrive(string root)
		{
			this.root = root;
			filePath = Path.Combine(FolderPath, $"NameIndex{root[0]}.bin");
			closeTimer = new(_ => Close());
			IsSupported = IsInternalNtfsDrive(root, out var isHardDisk) && FileChangeJournal.TryGetRange(root, out _, out _, out _);

			// Hard disks are slower when several folders are read at the same time
			threadCount = isHardDisk ? 1 : Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
		}

		internal T? Search<T>(Func<FileNameIndex, T?> search, CancellationToken token) where T : class
		{
			// The disk is read instead if a folder is too slow to answer
			var task = OpenAsync(isSearch: true);
			if (!task.Wait((int)maxUpdateTime.TotalMilliseconds, token) || task.Result is not { } currentIndex)
				return null;

			try
			{
				return search(currentIndex);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				Program.Logger.LogWarning(ex, "Failed to search in the name index");
				Delete(currentIndex);
				return null;
			}
		}

		internal void Maintain()
		{
			// The index is only updated when half of the journal was added since it was saved
			if (!FileNameIndex.TryReadPosition(root, filePath, out var savedJournalId, out var savedPosition) ||
				!FileChangeJournal.TryGetRange(root, out var journalId, out var firstPosition, out var nextPosition) ||
				savedJournalId != journalId || savedPosition - firstPosition < (nextPosition - firstPosition) / 2)
				_ = OpenAsync(isSearch: false);
		}

		internal Task<FileNameIndex?> OpenAsync(bool isSearch)
		{
			lock (stateLock)
			{
				if (openTask is not { IsCompleted: false })
					openTask = Task.Run(() => Open(isSearch));

				return openTask;
			}
		}

		internal void Close()
		{
			lock (stateLock)
			{
				// The latest changes are read again from the journal, unless there are too many of them
				if (index?.UnsavedFolderCount > maxUnsavedFolderCount && ServerHost.UseSearchIndex)
					TrySave(index, LastUse);

				index = null;
			}
		}

		private FileNameIndex? Open(bool isSearch)
		{
			var previousIndex = index;
			var currentIndex = previousIndex;

			var lastUse = isSearch ? DateTime.UtcNow : LastUse;
			try
			{
				if (currentIndex is null && File.Exists(filePath))
					currentIndex = FileNameIndex.Load(root, filePath);

				if (currentIndex?.TryUpdate(threadCount) is not true)
					currentIndex = null;
			}
			catch (Exception ex)
			{
				Program.Logger.LogWarning(ex, "Failed to open the name index");
				currentIndex = null;
			}

			if (currentIndex is null)
				Delete(previousIndex);
			else if (!isSearch)
				TrySave(currentIndex, lastUse);
			else
				SafetyExtensions.IgnoreExceptions(() => File.SetLastWriteTimeUtc(filePath, lastUse));

			if (currentIndex is null || DateTime.UtcNow - currentIndex.BuildDate > maxIndexAge)
				StartBuild(lastUse);

			lock (stateLock)
			{
				if (ServerHost.UseSearchIndex && (index is null || index == previousIndex))
					index = currentIndex;

				closeTimer.Change(closeDelay, Timeout.InfiniteTimeSpan);
			}

			return currentIndex;
		}

		private void StartBuild(DateTime lastUse)
		{
			// The whole drive has to be read, which can wait when the battery is low
			if (PowerManager.EnergySaverStatus is EnergySaverStatus.On)
				return;

			lock (stateLock)
			{
				if (isBuilding || hasBuildFailed)
					return;

				isBuilding = true;
			}

			new Thread(() => Build(lastUse)) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
		}

		private void Build(DateTime lastUse)
		{
			FileNameIndex? newIndex = null;
			try
			{
				newIndex = FileNameIndex.Build(root, threadCount);
			}
			catch (Exception ex)
			{
				Program.Logger.LogWarning(ex, "Failed to build the name index");
			}

			var isSaved = newIndex is not null && TrySave(newIndex, lastUse);
			lock (stateLock)
			{
				isBuilding = false;

				// The setting can have been turned off in the meantime
				if (!ServerHost.UseSearchIndex)
					return;

				// Not tried again until the server is restarted
				hasBuildFailed = !isSaved;
				index = newIndex ?? index;
				closeTimer.Change(closeDelay, Timeout.InfiniteTimeSpan);
			}
		}

		private void Delete(FileNameIndex? failedIndex)
		{
			lock (stateLock)
			{
				// A new index can have been built in the meantime
				if (index != failedIndex)
					return;

				index = null;
			}

			SafetyExtensions.IgnoreExceptions(() => File.Delete(filePath));
		}

		private bool TrySave(FileNameIndex savedIndex, DateTime lastUse)
		{
			lock (saveLock)
			{
				// A newer index can have been saved in the meantime
				if (savedIndex.BuildDate < savedBuildDate)
					return true;

				if (!ServerHost.UseSearchIndex || !TrySaveCore(savedIndex, lastUse))
					return false;

				savedBuildDate = savedIndex.BuildDate;

				// The files are deleted when the setting is turned off, which can be before this one is saved
				if (!ServerHost.UseSearchIndex)
					SafetyExtensions.IgnoreExceptions(() => File.Delete(filePath), Program.Logger);

				return true;
			}
		}

		private bool TrySaveCore(FileNameIndex savedIndex, DateTime lastUse)
		{
			// Another app, like an antivirus, can have the file open for a moment
			for (var isRetry = false; ; isRetry = true)
			{
				try
				{
					savedIndex.Save(filePath);
					File.SetLastWriteTimeUtc(filePath, lastUse);
					return true;
				}
				catch (Exception ex) when (!isRetry && ex is (IOException or UnauthorizedAccessException))
				{
					Thread.Sleep(500);
				}
				catch (Exception ex)
				{
					Program.Logger.LogWarning(ex, "Failed to save the name index");
					return false;
				}
			}
		}
	}

	// The other drives can be changed on another computer
	private static bool IsInternalNtfsDrive(string root, out bool isHardDisk)
	{
		isHardDisk = false;
		try
		{
			if (new DriveInfo(root) is not { DriveType: System.IO.DriveType.Fixed, DriveFormat: "NTFS" })
				return false;
		}
		catch (Exception)
		{
			return false;
		}

		using var handle = PInvoke.CreateFile(
			$@"\\.\{root[0]}:",
			0,
			FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
			null,
			FILE_CREATION_DISPOSITION.OPEN_EXISTING,
			0,
			null);
		if (handle.IsInvalid ||
			!TryQuery(STORAGE_PROPERTY_ID.StorageDeviceProperty, out STORAGE_DEVICE_DESCRIPTOR device) ||
			device.BusType is STORAGE_BUS_TYPE.BusTypeUsb or STORAGE_BUS_TYPE.BusType1394)
			return false;

		isHardDisk = TryQuery(STORAGE_PROPERTY_ID.StorageDeviceSeekPenaltyProperty, out DEVICE_SEEK_PENALTY_DESCRIPTOR seekPenalty) && seekPenalty.IncursSeekPenalty;
		return true;

		unsafe bool TryQuery<T>(STORAGE_PROPERTY_ID id, out T descriptor) where T : unmanaged
		{
			var query = new STORAGE_PROPERTY_QUERY { PropertyId = id, QueryType = STORAGE_QUERY_TYPE.PropertyStandardQuery };
			descriptor = default;
			return PInvoke.DeviceIoControl(
				handle,
				PInvoke.IOCTL_STORAGE_QUERY_PROPERTY,
				MemoryMarshal.AsBytes(new ReadOnlySpan<STORAGE_PROPERTY_QUERY>(in query)),
				MemoryMarshal.AsBytes(new Span<T>(ref descriptor)),
				out _,
				null);
		}
	}
}
