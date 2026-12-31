// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Files.App.Server
{
	/// <summary>
	/// Provides a helper for Win32 context menus.
	/// </summary>
	internal sealed partial class ContextMenu : Win32ContextMenu, IDisposable
	{
		// Packaged app and cloud provider commands that take longer are left out of the menu, including its classic items
		internal static readonly TimeSpan ModernItemsTimeout = TimeSpan.FromSeconds(3);

		// Apps still loading past the timeout and their class IDs, which later menus leave out until they're done
		private static readonly ConcurrentDictionary<string, Guid[]> stalledGroups = new(StringComparer.Ordinal);

		private readonly ContextMenuWorkerPool.Worker worker;
		private readonly Task<ClassicContextMenuBackend?> classicMenu;
		private readonly List<ModernMenu> modernMenus;
		private readonly HashSet<string> packagedVerbs;
		private bool disposedValue;

		private ContextMenu(ContextMenuWorkerPool.Worker worker, Task<ClassicContextMenuBackend?> classicMenu, List<ModernMenu>? modernMenus = null, HashSet<string>? packagedVerbs = null)
		{
			this.worker = worker;
			this.classicMenu = classicMenu;
			this.modernMenus = modernMenus ?? [];
			this.packagedVerbs = packagedVerbs ?? [];
		}

		public static async Task<bool> HasVerbAsync(string verb, string path, uint flags = PInvoke.CMF_OPTIMIZEFORINVOKE)
		{
			if (string.IsNullOrEmpty(verb) || string.IsNullOrEmpty(path))
				return false;

			var worker = ContextMenuWorkerPool.Rent();
			try
			{
				return await worker.Thread.PostMethod(() => OpenShellItems([path], ShellPath.Open, shellItems =>
				{
					try
					{
						return ClassicContextMenuBackend.HasVerb(ShellItemArray.Create(shellItems), verb, flags);
					}
					catch (COMException)
					{
						return false;
					}
				}));
			}
			finally
			{
				ContextMenuWorkerPool.Return(worker);
			}
		}

		public static async Task<bool> InvokeVerb(string verb, params string?[] filePaths)
		{
			using var contextMenu = await GetContextMenuForFiles(filePaths, PInvoke.CMF_DEFAULTONLY);
			return contextMenu is not null && await contextMenu.InvokeVerb(verb);
		}

		public async Task<bool> InvokeVerb(string? verb)
		{
			if (string.IsNullOrEmpty(verb))
				return false;

			var items = Items ?? throw new InvalidOperationException("The shell context menu has not been initialized.");
			var item = items.FirstOrDefault(x => x.CommandString == verb);
			if (item is not null && item.ID >= 0)
				return await InvokeItem(item.ID);

			var classic = await classicMenu;
			return classic is not null && await InvokeAsync(worker, () => classic.InvokeVerb(verb));
		}

		public async Task<bool> InvokeItem(int itemId, string? workingDirectory = null)
		{
			if (itemId < 0)
				return false;

			if (modernMenus.FirstOrDefault(modern => modern.Menu.HasItem(itemId)) is { } owner)
				return await InvokeAsync(owner.Worker, () => owner.Menu.InvokeItem(itemId));

			var classic = await classicMenu;
			return classic is not null && await InvokeAsync(worker, () => classic.InvokeItem(itemId, workingDirectory));
		}

		private async Task<bool> InvokeAsync(ContextMenuWorkerPool.Worker owner, Func<HRESULT> invoke)
		{
			try
			{
				HRESULT result = await owner.Thread.PostMethod(() =>
				{
					ObjectDisposedException.ThrowIf(disposedValue, this);
					return invoke();
				});
				return result.Succeeded;
			}
			catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
			{
				Debug.WriteLine(ex);
				return false;
			}
		}

		public static async Task<ContextMenu?> GetContextMenuForFiles(string?[] filePathList, uint flags, Func<string?, bool>? itemFilter = null, ContextMenuQueryOptions options = ContextMenuQueryOptions.None)
		{
			string[] paths = [.. filePathList.WhereNotNull().Where(path => !string.IsNullOrEmpty(path))];
			if (paths.Length is 0)
				return null;

			var worker = ContextMenuWorkerPool.Rent();
			var hasModernItems = options.HasFlag(ContextMenuQueryOptions.ModernItems);
			var isBackground = options.HasFlag(ContextMenuQueryOptions.Background);
			if (!hasModernItems)
				return await CreateClassicOnlyAsync(worker, worker.Thread.PostMethod(() => OpenShellItems(paths, ShellPath.Open, shellItems => CreateClassicMenu(shellItems, flags, itemFilter, hasModernItems, isBackground))));

			var registrationsTimeout = Task.Delay(ModernItemsTimeout);

			// Parse once and open the items from their ID lists on each worker
			var parse = worker.Thread.PostMethod(() =>
			{
				var parents = new Dictionary<string, ShellItem?>(StringComparer.Ordinal);
				try
				{
					return OpenShellItems(paths,
						path => ShellPath.GetStringAsPIDL(path, out var pidl) ? new ShellItem(pidl!) : paths.Length > 1 ? OpenFromParent(parents, path) : new ShellItem(path),
						shellItems => shellItems.Select(item => item.PIDL).ToArray());
				}
				finally
				{
					foreach (var parent in parents.Values)
						parent?.Dispose();
				}
			});
			var classicMenu = worker.Thread.PostMethod(() => parse.Result is { } parsed ? OpenShellItems(parsed, ShellItem.Open, shellItems => CreateClassicMenu(shellItems, flags, itemFilter, hasModernItems, isBackground)) : null);
			if (await Task.WhenAny(parse, registrationsTimeout) != parse)
				return new(worker, classicMenu) { Items = [] };

			if (await parse is not { } pidls)
			{
				await classicMenu;
				ContextMenuWorkerPool.Return(worker);
				return null;
			}

			var (modernMenus, packagedVerbs) = await LoadModernMenusAsync(pidls, isBackground, registrationsTimeout);
			return new(worker, classicMenu, modernMenus, packagedVerbs) { Items = [.. modernMenus.SelectMany(modern => modern.Menu.Items)] };
		}

		private static async Task<(List<ModernMenu> Menus, HashSet<string> PackagedVerbs)> LoadModernMenusAsync(ShellPidl[] pidls, bool isBackground, Task registrationsTimeout)
		{
			var registrations = LoadRegistrationsAsync(pidls, isBackground);
			if (await Task.WhenAny(registrations, registrationsTimeout) != registrations)
				return ([], []);

			var loads = new List<(ContextMenuWorkerPool.Worker Worker, Task<ModernContextMenuBackend?> Menu, IGrouping<string, ExplorerCommandRegistration> Group)>();
			foreach (var (groupIndex, group) in (registrations.Result?.Groups ?? []).Index())
			{
				if (stalledGroups.ContainsKey(group.Key))
					continue;

				var groupWorker = ContextMenuWorkerPool.Rent();
				var load = groupWorker.Thread.PostMethod(() => OpenShellItems(pidls, ShellItem.Open, shellItems => new ModernContextMenuBackend(ShellItemArray.Create(shellItems), shellItems, isBackground, group, groupIndex)));
				_ = MarkStalledAsync(group, load);
				loads.Add((groupWorker, load, group));
			}

			await Task.WhenAny(Task.WhenAll(loads.Select(load => load.Menu)), Task.Delay(ModernItemsTimeout));
			var menus = new List<ModernMenu>();
			foreach (var (groupWorker, menu, group) in loads)
			{
				if (menu.IsCompletedSuccessfully && menu.Result is { Items.Count: > 0 } loaded)
				{
					menus.Add(new(groupWorker, loaded, group));
				}
				else
				{
					_ = ReleaseAsync(groupWorker, () => menu.Result?.Dispose());
				}
			}

			return (menus, registrations.Result?.ClassicVerbs ?? []);
		}

		private static async Task<PackagedCommandRegistrations?> LoadRegistrationsAsync(ShellPidl[] pidls, bool isBackground)
		{
			var worker = ContextMenuWorkerPool.Rent();
			Task<PackagedCommandRegistrations?>? registrations;
			try
			{
				registrations = await worker.Thread.PostMethod(() => OpenShellItems(pidls, ShellItem.Open, shellItems =>
					SafetyExtensions.IgnoreExceptions(() => PackagedCommandRegistrations.GetAsync(shellItems, isBackground), Program.Logger)));
			}
			finally
			{
				ContextMenuWorkerPool.Return(worker);
			}

			return registrations is null ? null : await registrations;
		}

		private static async Task MarkStalledAsync(IGrouping<string, ExplorerCommandRegistration> group, Task task)
		{
			if (await Task.WhenAny(task, Task.Delay(ModernItemsTimeout)) == task)
				return;

			Guid[] classIds = [.. group.Select(registration => registration.ClassId)];
			stalledGroups.TryAdd(group.Key, classIds);
			await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
			stalledGroups.TryRemove(KeyValuePair.Create(group.Key, classIds));
		}

		private static bool IsStalledCommand(Guid classId) => stalledGroups.Any(stalled => stalled.Value.Contains(classId));

		public static async Task<ContextMenu?> GetContextMenuForFiles(ShellItem[] shellItems, uint flags, Func<string?, bool>? itemFilter = null)
		{
			if (shellItems.Length is 0)
				return null;

			var worker = ContextMenuWorkerPool.Rent();
			return await CreateClassicOnlyAsync(worker, worker.Thread.PostMethod(() => CreateClassicMenu(shellItems, flags, itemFilter)));
		}

		private static async Task<ContextMenu?> CreateClassicOnlyAsync(ContextMenuWorkerPool.Worker worker, Task<ClassicContextMenuBackend?> classicMenu)
		{
			if (await classicMenu is { } classic)
				return new(worker, classicMenu) { Items = classic.Items };

			ContextMenuWorkerPool.Return(worker);
			return null;
		}

		// Opens network items from their parent folder, parsing each parent once
		private static ShellItem OpenFromParent(Dictionary<string, ShellItem?> parents, string path)
		{
			if (!ShellImage.CanBindRelative(path) || Path.GetDirectoryName(path) is not { } parentPath)
				return new ShellItem(path);

			if (!parents.TryGetValue(parentPath, out var parent))
				parents[parentPath] = parent = path.StartsWith(@"\\", StringComparison.Ordinal) || SafetyExtensions.IgnoreExceptions(() => new DriveInfo(path).DriveType is System.IO.DriveType.Network) ? SafetyExtensions.IgnoreExceptions(() => new ShellItem(parentPath)) : null;

			return parent is not null && SafetyExtensions.IgnoreExceptions(() => new ShellItem(parent, Path.GetFileName(path))) is { } item ? item : new ShellItem(path);
		}

		private static T? OpenShellItems<TSource, T>(TSource[] sources, Func<TSource, ShellItem> open, Func<ShellItem[], T?> create)
		{
			var shellItems = new List<ShellItem>();
			try
			{
				foreach (var source in sources)
					shellItems.Add(open(source));
				return create([.. shellItems]);
			}
			catch
			{
				return default;
			}
			finally
			{
				foreach (ShellItem item in shellItems)
					item.Dispose();
			}
		}

		private static ClassicContextMenuBackend? CreateClassicMenu(ShellItem[] shellItems, uint flags, Func<string?, bool>? itemFilter, bool hasModernItems = false, bool isBackground = false)
		{
			using var activationFilter = hasModernItems ? new ComActivationFilter(IsStalledCommand) : null;
			try
			{
				return new(ShellItemArray.Create(shellItems), flags, itemFilter, isBackground ? shellItems[0] : null);
			}
			catch (COMException)
			{
				return null;
			}
		}

		public static async Task WarmUpQueryContextMenuAsync()
		{
			// The first lookup of packaged app commands in a process is slow, and their servers stay loaded once started
			var packagedCommands = SafetyExtensions.IgnoreExceptions(async () => await ExplorerCommandActivator.PrepareAsync(
				(await FileExplorerAppExtensions.GetCommandsAsync(["Directory", @"Directory\Background", "*"])).Select(registration => registration.ClassId)), Program.Logger);
			using var contextMenu = await GetContextMenuForFiles([Path.GetPathRoot(Environment.SystemDirectory)!], PInvoke.CMF_NORMAL);
			await packagedCommands;
		}

		// Icons and subcommands of the packaged app and cloud provider commands
		public Task LoadModernDetailsAsync()
		{
			foreach (var modern in modernMenus)
			{
				modern.Details = SafetyExtensions.IgnoreExceptions(() =>
					modern.Menu.LoadDetailsAsync(modern.Worker.Thread, modern.DetailsCancellation.Token), Program.Logger);

				_ = MarkStalledAsync(modern.Group, modern.Details);
			}

			return Task.WhenAll(modernMenus.Select(modern => modern.Details));
		}

		public async Task<List<Win32ContextMenuItem>> LoadClassicItemsAsync()
		{
			var classic = await classicMenu;
			ObjectDisposedException.ThrowIf(disposedValue, this);
			if (classic is null)
				return [];

			return [.. classic.Items.Where(item => !IsPackagedCommand(item))];
		}

		// TODO: This can filter unrelated commands that have the same title but different verbs,
		// for now this is intentional but we should figure out a better way to do deduplication.
		private bool IsPackagedCommand(Win32ContextMenuItem item)
			=> (item.CommandString is { } verb && packagedVerbs.Contains(verb)) || modernMenus.Any(modern => modern.Menu.HasTitle(item.Label));

		public async Task<bool> LoadSubMenu(List<Win32ContextMenuItem> subItems)
		{
			// The details of the app fill in its submenus
			if (modernMenus.FirstOrDefault(modern => modern.Menu.HasSubmenu(subItems)) is { } owner)
			{
				await owner.Details;
				return true;
			}

			// Load classic submenus on demand.
			if (!classicMenu.IsCompletedSuccessfully || await classicMenu is not { } classic || !classic.HasSubmenu(subItems))
				return false;

			try
			{
				return await worker.Thread.PostMethod(() => !disposedValue && classic.LoadSubMenu(subItems));
			}
			catch
			{
				return false;
			}
		}

		private void Dispose(bool disposing)
		{
			if (disposedValue)
				return;

			// Packaged app and cloud provider items are released by their backend, on its worker
			if (disposing && modernMenus.Count == 0 && Items is not null)
			{
				foreach (Win32ContextMenuItem item in Items)
					(item as IDisposable)?.Dispose();
			}

			// Release the shell objects on the workers' own STA threads once pending work completes.
			disposedValue = true;
			_ = ReleaseAsync(worker, () =>
			{
				if (classicMenu.IsCompletedSuccessfully)
					classicMenu.Result?.Dispose();
			});

			foreach (var modern in modernMenus)
			{
				modern.DetailsCancellation.Cancel();
				_ = ReleaseModernMenuAsync(modern);
			}
		}

		private static async Task ReleaseModernMenuAsync(ModernMenu modern)
		{
			await modern.Details;
			await ReleaseAsync(modern.Worker, modern.Menu.Dispose);
			modern.DetailsCancellation.Dispose();
		}

		private static async Task ReleaseAsync(ContextMenuWorkerPool.Worker owner, Action release)
		{
			await SafetyExtensions.IgnoreExceptions(() => owner.Thread.PostMethod(release), Program.Logger);
			ContextMenuWorkerPool.Return(owner);
		}

		public void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		~ContextMenu()
		{
			Dispose(false);
		}

		private sealed class ModernMenu(ContextMenuWorkerPool.Worker worker, ModernContextMenuBackend menu, IGrouping<string, ExplorerCommandRegistration> group)
		{
			public ContextMenuWorkerPool.Worker Worker { get; } = worker;

			public ModernContextMenuBackend Menu { get; } = menu;

			public IGrouping<string, ExplorerCommandRegistration> Group { get; } = group;

			// Its icons and subcommands
			public Task Details { get; set; } = Task.CompletedTask;

			public CancellationTokenSource DetailsCancellation { get; } = new();
		}
	}
}
