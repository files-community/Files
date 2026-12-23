// TEMPORARY BENCH HOOK - never commit
#nullable disable
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Files.App
{
	internal static class BenchHook
	{
		public const string Dir = @"C:\bench-arke\hook";

		private static bool started, busy;
		private static DispatcherQueueTimer timer, stallTimer;
		private static readonly StringBuilder log = new();
		private static readonly Stopwatch clock = Stopwatch.StartNew();
		private static long stallLast, stallMax, stallOver100;

		[System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr h, out long c, out long e, out long k, out long u);
		[System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
		private static long UiCpu() { GetThreadTimes(GetCurrentThread(), out _, out _, out var k, out var u); return (k + u) / 10000; }

		private static bool coldDone;
		private static long coldFirst = -1;
		private static string coldDir, coldTarget;

		private static void Log(string s)
		{
			lock (log)
				log.AppendLine(s);
		}

		private static long NowTicks => DateTime.UtcNow.Ticks;

		public static void Start()
		{
			if (started)
				return;
			started = true;
			Directory.CreateDirectory(Dir);
			var q = MainWindow.Instance.DispatcherQueue;
			var coldFile = Path.Combine(Dir, "cold.txt");
			File.WriteAllText(Path.Combine(Dir, "hookstart.txt"), $"{NowTicks}");
			var targetFile = Path.Combine(Dir, "coldtarget.txt");
			coldTarget = File.Exists(targetFile) ? File.ReadAllText(targetFile).Trim() : null;
			if (coldTarget is null)
				coldDone = true;
			CompositionTarget.Rendering += ColdWatch;

			timer = q.CreateTimer();
			timer.Interval = TimeSpan.FromMilliseconds(100);
			timer.Tick += async (s, e) =>
			{
				if (busy)
					return;
				var cmdFile = Path.Combine(Dir, "cmd.txt");
				if (!File.Exists(cmdFile))
					return;
				busy = true;
				try
				{
					var lines = File.ReadAllLines(cmdFile);
					File.Delete(cmdFile);
					foreach (var line in lines)
					{
						if (string.IsNullOrWhiteSpace(line))
							continue;
						try { await RunAsync(line.Split('\t')); }
						catch (Exception ex) { Log("ERR " + ex.GetType().Name + ": " + ex.Message); }
					}
				}
				catch (Exception ex) { Log("ERR " + ex); }
				string text;
				lock (log) { text = log.ToString(); log.Clear(); }
				try
				{
					File.WriteAllText(Path.Combine(Dir, "out.tmp"), text);
					File.Move(Path.Combine(Dir, "out.tmp"), Path.Combine(Dir, "out.txt"), true);
				}
				catch { }
				busy = false;
			};
			timer.Start();
		}

		private static IShellPage Page => Ioc.Default.GetRequiredService<IContentPageContext>().ShellPage;

		private static void ColdWatch(object sender, object e)
		{
			if (coldDone)
				return;
			try
			{
				var vm = Page?.ShellViewModel;
				if (vm is null || !string.Equals(vm.WorkingDirectory?.TrimEnd('\\'), coldTarget.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
					return;
				if (coldFirst < 0 && vm.FilesAndFolders.Count > 0)
				{
					coldFirst = NowTicks;
					BenchProbe.StartMark("firstrows");
					coldDir = vm.WorkingDirectory;
				}
				if (!vm.IsLoadingItems && (vm.FilesAndFolders.Count > 0 || vm.WorkingDirectory.EndsWith("empty", StringComparison.OrdinalIgnoreCase)))
				{
					coldDone = true;
					var full = NowTicks;
					var count = vm.FilesAndFolders.Count;
					coldDir ??= vm.WorkingDirectory;
					_ = Task.Run(async () =>
					{
						await Task.Delay(1000);
						var p = Process.GetCurrentProcess();
						p.Refresh();
						File.WriteAllText(Path.Combine(Dir, "cold.txt"), $"first={coldFirst}\nfull={full}\ncount={count}\ndir={coldDir}\npriv={p.PrivateMemorySize64}\nws={p.WorkingSet64}\nmarks={string.Join(",", BenchProbe.StartMarks)}\n");
					});
					CompositionTarget.Rendering -= ColdWatch;
				}
			}
			catch { }
		}

		private static void StallOn()
		{
			stallMax = 0; stallOver100 = 0; stallLast = clock.ElapsedMilliseconds;
			stallTimer?.Stop();
			stallTimer = MainWindow.Instance.DispatcherQueue.CreateTimer();
			stallTimer.Interval = TimeSpan.FromMilliseconds(5);
			stallTimer.Tick += (s, e) => { var n = clock.ElapsedMilliseconds; var g = n - stallLast; stallLast = n; if (g > stallMax) stallMax = g; if (g > 100) stallOver100++; };
			stallTimer.Start();
		}

		private static string StallOff()
		{
			stallTimer?.Stop();
			stallTimer = null;
			var n = clock.ElapsedMilliseconds - stallLast;
			if (n > stallMax) stallMax = n;
			return $"stallmax={stallMax} stalls100={stallOver100}";
		}

		private static string Mem()
		{
			var p = Process.GetCurrentProcess();
			p.Refresh();
			return $"priv={p.PrivateMemorySize64} ws={p.WorkingSet64}";
		}

		private static async Task NavAsync(string path, int expected, bool timed, int thumbCount = 0)
		{
			var vm = Page.ShellViewModel;
			if (string.Equals(vm.WorkingDirectory?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
			{
				Log($"NAV {path} already-here count={vm.FilesAndFolders.Count}");
				return;
			}
			long first = -1, full = -1, wf = 0, w1 = 0, cpuF = 0, cpu1 = 0;
			var sw = new Stopwatch();
			var done = new TaskCompletionSource();
			bool completed = false;
			ShellViewModel.ItemLoadStatusChangedEventHandler onStatus = (s, e) => { if (e.Status == ItemLoadStatusChangedEventArgs.ItemLoadStatus.Complete && string.Equals(e.Path?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) completed = true; };
			vm.ItemLoadStatusChanged += onStatus;
			var watched = vm;
			EventHandler<object> h = (s, e) =>
			{
				try
				{
					var v = Page.ShellViewModel;
					var here = string.Equals(v.WorkingDirectory?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
					if (!here)
						return;
					if (!ReferenceEquals(v, watched))
					{
						watched.ItemLoadStatusChanged -= onStatus;
						watched = v;
						v.ItemLoadStatusChanged += onStatus;
					}
					if (first < 0 && v.FilesAndFolders.Count > 0)
					{
						first = sw.ElapsedMilliseconds;
						wf = NowTicks; cpuF = BenchProbe.ThreadCpu();
						BenchProbe.Mark("firstframe");
					}
					if ((completed || (expected > 0 && !v.IsLoadingItems)) && (expected < 0 ? completed && !v.IsLoadingItems : v.FilesAndFolders.Count == expected) && w1 == 0)
					{
						w1 = NowTicks; cpu1 = BenchProbe.ThreadCpu();
						full = sw.ElapsedMilliseconds;
						done.TrySetResult();
					}
				}
				catch { }
			};
			if (timed)
				StallOn();
			var w0 = NowTicks; var cpu0 = BenchProbe.ThreadCpu();
			sw.Start();
			EventHandler<object> handler = (s, e) => h(s, e);
			CompositionTarget.Rendering += handler;
			Marks0();
			(Ioc.Default.GetRequiredService<IMultiPanesContext>().ActivePane ?? Page).NavigateToPath(path);
			await Task.WhenAny(done.Task, Task.Delay(120000));
			CompositionTarget.Rendering -= handler;
			watched.ItemLoadStatusChanged -= onStatus;
			var stall = timed ? StallOff() : "";
			if (!timed)
			{
				Log($"NAV {path} full={full} count={Page.ShellViewModel.FilesAndFolders.Count}");
				return;
			}
			long thumbs = -1;
			if (thumbCount > 0 && full >= 0)
			{
				while (sw.ElapsedMilliseconds < full + 60000)
				{
					var items = Page.ShellViewModel.FilesAndFolders.Take(thumbCount).ToList();
					if (items.Count > 0 && items.All(x => x.FileImage is not null))
					{
						thumbs = sw.ElapsedMilliseconds;
						break;
					}
					await Task.Delay(10);
				}
			}
			else
				await Task.Delay(1000);
			var mode = Page.InstanceViewModel.FolderSettings.LayoutMode;
			Log($"NAV {path} {BenchProbe.MarksReport()} first={first} full={full} thumbs={thumbs} layout={mode} count={Page.ShellViewModel.FilesAndFolders.Count} {stall} {Mem()} tid={BenchProbe.GetCurrentThreadId()} w0={w0} wf={wf} w1={w1} cpuf={(cpuF - cpu0) / 10000.0:0.0} cpu={(cpu1 - cpu0) / 10000.0:0.0} {Vis()}");
		}

		private static Files.App.Views.Layouts.ColumnsLayoutPage BenchCols()
		{
			var d = (Microsoft.UI.Xaml.DependencyObject)Page;
			return CommunityToolkit.WinUI.DependencyObjectExtensions.FindAscendant<Files.App.Views.Layouts.ColumnsLayoutPage>(d) ?? CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant<Files.App.Views.Layouts.ColumnsLayoutPage>(d) ?? CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant<Files.App.Views.Layouts.ColumnsLayoutPage>(MainWindow.Instance.Content);
		}

		private static string Vis()
		{
			try
			{
				var lv = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant<Microsoft.UI.Xaml.Controls.ListViewBase>((Microsoft.UI.Xaml.DependencyObject)Page.SlimContentPage);
				var panel = lv?.ItemsPanelRoot;
				int fv = -1, lvx = -1;
				if (panel is Microsoft.UI.Xaml.Controls.ItemsWrapGrid wg) { fv = wg.FirstVisibleIndex; lvx = wg.LastVisibleIndex; }
				else if (panel is Microsoft.UI.Xaml.Controls.ItemsStackPanel sp) { fv = sp.FirstVisibleIndex; lvx = sp.LastVisibleIndex; }
				var realized = panel?.Children.Count ?? -1;
				var sz = MainWindow.Instance.AppWindow.Size;
				return $"vis={fv}-{lvx} realized={realized} panel={panel?.ActualWidth:0}x{panel?.ActualHeight:0} lv={lv?.ActualWidth:0}x{lv?.ActualHeight:0} win={sz.Width}x{sz.Height}";
			}
			catch (Exception ex) { return "vis=err:" + ex.GetType().Name; }
		}

		private static void Marks0() { BenchProbe.GcStart(); BenchProbe.Marks.Clear(); BenchProbe.NavT0 = BenchProbe.Now; }

		private static IStorageItemWithPath Item(string p)
			=> StorageHelpers.FromPathAndType(p, Directory.Exists(p) ? FilesystemItemType.Directory : FilesystemItemType.File);

		private static async Task RunAsync(string[] a)
		{
			var fh = Page.FilesystemHelpers;
			if (a[0] is "recycle" or "delete" or "copy" or "move" or "unzip" or "rename")
				foreach (var p in a.Skip(1))
					if (!Path.GetFullPath(p).StartsWith(@"C:\bench-arke\", StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("path outside C:\\bench-arke: " + p);
			switch (a[0])
			{
				case "nav":
					await NavAsync(a[1], int.Parse(a[2]), a.Length > 3 && a[3] == "t", a.Length > 4 ? int.Parse(a[4]) : 0);
					break;
				case "showext":
					{
						var fs = Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService;
						fs.ShowFileExtensions = bool.Parse(a[1]);
						var first = Page.ShellViewModel.FilesAndFolders.FirstOrDefault(x => x.PrimaryItemAttribute == Windows.Storage.StorageItemTypes.File);
						Log($"SHOWEXT set={a[1]} read={fs.ShowFileExtensions} firstName={first?.Name}");
					}
					break;
				case "sizeunit":
					{
						var fs = Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService;
						fs.SizeUnitFormat = Enum.Parse<SizeUnitTypes>(a[1]);
						Log($"SIZEUNIT set={a[1]} read={fs.SizeUnitFormat} sample={1536L.ToSizeString()}");
					}
					break;
				case "kinds":
					{
						var items = Page.ShellViewModel.FilesAndFolders.ToList();
						var kinds = string.Join(" ", items.GroupBy(x => x.GetType().Name).Select(g => $"{g.Key}={g.Count()}"));
						var withIcon = items.Count(x => x.FileImage is not null);
						Log($"KINDS n={items.Count} {kinds} archives={items.Count(x => x.IsArchive)} folders={items.Count(x => x.PrimaryItemAttribute == Windows.Storage.StorageItemTypes.Folder)} icons={withIcon} first={string.Join("|", items.Take(3).Select(x => x.Name + ":" + x.ItemType + ":" + x.FileSize))} last={items.LastOrDefault()?.Name}");
					}
					break;
				case "dump":
					{
						var items = Page.ShellViewModel.FilesAndFolders.ToList();
						foreach (var x in items.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
							Log($"ITEM {x.Name}|{x.GetType().Name}|{x.ItemType}|archive={x.IsArchive}|folder={x.PrimaryItemAttribute == Windows.Storage.StorageItemTypes.Folder}|icon={x.FileImage is not null}|size={x.FileSize}|frn={x.FileFRN is not null}|init={x.ItemPropertiesInitialized}|sync={x.SyncStatusUI?.SyncStatus}|ctx={x.ContextualProperty}|elev={x.IsElevationRequired}|dims={x.ImageDimensions}|dur={x.MediaDuration}|ver={x.FileVersion}|tags={string.Join(",", x.FileTags ?? [])}|frid={x.FolderRelativeId is not null}|name={x.ItemNameRaw}|type={x.ItemType}|ovl={x.IconOverlay is not null}|drive={x.ShowDriveStorageDetails}|git={(x as IGitItem)?.UnmergedGitStatusName}/{(x as IGitItem)?.GitLastCommitMessage}/{(x as IGitItem)?.GitLastCommitAuthor}");
						Log($"DUMP n={items.Count}");
					}
					break;
				case "layout":
					{
						var ls = Ioc.Default.GetRequiredService<ILayoutSettingsService>();
						ls.DefaultLayoutMode = Enum.Parse<FolderLayoutModes>(a[1]);
						ls.GridViewSize = GridViewSizeKind.Medium;
						Log($"LAYOUT default={ls.DefaultLayoutMode} grid={ls.GridViewSize} details={ls.DetailsViewSize} list={ls.ListViewSize} cards={ls.CardsViewSize} thumbs={Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService.ShowThumbnails}");
					}
					break;
				case "probe":
					Log(BenchProbe.Report() + " " + BenchToggles.Report());
					break;
				case "mem":
					Log("MEM " + Mem());
					break;
				case "recycle":
				case "delete":
					{
						var t0 = NowTicks; var sw = Stopwatch.StartNew();
						var r = await fh.DeleteItemsAsync([Item(a[1])], DeleteConfirmationPolicies.Never, a[0] == "delete", true);
						Log($"OP {a[0]} t0={t0} ms={sw.ElapsedMilliseconds} result={r} {BenchProbe.OpProbe()}");
					}
					break;
				case "copy":
					{
						var t0 = NowTicks; var sw = Stopwatch.StartNew();
						var r = await fh.CopyItemsAsync([Item(a[1])], [Path.Combine(a[2], Path.GetFileName(a[1]))], false, true);
						Log($"OP copy t0={t0} ms={sw.ElapsedMilliseconds} result={r}");
					}
					break;
				case "move":
					{
						var src = Directory.EnumerateFileSystemEntries(a[1]).ToList();
						var t0 = NowTicks; var sw = Stopwatch.StartNew();
						var r = await fh.MoveItemsAsync(src.Select(Item).ToList(), src.Select(x => Path.Combine(a[2], Path.GetFileName(x))).ToList(), false, true);
						Log($"OP move n={src.Count} t0={t0} ms={sw.ElapsedMilliseconds} result={r}");
					}
					break;
				case "unzip":
					{
						var svc = Ioc.Default.GetRequiredService<IStorageArchiveService>();
						var t0 = NowTicks; var sw = Stopwatch.StartNew();
						var r = await svc.DecompressAsync(a[1], a[2], string.Empty, null);
						Log($"OP unzip t0={t0} ms={sw.ElapsedMilliseconds} result={r}");
					}
					break;
				case "wait":
					await Task.Delay(int.Parse(a[1]));
					break;
				case "rename":
					// rename <fullOldPath> <fullNewPath>, both under C:\bench-arke
					if (Directory.Exists(a[1])) Directory.Move(a[1], a[2]); else File.Move(a[1], a[2]);
					Log($"RENAME {a[1]} -> {a[2]}");
					break;
				case "hidden":
					Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService.ShowHiddenItems = bool.Parse(a[1]);
					Log($"HIDDEN {a[1]}");
					break;
				case "group":
					Ioc.Default.GetRequiredService<IDisplayPageContext>().GroupOption = Enum.Parse<GroupOption>(a[1]);
					Log($"GROUP {a[1]}");
					break;
				case "search":
					Page.SubmitSearch(a[1]);
					Log($"SEARCH {a[1]}");
					break;
				case "selname":
					{
						var it = Page.ShellViewModel.FilesAndFolders.FirstOrDefault(x => x.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase));
						if (it is not null) Page.SlimContentPage?.ItemManipulationModel.SetSelectedItem(it);
						Log($"SELNAME {a[1]} found={it is not null}");
					}
					break;
				case "refreshsel":
					Page.SlimContentPage?.ItemManipulationModel.RefreshItemThumbnail();
					Log("REFRESHSEL");
					break;
				case "refreshsels":
					Page.SlimContentPage?.ItemManipulationModel.RefreshItemsThumbnail();
					Log("REFRESHSELS");
					break;
				case "dualtab":
					await NavigationHelpers.AddNewTabByParamAsync(typeof(ShellPanesPage), new PaneNavigationArguments() { LeftPaneNavPathParam = a[1], RightPaneNavPathParam = a[2] });
					Log("DUALTAB");
					break;
				case "newtab":
					await NavigationHelpers.AddNewTabByPathAsync(typeof(ShellPanesPage), a[1], true);
					Log("NEWTAB");
					break;
				case "tabsdump":
					foreach (var t in MainPageViewModel.AppInstances)
						Log($"TABS desc={t.Description}|header={t.Header}|tip={t.ToolTipText}|icon={t.IconSource?.GetType().Name}");
					Log($"WINTITLE {MainWindow.Instance.AppWindow.Title}");
					break;
				case "navdump":
					{
						foreach (var pc in Page.ToolbarViewModel.PathComponents)
							Log($"CRUMB {pc.Path}|title={pc.Title}|tip={pc.ChevronToolTip}");
						var tab = Ioc.Default.GetRequiredService<IMultitaskingContext>().SelectedTabItem;
						Log($"TAB desc={tab?.Description}|win={MainWindow.Instance.AppWindow.Title}|header={tab?.Header}|tip={tab?.ToolTipText}|icon={tab?.IconSource?.GetType().Name}|cur={Page.ShellViewModel.CurrentFolder?.ItemNameRaw}|cursync={Page.ShellViewModel.CurrentFolder?.SyncStatusUI?.SyncStatus}");
					}
					break;
				case "groupdump":
					{
						var groups = Page.ShellViewModel.FilesAndFolders.GroupedCollection?.ToList() ?? [];
						foreach (var g in groups)
							Log($"GROUPHDR {g.Model.Key}|text={g.Model.Text}|img={g.Model.ImageSource is not null}|count={g.Count}");
						Log($"GROUPS n={groups.Count}");
					}
					break;
				case "act":
					{
						// act <back|forward|up|selectall|clearsel|selectfirst|selectnext> <settleMs>
						var settle = a.Length > 2 ? int.Parse(a[2]) : 1500;
						StallOn();
						var w0 = NowTicks; var cpu0 = BenchProbe.ThreadCpu();
						var im = Page.SlimContentPage?.ItemManipulationModel;
						var items = Page.ShellViewModel.FilesAndFolders;
						switch (a[1])
						{
							case "back": Page.Back_Click(); break;
							case "forward": Page.Forward_Click(); break;
							case "up": Page.Up_Click(); break;
							case "selectall": im?.SelectAllItems(); break;
							case "clearsel": im?.ClearSelection(); break;
							case "selectfirst": if (items.Count > 0) im?.SetSelectedItem(items[0]); break;
							case "selectnext": if (items.Count > 1) im?.SetSelectedItem(items[1]); break;
						}
						var cpuSync = BenchProbe.ThreadCpu();
						await Task.Delay(settle);
						var cpu1 = BenchProbe.ThreadCpu();
						var st = StallOff();
						Log($"ACT {a[1]} dir={Page.ShellViewModel.WorkingDirectory} count={Page.ShellViewModel.FilesAndFolders.Count} sel={Page.SlimContentPage?.SelectedItems?.Count} {st} tid={BenchProbe.GetCurrentThreadId()} w0={w0} w1={w0 + settle * 10000L} cpusync={(cpuSync - cpu0) / 10000.0:0.0} cpu={(cpu1 - cpu0) / 10000.0:0.0}");
					}
					break;
				case "go":
					Page.NavigateToPath(a[1]);
					break;
				case "gotime":
					{
						// gotime <path> <count> <timeoutMs>: far jump, time until the last column has <count> items and nothing is loading
						var tab = BenchCols()?.ParentShellPageInstance ?? Page;
						var want = int.Parse(a[2]);
						var cpu0 = UiCpu(); var p0 = Process.GetCurrentProcess().TotalProcessorTime; var t0 = clock.ElapsedMilliseconds; long tcol = -1;
						tab.NavigateToPath(a[1]);
						while (clock.ElapsedMilliseconds - t0 < int.Parse(a[3]))
						{
							await Task.Delay(5);
							var col = BenchCols()?.ActiveColumnShellPage?.ShellViewModel;
							if (tcol < 0 && col is not null && string.Equals(col.WorkingDirectory, a[1], StringComparison.OrdinalIgnoreCase) && !col.IsLoadingItems && col.FilesAndFolders.Count >= want)
								tcol = clock.ElapsedMilliseconds - t0;
							if (tcol >= 0 && tab.ShellViewModel?.IsLoadingItems != true)
								break;
						}
						Process.GetCurrentProcess().Refresh();
						Log($"GOTIME col={tcol} all={clock.ElapsedMilliseconds - t0} uicpu={UiCpu() - cpu0} proccpu={(long)(Process.GetCurrentProcess().TotalProcessorTime - p0).TotalMilliseconds}");
					}
					break;
				case "where":
					{
						var cw = BenchCols();
						Log($"WHERE cols={cw is not null} parent={Page.ShellViewModel.WorkingDirectory} pcount={Page.ShellViewModel.FilesAndFolders.Count} layout={Page.SlimContentPage?.GetType().Name} active={cw?.ActiveColumnShellPage?.ShellViewModel?.WorkingDirectory} acount={cw?.ActiveColumnShellPage?.ShellViewModel?.FilesAndFolders.Count}");
					}
					break;
				case "state":
					{
						var cw = BenchCols();
						var tab = cw?.ParentShellPageInstance ?? Page;
						var col = cw?.ActiveColumnShellPage;
						var ctx = Ioc.Default.GetRequiredService<IContentPageContext>();
						var ti = Ioc.Default.GetRequiredService<IMultitaskingContext>().SelectedTabItem;
						var sp = tab.SlimContentPage is Files.App.Views.Layouts.ColumnsLayoutPage ? col?.SlimContentPage : tab.SlimContentPage; var sb = sp?.StatusBarViewModel;
						string T(IShellPage p) => p is null ? "-" : $"back={p.ToolbarViewModel.CanGoBack},fwd={p.ToolbarViewModel.CanGoForward},refresh={p.ToolbarViewModel.CanRefresh},up={p.ToolbarViewModel.CanNavigateToParent},path={p.ToolbarViewModel.PathControlDisplayText}";
						Log($"STATE layout={tab.SlimContentPage?.GetType().Name} tabwd={tab.ShellViewModel?.WorkingDirectory} tabcount={tab.ShellViewModel?.FilesAndFolders.Count} tabcur={tab.ShellViewModel?.CurrentFolder?.ItemPath} tabloading={tab.ShellViewModel?.IsLoadingItems} | TAB {T(tab)} | COL wd={col?.ShellViewModel?.WorkingDirectory} count={col?.ShellViewModel?.FilesAndFolders.Count} {T(col)} | CTX back={ctx.CanGoBack} fwd={ctx.CanGoForward} refresh={ctx.CanRefresh} up={ctx.CanNavigateToParent} folder={ctx.Folder?.ItemPath} sel={ctx.SelectedItems.Count} | BLADES {(cw is null ? "-" : string.Join(";", CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(cw).OfType<Files.App.Views.Shells.ColumnShellPage>().Select(c => System.IO.Path.GetFileName(c.ShellViewModel?.WorkingDirectory ?? "?") + ":" + c.ShellViewModel?.FilesAndFolders.Count)))} | SB items={sb?.DirectoryItemCount} sel={sp?.SelectedItemsPropertiesViewModel?.SelectedItemsCountString} | TABITEM header={ti?.Header} spin={BenchProbe.LastSpin} title={MainWindow.Instance.AppWindow.Title} panes={tab.PaneHolder?.IsMultiPaneActive}");
					}
					break;
				case "cmd":
					{
						var c = Ioc.Default.GetRequiredService<ICommandManager>()[a[1]];
						var exe = c.IsExecutable;
						if (exe)
							await c.ExecuteAsync();
						Log($"CMD {a[1]} code={c.Code} executable={exe}");
					}
					break;
				case "enumreset":
					lock (BenchProbe.EnumLog) BenchProbe.EnumLog.Clear();
					BenchProbe.NavT0 = BenchProbe.Now;
					break;
				case "enumdump":
					lock (BenchProbe.EnumLog) { foreach (var e in BenchProbe.EnumLog) Log("ENUM " + e); BenchProbe.EnumLog.Clear(); }
					break;
				case "colsel":
					{
						// colsel <name> <settleMs>: select a folder in the active column (opens the next column like a click)
						var cols = BenchCols();
						var shell = cols?.ActiveColumnShellPage ?? Page;
						var it = shell.ShellViewModel.FilesAndFolders.FirstOrDefault(x => x.Name == a[1]);
						if (it is not null) shell.SlimContentPage?.ItemManipulationModel.SetSelectedItem(it);
						await Task.Delay(a.Length > 2 ? int.Parse(a[2]) : 1500);
						var cols2 = BenchCols();
						Log($"COLSEL {a[1]} found={it is not null} active={cols2?.ActiveColumnShellPage?.ShellViewModel?.WorkingDirectory} parent={Page.ShellViewModel.WorkingDirectory} title={MainWindow.Instance.AppWindow.Title}");
					}
					break;
				case "key":
					{
						// key <vk hex>...: focuses the file list and posts the keys to the focused window
						var (lv, _) = CbContainers();
						var sel0 = lv.SelectedItems.Count;
						lv.Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
						await Task.Delay(200);
						var h = GetFocus();
						foreach (var k in a.Skip(1)) { var vk = (IntPtr)Convert.ToInt32(k, 16); PostMessageW(h, 0x100, vk, (IntPtr)1); PostMessageW(h, 0x101, vk, unchecked((IntPtr)(int)0xC0000001)); await Task.Delay(250); }
						await Task.Delay(400);
						var fe = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(MainWindow.Instance.Content.XamlRoot) as Microsoft.UI.Xaml.Controls.Primitives.SelectorItem;
						Log($"KEY {string.Join(",", a.Skip(1))} hwnd={h != IntPtr.Zero} sel0={sel0} sel={lv.SelectedItems.Count} focusIdx={(fe is null ? -1 : lv.IndexFromContainer(fe))} focusState={fe?.FocusState} focusCb={(fe is null ? "-" : (CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(fe, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox)?.IsChecked?.ToString() ?? "none")}");
					}
					break;
				case "cbdump":
					Log(CbDump(a.Length > 1 ? a[1] : ""));
					break;
				case "cbsetting":
					Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService.ShowCheckboxesWhenSelectingItems = bool.Parse(a[1]);
					Log($"CBSETTING {a[1]}");
					break;
				case "cbhover":
					{
						// cbhover <realizedIndex> <enter|exit>: runs the page's pointer handler for that row's checkbox
						var (lv, conts) = CbContainers();
						var c = conts.ElementAtOrDefault(int.Parse(a[1]));
						var cb = c is null ? null : CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
						var m = Page.SlimContentPage.GetType().GetMethod(a[2] == "enter" ? "SelectionCheckbox_PointerEntered" : "SelectionCheckbox_PointerExited", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
						if (cb is not null) m?.Invoke(Page.SlimContentPage, [cb, null]);
						Log($"CBHOVER {a[1]} {a[2]} cb={cb is not null} op={cb?.Opacity}");
					}
					break;
				case "cbtoggle":
					{
						// cbtoggle <realizedIndex>: UIA Toggle on the row checkbox, as a click does
						var (lv, conts) = CbContainers();
						var c = conts.ElementAtOrDefault(int.Parse(a[1]));
						var cb = c is null ? null : CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
						var peer = cb is null ? null : Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(cb) as Microsoft.UI.Xaml.Automation.Provider.IToggleProvider;
						peer?.Toggle();
						await Task.Delay(300);
						Log($"CBTOGGLE {a[1]} cb={cb is not null} checked={cb?.IsChecked} itemSel={c?.IsSelected} sel={lv?.SelectedItems.Count}");
					}
					break;
				case "selrange":
					{
						// selrange <from> <to>: adds a range of items to the selection, as Shift+arrows do
						var (lv, _) = CbContainers();
						var items = Page.ShellViewModel.FilesAndFolders.ToList();
						lv.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(int.Parse(a[1]), (uint)(int.Parse(a[2]) - int.Parse(a[1]) + 1)));
						await Task.Delay(300);
						Log($"SELRANGE {a[1]}-{a[2]} sel={lv.SelectedItems.Count}");
					}
					break;
				case "scrollto":
					{
						// scrollto <index> <settleMs>
						var (lv, _) = CbContainers();
						var items = Page.ShellViewModel.FilesAndFolders;
						var i = Math.Min(int.Parse(a[1]), items.Count - 1);
						lv.ScrollIntoView(items[i]);
						await Task.Delay(a.Length > 2 ? int.Parse(a[2]) : 1500);
						Log($"SCROLLTO {i} {Vis()}");
					}
					break;
				case "tagset":
					{
						// tagset <itemName> <on|off>: gives the item a test tag (created in the bench package if none), or clears its tags
						try
						{
							var ts = Ioc.Default.GetRequiredService<IFileTagsSettingsService>();
							if (!ts.FileTagList.Any()) ts.CreateNewTag("CbTest", "#FF0078D4");
							var it = Page.ShellViewModel.FilesAndFolders.FirstOrDefault(x => x.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase));
							var tag = ts.FileTagList.FirstOrDefault();
							if (it is not null && tag is not null) it.FileTags = a[2] == "on" ? [tag.Uid] : [];
							await Task.Delay(500);
							Log($"TAGSET tags={ts.FileTagList.Count} {a[1]} {a[2]} found={it is not null} tag={tag?.Name} ui={it?.FileTagsUI?.Count}");
						}
						catch (Exception ex) { Log("TAGSET ERROR " + ex.GetType().Name + ": " + ex.Message); }
					}
					break;
				case "tagclean":
					{
						var ts = Ioc.Default.GetRequiredService<IFileTagsSettingsService>();
						foreach (var tg in ts.FileTagList.Where(x => x.Name == "CbTest").ToList()) ts.DeleteTag(tg.Uid);
						Log($"TAGCLEAN left={ts.FileTagList.Count}");
					}
					break;
				case "cloudset":
					{
						// cloudset <itemName> <status|none>: sets the row's sync status, as a cloud folder does
						var it = Page.ShellViewModel.FilesAndFolders.FirstOrDefault(x => x.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase));
						if (it is not null) it.SyncStatusUI = a[2] == "none" ? new() : CloudDriveSyncStatusUI.FromCloudDriveSyncStatus(Enum.Parse<CloudDriveSyncStatus>(a[2]));
						await Task.Delay(500);
						Log($"CLOUDSET {a[1]} {a[2]} found={it is not null} load={it?.SyncStatusUI.LoadSyncStatus}");
					}
					break;
				case "dragsim":
					{
						// dragsim: runs the page's drag-start handler with the selected items, then cancels; nothing is dropped
						var (lv, conts) = CbContainers();
						var e = new Microsoft.UI.Xaml.Controls.DragItemsStartingEventArgs();
						string err = "-";
						try
						{
							foreach (var x in lv.SelectedItems) e.Items.Add(x);
						}
						catch (Exception ex) { err = "items:" + ex.GetType().Name; }
						try
						{
							var m = Page.SlimContentPage.GetType().GetMethod("FileList_DragItemsStarting", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
							m.Invoke(Page.SlimContentPage, [lv, e]);
						}
						catch (Exception ex) { err += " invoke:" + (ex.InnerException ?? ex).GetType().Name + ":" + (ex.InnerException ?? ex).Message; }
						var fmts = "";
						try { fmts = string.Join(",", e.Data.GetView().AvailableFormats); } catch (Exception ex) { fmts = "err:" + ex.GetType().Name; }
						var canceled = e.Cancel;
						e.Cancel = true;
						var m2 = Page.SlimContentPage.GetType().GetMethod("FileList_DragItemsCompleted", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
						await Task.Delay(500);
						Log($"DRAGSIM items={e.Items.Count} handlerCancel={canceled} formats={fmts} sel={lv.SelectedItems.Count} completedHandler={m2 is not null} err={err}");
					}
					break;
				case "hc":
					{
						// hc: copies the high contrast theme resources over Light, Dark and Default in the app's resources, then flips the root theme so they apply
						int n = 0; string err = "-";
						try
						{
							var app = Microsoft.UI.Xaml.Application.Current.Resources;
							var sources = new List<Microsoft.UI.Xaml.ResourceDictionary>();
							void Collect(Microsoft.UI.Xaml.ResourceDictionary d) { if (d.ThemeDictionaries.TryGetValue("HighContrast", out var hc) && hc is Microsoft.UI.Xaml.ResourceDictionary hd) sources.Add(hd); foreach (var md in d.MergedDictionaries) Collect(md); }
							Collect(app);
							foreach (var theme in new[] { "Light", "Dark", "Default" })
							{
								Microsoft.UI.Xaml.ResourceDictionary target;
								if (app.ThemeDictionaries.TryGetValue(theme, out var td) && td is Microsoft.UI.Xaml.ResourceDictionary existing) target = existing;
								else { target = new(); app.ThemeDictionaries[theme] = target; }
								foreach (var src in sources)
									foreach (var kv in src) { target[kv.Key] = kv.Value; n++; }
							}
							if (MainWindow.Instance.Content is Microsoft.UI.Xaml.FrameworkElement root)
							{
								var t0 = root.RequestedTheme;
								root.RequestedTheme = Microsoft.UI.Xaml.ElementTheme.Dark; await Task.Delay(200);
								root.RequestedTheme = Microsoft.UI.Xaml.ElementTheme.Light; await Task.Delay(200);
								root.RequestedTheme = t0;
							}
						}
						catch (Exception ex) { err = ex.GetType().Name + ":" + ex.Message; }
						await Task.Delay(800);
						Log($"HC copied={n} err={err}");
					}
					break;
				case "cbsnap":
					{
						// cbsnap <tag> <count>: hashes the rendered pixels of the first rows' checkboxes
						var (lv, conts) = CbContainers();
						var sb = new StringBuilder();
						foreach (var c in conts.Take(int.Parse(a[2])))
						{
							var cb = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
							if (cb is null) { sb.Append(" none"); continue; }
							try
							{
								var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
								await rtb.RenderAsync(cb);
								var px = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(await rtb.GetPixelsAsync());
								sb.Append($" {lv.IndexFromContainer(c)}:{rtb.PixelWidth}x{rtb.PixelHeight}:{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(px))[..10]}:chk={cb.IsChecked}:op={cb.Opacity}");
							}
							catch (Exception ex) { sb.Append(" err:" + ex.GetType().Name); }
						}
						Log($"CBSNAP {a[1]}{sb}");
					}
					break;
				case "dbltap":
					{
						// dbltap <idx> <cb|row>: posts a mouse double-click on the row's checkbox or on its icon area
						var (lv, conts) = CbContainers();
						var idx = int.Parse(a[1]);
						var c = conts.FirstOrDefault(x => lv.IndexFromContainer(x) == idx);
						if (c is null) { Log($"DBLTAP {a[1]} {a[2]} no-row"); break; }
						var cb = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
						Microsoft.UI.Xaml.FrameworkElement target = a[2] == "cb" ? cb : c;
						if (target is null) { Log($"DBLTAP {a[1]} {a[2]} no-cb"); break; }
						var before = Page.ShellViewModel.WorkingDirectory;
						var chk0 = cb?.IsChecked;
						if (a[2] == "cb") { cb.Opacity = 1; }
						lv.Focus(Microsoft.UI.Xaml.FocusState.Pointer);
						await Task.Delay(200);
						var h = GetFocus();
						var scale = c.XamlRoot.RasterizationScale;
						var pt = target.TransformToVisual(null).TransformPoint(a[2] == "cb" ? new Windows.Foundation.Point(target.ActualWidth / 2, target.ActualHeight / 2) : new Windows.Foundation.Point(Math.Min(60, target.ActualWidth / 2), target.ActualHeight / 2));
						var lp = (IntPtr)(((int)(pt.Y * scale) << 16) | ((int)(pt.X * scale) & 0xFFFF));
						PostMessageW(h, 0x200, IntPtr.Zero, lp);
						PostMessageW(h, 0x201, (IntPtr)1, lp); PostMessageW(h, 0x202, IntPtr.Zero, lp);
						PostMessageW(h, 0x203, (IntPtr)1, lp); PostMessageW(h, 0x202, IntPtr.Zero, lp);
						await Task.Delay(1500);
						var after = Page.ShellViewModel.WorkingDirectory;
						Log($"DBLTAP {a[1]} {a[2]} item={(c.Content as ListedItem)?.ItemNameRaw} isFolder={(c.Content as ListedItem)?.PrimaryItemAttribute == Windows.Storage.StorageItemTypes.Folder} navigated={before != after} chk0={chk0} chk1={cb?.IsChecked} sel={lv.SelectedItems.Count} pt={(int)pt.X},{(int)pt.Y}");
						if (before != after) { Page.Back_Click(); await Task.Delay(1500); }
					}
					break;
				case "extreset":
					BenchProbe.ExtLoads = 0;
					Log("EXTRESET");
					break;
				case "extdump":
					{
						// extdump <tag>: extended-properties loads since extreset, and what the realized rows show
						var (lv, conts) = CbContainers();
						int init = 0, img = 0, ovl = 0, sync = 0, imgUi = 0, cbBad = 0, cbAnim = 0;
						foreach (var c in conts)
						{
							if (c.Content is not ListedItem it) continue;
							if (it.ItemPropertiesInitialized) init++;
							if (it.FileImage is not null) img++;
							if (it.IconOverlay is not null) ovl++;
							if (it.SyncStatusUI?.LoadSyncStatus == true) sync++;
							if (CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(c).OfType<Microsoft.UI.Xaml.Controls.Image>().Any(im => im.Source is not null && im.Visibility == Microsoft.UI.Xaml.Visibility.Visible)) imgUi++;
							var cb = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
							if (c.IsSelected && (cb is null || cb.IsChecked != true)) cbBad++;
							if (c.IsSelected && cb is not null && cb.Opacity is > 0 and < 1) cbAnim++;
						}
						Log($"EXT {a[1]} loads={BenchProbe.ExtLoads} rows={conts.Count} init={init} img={img} imgUi={imgUi} ovl={ovl} sync={sync} sel={lv.SelectedItems.Count} selCbBad={cbBad} selCbAnim={cbAnim} mode={Page.InstanceViewModel?.FolderSettings?.LayoutMode}");
					}
					break;
				case "rowsnap":
					{
						// rowsnap <tag> <count> <Normal|Selected|Focused|vsm:<state>>: hashes the rendered pixels of the first rows
						var (lv, conts) = CbContainers();
						var take = conts.Take(int.Parse(a[2])).ToList();
						var st = a[3];
						if (st == "Selected") { lv.SelectedItems.Clear(); foreach (var c in take) lv.SelectedItems.Add(c.Content); }
						else lv.SelectedItems.Clear();
						var sb = new StringBuilder();
						foreach (var c in take)
						{
							var vs = "";
							if (st == "Focused") c.Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
							else if (st.StartsWith("vsm:")) vs = Microsoft.UI.Xaml.VisualStateManager.GoToState(c, st[4..], false) ? ":vs1" : ":vs0";
							await Task.Delay(600);
							try
							{
								var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
								await rtb.RenderAsync(c);
								var px = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(await rtb.GetPixelsAsync());
								sb.Append($" {lv.IndexFromContainer(c)}:{rtb.PixelWidth}x{rtb.PixelHeight}:{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(px))[..10]}{vs}");
							}
							catch (Exception ex) { sb.Append(" err:" + ex.GetType().Name); }
							if (st.StartsWith("vsm:")) Microsoft.UI.Xaml.VisualStateManager.GoToState(c, "Normal", false);
						}
						lv.SelectedItems.Clear();
						Log($"ROWSNAP {a[1]} {st} style={lv.ItemContainerStyle?.GetHashCode():x}{sb}");
					}
					break;
				case "exit":
					Microsoft.UI.Xaml.Application.Current.Exit();
					break;
			}
		}

		[System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();
		[System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);

		private static (Microsoft.UI.Xaml.Controls.ListViewBase, List<Microsoft.UI.Xaml.Controls.Primitives.SelectorItem>) CbContainers()
		{
			var lv = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant<Microsoft.UI.Xaml.Controls.ListViewBase>((Microsoft.UI.Xaml.DependencyObject)Page.SlimContentPage);
			var conts = new List<Microsoft.UI.Xaml.Controls.Primitives.SelectorItem>();
			if (lv?.ItemsPanelRoot is { } panel)
				foreach (var ch in CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(panel).OfType<Microsoft.UI.Xaml.Controls.Primitives.SelectorItem>())
					if (ch.Content is ListedItem && ch.Visibility == Microsoft.UI.Xaml.Visibility.Visible)
						conts.Add(ch);
			conts.Sort((x, y) => lv.IndexFromContainer(x).CompareTo(lv.IndexFromContainer(y)));
			return (lv, conts);
		}

		private static string CbDump(string tag)
		{
			var (lv, conts) = CbContainers();
			var showSetting = Ioc.Default.GetRequiredService<IUserSettingsService>().FoldersSettingsService.ShowCheckboxesWhenSelectingItems;
			int cloudRows = 0, withCb = 0, chkMismatch = 0, visMismatch = 0, shown = 0, checkedN = 0, nameMismatch = 0, imgRows = 0, tagRows = 0, taggedItems = 0, idxBad = 0;
			var bad = new StringBuilder();
			foreach (var c in conts)
			{
				var item = (ListedItem)c.Content;
				var idx = lv.IndexFromContainer(c);
				if (idx < 0) idxBad++;
				var cb = CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendant(c, "SelectionCheckbox") as Microsoft.UI.Xaml.Controls.CheckBox;
				var peerName = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(c)?.GetName();
				if (peerName != item.Name) { nameMismatch++; if (bad.Length < 400) bad.Append($" name[{idx}]='{peerName}'!='{item.Name}'"); }
				if (CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(c).OfType<Microsoft.UI.Xaml.Controls.Image>().Any(im => im.Source is not null && im.Visibility == Microsoft.UI.Xaml.Visibility.Visible)) imgRows++;
				if (item.FileTagsUI is { Count: > 0 } tg && CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(c).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Any(tb => tb.Text == tg[0].Name)) tagRows++;
				if (item.FileTagsUI is { Count: > 0 }) taggedItems++;
				if (item.SyncStatusUI.LoadSyncStatus && CommunityToolkit.WinUI.DependencyObjectExtensions.FindDescendants(c).OfType<Microsoft.UI.Xaml.FrameworkElement>().Any(fe => fe.Visibility == Microsoft.UI.Xaml.Visibility.Visible && Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(fe) as string == item.SyncStatusUI.SyncStatusString)) cloudRows++;
				if (cb is null) { if (bad.Length < 400) bad.Append($" nocb[{idx}]"); continue; }
				withCb++;
				var sel = c.IsSelected;
				if ((cb.IsChecked == true) != sel) { chkMismatch++; if (bad.Length < 400) bad.Append($" chk[{idx}]={cb.IsChecked}/sel={sel}"); }
				if (cb.IsChecked == true) checkedN++;
				var isShown = cb.Opacity > 0.5;
				if (isShown) shown++;
				var expect = showSetting && sel || cb.IsPointerOver;
				if (isShown != expect) { visMismatch++; if (bad.Length < 400) bad.Append($" vis[{idx}]={cb.Opacity}/exp={expect}"); }
			}
			return $"CBDUMP {tag} layout={Page.SlimContentPage?.GetType().Name} mode={Page.InstanceViewModel?.FolderSettings?.LayoutMode} setting={showSetting} realized={conts.Count} withCb={withCb} checked={checkedN} shown={shown} sel={lv?.SelectedItems.Count} chkMismatch={chkMismatch} visMismatch={visMismatch} nameMismatch={nameMismatch} imgRows={imgRows} tagged={taggedItems} tagRows={tagRows} cloud={cloudRows} idxBad={idxBad} {Vis()}{bad}";
		}
	}
}
