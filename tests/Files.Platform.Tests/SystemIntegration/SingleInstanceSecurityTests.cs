// Copyright (c) Files Community
// Licensed under the MIT License.

#pragma warning disable CA1416

using Files.Platform.Abstractions.Instance;
using Files.Platform.Linux.Instance;
using Files.Platform.Linux.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.SystemIntegration
{
	[TestClass]
	public sealed class SingleInstanceSecurityTests
	{
		private sealed class FakeInspector : IFileOwnershipInspector
		{
			public Dictionary<string, FileEntryInfo> Entries { get; } = [];

			public bool TryGetInfo(string path, out FileEntryInfo info)
			{
				if (Entries.TryGetValue(path, out var found))
				{
					info = found;
					return true;
				}

				info = null!;
				return false;
			}
		}

		private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
		private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		[TestMethod]
		public void DirectoryMustBeOwnedPrivateAndNotASymlink()
		{
			var fake = new FakeInspector();
			fake.Entries["/run/user/1000"] = new(true, false, 1000, Private);
			fake.Entries["/run/user/other"] = new(true, false, 4242, Private);
			fake.Entries["/run/user/open"] = new(true, false, 1000, Private | UnixFileMode.GroupRead);
			fake.Entries["/run/user/sticky-tmp"] = new(true, false, 1000, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
			fake.Entries["/run/user/link"] = new(true, true, 1000, Private);
			fake.Entries["/run/user/file"] = new(false, false, 1000, Private);
			fake.Entries["/run/user/no-enter"] = new(true, false, 1000, UnixFileMode.UserRead | UnixFileMode.UserWrite);

			Assert.IsTrue(SingleInstanceSecurity.IsTrustedDirectory("/run/user/1000", fake, 1000));
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/other", fake, 1000), "owned by someone else");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/open", fake, 1000), "group readable");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/sticky-tmp", fake, 1000), "world writable");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/link", fake, 1000), "symlink");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/file", fake, 1000), "not a directory");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/no-enter", fake, 1000), "the owner cannot enter it");
			Assert.IsFalse(SingleInstanceSecurity.IsTrustedDirectory("/run/user/missing", fake, 1000));
		}

		[TestMethod]
		public void EntriesMustNotBeSymlinksOrForeign()
		{
			var fake = new FakeInspector();
			fake.Entries["/d/lock"] = new(false, false, 1000, UnixFileMode.UserRead);
			fake.Entries["/d/link"] = new(false, true, 1000, UnixFileMode.UserRead);
			fake.Entries["/d/foreign"] = new(false, false, 0, UnixFileMode.UserRead);
			fake.Entries["/d/dir"] = new(true, false, 1000, Private);

			Assert.IsTrue(SingleInstanceSecurity.IsSafeEntry("/d/lock", fake, 1000));
			Assert.IsFalse(SingleInstanceSecurity.IsSafeEntry("/d/link", fake, 1000));
			Assert.IsFalse(SingleInstanceSecurity.IsSafeEntry("/d/foreign", fake, 1000));
			Assert.IsFalse(SingleInstanceSecurity.IsSafeEntry("/d/dir", fake, 1000));
			Assert.IsTrue(SingleInstanceSecurity.IsSafeEntry("/nonexistent-for-test/x", fake, 1000));
		}

		private static string NewPrivateDir()
		{
			// Holds a Unix socket, so it must stay under the 108-byte sun_path limit whatever $TMPDIR is.
			return ShortTempDirectory.Create("fs-").Path;
		}

		[TestMethod]
		public async Task SymlinkedOrOpenRuntimeDirectoryIsRefusedWithoutCreatingFiles()
		{
			var real = NewPrivateDir();
			var parent = Path.Combine(Path.GetTempPath(), "fl-" + Guid.NewGuid().ToString("N")[..8]);
			Directory.CreateDirectory(parent);
			var link = Path.Combine(parent, "run");
			Directory.CreateSymbolicLink(link, real);
			var open = Path.Combine(parent, "open");
			Directory.CreateDirectory(open);
			File.SetUnixFileMode(open, Private | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
			try
			{
				foreach (var dir in new[] { link, open })
				{
					await using var service = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir });
					// Cannot coordinate safely: runs as primary on its own, and creates nothing there
					Assert.IsTrue(await service.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				}

				Assert.AreEqual(0, Directory.GetFileSystemEntries(real).Length);
				Assert.AreEqual(0, Directory.GetFileSystemEntries(open).Length);
			}
			finally
			{
				Directory.Delete(parent, true);
				Directory.Delete(real, true);
			}
		}

		[TestMethod]
		public async Task SymlinkedLockFileIsRefused()
		{
			var dir = NewPrivateDir();
			var victim = Path.Combine(dir, "victim");
			File.WriteAllText(victim, "keep");
			File.CreateSymbolicLink(Path.Combine(dir, "io.github.memergamer.LinuxFiles.lock"), victim);
			try
			{
				await using var service = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir });
				Assert.IsTrue(await service.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				Assert.IsFalse(File.Exists(Path.Combine(dir, "io.github.memergamer.LinuxFiles.sock")), "no listener was started");
				Assert.AreEqual("keep", File.ReadAllText(victim));
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task RequestsFromAnotherUserAreDropped()
		{
			var dir = NewPrivateDir();
			try
			{
				var ours = ProcessIdentityNative.CurrentUserId;
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir, PeerUserIdReader = _ => ours + 1 };
				await using var first = new LinuxSingleInstanceService(options);
				var received = new List<InstanceRequest>();
				first.RequestReceived += (_, r) => received.Add(r);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

				await using var second = new LinuxSingleInstanceService(options with { PeerUserIdReader = null });
				// The primary sees a foreign peer uid, never acknowledges, and the second launch gives up forwarding
				Assert.IsTrue(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", ["/etc"])));
				Assert.AreEqual(0, received.Count);
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task HashedSocketNameFitsWithinLimitAndIsSeparatedByRuntimeDirectory()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			// 70 bytes total: "<scratch>/<pad>" + "/io.github.memergamer.LinuxFiles.sock" (>100),
			// while "<scratch>/<pad>" + "/f-<16hex>.sock" fits within 100 bytes.
			var padLen = Math.Max(10, 70 - scratch.Path.Length - 1);
			var dirA = Path.Combine(scratch.Path, "a" + new string('x', padLen - 1));
			var dirB = Path.Combine(scratch.Path, "b" + new string('x', padLen - 1));
			Directory.CreateDirectory(dirA, Private);
			Directory.CreateDirectory(dirB, Private);
			const string BusName = "io.github.memergamer.LinuxFiles";

			var (lockA, sockA) = LinuxSingleInstanceService.ResolveSocketPaths(dirA, BusName);
			var (_, sockB) = LinuxSingleInstanceService.ResolveSocketPaths(dirB, BusName);
			var (_, sockOtherBus) = LinuxSingleInstanceService.ResolveSocketPaths(dirA, BusName + ".Other");
			var equivalentDirA = Path.GetDirectoryName(dirA)! + "//./" + Path.GetFileName(dirA) + "/";
			var (lockAEquiv, sockAEquiv) = LinuxSingleInstanceService.ResolveSocketPaths(equivalentDirA, BusName);

			Assert.IsLessThanOrEqualTo(100, System.Text.Encoding.UTF8.GetByteCount(sockA));
			Assert.IsLessThanOrEqualTo(100, System.Text.Encoding.UTF8.GetByteCount(sockB));
			Assert.AreEqual(dirA, Path.GetDirectoryName(sockA));
			Assert.AreEqual(dirB, Path.GetDirectoryName(sockB));
			Assert.AreNotEqual(sockA, sockB, "Endpoints must stay separated by their runtime directory.");
			Assert.AreEqual(Path.GetFileName(sockA), Path.GetFileName(sockB), "Hashed filename depends only on the bus name.");
			Assert.AreNotEqual(Path.GetFileName(sockA), Path.GetFileName(sockOtherBus), "Different bus names hash to distinct filenames.");
			Assert.AreEqual(lockA, lockAEquiv);
			Assert.AreEqual(sockA, sockAEquiv);

			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dirA, BusName = BusName };
			await using var first = new LinuxSingleInstanceService(options);
			var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
			first.RequestReceived += (_, r) => received.Enqueue(r);
			Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
			Assert.IsTrue(File.Exists(sockA), "Socket is created at the hashed path inside the runtime directory.");

			await using var second = new LinuxSingleInstanceService(options);
			Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", ["/etc"])));
			Assert.IsTrue(received.TryDequeue(out var request));
			Assert.AreEqual("/w", request.WorkingDirectory);
		}

		[TestMethod]
		public async Task EquivalentSpellingsOfOversizedAndBoundaryRuntimeDirectoriesForwardToPrimary()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			// Test both an oversized directory (70 bytes -> hashed) and a directory right at the hashed limit (76 bytes: 76+1+23 = 100),
			// plus the unhashed boundary (63 bytes: 63+1+36 = 100), ensuring //, /./ and trailing / never split or flip behavior.
			foreach (var targetDirBytes in new[] { 63, 70, 76 })
			{
				var padLen = targetDirBytes - Encoding.UTF8.GetByteCount(scratch.Path) - 1;
				Assert.IsTrue(padLen >= 4, "Scratch path leaves insufficient room for the test directory name.");
				var dir = Path.Combine(scratch.Path, $"d{targetDirBytes}_" + new string('z', padLen - 4));
				Directory.CreateDirectory(dir, Private);
				var equivalent = Path.GetDirectoryName(dir)! + "//./" + Path.GetFileName(dir) + "/";

				await using var first = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir });
				var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
				first.RequestReceived += (_, r) => received.Enqueue(r);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

				await using var second = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = equivalent });
				Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/equiv", ["/etc"])),
					$"Equivalent spelling '{equivalent}' for {targetDirBytes}-byte dir must forward to primary.");
				Assert.IsTrue(received.TryDequeue(out var request));
				Assert.AreEqual("/equiv", request.WorkingDirectory);
			}
		}

		[TestMethod]
		public async Task DistinctOversizedRuntimeDirectoriesDoNotShareAnEndpoint()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var padLen = Math.Max(10, 70 - scratch.Path.Length - 1);
			var dirA = Path.Combine(scratch.Path, "a" + new string('y', padLen - 1));
			var dirB = Path.Combine(scratch.Path, "b" + new string('y', padLen - 1));
			Directory.CreateDirectory(dirA, Private);
			Directory.CreateDirectory(dirB, Private);

			var optionsA = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dirA };
			var optionsB = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dirB };

			await using var primaryA = new LinuxSingleInstanceService(optionsA);
			var receivedA = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
			primaryA.RequestReceived += (_, r) => receivedA.Enqueue(r);
			Assert.IsTrue(await primaryA.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/a", [])));

			await using var primaryB = new LinuxSingleInstanceService(optionsB);
			var receivedB = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
			primaryB.RequestReceived += (_, r) => receivedB.Enqueue(r);
			Assert.IsTrue(await primaryB.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/b", [])));

			await using var secondA = new LinuxSingleInstanceService(optionsA);
			Assert.IsFalse(await secondA.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/from-a", [])));
			await using var secondB = new LinuxSingleInstanceService(optionsB);
			Assert.IsFalse(await secondB.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/from-b", [])));

			Assert.IsTrue(receivedA.TryDequeue(out var reqA));
			Assert.AreEqual("/from-a", reqA.WorkingDirectory);
			Assert.IsTrue(receivedB.TryDequeue(out var reqB));
			Assert.AreEqual("/from-b", reqB.WorkingDirectory);
		}

		[TestMethod]
		[DataRow(77)]
		[DataRow(120)]
		public async Task LongRuntimeDirectoryCoordinatesThroughTheDirectoryDescriptor(int targetDirBytes)
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var padLen = targetDirBytes - Encoding.UTF8.GetByteCount(scratch.Path) - 1;
			Assert.IsTrue(padLen > 0, "Scratch path leaves insufficient room for the test directory name.");
			var dir = Path.Combine(scratch.Path, new string('a', padLen));
			Directory.CreateDirectory(dir, Private);
			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
			var (_, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(dir, options.BusName);
			Assert.IsGreaterThan(100, Encoding.UTF8.GetByteCount(socketPath));

			await using var first = new LinuxSingleInstanceService(options);
			var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
			first.RequestReceived += (_, r) => received.Enqueue(r);
			Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
			Assert.IsTrue(File.Exists(socketPath), "The primary bound the hashed socket in the long directory.");

			await using var second = new LinuxSingleInstanceService(options);
			Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
			Assert.IsTrue(received.TryDequeue(out var request));
			Assert.AreEqual("/w", request.WorkingDirectory);
		}

		private sealed class OverridingInspector(Func<string, FileEntryInfo?> overrideFor) : IFileOwnershipInspector
		{
			private readonly StatxFileOwnershipInspector real = new();

			public bool TryGetInfo(string path, out FileEntryInfo info)
			{
				if (overrideFor(path) is { } forced)
				{
					info = forced;
					return true;
				}

				return real.TryGetInfo(path, out info);
			}
		}

		private static string FallbackDirectoryIn(string temp)
			=> Path.Combine(temp, "files-" + ProcessIdentityNative.CurrentUserId.ToString(System.Globalization.CultureInfo.InvariantCulture));

		/// <summary>Runs <paramref name="body"/> with no <c>$XDG_RUNTIME_DIR</c> and <c>$TMPDIR</c> set to <paramref name="temp"/>.</summary>
		private static async Task WithoutRuntimeDirectoryAsync(string temp, Func<Task> body)
		{
			var oldRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
			var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
			try
			{
				Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", null);
				Environment.SetEnvironmentVariable("TMPDIR", temp);
				await body();
			}
			finally
			{
				Environment.SetEnvironmentVariable("TMPDIR", oldTemp);
				Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", oldRuntime);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public async Task LaunchesWithoutRuntimeDirectoryMeetInAPrivatePerUserDirectory()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var options = new SingleInstanceOptions { DisableDBus = true };
				var fallback = FallbackDirectoryIn(scratch.Path);

				await using (var first = new LinuxSingleInstanceService(options))
				{
					var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
					first.RequestReceived += (_, r) => received.Enqueue(r);
					Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

					Assert.IsTrue(new StatxFileOwnershipInspector().TryGetInfo(fallback, out var info), "The per-user directory exists.");
					Assert.IsTrue(info.IsDirectory && !info.IsSymbolicLink);
					Assert.AreEqual(ProcessIdentityNative.CurrentUserId, info.OwnerUserId);
					Assert.AreEqual(Private, info.Mode, "Created with mode 0700.");

					await using var second = new LinuxSingleInstanceService(options);
					Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", ["/etc"])),
						"A second launch of the same user forwards to the first.");
					Assert.IsTrue(received.TryDequeue(out var request));
					Assert.AreEqual("/w", request.WorkingDirectory);
				}

				// Only the shared per-user directory and its lock file remain; the socket goes with the primary.
				CollectionAssert.AreEqual(new[] { fallback }, Directory.GetFileSystemEntries(scratch.Path));
				var (lockPath, _) = LinuxSingleInstanceService.ResolveSocketPaths(fallback, new SingleInstanceOptions().BusName);
				CollectionAssert.AreEqual(new[] { lockPath }, Directory.GetFileSystemEntries(fallback));
			});
		}

		[System.Runtime.InteropServices.DllImport("libc", EntryPoint = "umask")]
		private static extern uint SetUmask(uint mask);

		[TestMethod]
		[DoNotParallelize]
		[DataRow(0x40u)] // 0100: mkdir alone would give 0600, which cannot be entered
		[DataRow(0x100u)] // 0400: 0300, which cannot be opened for reading
		[DataRow(0x80u)] // 0200: 0500 and a read-only lock file later launches cannot open
		public async Task FallbackEntriesAreExactlyPrivateWhateverTheUmask(uint mask)
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var oldMask = SetUmask(mask);
				try
				{
					var options = new SingleInstanceOptions { DisableDBus = true };
					await using var first = new LinuxSingleInstanceService(options);
					var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
					first.RequestReceived += (_, r) => received.Enqueue(r);
					Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
					var fallback = FallbackDirectoryIn(scratch.Path);
					Assert.AreEqual(Private, File.GetUnixFileMode(fallback));
					var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(fallback, options.BusName);
					Assert.AreEqual(PrivateFile, File.GetUnixFileMode(lockPath));
					Assert.AreEqual(PrivateFile, File.GetUnixFileMode(socketPath));

					await using var second = new LinuxSingleInstanceService(options);
					Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
					Assert.IsTrue(received.TryDequeue(out var request));
					Assert.AreEqual("/w", request.WorkingDirectory);
				}
				finally
				{
					SetUmask(oldMask);
				}
			});
		}

		[TestMethod]
		[DoNotParallelize]
		public async Task ContenderRepairsDirectoryWhileCreatorIsPaused()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var oldMask = SetUmask(0x40); // 0100: mkdir creates a directory the owner cannot enter.
				var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				using var resume = new ManualResetEventSlim();
				var request = new InstanceRequest(InstanceRequestKind.CommandLine, "/", []);
				var options = new SingleInstanceOptions { DisableDBus = true };
				await using var creator = new LinuxSingleInstanceService(options with
				{
					AfterFallbackDirectoryCreated = () =>
					{
						created.SetResult();
						if (!resume.Wait(TimeSpan.FromSeconds(15)))
							throw new TimeoutException("Test did not release the directory creator.");
					},
				});
				await using var contender = new LinuxSingleInstanceService(options);
				var forwarded = new TaskCompletionSource<InstanceRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
				contender.RequestReceived += (_, r) => forwarded.TrySetResult(r);
				var creating = Task.Run(() => creator.TryBecomePrimaryAsync(request));
				try
				{
					await created.Task.WaitAsync(TimeSpan.FromSeconds(5));
					var fallback = FallbackDirectoryIn(scratch.Path);
					Assert.AreEqual(PrivateFile, File.GetUnixFileMode(fallback));

					Assert.IsTrue(await contender.TryBecomePrimaryAsync(request));
					Assert.AreEqual(Private, File.GetUnixFileMode(fallback));
					resume.Set();
					Assert.IsFalse(await creating);
					Assert.AreEqual("/", (await forwarded.Task.WaitAsync(TimeSpan.FromSeconds(5))).WorkingDirectory);
				}
				finally
				{
					resume.Set();
					try { await creating; }
					finally { SetUmask(oldMask); }
				}
			});
		}

		[TestMethod]
		[DoNotParallelize]
		public async Task LaunchRetriesIfFallbackDirectoryVanishesBeforeLockCreation()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var fallback = FallbackDirectoryIn(scratch.Path);
				var creations = 0;
				var options = new SingleInstanceOptions { DisableDBus = true };
				await using var primary = new LinuxSingleInstanceService(options with
				{
					AfterFallbackDirectoryCreated = () =>
					{
						if (++creations == 1)
							Directory.Delete(fallback);
					},
				});
				var request = new InstanceRequest(InstanceRequestKind.CommandLine, "/", []);
				Assert.IsTrue(await primary.TryBecomePrimaryAsync(request));
				Assert.AreEqual(2, creations);

				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await second.TryBecomePrimaryAsync(request));
			});
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow(0x100u)] // 0400: an interrupted creation under umask 0200.
		[DataRow(0x136u)] // 0466: an existing lock from an older version.
		[DataRow(0u)]
		public async Task LaunchRepairsAbandonedFallbackDirectoryAndLock(uint mode)
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var options = new SingleInstanceOptions { DisableDBus = true };
				var fallback = FallbackDirectoryIn(scratch.Path);
				Directory.CreateDirectory(fallback, Private);
				var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(fallback, options.BusName);
				File.WriteAllText(lockPath, "");
				File.SetUnixFileMode(lockPath, (UnixFileMode)mode);
				File.SetUnixFileMode(fallback, 0);

				var request = new InstanceRequest(InstanceRequestKind.CommandLine, "/", []);
				await using var primary = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await primary.TryBecomePrimaryAsync(request));
				Assert.AreEqual(Private, File.GetUnixFileMode(fallback));
				Assert.AreEqual(PrivateFile, File.GetUnixFileMode(lockPath));
				Assert.AreEqual(PrivateFile, File.GetUnixFileMode(socketPath));

				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await second.TryBecomePrimaryAsync(request));
			});
		}

		[TestMethod]
		public async Task LockRepairLeavesUnrelatedFilesUntouched()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = scratch.Path };
			var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(scratch.Path, options.BusName);
			var request = new InstanceRequest(InstanceRequestKind.CommandLine, "/", []);

			File.WriteAllText(lockPath, "keep");
			File.SetUnixFileMode(lockPath, UnixFileMode.UserRead);
			await using (var launch = new LinuxSingleInstanceService(options))
				Assert.IsTrue(await launch.TryBecomePrimaryAsync(request));
			Assert.AreEqual("keep", File.ReadAllText(lockPath));
			Assert.AreEqual(UnixFileMode.UserRead, File.GetUnixFileMode(lockPath));
			Assert.IsFalse(File.Exists(socketPath));

			File.Delete(lockPath);
			var unrelated = Path.Combine(scratch.Path, "unrelated");
			File.WriteAllText(unrelated, "");
			File.SetUnixFileMode(unrelated, UnixFileMode.UserRead);
			using (var ln = System.Diagnostics.Process.Start("ln", [unrelated, lockPath])!)
			{
				await ln.WaitForExitAsync();
				Assert.AreEqual(0, ln.ExitCode);
			}

			await using (var launch = new LinuxSingleInstanceService(options))
				Assert.IsTrue(await launch.TryBecomePrimaryAsync(request));
			Assert.AreEqual(UnixFileMode.UserRead, File.GetUnixFileMode(unrelated));
			Assert.IsFalse(File.Exists(socketPath));
		}

		[TestMethod]
		public async Task RegularFileAtSocketPathIsNeverRemoved()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = scratch.Path };
			var (_, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(scratch.Path, options.BusName);
			File.WriteAllText(socketPath, "keep");

			await using (var launch = new LinuxSingleInstanceService(options))
				Assert.IsTrue(await launch.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
			Assert.AreEqual("keep", File.ReadAllText(socketPath));
		}

		[TestMethod]
		public async Task LaunchReplacesStaleSocketAndRemovesItsOwnSocketOnDispose()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = scratch.Path };
			var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(scratch.Path, options.BusName);
			var originalPath = Path.Combine(scratch.Path, "original.sock");
			using (var stale = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
			{
				stale.Bind(new UnixDomainSocketEndPoint(originalPath));
				// Renaming leaves the socket entry behind when .NET removes the original bound path.
				File.Move(originalPath, socketPath);
			}
			Assert.IsTrue(File.Exists(socketPath));

			var request = new InstanceRequest(InstanceRequestKind.CommandLine, "/", []);
			await using (var primary = new LinuxSingleInstanceService(options))
			{
				Assert.IsTrue(await primary.TryBecomePrimaryAsync(request));
				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await second.TryBecomePrimaryAsync(request));
			}
			CollectionAssert.AreEqual(new[] { lockPath }, Directory.GetFileSystemEntries(scratch.Path));

			await using var successor = new LinuxSingleInstanceService(options);
			Assert.IsTrue(await successor.TryBecomePrimaryAsync(request));
			Assert.IsTrue(File.Exists(socketPath));
		}

		[TestMethod]
		public async Task FailedListenerLeavesTheSuccessorsSocketAlone()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				var (_, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(dir, options.BusName);

				var failed = new LinuxSingleInstanceService(options with { AfterBind = () => throw new IOException("listen failed") });
				Assert.IsTrue(await failed.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])), "Runs uncoordinated.");
				Assert.IsFalse(File.Exists(socketPath), "The endpoint it bound is removed.");

				await using var successor = new LinuxSingleInstanceService(options);
				var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
				successor.RequestReceived += (_, r) => received.Enqueue(r);
				Assert.IsTrue(await successor.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

				await failed.DisposeAsync();
				Assert.IsTrue(File.Exists(socketPath), "Disposing the failed launch leaves the successor's socket alone.");

				await using var third = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await third.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
				Assert.IsTrue(received.TryDequeue(out var request));
				Assert.AreEqual("/w", request.WorkingDirectory);
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task LaunchTakesTheLockWhenTheHolderExitsWithoutListening()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(dir, options.BusName);

				// A primary that took the lock and exits before it listens.
				var holder = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
				var release = Task.Run(async () =>
				{
					await Task.Delay(500);
					holder.Dispose();
				});

				await using var launch = new LinuxSingleInstanceService(options);
				var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
				launch.RequestReceived += (_, r) => received.Enqueue(r);
				var clock = System.Diagnostics.Stopwatch.StartNew();
				Assert.IsTrue(await launch.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				await release;
				Assert.IsLessThan(TimeSpan.FromSeconds(4), clock.Elapsed, "The lock is retried instead of waiting out the forward timeout.");
				Assert.IsTrue(File.Exists(socketPath), "It became the listening primary.");

				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
				Assert.IsTrue(received.TryDequeue(out var request));
				Assert.AreEqual("/w", request.WorkingDirectory);
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task ElectionStaysWithinOneForwardTimeout()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(dir, options.BusName);

				// A holder that keeps the lock and, late in the forward window, listens without ever answering.
				using var holder = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
				using var silent = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
				var listenLate = Task.Run(async () =>
				{
					await Task.Delay(4000);
					silent.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
					silent.Listen(4);
				});

				await using var launch = new LinuxSingleInstanceService(options);
				var clock = System.Diagnostics.Stopwatch.StartNew();
				Assert.IsTrue(await launch.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				await listenLate;
				Assert.IsLessThan(TimeSpan.FromSeconds(6.5), clock.Elapsed, "A late forward attempt does not get a fresh forward timeout.");
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task RuntimeDirectoryBehindASymlinkedAncestorIsRefusedByTheDescriptorWalk()
		{
			using var real = ShortTempDirectory.Create("fs-");
			using var links = ShortTempDirectory.Create("fl-");
			var inner = Path.Combine(real.Path, "rt");
			Directory.CreateDirectory(inner);
			File.SetUnixFileMode(inner, Private);
			var link = Path.Combine(links.Path, "l");
			Directory.CreateSymbolicLink(link, real.Path);
			var viaLink = Path.Combine(link, "rt");
			Assert.IsTrue(SingleInstanceSecurity.IsTrustedDirectory(viaLink, new StatxFileOwnershipInspector(), ProcessIdentityNative.CurrentUserId), "The path check alone accepts it.");

			var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = viaLink };
			await using var first = new LinuxSingleInstanceService(options);
			Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
			await using var second = new LinuxSingleInstanceService(options);
			Assert.IsTrue(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
			Assert.AreEqual(0, Directory.GetFileSystemEntries(inner).Length, "Nothing is created through the link.");
		}

		[TestMethod]
		public async Task NonRegularLockEntryIsRefusedByTheDescriptorCheck()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				var (lockPath, socketPath) = LinuxSingleInstanceService.ResolveSocketPaths(dir, options.BusName);
				using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [lockPath])!)
				{
					await mkfifo.WaitForExitAsync();
					Assert.AreEqual(0, mkfifo.ExitCode);
				}

				Assert.IsTrue(SingleInstanceSecurity.IsSafeEntry(lockPath, new StatxFileOwnershipInspector(), ProcessIdentityNative.CurrentUserId), "The path check alone accepts it.");

				await using var service = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await service.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				Assert.IsFalse(File.Exists(socketPath), "No listener was started.");
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public void VarRunIsMappedToRunOnlyThroughTheRootOwnedSystemAlias()
		{
			const UnixFileMode Shared = Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
			var fake = new FakeInspector();
			fake.Entries["/var"] = new(true, false, 0, Shared);
			fake.Entries["/var/run"] = new(false, true, 0, Shared | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);

			string? Resolve(string dir, string? target)
			{
				var service = new LinuxSingleInstanceService(new SingleInstanceOptions { RuntimeDirectory = dir, Inspector = fake });
				var resolved = service.ResolveRuntimeDirectoryPath(out var isFallback, path =>
				{
					Assert.AreEqual("/var/run", path);
					return target;
				});
				Assert.IsFalse(isFallback);
				return resolved;
			}

			Assert.AreEqual("/run/user/1000", Resolve("/var//run/./user/1000/", "../run"));
			Assert.AreEqual("/run", Resolve("/var/run", "/run"));
			Assert.AreEqual("/var/runner/x", Resolve("/var/runner/x", "/run"), "Only the /var/run component.");
			Assert.AreEqual("/var/run/user/1000", Resolve("/var/run/user/1000", "/tmp/run"), "Another target.");
			Assert.AreEqual("/var/run/user/1000", Resolve("/var/run/user/1000", null), "Unreadable link.");

			fake.Entries["/var/run"] = new(false, true, 1000, Shared);
			Assert.AreEqual("/var/run/user/1000", Resolve("/var/run/user/1000", "/run"), "Not root-owned.");

			fake.Entries["/var/run"] = new(false, true, 0, Shared);
			fake.Entries["/var"] = new(true, false, 0, Shared | UnixFileMode.OtherWrite);
			Assert.AreEqual("/var/run/user/1000", Resolve("/var/run/user/1000", "/run"), "/var writable by others.");
		}

		[TestMethod]
		[DoNotParallelize]
		public async Task MissingProcFdRunsUncoordinatedWithoutCreatingTheFallbackDirectory()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var creations = 0;
				var options = new SingleInstanceOptions
				{
					DisableDBus = true,
					ProcFdAvailable = false,
					AfterFallbackDirectoryCreated = () => creations++,
				};
				await using var first = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));
				Assert.AreEqual(0, creations, "Neither launch should create the fallback directory.");
				Assert.AreEqual(0, Directory.GetFileSystemEntries(scratch.Path).Length);
			});
		}

		[TestMethod]
		[DoNotParallelize]
		public async Task FallbackDirectoryIsRemovedWhenItsEntriesAreUnsafe()
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				// The lock file looks like a symlink: the launch gives up right after creating its directory.
				var inspector = new OverridingInspector(path => path.EndsWith(".lock", StringComparison.Ordinal)
					? new FileEntryInfo(false, true, ProcessIdentityNative.CurrentUserId, UnixFileMode.UserRead)
					: null);

				await using var service = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, Inspector = inspector });
				Assert.IsTrue(await service.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				Assert.AreEqual(0, Directory.GetFileSystemEntries(scratch.Path).Length, "The directory created by this launch is removed.");
			});
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow("symlink")]
		[DataRow("open")]
		[DataRow("foreign")]
		public async Task UnsafePreexistingFallbackDirectoryIsLeftAloneAndRunsUncoordinated(string kind)
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			using var target = ShortTempDirectory.Create("ft-");
			var fallback = FallbackDirectoryIn(scratch.Path);
			var ours = ProcessIdentityNative.CurrentUserId;
			IFileOwnershipInspector? inspector = null;
			const UnixFileMode Open = Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

			switch (kind)
			{
				case "symlink":
					Directory.CreateSymbolicLink(fallback, target.Path);
					break;
				case "open":
					Directory.CreateDirectory(fallback);
					File.SetUnixFileMode(fallback, Open);
					break;
				default:
					// Another user created it first in a shared /tmp.
					Directory.CreateDirectory(fallback, Private);
					inspector = new OverridingInspector(path => path == fallback ? new FileEntryInfo(true, false, ours + 1, Private) : null);
					break;
			}

			await WithoutRuntimeDirectoryAsync(scratch.Path, async () =>
			{
				var options = new SingleInstanceOptions { DisableDBus = true, Inspector = inspector };
				await using var first = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", [])));

				// No other directory is used instead, and nothing is created in, or changed on, the existing entry.
				CollectionAssert.AreEqual(new[] { fallback }, Directory.GetFileSystemEntries(scratch.Path));
				Assert.AreEqual(0, Directory.GetFileSystemEntries(kind == "symlink" ? target.Path : fallback).Length);
				if (kind == "symlink")
					Assert.IsNotNull(new FileInfo(fallback).LinkTarget, "The symlink is not replaced.");
				if (kind == "open")
					Assert.AreEqual(Open, File.GetUnixFileMode(fallback), "The mode is not repaired.");
			});
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow(false)]
		[DataRow(true)]
		public async Task FallbackNeedsATempDirectoryOthersCannotRenameIn(bool sticky)
		{
			using var scratch = ShortTempDirectory.Create("fs-");
			var shared = Path.Combine(scratch.Path, "t");
			Directory.CreateDirectory(shared);
			var everyone = Private | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
				| UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
			File.SetUnixFileMode(shared, sticky ? everyone | UnixFileMode.StickyBit : everyone);

			await WithoutRuntimeDirectoryAsync(shared, async () =>
			{
				var options = new SingleInstanceOptions { DisableDBus = true };
				await using var first = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));
				await using var second = new LinuxSingleInstanceService(options);
				var forwarded = !await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", []));

				// A sticky world-writable directory (like /tmp) is fine; a plain world-writable one is not, and nothing is created there.
				Assert.AreEqual(sticky, forwarded);
				Assert.AreEqual(sticky ? 1 : 0, Directory.GetFileSystemEntries(shared).Length);
			});
		}

		[TestMethod]
		public async Task ClientRefusesServerWithForeignPeerUidBeforeWritingLaunchData()
		{
			var dir = NewPrivateDir();
			try
			{
				var ours = ProcessIdentityNative.CurrentUserId;
				var lockPath = Path.Combine(dir, "io.github.memergamer.LinuxFiles.lock");
				var socketPath = Path.Combine(dir, "io.github.memergamer.LinuxFiles.sock");

				using var lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
				using var server = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
				server.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
				server.Listen(1);

				var acceptedBytes = Task.Run(async () =>
				{
					using var accepted = await server.AcceptAsync();
					using var stream = new System.Net.Sockets.NetworkStream(accepted, ownsSocket: false);
					var buffer = new byte[64];
					return await stream.ReadAsync(buffer);
				});

				await using var client = new LinuxSingleInstanceService(new SingleInstanceOptions
				{
					DisableDBus = true,
					RuntimeDirectory = dir,
					PeerUserIdReader = _ => ours + 1,
				});

				Assert.IsTrue(await client.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/secret-cwd", ["secret-arg"])));
				Assert.AreEqual(0, await acceptedBytes.WaitAsync(TimeSpan.FromSeconds(5)), "Client must not write launch data to a server with a foreign UID.");
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task RequestsFromTheSameUserAreAcceptedWithRealPeerCredentials()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				await using var first = new LinuxSingleInstanceService(options);
				var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
				first.RequestReceived += (_, r) => received.Enqueue(r);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

				await using var second = new LinuxSingleInstanceService(options);
				Assert.IsFalse(await second.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/w", ["/etc"])));
				Assert.IsTrue(received.TryDequeue(out var request));
				Assert.AreEqual("/w", request.WorkingDirectory);
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[TestMethod]
		public async Task OversizedAndMalformedMessagesAreIgnored()
		{
			var dir = NewPrivateDir();
			try
			{
				var options = new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = dir };
				await using var first = new LinuxSingleInstanceService(options);
				var received = new System.Collections.Concurrent.ConcurrentQueue<InstanceRequest>();
				first.RequestReceived += (_, r) => received.Enqueue(r);
				Assert.IsTrue(await first.TryBecomePrimaryAsync(new InstanceRequest(InstanceRequestKind.CommandLine, "/", [])));

				var socketPath = Path.Combine(dir, "io.github.memergamer.LinuxFiles.sock");

				// An argument bigger than the cap, then a NUL inside an argument
				foreach (var bad in new[] { new string('a', 20000), "ok\0evil" })
				{
					using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
					await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
					using var stream = new System.Net.Sockets.NetworkStream(socket);
					// The server may close mid-write once it rejects the message (EPIPE): that is also a rejection.
					try
					{
						using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
						writer.Write(0);
						writer.Write("/w");
						writer.Write(1);
						writer.Write(bad);
					}
					catch (IOException)
					{
					}

					var ack = new byte[1];
					try { Assert.AreEqual(0, await stream.ReadAsync(ack), "no acknowledgement for rejected messages"); }
					catch (IOException) { /* connection reset: also a rejection */ }
				}

				Assert.AreEqual(0, received.Count);
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}
	}
}
