// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Shared.Helpers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Files.App.Server;

/// <summary>
/// Keeps the name of every item of an NTFS drive in memory. Only the folders listed in the change journal of the drive are read again.
/// </summary>
internal sealed class FileNameIndex
{
	private const int FormatVersion = 3;
	private const int ReadBufferSize = 64 * 1024;

	// Stored in the upper bits of the parents
	private const uint FolderFlag = 0x80000000;
	private const uint HiddenFlag = 0x40000000;
	private const uint DeletedFlag = 0x20000000;
	private const uint CloudFlag = 0x10000000;
	private const uint IdMask = 0x0FFFFFFF;

	private readonly string root;
	private readonly Lock itemsLock = new();

	// Names in lowercase and without accents, in UTF-8 and separated by a null byte
	private byte[] text;
	private int[] starts;
	private uint[] parents;
	private int textLength;
	private int count;
	private bool hasDeletedItems;

	// The original names are made from the text and its uppercase letters, except those that aren't ASCII
	private byte[] upperCaseBits;
	private Dictionary<int, string> otherNames;

	private readonly Dictionary<ulong, int> folderIds;

	// Folders to read again at the next update
	private readonly HashSet<ulong> unreadFolders = [];

	private ulong journalId;
	private long journalPosition;

	public int Count => count;

	public DateTime BuildDate { get; private init; } = DateTime.UtcNow;

	/// <summary>
	/// The number of folders read by the updates since the index was built or saved.
	/// </summary>
	public int UnsavedFolderCount { get; private set; }

	private FileNameIndex(string root, int itemCapacity, int textCapacity)
	{
		this.root = root;
		text = new byte[textCapacity];
		upperCaseBits = new byte[textCapacity / 8 + 1];
		starts = new int[itemCapacity];
		parents = new uint[itemCapacity];
		otherNames = [];
		folderIds = [];
	}

	/// <summary>
	/// Reads the whole drive.
	/// </summary>
	/// <returns>The index, or null if the drive has no change journal.</returns>
	public static FileNameIndex? Build(string root, int threadCount)
	{
		var index = new FileNameIndex(root, 1 << 16, 1 << 20);

		// Items changed while the drive is read are found in the journal by the first update
		if (!FileChangeJournal.TryGetRange(root, out index.journalId, out _, out index.journalPosition) || FileIdentity.GetFileFRN(root) is not { } rootFileId)
			return null;

		index.Add(root, 0, FolderFlag);
		index.folderIds.Add(rootFileId, 0);
		index.ReadFolders([new(root, rootFileId, 0)], threadCount);
		return index;
	}

	/// <summary>
	/// Applies the changes made since the last update, including those made while the app was closed.
	/// </summary>
	/// <returns>False if the changes are unknown, in which case the index must be built again.</returns>
	public bool TryUpdate(int threadCount)
	{
		lock (itemsLock)
		{
			var changedFolders = new HashSet<ulong>(unreadFolders);
			if (!FileChangeJournal.TryReadChangedFolders(root, journalId, ref journalPosition, changedFolders))
				return false;

			Update(changedFolders, threadCount);
			return true;
		}
	}

	/// <summary>
	/// Finds the folders that directly contain matching items.
	/// </summary>
	/// <param name="folder">The folder to search in, including its subfolders.</param>
	/// <returns>The folders, or null if the folder isn't in the index or if there are more than <paramref name="maxCount"/> of them.</returns>
	public NameSearchInfo? FindFolders(string folder, FileNameMatcher matcher, int maxCount, CancellationToken token)
	{
		lock (itemsLock)
		{
			var paths = new Dictionary<int, string>();
			if (GetScopes(folder, paths) is not { } scopes)
				return null;

			var isFound = new bool[count];
			foreach (var id in FindItems(matcher, token))
			{
				if ((parents[id] & DeletedFlag) == 0)
					isFound[(int)(parents[id] & IdMask)] = true;
			}

			var ids = Enumerable.Range(0, count).Where(id => isFound[id] && scopes[id].HasFlag(Scope.Inside)).Take(maxCount + 1).ToList();
			return ids.Count > maxCount ? null : new(
				[.. ids.Select(id => GetPath(id, paths))],
				[.. ids.Select(id => (byte)(scopes[id] & ~Scope.Inside))]);
		}
	}

	/// <summary>
	/// Finds the best matches: the items that aren't hidden, then the names that start with the search, then the shortest names.
	/// </summary>
	/// <param name="folder">The folder to search in, including its subfolders.</param>
	/// <returns>The paths, or null if the folder isn't in the index.</returns>
	public NameSearchInfo? FindBestItems(string folder, FileNameMatcher matcher, int maxCount, CancellationToken token)
	{
		lock (itemsLock)
		{
			var paths = new Dictionary<int, string>();
			if (GetScopes(folder, paths) is not { } scopes)
				return null;

			var literal = Encoding.UTF8.GetBytes(matcher.Literal);
			var bestItems = new PriorityQueue<int, (int, int, int, int)>();
			foreach (var id in FindItems(matcher, token))
			{
				var parentScope = scopes[(int)(parents[id] & IdMask)];
				if ((parents[id] & DeletedFlag) != 0 || !parentScope.HasFlag(Scope.Inside))
					continue;

				// The worst item is the first one of the queue
				var isStart = text.AsSpan(starts[id]).StartsWith(literal);
				var isHidden = parentScope.HasFlag(Scope.Hidden) || (parents[id] & HiddenFlag) != 0;
				var rank = (isHidden ? 0 : 1, isStart ? 1 : 0, starts[id] - GetEnd(id), -id);
				if (bestItems.Count < maxCount)
					bestItems.Enqueue(id, rank);
				else
					bestItems.EnqueueDequeue(id, rank);
			}

			var ids = new List<int>();
			while (bestItems.TryDequeue(out var id, out _))
				ids.Add(id);

			ids.Reverse();
			return new(
				[.. ids.Select(id => Path.Join(GetPath((int)(parents[id] & IdMask), paths), GetName(id)))],
				[.. ids.Select(id => (byte)(scopes[(int)(parents[id] & IdMask)] & ~Scope.Inside))]);
		}
	}

	public void Save(string filePath)
	{
		lock (itemsLock)
		{
			if (hasDeletedItems)
				RemoveDeletedItems();

			var temporaryPath = $"{filePath}.tmp";
			try
			{
				using (var stream = File.Create(temporaryPath, ReadBufferSize))
				{
					using var writer = new BinaryWriter(stream);
					writer.Write(FormatVersion);
					writer.Write(root);
					writer.Write(journalId);
					writer.Write(journalPosition);
					writer.Write(BuildDate.Ticks);
					writer.Write(count);
					writer.Write(textLength);
					writer.Write(folderIds.Count);
					writer.Write(otherNames.Count);
					writer.Write(text.AsSpan(0, textLength));
					writer.Write(upperCaseBits.AsSpan(0, textLength / 8 + 1));
					writer.Write(MemoryMarshal.AsBytes(starts.AsSpan(0, count)));
					writer.Write(MemoryMarshal.AsBytes(parents.AsSpan(0, count)));
					foreach (var (fileId, id) in folderIds)
					{
						writer.Write(fileId);
						writer.Write(id);
					}

					writer.Write(unreadFolders.Count);
					foreach (var fileId in unreadFolders)
						writer.Write(fileId);

					// Not written as strings, since NTFS allows names that aren't valid Unicode
					foreach (var (id, name) in otherNames)
					{
						writer.Write(id);
						writer.Write((ushort)name.Length);
						writer.Write(MemoryMarshal.AsBytes(name.AsSpan()));
					}

					// The file must be complete before it replaces the previous one
					writer.Flush();
					stream.Flush(flushToDisk: true);
				}

				File.Move(temporaryPath, filePath, true);
				UnsavedFolderCount = 0;
			}
			catch
			{
				File.Delete(temporaryPath);
				throw;
			}
		}
	}

	/// <returns>The saved index, or null if it was made for another drive or by another version of the app.</returns>
	public static FileNameIndex? Load(string root, string filePath)
	{
		using var stream = File.OpenRead(filePath);
		using var reader = new BinaryReader(stream);
		if (reader.ReadInt32() != FormatVersion || reader.ReadString() != root)
			return null;

		var journalId = reader.ReadUInt64();
		var journalPosition = reader.ReadInt64();
		var buildDate = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
		var count = reader.ReadInt32();
		var textLength = reader.ReadInt32();
		var folderCount = reader.ReadInt32();
		var otherNameCount = reader.ReadInt32();
		if (count <= 0 || textLength <= 0 || folderCount < 0 || folderCount > count || otherNameCount < 0 || otherNameCount > count ||
			stream.Length - stream.Position < (long)textLength + textLength / 8 + (sizeof(int) + sizeof(uint)) * (long)count + (sizeof(ulong) + sizeof(int)) * (long)folderCount)
			throw new InvalidDataException();

		var index = new FileNameIndex(root, count, textLength)
		{
			journalId = journalId,
			journalPosition = journalPosition,
			BuildDate = buildDate,
			count = count,
			textLength = textLength,
		};
		stream.ReadExactly(index.text);
		stream.ReadExactly(index.upperCaseBits);
		stream.ReadExactly(MemoryMarshal.AsBytes(index.starts.AsSpan()));
		stream.ReadExactly(MemoryMarshal.AsBytes(index.parents.AsSpan()));

		index.folderIds.EnsureCapacity(folderCount);
		for (var i = 0; i < folderCount; i++)
			index.folderIds.Add(reader.ReadUInt64(), reader.ReadInt32());

		for (var i = reader.ReadInt32(); i > 0; i--)
			index.unreadFolders.Add(reader.ReadUInt64());

		index.otherNames.EnsureCapacity(otherNameCount);
		for (var i = 0; i < otherNameCount; i++)
		{
			var id = reader.ReadInt32();
			var name = new char[reader.ReadUInt16()];
			stream.ReadExactly(MemoryMarshal.AsBytes(name.AsSpan()));
			index.otherNames.Add(id, new(name));
		}

		index.ThrowIfInvalid();
		return index;
	}

	/// <summary>
	/// Reads only the position of a saved index in the journal.
	/// </summary>
	public static bool TryReadPosition(string root, string filePath, out ulong journalId, out long journalPosition)
	{
		(journalId, journalPosition) = (0, 0);
		try
		{
			using var reader = new BinaryReader(File.OpenRead(filePath));
			if (reader.ReadInt32() != FormatVersion || reader.ReadString() != root)
				return false;

			(journalId, journalPosition) = (reader.ReadUInt64(), reader.ReadInt64());
			return true;
		}
		catch (Exception ex) when (ex is IOException or FormatException)
		{
			return false;
		}
	}

	// A damaged file must not be able to crash the app
	private void ThrowIfInvalid()
	{
		var isValid = starts[0] == 0 && folderIds.Values.All(x => x >= 0 && x < count) && otherNames.Keys.All(x => x >= 0 && x < count);
		for (var id = 1; id < count && isValid; id++)
			isValid = starts[id] > starts[id - 1] && starts[id] < textLength && (parents[id] & IdMask) < id;

		if (!isValid)
			throw new InvalidDataException();
	}

	private void Update(HashSet<ulong> changedFolders, int threadCount)
	{
		// Unknown folders are new, and are read with their parent
		var changedItems = new Dictionary<int, (ulong FileId, List<int> ItemIds)>();
		foreach (var fileId in changedFolders)
		{
			if (folderIds.TryGetValue(fileId, out var id))
				changedItems[id] = (fileId, []);
		}

		unreadFolders.Clear();
		if (changedItems.Count == 0)
			return;

		var isChanged = new bool[count];
		foreach (var id in changedItems.Keys)
			isChanged[id] = true;

		for (var id = 1; id < count; id++)
		{
			var parent = parents[id];
			if ((parent & DeletedFlag) == 0 && isChanged[(int)(parent & IdMask)])
				changedItems[(int)(parent & IdMask)].ItemIds.Add(id);
		}

		var paths = new Dictionary<int, string>();
		var folders = changedItems.Where(x => !IsDeleted(x.Key)).Select(x => new Folder(GetPath(x.Key, paths), x.Value.FileId, x.Key)).ToList();
		var entries = new List<Entry>?[folders.Count];
		Parallel.For(0, folders.Count, new() { MaxDegreeOfParallelism = threadCount }, () => new byte[ReadBufferSize], (i, _, buffer) =>
		{
			var folderEntries = new List<Entry>();
			entries[i] = ReadFolder(folders[i], buffer, folderEntries) is ReadResult.Changed ? null : folderEntries;
			return buffer;
		}, _ => { });

		var newFolders = new List<Folder>();
		for (var i = 0; i < folders.Count; i++)
		{
			if (entries[i] is { } folderEntries)
				UpdateFolder(folders[i], changedItems[folders[i].Id].ItemIds, folderEntries, newFolders);
		}

		// The other folders were moved or deleted, and their parents were read again
		for (var i = 0; i < folders.Count; i++)
		{
			if (entries[i] is null && !IsDeleted(folders[i].Id))
				unreadFolders.Add(folders[i].FileId);
		}

		ReadFolders(newFolders, threadCount);
		UnsavedFolderCount += folders.Count;
	}

	private void UpdateFolder(Folder folder, List<int> itemIds, List<Entry> entries, List<Folder> newFolders)
	{
		var oldItems = new Dictionary<string, int>();
		foreach (var id in itemIds)
		{
			// The same name can be read twice when the folder changes in the meantime
			if (!oldItems.TryAdd(GetName(id), id))
				Delete(id);
		}

		foreach (var entry in entries)
		{
			// A folder can be replaced by another one with the same name
			if (oldItems.TryGetValue(entry.Name, out var id) &&
				((parents[id] & FolderFlag) != 0) == entry.IsFolder &&
				(!entry.IsFolder || (folderIds.TryGetValue(entry.FileId, out var knownId) && knownId == id)))
			{
				oldItems.Remove(entry.Name);
				parents[id] = (parents[id] & IdMask) | entry.Flags;
			}
			else
			{
				AddItem(entry, folder, newFolders);
			}
		}

		foreach (var id in oldItems.Values)
			Delete(id);

		void Delete(int id)
		{
			parents[id] |= DeletedFlag;
			hasDeletedItems = true;
		}
	}

	private void ReadFolders(List<Folder> folders, int threadCount)
	{
		if (folders.Count == 0)
			return;

		using var pendingFolders = new BlockingCollection<Folder>(new ConcurrentQueue<Folder>(folders));
		var pendingFolderCount = folders.Count;
		var priority = Thread.CurrentThread.Priority;
		var addLock = new Lock();
		var readers = new Task[threadCount];
		for (var i = 0; i < readers.Length; i++)
			readers[i] = Task.Factory.StartNew(ReadPendingFolders, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

		Task.WaitAll(readers);

		void ReadPendingFolders()
		{
			Thread.CurrentThread.Priority = priority;
			var buffer = new byte[ReadBufferSize];
			var entries = new List<Entry>();
			var newFolders = new List<Folder>();
			foreach (var folder in pendingFolders.GetConsumingEnumerable())
			{
				try
				{
					entries.Clear();
					newFolders.Clear();

					var isUnread = ReadFolder(folder, buffer, entries) is ReadResult.Changed;
					lock (addLock)
					{
						if (isUnread)
							unreadFolders.Add(folder.FileId);

						foreach (var entry in entries)
							AddItem(entry, folder, newFolders);
					}

					Interlocked.Add(ref pendingFolderCount, newFolders.Count);
					newFolders.ForEach(pendingFolders.Add);
				}
				finally
				{
					if (Interlocked.Decrement(ref pendingFolderCount) == 0)
						pendingFolders.CompleteAdding();
				}
			}
		}
	}

	private void AddItem(Entry entry, Folder parent, List<Folder> newFolders)
	{
		var id = Add(entry.Name, parent.Id, entry.Flags);
		if (!entry.IsFolder)
			return;

		folderIds[entry.FileId] = id;
		if (!entry.IsLink)
			newFolders.Add(new(Path.Join(parent.Path, entry.Name), entry.FileId, id));
	}

	private int Add(string name, int parent, uint flags)
	{
		if (count == starts.Length)
		{
			Array.Resize(ref starts, count * 2);
			Array.Resize(ref parents, count * 2);
		}

		var isAscii = Ascii.IsValid(name);
		var foldedName = isAscii ? name : FileNameMatcher.Fold(name);
		var length = Encoding.UTF8.GetByteCount(foldedName) + 1;
		if (textLength + length > text.Length)
		{
			Array.Resize(ref text, checked(Math.Max(text.Length * 2, textLength + length)));
			Array.Resize(ref upperCaseBits, text.Length / 8 + 1);
		}

		starts[count] = textLength;
		parents[count] = (uint)parent | flags;
		var nameText = text.AsSpan(textLength, length);
		Encoding.UTF8.GetBytes(foldedName, nameText);
		nameText[^1] = 0;
		if (!isAscii)
		{
			otherNames.Add(count, name);
		}
		else
		{
			for (var i = 0; i < name.Length; i++)
			{
				if (!char.IsAsciiLetterUpper(name[i]))
					continue;

				nameText[i] |= 0x20;
				upperCaseBits[(textLength + i) / 8] |= (byte)(1 << (textLength + i) % 8);
			}
		}

		textLength += length;
		return count++;
	}

	private void RemoveDeletedItems()
	{
		var newIds = new int[count];
		var compacted = new FileNameIndex(root, count, textLength);
		for (var id = 0; id < count; id++)
		{
			// Parents are always added before their items
			var parent = newIds[(int)(parents[id] & IdMask)];
			newIds[id] = (parents[id] & DeletedFlag) != 0 || parent < 0 ? -1 : compacted.Add(GetName(id), parent, parents[id] & ~IdMask);
		}

		(text, upperCaseBits, starts, parents, otherNames) = (compacted.text, compacted.upperCaseBits, compacted.starts, compacted.parents, compacted.otherNames);
		(textLength, count, hasDeletedItems) = (compacted.textLength, compacted.count, false);
		foreach (var (fileId, id) in folderIds.ToList())
		{
			if (newIds[id] < 0)
				folderIds.Remove(fileId);
			else
				folderIds[fileId] = newIds[id];
		}
	}

	private IEnumerable<int> FindItems(FileNameMatcher matcher, CancellationToken token)
	{
		var literal = Encoding.UTF8.GetBytes(matcher.Literal);
		if (literal.Length == 0)
			throw new ArgumentException("The search has no text to find.", nameof(matcher));

		// The first item is the drive itself
		for (int position = GetEnd(0), id = 0; ;)
		{
			token.ThrowIfCancellationRequested();

			var offset = text.AsSpan(position, textLength - position).IndexOf(literal);
			if (offset < 0)
				break;

			id = FindId(position + offset, id);
			var literalIndex = position + offset - starts[id];
			position = GetEnd(id);
			if (matcher.IsMatch(text.AsSpan(starts[id], position - starts[id] - 1), literalIndex))
				yield return id;
		}
	}

	private int FindId(int position, int firstId)
	{
		var index = starts.AsSpan(firstId, count - firstId).BinarySearch(position);
		return firstId + (index >= 0 ? index : ~index - 1);
	}

	// Tells for each folder whether its items are inside the searched folder. Parents are always added before their items.
	private Scope[]? GetScopes(string folder, Dictionary<int, string> paths)
	{
		// A link has the identifier of its target, which can be on another drive
		if (FileIdentity.GetFileFRN(folder) is not { } fileId || !folderIds.TryGetValue(fileId, out var folderId) || IsDeleted(folderId) ||
			!GetPath(folderId, paths).TrimEnd('\\').Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
			return null;

		var scopes = new Scope[count];
		scopes[folderId] = Scope.Inside | GetCloudScope(folderId);
		for (var id = folderId + 1; id < count; id++)
		{
			var parent = parents[id];
			var parentScope = scopes[(int)(parent & IdMask)];
			if (parentScope != 0 && (parent & (FolderFlag | DeletedFlag)) == FolderFlag)
				scopes[id] = parentScope | ((parent & HiddenFlag) != 0 ? Scope.Hidden : 0) | ((parent & CloudFlag) != 0 ? Scope.Cloud : 0);
		}

		return scopes;

		Scope GetCloudScope(int id)
		{
			for (; id != 0; id = (int)(parents[id] & IdMask))
			{
				if ((parents[id] & CloudFlag) != 0)
					return Scope.Cloud;
			}

			return 0;
		}
	}

	private bool IsDeleted(int id)
	{
		for (; id != 0; id = (int)(parents[id] & IdMask))
		{
			if ((parents[id] & DeletedFlag) != 0)
				return true;
		}

		return false;
	}

	private string GetPath(int folderId, Dictionary<int, string> paths)
	{
		var pendingIds = new Stack<int>();
		string? path;
		while (!paths.TryGetValue(folderId, out path) && folderId != 0)
		{
			pendingIds.Push(folderId);
			folderId = (int)(parents[folderId] & IdMask);
		}

		path ??= root;
		while (pendingIds.TryPop(out var id))
		{
			path = Path.Join(path, GetName(id));
			paths[id] = path;
		}

		return path;
	}

	private int GetEnd(int id)
		=> id + 1 < count ? starts[id + 1] : textLength;

	private string GetName(int id)
	{
		if (otherNames.TryGetValue(id, out var otherName))
			return otherName;

		var start = starts[id];
		return string.Create(GetEnd(id) - start - 1, (text, upperCaseBits, start), static (characters, state) =>
		{
			for (var i = 0; i < characters.Length; i++)
			{
				var position = state.start + i;
				var character = (char)state.text[position];
				characters[i] = (state.upperCaseBits[position / 8] & 1 << position % 8) != 0 ? char.ToUpperInvariant(character) : character;
			}
		});
	}

	private static unsafe ReadResult ReadFolder(Folder folder, byte[] buffer, List<Entry> entries)
	{
		using var handle = PInvoke.CreateFile(
			@"\\?\" + folder.Path,
			(uint)FILE_ACCESS_RIGHTS.FILE_LIST_DIRECTORY,
			FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
			null,
			FILE_CREATION_DISPOSITION.OPEN_EXISTING,
			FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,
			null);

		if (handle.IsInvalid)
			return Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_ACCESS_DENIED ? ReadResult.AccessDenied : ReadResult.Changed;

		// Another folder can have this path now
		FILE_ID_INFO fileId = default;
		if (!PInvoke.GetFileInformationByHandleEx(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdInfo, MemoryMarshal.AsBytes(new Span<FILE_ID_INFO>(ref fileId))) ||
			BitConverter.ToUInt64(fileId.FileId.Identifier.AsReadOnlySpan()) != folder.FileId)
			return ReadResult.Changed;

		while (PInvoke.GetFileInformationByHandleEx(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdBothDirectoryInfo, buffer))
		{
			fixed (byte* start = buffer)
			{
				for (var info = (FILE_ID_BOTH_DIR_INFO*)start; ; info = (FILE_ID_BOTH_DIR_INFO*)((byte*)info + info->NextEntryOffset))
				{
					var name = new ReadOnlySpan<char>(&info->FileName, (int)info->FileNameLength / sizeof(char));
					if (name is not ("." or ".."))
						entries.Add(new(name.ToString(), (ulong)info->FileId, (FileAttributes)info->FileAttributes, info->EaSize));

					if (info->NextEntryOffset == 0)
						break;
				}
			}
		}

		return Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_NO_MORE_FILES ? ReadResult.Read : ReadResult.Changed;
	}

	private enum ReadResult
	{
		Read,

		// The change of the permissions will be in the journal, so the folder isn't read again until then
		AccessDenied,

		// The folder was moved, deleted or replaced in the meantime
		Changed,
	}

	[Flags]
	private enum Scope : byte
	{
		Hidden = NameSearchFlags.Hidden,
		Cloud = NameSearchFlags.Cloud,
		Inside = 4,
	}

	private readonly record struct Folder(string Path, ulong FileId, int Id);

	// The reparse tag is only valid for reparse points
	private readonly record struct Entry(string Name, ulong FileId, FileAttributes Attributes, uint ReparseTag)
	{
		public bool IsFolder => Attributes.HasFlag(FileAttributes.Directory);

		// Junctions, symlinks and mount points
		public bool IsLink => Attributes.HasFlag(FileAttributes.ReparsePoint) && (ReparseTag & 0x20000000) != 0;

		// IO_REPARSE_TAG_CLOUD and IO_REPARSE_TAG_CLOUD_1 to _F
		private bool IsInCloud => Attributes.HasFlag(FileAttributes.ReparsePoint) && (ReparseTag & 0xFFFF0FFF) == 0x9000001A;

		public uint Flags =>
			(IsFolder ? FolderFlag : 0) |
			(Attributes.HasFlag(FileAttributes.Hidden) ? HiddenFlag : 0) |
			(IsInCloud ? CloudFlag : 0);
	}
}
