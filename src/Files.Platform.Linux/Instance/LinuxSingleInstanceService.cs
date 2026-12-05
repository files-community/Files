// Copyright (c) Files Community
// Licensed under the MIT License.

#pragma warning disable CA1416

using Files.Platform.Abstractions.Instance;
using Files.Platform.Linux.DBus;
using Files.Platform.Linux.Native;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Files.Platform.Linux.Instance
{
	/// <summary>
	/// Configures <see cref="LinuxSingleInstanceService"/>.
	/// </summary>
	public sealed record SingleInstanceOptions
	{
		/// <summary>Gets the bus address. Null means <c>$DBUS_SESSION_BUS_ADDRESS</c>. Tests pass a private bus.</summary>
		public string? BusAddress { get; init; }

		/// <summary>Gets the well-known name claimed on the bus.</summary>
		public string BusName { get; init; } = "io.github.memergamer.LinuxFiles";

		/// <summary>Gets a value indicating whether to skip D-Bus and use only the socket (forced fallback).</summary>
		public bool DisableDBus { get; init; }

		/// <summary>Gets the directory for the fallback socket and lock file. Null means <c>$XDG_RUNTIME_DIR</c>, or else <c>$TMPDIR/files-&lt;uid&gt;</c>.</summary>
		public string? RuntimeDirectory { get; init; }

		/// <summary>Gets the file ownership lookup (a test seam; defaults to <c>statx</c>).</summary>
		public IFileOwnershipInspector? Inspector { get; init; }

		/// <summary>Gets the user id this process runs as (a test seam; defaults to <c>geteuid</c>).</summary>
		public uint? CurrentUserId { get; init; }

		/// <summary>Gets how the user id of a connecting peer is read (a test seam; defaults to <c>SO_PEERCRED</c>).</summary>
		public Func<Socket, uint?>? PeerUserIdReader { get; init; }

		/// <summary>Gets an action run after creating the fallback directory, before setting its mode (a test seam).</summary>
		internal Action? AfterFallbackDirectoryCreated { get; init; }

		/// <summary>Gets an action run after the socket is bound and before it listens (a test seam for a failing listener).</summary>
		internal Action? AfterBind { get; init; }

		/// <summary>Overrides the availability check for <c>/proc/self/fd</c> in tests.</summary>
		internal bool? ProcFdAvailable { get; init; }

		/// <summary>Overrides the election budget shared by the D-Bus connect and the election (a test seam; defaults to 5 s).</summary>
		internal TimeSpan? ElectionBudget { get; init; }

		/// <summary>Replaces the D-Bus connect, which receives the time left in the election budget (a test seam).</summary>
		internal Func<string?, TimeSpan, Task<DBusConnection?>>? BusConnector { get; init; }
	}

	/// <summary>
	/// Decides whether directories and entries used for the socket fallback can be trusted.
	/// </summary>
	public static class SingleInstanceSecurity
	{
		/// <summary>
		/// A directory is trusted when it is a real directory (not a symbolic link) owned by <paramref name="userId"/> that nobody else can read, write or enter
		/// and its owner can (<c>0700</c>).
		/// </summary>
		public static bool IsTrustedDirectory(string path, IFileOwnershipInspector inspector, uint userId)
			=> inspector.TryGetInfo(path, out var info) && IsTrustedDirectory(info, userId);

		/// <summary>
		/// The check of <see cref="IsTrustedDirectory(string, IFileOwnershipInspector, uint)"/> on an entry already looked up: owned by
		/// <paramref name="userId"/>, closed to everybody else, and readable, writable and enterable by the owner (a directory created
		/// under an umask that drops owner bits is unusable).
		/// </summary>
		public static bool IsTrustedDirectory(FileEntryInfo info, uint userId)
		{
			const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			return IsPrivateDirectory(info, userId) && (info.Mode & Owner) == Owner;
		}

		internal static bool IsPrivateDirectory(FileEntryInfo info, uint userId)
		{
			const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
				| UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
			return info.IsDirectory && !info.IsSymbolicLink && info.OwnerUserId == userId && (info.Mode & Others) == 0;
		}

		/// <summary>
		/// A parent for the per-user fallback directory is safe when it is a real directory (not a symbolic link) owned by
		/// <paramref name="userId"/> or root, and either nobody else can write to it or it is sticky (like <c>/tmp</c>), so other
		/// users can neither replace nor rename the entries this user creates in it.
		/// </summary>
		public static bool IsSafeParentDirectory(string path, IFileOwnershipInspector inspector, uint userId)
			=> inspector.TryGetInfo(path, out var info) && IsSafeParentDirectory(info, userId);

		/// <summary>The check of <see cref="IsSafeParentDirectory(string, IFileOwnershipInspector, uint)"/> on an entry already looked up.</summary>
		public static bool IsSafeParentDirectory(FileEntryInfo info, uint userId)
		{
			if (!info.IsDirectory || info.IsSymbolicLink)
				return false;

			if (info.OwnerUserId != userId && info.OwnerUserId != 0)
				return false;

			const UnixFileMode OthersWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
			return (info.Mode & OthersWrite) == 0 || (info.Mode & UnixFileMode.StickyBit) != 0;
		}

		/// <summary>
		/// An entry (lock file or socket) is safe to reuse when it does not exist, or is a non-directory, non-symlink owned by <paramref name="userId"/>.
		/// </summary>
		public static bool IsSafeEntry(string path, IFileOwnershipInspector inspector, uint userId)
		{
			if (!inspector.TryGetInfo(path, out var info))
				return !File.Exists(path) && !Directory.Exists(path);

			return !info.IsDirectory && !info.IsSymbolicLink && info.OwnerUserId == userId;
		}
	}

	/// <summary>
	/// Single instance through a D-Bus well-known name (<c>org.freedesktop.Application</c> plus a <c>Launch</c> method for full command lines);
	/// without a session bus, through a Unix domain socket in <c>$XDG_RUNTIME_DIR</c> (or a private per-user directory under <c>$TMPDIR</c>)
	/// guarded by a lock file (<c>flock</c>).
	/// </summary>
	public sealed class LinuxSingleInstanceService : ISingleInstanceService
	{
		private const string ApplicationInterface = "org.freedesktop.Application";
		private const string InstanceInterface = "io.github.memergamer.LinuxFiles.Instance";
		private static readonly TimeSpan BusTimeout = TimeSpan.FromSeconds(3);
		private static readonly TimeSpan DefaultForwardTimeout = TimeSpan.FromSeconds(5);

		// Earlier versions chose a hashed name when the full path exceeded this threshold.
		private const int SocketNameHashThresholdBytes = 100;
		private const int MaxSocketPathBytes = 107; // sun_path has 108 bytes including the terminator.
		private static int oversizedEndpointLogged;
		private static int refusedPeerLogged;
		private static int untrustedFallbackLogged;
		private static int symlinkedPathLogged;
		private static int nonDirectoryPathLogged;
		private static int procUnavailableLogged;

		private readonly SingleInstanceOptions options;
		private TimeSpan ForwardTimeout => options.ElectionBudget ?? DefaultForwardTimeout;
		private readonly object gate = new();
		private readonly Queue<InstanceRequest> pending = new();
		private EventHandler<InstanceRequest>? requestReceived;

		private DBusConnection? connection;
		private SafeFileHandle? lockFile;
		private SocketDirectory? socketDirectory;
		private Socket? listener;
		private string? socketName;
		private CancellationTokenSource? acceptCts;

		/// <summary>
		/// Creates the service.
		/// </summary>
		public LinuxSingleInstanceService(SingleInstanceOptions? options = null)
		{
			this.options = options ?? new SingleInstanceOptions();
		}

		/// <inheritdoc/>
		public event EventHandler<InstanceRequest>? RequestReceived
		{
			add
			{
				List<InstanceRequest> toDeliver;
				lock (gate)
				{
					requestReceived += value;
					toDeliver = [.. pending];
					pending.Clear();
				}

				foreach (var request in toDeliver)
					value?.Invoke(this, request);
			}
			remove
			{
				lock (gate)
					requestReceived -= value;
			}
		}

		/// <summary>
		/// Raises a request as if it came from another instance (used by other services such as FileManager1).
		/// </summary>
		public void Post(InstanceRequest request)
		{
			EventHandler<InstanceRequest>? handler;
			lock (gate)
			{
				handler = requestReceived;
				if (handler is null)
				{
					pending.Enqueue(request);
					return;
				}
			}

			handler(this, request);
		}

		/// <inheritdoc/>
		public async Task<bool> TryBecomePrimaryAsync(InstanceRequest launchRequest, CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// One clock for the D-Bus connect and the election after it (bus or socket).
			var clock = Stopwatch.StartNew();
			if (!options.DisableDBus)
			{
				// The connect gets at most BusTimeout and never more than what is left of the budget.
				var connectTimeout = ForwardTimeout - clock.Elapsed;
				if (connectTimeout > BusTimeout)
					connectTimeout = BusTimeout;

				if (connectTimeout > TimeSpan.Zero)
				{
					var connect = options.BusConnector ?? DBusSession.TryConnectAsync;
					var bus = await connect(options.BusAddress, connectTimeout).ConfigureAwait(false);
					if (bus is not null)
						return await TryBecomePrimaryOnBusAsync(bus, launchRequest, clock, cancellationToken).ConfigureAwait(false);
				}
			}

			return await TryBecomePrimaryOnSocketAsync(launchRequest, clock, cancellationToken).ConfigureAwait(false);
		}

		/// <inheritdoc/>
		public ValueTask DisposeAsync()
		{
			acceptCts?.Cancel();
			listener?.Dispose();
			listener = null;
			acceptCts?.Dispose();
			acceptCts = null;

			// The socket goes while the lock is still held, so it can only be this primary's own.
			if (socketName is not null && socketDirectory is not null)
			{
				try { PosixNative.UnlinkAt(socketDirectory.Handle.Descriptor, socketName, 0, socketName); }
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
			}

			socketName = null;

			// The lock file stays: unlinking it would let a launch that already opened it and a new one both win the lock.
			lockFile?.Dispose();
			lockFile = null;
			socketDirectory?.Dispose();
			socketDirectory = null;

			connection?.Dispose();
			connection = null;
			return ValueTask.CompletedTask;
		}

		// ---- D-Bus ----

		private async Task<bool> TryBecomePrimaryOnBusAsync(DBusConnection bus, InstanceRequest launchRequest, Stopwatch clock, CancellationToken cancellationToken)
		{
			using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			deadline.CancelAfter(ForwardTimeout - clock.Elapsed > TimeSpan.Zero ? ForwardTimeout - clock.Elapsed : TimeSpan.Zero);
			try
			{
				deadline.Token.ThrowIfCancellationRequested();
				var path = ObjectPathFor(options.BusName);
				bus.AddMethodHandler(new ApplicationHandler(path, this));

				if (await bus.TryRequestNameAsync(options.BusName, RequestNameOptions.None).WaitAsync(deadline.Token).ConfigureAwait(false))
				{
					connection = bus;
					return true;
				}

				// Somebody else owns the name: hand over the command line
				var message = BuildLaunch(bus, path, launchRequest);

				await bus.CallTracedAsync("dbus.instance", message).WaitAsync(deadline.Token).ConfigureAwait(false);
				return false;
			}
			catch (Exception ex) when (ex is OperationCanceledException or DBusExceptionBase or InvalidOperationException)
			{
				cancellationToken.ThrowIfCancellationRequested();
				// The owner did not answer: run on our own rather than refusing to start
				return true;
			}
			finally
			{
				if (connection != bus)
					bus.Dispose();
			}
		}

		private MessageBuffer BuildLaunch(DBusConnection bus, string path, InstanceRequest launchRequest)
		{
			using var writer = bus.GetMessageWriter();
			writer.WriteMethodCallHeader(options.BusName, path, InstanceInterface, "Launch", "sias");
			writer.WriteString(launchRequest.WorkingDirectory);
			writer.WriteInt32((int)launchRequest.Kind);
			var start = writer.WriteArrayStart(DBusType.String);
			foreach (var argument in launchRequest.Arguments)
				writer.WriteString(argument);
			writer.WriteArrayEnd(start);

			return writer.CreateMessage();
		}

		private static string ObjectPathFor(string busName) => "/" + busName.Replace('.', '/');

		private sealed class ApplicationHandler : IPathMethodHandler
		{
			private readonly LinuxSingleInstanceService owner;

			public ApplicationHandler(string path, LinuxSingleInstanceService owner)
			{
				Path = path;
				this.owner = owner;
			}

			public string Path { get; }

			public bool HandlesChildPaths => false;

			public ValueTask HandleMethodAsync(MethodContext context)
			{
				var request = context.Request;

				if (context.IsDBusIntrospectRequest)
				{
					context.ReplyIntrospectXml([Introspection]);
					return ValueTask.CompletedTask;
				}

				var iface = request.InterfaceAsString;
				var member = request.MemberAsString;
				var cwd = Environment.CurrentDirectory;

				if (iface == ApplicationInterface && member == "Activate")
				{
					owner.Post(new InstanceRequest(InstanceRequestKind.CommandLine, cwd, []));
				}
				else if (iface == ApplicationInterface && member == "Open")
				{
					var paths = FileManagerService.UrisToPaths(request.GetBodyReader().ReadArrayOfString());
					owner.Post(new InstanceRequest(InstanceRequestKind.CommandLine, cwd, paths));
				}
				else if (iface == ApplicationInterface && member == "ActivateAction")
				{
					var action = request.GetBodyReader().ReadString();
					string[] args = action switch
					{
						"new-tab" => ["--new-tab"],
						"new-window" => ["--new-window"],
						_ => [],
					};
					owner.Post(new InstanceRequest(InstanceRequestKind.CommandLine, cwd, args));
				}
				else if (iface == InstanceInterface && member == "Launch")
				{
					var reader = request.GetBodyReader();
					var directory = reader.ReadString();
					var kind = reader.ReadInt32();
					var args = reader.ReadArrayOfString();
					owner.Post(new InstanceRequest(Enum.IsDefined((InstanceRequestKind)kind) ? (InstanceRequestKind)kind : InstanceRequestKind.CommandLine, directory, args));
				}
				else
				{
					context.ReplyUnknownMethodError();
					return ValueTask.CompletedTask;
				}

				if (!context.NoReplyExpected)
				{
					using var writer = context.CreateReplyWriter("");
					context.Reply(writer.CreateMessage());
				}

				return ValueTask.CompletedTask;
			}

			private static readonly byte[] Introspection = Encoding.UTF8.GetBytes("""
				<interface name="org.freedesktop.Application">
				  <method name="Activate"><arg type="a{sv}" name="platform_data" direction="in"/></method>
				  <method name="Open"><arg type="as" name="uris" direction="in"/><arg type="a{sv}" name="platform_data" direction="in"/></method>
				  <method name="ActivateAction"><arg type="s" name="action_name" direction="in"/><arg type="av" name="parameter" direction="in"/><arg type="a{sv}" name="platform_data" direction="in"/></method>
				</interface>
				<interface name="io.github.memergamer.LinuxFiles.Instance">
				  <method name="Launch"><arg type="s" name="cwd" direction="in"/><arg type="i" name="kind" direction="in"/><arg type="as" name="arguments" direction="in"/></method>
				</interface>
				""");
		}

		// ---- Unix socket fallback ----

		private const int EINTR = 4;
		private const int EWOULDBLOCK = 11;
		private const int EEXIST = 17;
		private const uint PrivateDirectoryMode = 0x1C0; // 0700
		private const uint PrivateFileMode = 0x180; // 0600
		private const int MaxDirectoryAttempts = 3;

		private IFileOwnershipInspector Inspector => options.Inspector ?? new StatxFileOwnershipInspector();

		private uint UserId => options.CurrentUserId ?? ProcessIdentityNative.CurrentUserId;

		/// <summary>
		/// The verified directory holding the lock file and socket. After it is opened, everything in it is reached through its
		/// descriptor (the socket through <c>/proc/self/fd</c>), so swapping a path component afterwards cannot redirect anything.
		/// </summary>
		private sealed class SocketDirectory : IDisposable
		{
			private readonly string name;
			private DirectoryHandle? parent;

			public SocketDirectory(DirectoryHandle handle, string path, DirectoryHandle? parent, bool created)
			{
				Handle = handle;
				DirectoryPath = path;
				name = Path.GetFileName(path);
				this.parent = parent;
				Created = created;
			}

			public DirectoryHandle Handle { get; }

			/// <summary>Gets the path the directory was opened by, for names and messages only.</summary>
			public string DirectoryPath { get; }

			/// <summary>Gets a value indicating whether this launch created the directory and has not yet used it.</summary>
			public bool Created { get; private set; }

			public string EndpointFor(string entry)
				=> "/proc/self/fd/" + Handle.Descriptor.ToString(CultureInfo.InvariantCulture) + "/" + entry;

			/// <summary>From now on the directory is shared with other launches and is never removed.</summary>
			public void Publish()
			{
				Created = false;
				parent?.Dispose();
				parent = null;
			}

			public void Dispose()
			{
				Handle.Dispose();
				if (Created && parent is not null)
					TryRemoveDirectory(parent.Descriptor, name, DirectoryPath);

				Created = false;
				parent?.Dispose();
				parent = null;
			}
		}

		/// <summary>
		/// Removes a directory this launch created, relative to its parent's descriptor. Only an empty directory goes; a launch that
		/// opened it meanwhile finds it gone when it creates its lock file and resolves it again.
		/// </summary>
		private static void TryRemoveDirectory(int parentFd, string name, string displayPath)
		{
			try { PosixNative.UnlinkAt(parentFd, name, PosixNative.AtRemoveDir, displayPath); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		}

		private static string? NormalizeRootedDirectory(string? dir)
		{
			if (string.IsNullOrEmpty(dir) || !Path.IsPathRooted(dir))
				return null;

			try
			{
				return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
			{
				return null;
			}
		}

		private static void LogOnce(ref int flag, string message)
		{
			if (Interlocked.Exchange(ref flag, 1) == 0)
			{
				try { Console.Error.WriteLine(message); }
				catch (IOException) { }
			}
		}

		/// <summary>Logs directory components that the no-follow open refused.</summary>
		private static void LogRefusedDirectoryPath(Exception ex, string path)
		{
			if (PosixNative.IsNotDirectory(ex.HResult))
				LogOnce(ref nonDirectoryPathLogged, $"[Files] A component of '{path}' is not a directory or is a symbolic link; running uncoordinated.");
			else if (PosixNative.IsNotFollowedError(ex.HResult))
				LogOnce(ref symlinkedPathLogged, $"[Files] '{path}' contains a symbolic link (only /var/run -> /run is followed); running uncoordinated.");
		}

		private static string? ReadLinkOrNull(string path)
		{
			try { return PosixNative.ReadLinkAt(PosixNative.AtFdCwd, path, path); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
		}

		/// <summary>
		/// Rewrites <c>/var/run[/...]</c> to <c>/run[/...]</c> when <c>/var</c> is a root-owned directory others cannot write to and
		/// <c>/var/run</c> is a root-owned symbolic link to <c>/run</c>, the usual system alias. Every other symbolic link in a runtime
		/// directory path disables coordination, because the directory is opened without following links.
		/// </summary>
		private static string MapVarRunAlias(string dir, IFileOwnershipInspector inspector, Func<string, string?> readLink)
		{
			const string Alias = "/var/run";
			if (dir != Alias && !dir.StartsWith(Alias + "/", StringComparison.Ordinal))
				return dir;

			const UnixFileMode OthersWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
			if (!inspector.TryGetInfo("/var", out var parent) || !parent.IsDirectory || parent.IsSymbolicLink || parent.OwnerUserId != 0 || (parent.Mode & OthersWrite) != 0)
				return dir;

			if (!inspector.TryGetInfo(Alias, out var link) || !link.IsSymbolicLink || link.OwnerUserId != 0 || readLink(Alias) is not { Length: > 0 } target)
				return dir;

			var resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target, "/var"));
			return resolved == "/run" ? "/run" + dir[Alias.Length..] : dir;
		}

		private static FileEntryInfo ToEntryInfo(PosixStat stat)
			=> new(stat.IsDirectory, stat.IsSymbolicLink, stat.OwnerUserId, (UnixFileMode)(stat.Mode & 0xFFF));

		/// <summary>
		/// Returns the path of <c>$XDG_RUNTIME_DIR</c> (or the configured directory), or else of the per-user fallback
		/// <c>$TMPDIR/files-&lt;uid&gt;</c>. Nothing is opened or created here.
		/// </summary>
		internal string? ResolveRuntimeDirectoryPath(out bool isFallback, Func<string, string?>? readLink = null)
		{
			readLink ??= ReadLinkOrNull;
			isFallback = false;
			var rawDir = options.RuntimeDirectory ?? Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
			if (!string.IsNullOrEmpty(rawDir) && Path.IsPathRooted(rawDir))
				return NormalizeRootedDirectory(rawDir) is { } dir ? MapVarRunAlias(dir, Inspector, readLink) : null;

			isFallback = true;
			var parent = NormalizeRootedDirectory(Path.GetTempPath());
			return parent is null ? null : Path.Combine(MapVarRunAlias(parent, Inspector, readLink), "files-" + UserId.ToString(CultureInfo.InvariantCulture));
		}

		/// <summary>
		/// Opens a configured runtime directory, refusing a symbolic link in any component, and accepts it only if the opened
		/// directory itself is owned by this user and private (<c>0700</c>).
		/// </summary>
		private SocketDirectory? OpenRuntimeDirectory(string dir)
		{
			if (!SingleInstanceSecurity.IsTrustedDirectory(dir, Inspector, UserId))
				return null;

			DirectoryHandle? handle = null;
			try
			{
				handle = DirectoryHandle.OpenPath(dir);
				if (!PosixNative.TryStat(handle.Descriptor, out var stat) || !SingleInstanceSecurity.IsTrustedDirectory(ToEntryInfo(stat), UserId))
				{
					handle.Dispose();
					return null;
				}

				return new SocketDirectory(handle, dir, null, false);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				LogRefusedDirectoryPath(ex, dir);
				handle?.Dispose();
				return null;
			}
		}

		/// <summary>
		/// Without a runtime directory, launches of the same user meet in <c>$TMPDIR/files-&lt;uid&gt;</c>. <c>$TMPDIR</c> is opened
		/// without following links and must be owned by this user or root and not writable by others unless sticky (like <c>/tmp</c>).
		/// The directory is created there with <c>mkdirat</c> mode <c>0700</c> and opened with <c>O_PATH|O_DIRECTORY|O_NOFOLLOW</c>,
		/// which needs no permission on it. If an umask removed owner permissions, any launch can restore them through the descriptor.
		/// A symlink, a directory another user created first or one with any group or other permissions is left untouched and
		/// the launch runs uncoordinated. <paramref name="vanished"/> reports a directory removed by its creator before it was opened.
		/// </summary>
		private SocketDirectory? OpenFallbackDirectory(string dir, out bool vanished)
		{
			vanished = false;
			var parentPath = Path.GetDirectoryName(dir);
			if (parentPath is null || !SingleInstanceSecurity.IsSafeParentDirectory(parentPath, Inspector, UserId))
				return RefuseFallback(parentPath ?? dir);

			// An existing entry that is not private to this user is refused before anything is created. The decision on a directory
			// that is used is made on its descriptor below.
			if (Inspector.TryGetInfo(dir, out var existing) && !SingleInstanceSecurity.IsPrivateDirectory(existing, UserId))
				return RefuseFallback(dir);

			var name = Path.GetFileName(dir);
			DirectoryHandle? parent = null;
			SocketDirectory? result = null;
			try
			{
				parent = DirectoryHandle.OpenPath(parentPath);
				if (!PosixNative.TryStat(parent.Descriptor, out var parentStat) || !SingleInstanceSecurity.IsSafeParentDirectory(ToEntryInfo(parentStat), UserId))
					return RefuseFallback(parentPath);

				var created = PosixNative.MakeDirectoryAt(parent.Descriptor, name, out var errno);
				if (!created && errno != EEXIST)
					return null;

				var handle = DirectoryHandle.TryOpen(parent.Descriptor, name, dir, noFollow: true, out var openErrno, pathOnly: true);
				if (handle is null)
				{
					if (created)
						TryRemoveDirectory(parent.Descriptor, name, dir);

					if (PosixNative.IsNotFound(openErrno))
					{
						vanished = true;
						return null;
					}

					return RefuseFallback(dir);
				}

				result = new SocketDirectory(handle, dir, parent, created);
				parent = null;

				if (created)
					options.AfterFallbackDirectoryCreated?.Invoke();

				if (!PosixNative.TryStat(handle.Descriptor, out var stat) || !SingleInstanceSecurity.IsPrivateDirectory(ToEntryInfo(stat), UserId))
					return RefuseFallback(dir);

				if (created || !SingleInstanceSecurity.IsTrustedDirectory(ToEntryInfo(stat), UserId))
				{
					PosixNative.ChangeModeOfDescriptor(handle.Descriptor, true, PrivateDirectoryMode, dir);
					if (!PosixNative.TryStat(handle.Descriptor, out stat))
						return null;
				}

				if (!SingleInstanceSecurity.IsTrustedDirectory(ToEntryInfo(stat), UserId))
					return RefuseFallback(dir);

				var verified = result;
				result = null;
				return verified;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				LogRefusedDirectoryPath(ex, parentPath);
				return null;
			}
			finally
			{
				// On every refusal this removes a directory created here; the parent goes with it.
				result?.Dispose();
				parent?.Dispose();
			}
		}

		private static SocketDirectory? RefuseFallback(string path)
		{
			LogOnce(ref untrustedFallbackLogged, $"[Files] '{path}' is not private to the current user; running uncoordinated.");
			return null;
		}

		/// <summary>
		/// Computes the lock and socket paths inside <paramref name="directory"/>, shortening the base name to a hash if the full name
		/// would exceed the original <see cref="SocketNameHashThresholdBytes"/> naming threshold.
		/// </summary>
		internal static (string LockPath, string SocketPath) ResolveSocketPaths(string directory, string busName)
		{
			var normalizedDir = NormalizeRootedDirectory(directory) ?? Path.TrimEndingDirectorySeparator(directory);
			var lockPath = Path.Combine(normalizedDir, busName + ".lock");
			var path = Path.Combine(normalizedDir, busName + ".sock");
			if (Encoding.UTF8.GetByteCount(path) <= SocketNameHashThresholdBytes)
				return (lockPath, path);

			// Keep the endpoint inside the trusted runtime directory with a shorter deterministic name derived from the bus name.
			var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(busName)).AsSpan(0, 8));
			var shortBase = "f-" + hash;
			return (Path.Combine(normalizedDir, shortBase + ".lock"), Path.Combine(normalizedDir, shortBase + ".sock"));
		}

		private async Task<bool> TryBecomePrimaryOnSocketAsync(InstanceRequest launchRequest, Stopwatch clock, CancellationToken cancellationToken)
		{
			var dir = ResolveRuntimeDirectoryPath(out var isFallback);
			if (dir is null)
				return true;

			// Keep the names derived from the runtime directory so existing launches agree on them.
			var (lockPath, path) = ResolveSocketPaths(dir, options.BusName);

			// The socket is reached through the directory descriptor, which needs /proc.
			if (!(options.ProcFdAvailable ?? Directory.Exists("/proc/self/fd")))
			{
				LogOnce(ref procUnavailableLogged, "[Files] /proc/self/fd is unavailable; running uncoordinated.");
				return true;
			}

			for (var attempt = 0; attempt < MaxDirectoryAttempts; attempt++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var vanished = false;
				var directory = isFallback ? OpenFallbackDirectory(dir, out vanished) : OpenRuntimeDirectory(dir);
				if (directory is null)
				{
					// A contender removed the directory it had just created: resolve it again.
					if (vanished)
						continue;

					return true;
				}

				var name = Path.GetFileName(path);
				var endpoint = directory.EndpointFor(name);
				if (Encoding.UTF8.GetByteCount(endpoint) > MaxSocketPathBytes)
				{
					LogOnce(ref oversizedEndpointLogged, "[Files] The descriptor-relative Unix socket path is too long; running uncoordinated.");
					directory.Dispose();
					return true;
				}

				if (!SingleInstanceSecurity.IsSafeEntry(lockPath, Inspector, UserId) || !SingleInstanceSecurity.IsSafeEntry(path, Inspector, UserId))
				{
					directory.Dispose();
					return true;
				}

				var lockHandle = OpenLockFile(directory, Path.GetFileName(lockPath), out var errno);
				if (lockHandle is null)
				{
					directory.Dispose();

					// Another launch removed the directory it had just created: resolve it again.
					if (PosixNative.IsNotFound(errno))
						continue;

					return true;
				}

				directory.Publish();
				return await ElectAsync(directory, lockHandle, name, endpoint, clock, launchRequest, cancellationToken).ConfigureAwait(false);
			}

			return true;
		}

		/// <summary>
		/// Opens a private lock file, restoring permissions if an earlier launch left an empty lock with an incomplete mode.
		/// </summary>
		private SafeFileHandle? OpenLockFile(SocketDirectory directory, string name, out int errno)
		{
			var dirfd = directory.Handle.Descriptor;
			var fd = PosixNative.OpenAt(dirfd, name, PosixNative.CreateExclusiveFlags, out errno, PrivateFileMode);
			if (fd < 0 && errno == EEXIST)
				return OpenExistingLockFile(dirfd, name, out errno);

			if (fd < 0)
				return null;

			var handle = new SafeFileHandle(fd, ownsHandle: true);
			try
			{
				PosixNative.ChangeModeOfDescriptor(fd, false, PrivateFileMode, name);
				return handle;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				handle.Dispose();
				return null;
			}
		}

		private SafeFileHandle? OpenExistingLockFile(int dirfd, string name, out int errno)
		{
			var fd = PosixNative.OpenPathAt(dirfd, name, out errno);
			if (fd < 0)
				return null;

			using var pathHandle = new SafeFileHandle(fd, ownsHandle: true);
			if (!PosixNative.TryStat(fd, out var stat) || !stat.IsRegularFile || stat.OwnerUserId != UserId || stat.LinkCount != 1)
				return null;

			if ((stat.Mode & 0xFFF) != PrivateFileMode)
			{
				// Our lock files are empty. Leave any file containing data untouched.
				if (stat.Size != 0)
					return null;

				try { PosixNative.ChangeModeOfDescriptor(fd, true, PrivateFileMode, name); }
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
			}

			// Reopen the verified inode for flock, even if the name changed since OpenPathAt.
			const int ReadWrite = 0x2;
			var lockFd = PosixNative.OpenAt(PosixNative.AtFdCwd, "/proc/self/fd/" + fd.ToString(CultureInfo.InvariantCulture),
				ReadWrite | PosixNative.NonBlockingFlags, out errno);
			return lockFd < 0 ? null : new SafeFileHandle(lockFd, ownsHandle: true);
		}

		/// <summary>
		/// Becomes primary by taking <c>flock(LOCK_EX|LOCK_NB)</c> on the lock file, or forwards to the holder. While the holder does
		/// not answer, the lock is tried again, so a holder that exits before listening is replaced. The whole election, including
		/// every forward attempt and delay, stays within one <see cref="ForwardTimeout"/>.
		/// </summary>
		private async Task<bool> ElectAsync(SocketDirectory directory, SafeFileHandle lockHandle, string socketName, string endpoint, Stopwatch clock, InstanceRequest launchRequest, CancellationToken cancellationToken)
		{
			var keep = false;
			try
			{
				TimeSpan Remaining() => ForwardTimeout - clock.Elapsed;
				while (true)
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (Remaining() <= TimeSpan.Zero)
						return true;

					if (PosixNative.TryLockExclusive((int)lockHandle.DangerousGetHandle(), out var errno))
					{
						try
						{
							StartListening(directory, socketName, endpoint);
						}
						catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException)
						{
							return true;
						}

						lockFile = lockHandle;
						socketDirectory = directory;
						keep = true;
						return true;
					}

					if (errno == EINTR)
						continue;

					// Not contention (for example no flock support): coordination is impossible, so run on our own.
					if (errno != EWOULDBLOCK)
						return true;

					var attempt = await TrySendAsync(endpoint, launchRequest, Remaining(), cancellationToken).ConfigureAwait(false);
					if (attempt == ForwardAttemptResult.Forwarded)
						return false;

					if (attempt == ForwardAttemptResult.RefusedPeer)
					{
						LogOnce(ref refusedPeerLogged, "[Files] Could not verify the Unix socket peer as the current user; running uncoordinated.");
						return true;
					}

					var remaining = Remaining();
					if (remaining <= TimeSpan.Zero)
						return true;

					await Task.Delay(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
				}
			}
			finally
			{
				if (!keep)
				{
					// Releases the lock (if taken) only after a failed listener has removed its endpoint.
					lockHandle.Dispose();
					directory.Dispose();
				}
			}
		}

		private void StartListening(SocketDirectory directory, string name, string endpoint)
		{
			var fd = directory.Handle.Descriptor;
			var displayPath = Path.Combine(directory.DirectoryPath, name);

			if (PosixNative.TryStat(fd, name, PosixNative.AtSymlinkNofollow, out var existing, out var errno))
			{
				if (!existing.IsSocket || existing.OwnerUserId != UserId)
					throw new IOException($"'{displayPath}' cannot be replaced by a socket.");

				// Left by a primary that crashed. We hold the lock, so nobody listens on it.
				PosixNative.UnlinkAt(fd, name, 0, displayPath);
			}
			else if (!PosixNative.IsNotFound(errno))
			{
				throw PosixNative.CreateException(errno, displayPath);
			}

			var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			var bound = false;
			try
			{
				socket.Bind(new UnixDomainSocketEndPoint(endpoint));
				bound = true;
				File.SetUnixFileMode(endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
				options.AfterBind?.Invoke();
				socket.Listen(8);
			}
			catch
			{
				// Still holding the lock and the directory: remove only the endpoint this socket bound.
				socket.Dispose();
				if (bound)
				{
					try { PosixNative.UnlinkAt(fd, name, 0, displayPath); }
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
				}

				throw;
			}

			listener = socket;
			socketName = name;
			acceptCts = new CancellationTokenSource();
			var token = acceptCts.Token;
			_ = Task.Run(() => AcceptLoopAsync(socket, token));
		}

		private async Task AcceptLoopAsync(Socket socket, CancellationToken token)
		{
			while (!token.IsCancellationRequested)
			{
				Socket client;
				try
				{
					client = await socket.AcceptAsync(token).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
				{
					return;
				}

				// No token for Task.Run: a cancelled start would skip the handler, which disposes the accepted socket.
				_ = Task.Run(() => HandleClientAsync(client, token));
			}
		}

		private async Task HandleClientAsync(Socket client, CancellationToken token)
		{
			try
			{
				using var stream = new NetworkStream(client, ownsSocket: true);
				using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
				timeout.CancelAfter(ForwardTimeout);

				// Only the same user may talk to us (the directory is 0700 already; this is the second line of defence)
				var peerUid = (options.PeerUserIdReader ?? ProcessIdentityNative.GetPeerUserId)(client);
				if (peerUid is null || peerUid != UserId)
					return;

				var request = await ReadRequestAsync(stream, timeout.Token).ConfigureAwait(false);
				if (request is not null)
				{
					Post(request);
					await stream.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
				}
			}
			catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException or SocketException)
			{
				// A broken client must not take the listener down
			}
		}

		private enum ForwardAttemptResult
		{
			Forwarded,
			Retry,
			RefusedPeer,
		}

		private async Task<ForwardAttemptResult> TrySendAsync(string path, InstanceRequest request, TimeSpan timeLimit, CancellationToken cancellationToken)
		{
			try
			{
				using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
				using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				timeout.CancelAfter(timeLimit > TimeSpan.Zero ? timeLimit : TimeSpan.Zero);

				await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token).ConfigureAwait(false);

				// Verify the server belongs to the same user before sending any launch arguments or working directory.
				var peerUid = (options.PeerUserIdReader ?? ProcessIdentityNative.GetPeerUserId)(socket);
				if (peerUid is null || peerUid != UserId)
					return ForwardAttemptResult.RefusedPeer;

				using var stream = new NetworkStream(socket, ownsSocket: false);

				var buffer = new MemoryStream();
				using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
				{
					writer.Write((int)request.Kind);
					writer.Write(request.WorkingDirectory);
					writer.Write(request.Arguments.Count);
					foreach (var argument in request.Arguments)
						writer.Write(argument);
				}

				await stream.WriteAsync(buffer.ToArray(), timeout.Token).ConfigureAwait(false);

				// Wait for the acknowledgement so we know the primary took it
				var ack = new byte[1];
				return await stream.ReadAsync(ack, timeout.Token).ConfigureAwait(false) == 1
					? ForwardAttemptResult.Forwarded
					: ForwardAttemptResult.Retry;
			}
			catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
			{
				cancellationToken.ThrowIfCancellationRequested();
				return ForwardAttemptResult.Retry;
			}
		}

		private static async Task<InstanceRequest?> ReadRequestAsync(Stream stream, CancellationToken token)
		{
			const int MaxArguments = 1024;
			const int MaxStringBytes = 8192;
			const int MaxTotalBytes = 256 * 1024;
			var total = 0;
			var header = new byte[4];

			async Task<int> ReadInt()
			{
				await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
				return BitConverter.ToInt32(header);
			}

			async Task<string> ReadString()
			{
				// BinaryWriter writes a 7-bit encoded length prefix
				var length = 0;
				var shift = 0;
				var one = new byte[1];
				while (true)
				{
					await stream.ReadExactlyAsync(one, token).ConfigureAwait(false);
					length |= (one[0] & 0x7F) << shift;
					if ((one[0] & 0x80) == 0)
						break;

					shift += 7;
					if (shift > 28)
						throw new InvalidDataException();
				}

				if (length is < 0 or > MaxStringBytes || (total += length) > MaxTotalBytes)
					throw new InvalidDataException();

				var bytes = new byte[length];
				await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
				return Encoding.UTF8.GetString(bytes);
			}

			var kind = await ReadInt().ConfigureAwait(false);
			var cwd = await ReadString().ConfigureAwait(false);
			var count = await ReadInt().ConfigureAwait(false);
			if (count is < 0 or > MaxArguments)
				return null;

			var args = new string[count];
			for (var i = 0; i < count; i++)
				args[i] = await ReadString().ConfigureAwait(false);

			// Forwarded arguments are untrusted data: they are only ever parsed as paths and known flags by the app, never executed
			if (args.Any(a => a.Contains('\0')) || cwd.Contains('\0'))
				return null;

			return new InstanceRequest(Enum.IsDefined((InstanceRequestKind)kind) ? (InstanceRequestKind)kind : InstanceRequestKind.CommandLine, cwd, args);
		}
	}
}
