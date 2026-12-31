// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace Files.App.Server;

/// <summary>
/// Reads the journal in which NTFS records the changes made on a drive, which doesn't require administrator rights.
/// </summary>
internal static class FileChangeJournal
{
	private const uint NameChangeReasons =
		PInvoke.USN_REASON_FILE_CREATE |
		PInvoke.USN_REASON_FILE_DELETE |
		PInvoke.USN_REASON_RENAME_OLD_NAME |
		PInvoke.USN_REASON_RENAME_NEW_NAME |
		PInvoke.USN_REASON_HARD_LINK_CHANGE;

	// A folder can become hidden, or be turned into a junction
	private const uint FolderChangeReasons =
		PInvoke.USN_REASON_BASIC_INFO_CHANGE |
		PInvoke.USN_REASON_REPARSE_POINT_CHANGE;

	/// <summary>
	/// Gets the identifier of the journal, and the positions of its oldest change and of the next one.
	/// </summary>
	/// <returns>False if the drive has no journal.</returns>
	public static bool TryGetRange(string root, out ulong journalId, out long firstPosition, out long nextPosition)
	{
		using var handle = OpenDrive(root);
		var isRead = TryQuery(handle, out var journal);
		(journalId, firstPosition, nextPosition) = (journal.UsnJournalID, GetFirstPosition(journal), journal.NextUsn);
		return isRead;
	}

	/// <summary>
	/// Adds the folders to read again because of the changes made after a position, which is moved to the end of the journal.
	/// </summary>
	/// <returns>False if some of the changes are no longer in the journal.</returns>
	public static unsafe bool TryReadChangedFolders(string root, ulong journalId, ref long position, HashSet<ulong> changedFolders)
	{
		using var handle = OpenDrive(root);
		if (!TryQuery(handle, out var journal) || journal.UsnJournalID != journalId || position < GetFirstPosition(journal) || position > journal.NextUsn)
			return false;

		var buffer = new byte[64 * 1024];
		while (position < journal.NextUsn)
		{
			var request = new READ_USN_JOURNAL_DATA_V1
			{
				StartUsn = position,
				ReasonMask = NameChangeReasons | FolderChangeReasons | PInvoke.USN_REASON_SECURITY_CHANGE,
				UsnJournalID = journalId,
				MinMajorVersion = 2,
				MaxMajorVersion = 2,
			};

			if (!PInvoke.DeviceIoControl(handle, PInvoke.FSCTL_READ_UNPRIVILEGED_USN_JOURNAL, MemoryMarshal.AsBytes(new ReadOnlySpan<READ_USN_JOURNAL_DATA_V1>(in request)), buffer, out var length, null))
				return false;

			// The records follow the position of the next one
			for (var offset = sizeof(long); offset < length;)
			{
				var record = MemoryMarshal.Read<USN_RECORD_V2>(buffer.AsSpan(offset));
				var isFolder = ((FileAttributes)record.FileAttributes).HasFlag(FileAttributes.Directory);
				if ((record.Reason & NameChangeReasons) != 0 || (isFolder && (record.Reason & FolderChangeReasons) != 0))
					changedFolders.Add(record.ParentFileReferenceNumber);

				// The folder itself can be readable now
				if (isFolder && (record.Reason & PInvoke.USN_REASON_SECURITY_CHANGE) != 0)
					changedFolders.Add(record.FileReferenceNumber);

				offset += (int)record.RecordLength;
			}

			var nextPosition = MemoryMarshal.Read<long>(buffer);
			if (nextPosition <= position)
				break;

			position = nextPosition;
		}

		return true;
	}

	// Some changes can be missing before the lowest valid position, when the drive was used by another system
	private static long GetFirstPosition(USN_JOURNAL_DATA_V0 journal)
		=> Math.Max(journal.FirstUsn, journal.LowestValidUsn);

	private static unsafe bool TryQuery(SafeFileHandle handle, out USN_JOURNAL_DATA_V0 journal)
	{
		journal = default;
		return !handle.IsInvalid &&
			PInvoke.DeviceIoControl(handle, PInvoke.FSCTL_QUERY_USN_JOURNAL, [], MemoryMarshal.AsBytes(new Span<USN_JOURNAL_DATA_V0>(ref journal)), out _, null);
	}

	// The root folder is opened instead of the volume, which requires administrator rights
	private static SafeFileHandle OpenDrive(string root)
		=> PInvoke.CreateFile(
			Path.GetPathRoot(root)!,
			(uint)FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES,
			FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
			null,
			FILE_CREATION_DISPOSITION.OPEN_EXISTING,
			FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,
			null);
}
