// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Files.Storage;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;
using Windows.Storage;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace Files.App.Server;

internal static class DriveCatalog
{
	private static readonly ConcurrentDictionary<string, byte> portable = new(StringComparer.OrdinalIgnoreCase);
	private static readonly ConcurrentDictionary<string, (string Id, StorageFolder Root)> portableRoots = new(StringComparer.OrdinalIgnoreCase);
	private static readonly ConcurrentDictionary<string, CachedTask<DriveItemInfo?>> drives = new(StringComparer.OrdinalIgnoreCase);
	private static readonly ConcurrentDictionary<(string Path, bool Cloud), CachedTask<DrivePropertiesInfo>> properties = new();
	private static readonly Lazy<Task> starting = new(() => ServerHost.InvokeAsync(Start));
	private static DeviceWatcher? watcher;

	internal static async Task<IReadOnlyList<string>> GetIdsAsync()
	{
		await starting.Value;
		return System.IO.DriveInfo.GetDrives().Select(drive => drive.Name).Concat(portable.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	private static void Start()
	{
		watcher = DeviceInformation.CreateWatcher(StorageDevice.GetDeviceSelector());
		watcher.Added += (_, item) =>
		{
			portable[item.Id] = 0;
			Changed(item.Id);
		};
		watcher.Removed += (sender, item) =>
		{
			portable.TryRemove(item.Id, out _);
			Changed(item.Id);
		};
		watcher.Updated += (_, item) => Changed(item.Id);
		watcher.EnumerationCompleted += (_, _) => ServerEvents.Notify(ServerChangeNames.Drives);
		watcher.Start();
		WindowsDriveManager.Default.DeviceAdded += OnDriveChanged;
		WindowsDriveManager.Default.DeviceRemoved += OnDriveChanged;
		WindowsDriveManager.Default.DeviceInserted += OnDriveChanged;
		WindowsDriveManager.Default.DeviceEjected += OnDriveChanged;
		WindowsDriveManager.Default.Start();
	}

	private static void OnDriveChanged(object? sender, DeviceEventArgs e)
	{
		Changed(e.DeviceId.TrimEnd('\\') + "\\");
		_ = Task.Run(() => SafetyExtensions.IgnoreExceptions(CatalogWatchers.RefreshRecycleBinWatcher, Program.Logger));
	}

	private static void Changed(string id)
	{
		MtpHelpers.ClearCache();
		drives.TryRemove(id, out _);
		foreach (var pair in portableRoots.Where(pair => pair.Value.Id == id))
			portableRoots.TryRemove(pair.Key, out _);
		properties.Clear();
		ServerEvents.Notify(ServerChangeNames.Drives);
	}

	internal static void Invalidate(string id)
	{
		if (drives.TryGetValue(id, out var drive))
			drive.Invalidate();

		// Portable-device IDs can cache a snapshot of the same filesystem drive.
		foreach (var portableId in portable.Keys)
		{
			if (drives.TryGetValue(portableId, out var portableDrive))
				portableDrive.Invalidate();
		}

		ServerEvents.Notify(ServerChangeNames.Drives);
	}

	internal static Task<DriveItemInfo?> GetAsync(string id) => drives.GetOrAdd(id,
		key => new CachedTask<DriveItemInfo?>(() => LoadAsync(key), TimeSpan.FromMinutes(1), allowNull: true)).GetAsync();

	private static async Task<DriveItemInfo?> LoadAsync(string id)
	{
		return await SafetyExtensions.IgnoreExceptions(async () =>
		{
			var isPortable = portable.ContainsKey(id);
			StorageFolder root;
			string label = string.Empty;
			var kind = DriveType.Removable;
			if (isPortable)
			{
				root = StorageDevice.FromId(id);
				if (!string.IsNullOrEmpty(root.Path) && !root.Path.StartsWith(@"\\?\", StringComparison.Ordinal))
					return await GetAsync(root.Path);
				var path = string.IsNullOrEmpty(root.Path) ? $"\\\\?\\{root.Name}\\" : root.Path;
				portableRoots[path] = (id, root);
			}
			else
			{
				var info = await Task.Factory.StartNew(() =>
				{
					var drive = new System.IO.DriveInfo(id);
					var ready = drive.IsReady || IsUnauthorizedDrive(drive);
					var type = drive.DriveType;
					var floppy = ready && type is System.IO.DriveType.Removable or System.IO.DriveType.Unknown && IsFloppyDrive(id);
					return (Ready: ready, Label: DriveLabel.GetExtendedDriveLabel(drive), Type: type, Floppy: floppy);
				}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				if (!info.Ready)
					return null;
				label = info.Label;
				kind = info.Floppy ? DriveType.FloppyDisk : info.Type switch
				{
					System.IO.DriveType.Fixed => DriveType.Fixed,
					System.IO.DriveType.Removable => DriveType.Removable,
					System.IO.DriveType.Network => DriveType.Network,
					System.IO.DriveType.Ram => DriveType.Ram,
					System.IO.DriveType.CDRom => DriveType.CDRom,
					System.IO.DriveType.NoRootDirectory => DriveType.NoRootDirectory,
					_ => DriveType.Unknown,
				};
				root = await StorageFolder.GetFolderFromPathAsync(id);
			}
			var name = kind == DriveType.CDRom && label.Length > 0 ? root.DisplayName.Replace(label[..Math.Min(32, label.Length)], label) : root.DisplayName;
			var icon = await STATask.RunPooled(() =>
			{
				var path = string.IsNullOrEmpty(root.Path) ? $"\\\\?\\{root.Name}\\" : root.Path;
				if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
					path = MtpHelpers.ResolveMtpShellPath(path) ?? path;
				return ShellImage.GetIcon(path, 40, true, IconOptions.ReturnIconOnly) ?? [];
			}, Program.Logger) ?? [];

			return new DriveItemInfo(id, root, name, label, kind, icon);
		}, Program.Logger);
	}

	private static bool IsUnauthorizedDrive(System.IO.DriveInfo driveInfo)
	{
		try
		{
			_ = Directory.EnumerateFileSystemEntries(driveInfo.Name).FirstOrDefault();
			return false;
		}
		catch (UnauthorizedAccessException)
		{
			// probably BitLocker locked drive.
			return true;
		}
		catch (IOException ex) when (ex.HResult == unchecked((int)0x80310000)) // FVE_E_LOCKED_VOLUME
		{
			// BitLocker locked drive.
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static unsafe bool IsFloppyDrive(string id)
	{
		const uint FileDeviceDisk = 0x00000007;

		var root = id.TrimEnd('\\', '/');
		string devicePath;
		if (root.StartsWith(@"\\.\", StringComparison.Ordinal) || root.StartsWith(@"\\?\", StringComparison.Ordinal))
			devicePath = root;
		else if (root.Length == 2 && char.IsAsciiLetter(root[0]) && root[1] == ':')
			devicePath = $@"\\.\{root}";
		else
			return false;

		using var handle = PInvoke.CreateFile(devicePath, 0,
			FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
			null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, 0, null);
		if (handle.IsInvalid)
			return false;

		Span<byte> buffer = stackalloc byte[2048];
		if (PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_STORAGE_GET_MEDIA_TYPES_EX, default, buffer, out var bytesReturned))
			return HasFloppyMediaTypesEx(buffer[..(int)Math.Min(bytesReturned, (uint)buffer.Length)], FileDeviceDisk);

		// flpydisk.sys and sfloppy.sys do not implement IOCTL_STORAGE_GET_MEDIA_TYPES_EX; fall back to disk media/geometry IOCTLs
		if (PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_DISK_GET_MEDIA_TYPES, default, buffer, out bytesReturned))
			return HasFloppyDiskGeometries(buffer[..(int)Math.Min(bytesReturned, (uint)buffer.Length)]);

		if (PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_DISK_GET_DRIVE_GEOMETRY, default, buffer, out bytesReturned))
			return HasFloppyDiskGeometries(buffer[..(int)Math.Min(bytesReturned, (uint)sizeof(DISK_GEOMETRY))]);

		return false;
	}

	private static unsafe bool HasFloppyMediaTypesEx(ReadOnlySpan<byte> data, uint expectedDeviceType)
	{
		if (data.Length < sizeof(GET_MEDIA_TYPES))
			return false;

		ref readonly var header = ref MemoryMarshal.AsRef<GET_MEDIA_TYPES>(data);
		if (header.DeviceType != expectedDeviceType)
			return false;

		var mediaOffset = sizeof(GET_MEDIA_TYPES) - sizeof(DEVICE_MEDIA_INFO);
		var items = MemoryMarshal.Cast<byte, DEVICE_MEDIA_INFO>(data[mediaOffset..]);
		var count = (int)Math.Min(header.MediaInfoCount, (uint)items.Length);
		for (var i = 0; i < count; i++)
		{
			if (IsFloppyMediaType(items[i].DeviceSpecific.RemovableDiskInfo.MediaType))
				return true;
		}

		return false;
	}

	private static bool HasFloppyDiskGeometries(ReadOnlySpan<byte> data)
	{
		foreach (ref readonly var geometry in MemoryMarshal.Cast<byte, DISK_GEOMETRY>(data))
		{
			if (IsFloppyMediaType((STORAGE_MEDIA_TYPE)geometry.MediaType))
				return true;
		}

		return false;
	}

	private static bool IsFloppyMediaType(STORAGE_MEDIA_TYPE mediaType) => (MEDIA_TYPE)mediaType switch
	{
		>= MEDIA_TYPE.F5_1Pt2_512 and <= MEDIA_TYPE.F5_160_512 => true,
		>= MEDIA_TYPE.F3_120M_512 and <= MEDIA_TYPE.F5_1Pt23_1024 => true,
		>= MEDIA_TYPE.F8_256_128 and <= MEDIA_TYPE.F3_32M_512 => true,
		_ => mediaType == STORAGE_MEDIA_TYPE.AVATAR_F2,
	};

	internal static Task<DrivePropertiesInfo> GetPropertiesAsync(string path, bool cloud) => properties.GetOrAdd((path, cloud),
		key => new CachedTask<DrivePropertiesInfo>(() => LoadPropertiesAsync(key.Path, key.Cloud), TimeSpan.FromSeconds(5))).GetAsync();

	private static async Task<DrivePropertiesInfo> LoadPropertiesAsync(string path, bool cloud)
	{
		if (cloud)
		{
			var quota = await SafetyExtensions.IgnoreExceptions(() => SyncRootHelpers.GetSyncRootQuotaAsync(path), Program.Logger);
			if (quota.Success)
				return new DrivePropertiesInfo(true, quota.Capacity, quota.Capacity >= quota.Used ? quota.Capacity - quota.Used : 0, string.Empty);
		}
		var root = portableRoots.TryGetValue(path, out var device) ? device.Root : await StorageFolder.GetFolderFromPathAsync(path);
		var values = await root.Properties.RetrievePropertiesAsync(new[] { "System.FreeSpace", "System.Capacity", "System.Volume.FileSystem" }).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
		return new DrivePropertiesInfo(values["System.Capacity"] is ulong && values["System.FreeSpace"] is ulong,
			values["System.Capacity"] is ulong capacity ? capacity : 0,
			values["System.FreeSpace"] is ulong free ? free : 0,
			values["System.Volume.FileSystem"] as string ?? string.Empty);
	}

	internal static void Stop()
	{
		if (watcher is null)
			return;
		if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
			watcher.Stop();
		WindowsDriveManager.Default.DeviceAdded -= OnDriveChanged;
		WindowsDriveManager.Default.DeviceRemoved -= OnDriveChanged;
		WindowsDriveManager.Default.DeviceInserted -= OnDriveChanged;
		WindowsDriveManager.Default.DeviceEjected -= OnDriveChanged;
		WindowsDriveManager.Default.Dispose();
	}
}
