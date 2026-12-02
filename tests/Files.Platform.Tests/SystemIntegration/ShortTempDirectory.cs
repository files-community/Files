// Copyright (c) Files Community
// Licensed under the MIT License.

#pragma warning disable CA1416

using System;
using System.IO;
using System.Text;

namespace Files.Platform.Tests.SystemIntegration
{
	/// <summary>
	/// A private (<c>0700</c>), uniquely named directory with a short path, for Unix domain sockets. A socket path is limited to
	/// 108 bytes (<c>sun_path</c>), which a long <c>$TMPDIR</c> can exceed, so these directories never depend on <c>$TMPDIR</c>.
	/// </summary>
	internal sealed class ShortTempDirectory : IDisposable
	{
		private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

		// Leaves room for the longest socket file name used by the tests ("io.github.memergamer.LinuxFiles.sock") below the kernel limit.
		private const int MaxBaseBytes = 40;

		public string Path { get; }

		private ShortTempDirectory(string path) => Path = path;

		/// <summary>Creates the directory under <c>$XDG_RUNTIME_DIR</c> or <c>/tmp</c>, whichever is short enough.</summary>
		public static ShortTempDirectory Create(string prefix = "fl-")
		{
			foreach (var candidate in new[] { Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), "/tmp", "/dev/shm" })
			{
				if (string.IsNullOrEmpty(candidate) || !System.IO.Path.IsPathRooted(candidate) || !Directory.Exists(candidate) || Encoding.UTF8.GetByteCount(candidate) > MaxBaseBytes)
					continue;

				var path = System.IO.Path.Combine(candidate, prefix + Guid.NewGuid().ToString("N")[..8]);
				try
				{
					Directory.CreateDirectory(path, Private);
					try
					{
						// CreateDirectory honours the umask; make the mode exact.
						File.SetUnixFileMode(path, Private);
					}
					catch
					{
						try { Directory.Delete(path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
						throw;
					}

					return new ShortTempDirectory(path);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}

			throw new InvalidOperationException("No short, writable directory is available for Unix socket tests.");
		}

		public void Dispose()
		{
			try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}
}
