// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.IO;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Files.App.Utils.Storage.Operations
{
	internal sealed class FileSizeCalculator
	{
		private readonly string[] _paths;
		private readonly ConcurrentDictionary<string, long> _computedFiles = new(StringComparer.OrdinalIgnoreCase);
		private long _size;

		public long Size => _size;
		public int ItemsCount => _computedFiles.Count;
		public bool Completed { get; private set; }

		public event Action<int>? ItemsCountChanged;

		public FileSizeCalculator(params string[] paths)
		{
			_paths = paths;
		}

		public async Task ComputeSizeAsync(CancellationToken cancellationToken = default)
		{
			await Parallel.ForEachAsync(
				_paths,
				cancellationToken,
				(path, token) =>
				{
					ComputeSizeRecursively(path, token);
					return ValueTask.CompletedTask;
				});

			Completed = true;

			unsafe void ComputeSizeRecursively(string path, CancellationToken token)
			{
				var queue = new Queue<string>();
				if (!Win32Helper.HasFileAttribute(path, FileAttributes.Directory))
				{
					ComputeFileSize(path);
				}
				else
				{
					queue.Enqueue(path);

					while (queue.TryDequeue(out var directory))
					{
						WIN32_FIND_DATAW findData = default;

						fixed (char* pszFilePath = directory + "\\*.*")
						{
							var hFile = PInvoke.FindFirstFileEx(
								pszFilePath,
								FINDEX_INFO_LEVELS.FindExInfoBasic,
								&findData,
								FINDEX_SEARCH_OPS.FindExSearchNameMatch,
								null,
								FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);

							if (!hFile.IsNull)
							{
								try
								{
									do
									{
										FILE_FLAGS_AND_ATTRIBUTES attributes = (FILE_FLAGS_AND_ATTRIBUTES)findData.dwFileAttributes;

										if (attributes.HasFlag(FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_REPARSE_POINT))
											// Skip symbolic links and junctions
											continue;

										var itemPath = Path.Combine(directory, findData.cFileName.ToString());

										// Skip current and parent directory entries
										var fileName = findData.cFileName.ToString();
										if (fileName.Equals(".", StringComparison.OrdinalIgnoreCase) ||
											fileName.Equals("..", StringComparison.OrdinalIgnoreCase))
										{
											continue;
										}

										if (attributes.HasFlag(FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_DIRECTORY))
										{
											queue.Enqueue(itemPath);
										}
										else
										{
											// Files that are still being written can be listed as empty
											var size = findData.GetSize();
											if (size > 0)
												AddFile(itemPath, size);
											else
												ComputeFileSize(itemPath);
										}

										if (token.IsCancellationRequested)
											break;
									}
									while (PInvoke.FindNextFile(hFile, &findData));
								}
								finally
								{
									PInvoke.FindClose(hFile);
								}
							}
						}
					}
				}
			}
		}

		private long ComputeFileSize(string path)
		{
			if (_computedFiles.TryGetValue(path, out var size))
				return size;

			using var hFile = PInvoke.CreateFile(
				path,
				(uint)FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES,
				FILE_SHARE_MODE.FILE_SHARE_READ,
				null,
				FILE_CREATION_DISPOSITION.OPEN_EXISTING,
				0,
				null);

			if (!hFile.IsInvalid && PInvoke.GetFileSizeEx(hFile, out size))
				AddFile(path, size);

			return size;
		}

		private void AddFile(string path, long size)
		{
			if (!_computedFiles.TryAdd(path, size))
				return;

			Interlocked.Add(ref _size, size);
			ItemsCountChanged?.Invoke(ItemsCount);
		}

		public void ForceComputeFileSize(string path)
		{
			if (_computedFiles.ContainsKey(path))
				return;

			if (!Win32Helper.HasFileAttribute(path, FileAttributes.Directory))
				ComputeFileSize(path);
		}

		public bool TryGetComputedFileSize(string path, out long size)
		{
			return _computedFiles.TryGetValue(path, out size);
		}
	}
}
