// Copyright (c) Files Community
// Licensed under the MIT License.

using System.IO;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Files.Storage;

public static class FileIdentity
{
	/// <summary>Gets a file path from its file reference number.</summary>
	/// <param name="frn">File reference number.</param>
	/// <param name="volumeHint">Drive containing the file (e.g. "C:\").</param>
	/// <returns>The file path, or null if it cannot be resolved.</returns>
	public static string? PathFromFileId(ulong frn, string volumeHint)
	{
		string? volumePath = Path.GetPathRoot(volumeHint);
		if (string.IsNullOrEmpty(volumePath))
			return null;

		using var volumeHandle = PInvoke.CreateFile(volumePath, (uint)FILE_ACCESS_RIGHTS.FILE_GENERIC_READ, FILE_SHARE_MODE.FILE_SHARE_READ, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
		if (volumeHandle.IsInvalid)
			return null;

		FILE_ID_DESCRIPTOR fileId = new() { dwSize = (uint)Marshal.SizeOf<FILE_ID_DESCRIPTOR>(), Type = FILE_ID_TYPE.FileIdType };
		fileId.FileId = (long)frn;

		using var hFile = PInvoke.OpenFileById(volumeHandle, fileId, (uint)FILE_ACCESS_RIGHTS.FILE_GENERIC_READ, FILE_SHARE_MODE.FILE_SHARE_READ, null, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS);
		if (hFile.IsInvalid)
			return null;

		Span<char> path = stackalloc char[4096];
		uint length = PInvoke.GetFinalPathNameByHandle(hFile, path, GETFINALPATHNAMEBYHANDLE_FLAGS.FILE_NAME_NORMALIZED | GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_DOS);
		return length is > 0 and < 4096 ? path[..(int)length].ToString() : null;
	}

	public static unsafe ulong? GetFileFRN(string filePath)
	{
		using var handle = PInvoke.CreateFile(filePath, (uint)FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
		if (!handle.IsInvalid)
		{
			try
			{
				FILE_ID_INFO fileId = default;
				if (PInvoke.GetFileInformationByHandleEx(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdInfo, MemoryMarshal.AsBytes(new Span<FILE_ID_INFO>(ref fileId))))
					return BitConverter.ToUInt64(fileId.FileId.Identifier.AsReadOnlySpan());
			}
			catch { }
		}
		return null;
	}

	/// <summary>Gets a file's change time, write time and attributes, which together change whenever its content, metadata or name does.</summary>
	/// <returns>The values, or null if they can't be read or the file system keeps no change time.</returns>
	public static (long ChangeTime, long LastWriteTime, uint Attributes)? GetChangeStamp(string filePath)
	{
		using var handle = PInvoke.CreateFile(filePath, (uint)FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
		FILE_BASIC_INFO info = default;
		if (handle.IsInvalid || !PInvoke.GetFileInformationByHandleEx(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo, MemoryMarshal.AsBytes(new Span<FILE_BASIC_INFO>(ref info))) || info.ChangeTime == 0)
			return null;

		return (info.ChangeTime, info.LastWriteTime, info.FileAttributes);
	}

	/// <summary>Gets the change stamps of a folder's files by name, as <see cref="GetChangeStamp"/> does, from one directory query.</summary>
	/// <returns>The stamps, or as many as were read before an error.</returns>
	public static Dictionary<string, (long ChangeTime, long LastWriteTime, uint Attributes)> GetChildChangeStamps(string folderPath)
	{
		var stamps = new Dictionary<string, (long, long, uint)>(StringComparer.Ordinal);
		var buffer = new byte[64 * 1024];
		try
		{
			using var handle = PInvoke.CreateFile(folderPath, (uint)FILE_ACCESS_RIGHTS.FILE_LIST_DIRECTORY, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
			while (!handle.IsInvalid && PInvoke.GetFileInformationByHandleEx(handle, FILE_INFO_BY_HANDLE_CLASS.FileFullDirectoryInfo, buffer))
			{
				// FILE_FULL_DIR_INFO entries: next offset at 0, LastWriteTime at 24, ChangeTime at 32, attributes at 56, name length at 60, name at 68
				for (int offset = 0, next = 1; next > 0; offset += next)
				{
					next = BitConverter.ToInt32(buffer, offset);
					var (changeTime, attributes) = (BitConverter.ToInt64(buffer, offset + 32), BitConverter.ToUInt32(buffer, offset + 56));
					if (changeTime != 0 && (attributes & (uint)FileAttributes.Directory) == 0)
						stamps[System.Text.Encoding.Unicode.GetString(buffer, offset + 68, BitConverter.ToInt32(buffer, offset + 60))] = (changeTime, BitConverter.ToInt64(buffer, offset + 24), attributes);
				}
			}
		}
		catch (Exception)
		{
			// A partial list only costs the missing files a full load next time
		}

		return stamps;
	}
}
