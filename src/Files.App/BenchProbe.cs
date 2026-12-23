// TEMPORARY LISTING PROBE - never commit
using System.Diagnostics;

namespace Files.App
{
	internal static class BenchProbe
	{
		public static int ExtLoads;
		public static long OpPre, OpPreN, OpPost, OpPostN, OpTags, OpReport, OpRemove, OpRemoveN;
		public static string OpProbe() { var s = $"pre={Ms(OpPre):0}ms/{OpPreN} report={Ms(OpReport):0} post={Ms(OpPost):0}ms/{OpPostN} tags={Ms(OpTags):0} remove={Ms(OpRemove):0}ms/{OpRemoveN}"; OpPre = OpPreN = OpPost = OpPostN = OpTags = OpReport = OpRemove = OpRemoveN = 0; return s; }
		public static long Loop, GetFile, Dates, Lib, Zip, Item, Icon, Inter, InterApply, InterSort, FinalAdd, FinalSort, FinalApply, UiApply, LoadCols;
		public static long Folders, FGet, FName, FLoc, FLocN, FIcon;
		public static long Files, Size, TypeName, SortToList, SortNames, SortOptions, SortOrder, SortWrap; static long lib0;
		public static bool Lib0() { lib0 = Now; return true; }
		public static bool Lib1() { Lib += Now - lib0; return false; }

		public static long Now => Stopwatch.GetTimestamp();
		public static readonly System.Collections.Concurrent.ConcurrentQueue<string> StartMarks = new();
		public static void StartMark(string name) => StartMarks.Enqueue($"{name}:{DateTime.UtcNow.Ticks}");
		public static long NavT0, Ccc, CccCount, CccRecycle, Frames, Itf, ItfCount, Sb, SbCount, Sb1, Sb2, Sb3, Sfp, SfpCount, Sff, SffCount;
		public static readonly System.Collections.Concurrent.ConcurrentQueue<(string Name, long At)> Marks = new();
		public static void Mark(string name) { if (NavT0 != 0) Marks.Enqueue((name, Now)); }
		public static readonly int[] CccNewByPhase = new int[4]; public static int CccAgain; public static readonly HashSet<object> CccSeen = new(ReferenceEqualityComparer.Instance);
		public static void Seen(Microsoft.UI.Xaml.Controls.ContainerContentChangingEventArgs a) { if (a.Phase == 0 && a.Item is { } it && !CccSeen.Add(it)) CccAgain++; }
		public static readonly List<string> EnumLog = new(); public static void En(string what, string? path, object? owner = null) { lock (EnumLog) EnumLog.Add($"{Ms(Now - NavT0):0} {what} {path} vm={(owner is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner))} tid={Environment.CurrentManagedThreadId}"); }
		public static bool LastSpin;
		public static long CccGc; public static TimeSpan NavGc0; public static int[] NavGcN0 = new int[3];
		public static string GcReport() { var r = $"cccgc={CccGc / 10000.0:0}ms navgc={(GC.GetTotalPauseDuration() - NavGc0).TotalMilliseconds:0}ms/{GC.CollectionCount(0) - NavGcN0[0]}/{GC.CollectionCount(1) - NavGcN0[1]}/{GC.CollectionCount(2) - NavGcN0[2]} gcmode={(System.Runtime.GCSettings.IsServerGC ? "srv" : "ws")}/{System.Runtime.GCSettings.LatencyMode} heap={GC.GetTotalMemory(false) / 1048576}MB gcs={Gcl.Report()} alloc={(GC.GetTotalAllocatedBytes(false) - Alloc0) / 1048576.0:0.0}MB uialloc={(GC.GetAllocatedBytesForCurrentThread() - UiAlloc0) / 1048576.0:0.0}MB nogc={NoGc}/{System.Runtime.GCSettings.LatencyMode}"; if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) { try { GC.EndNoGCRegion(); } catch { } } CccGc = 0; return r; }
		public static GcListener Gcl = new();
		public static long Alloc0, UiAlloc0; [ThreadStatic] public static bool IsUi = false;
		public static string NoGc = "";
		public static void GcStart() { if (BenchToggles.On("nogc")) { try { if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion(); GC.Collect(); GC.WaitForPendingFinalizers(); NoGc = GC.TryStartNoGCRegion(200L << 20) ? "on" : "fail"; } catch (Exception ex) { NoGc = ex.GetType().Name; } } Gcl.Reset(); Alloc0 = GC.GetTotalAllocatedBytes(false); UiAlloc0 = GC.GetAllocatedBytesForCurrentThread(); NavGc0 = GC.GetTotalPauseDuration(); NavGcN0[0] = GC.CollectionCount(0); NavGcN0[1] = GC.CollectionCount(1); NavGcN0[2] = GC.CollectionCount(2); }
		public static long CccMax; public static string CccMaxWhere = ""; public static readonly long[] CccSecs = new long[8]; public static readonly long[] CccSecMax = new long[8];
		public static string CccSec() { var r = string.Join("/", CccSecs.Select(x => Ms(x).ToString("0"))) + "|max" + string.Join("/", CccSecMax.Select(x => Ms(x).ToString("0"))); System.Array.Clear(CccSecMax); return r; }
		public static void Sec(int i, long t0) { var d = Now - t0; CccSecs[i] += d; if (d > CccSecMax[i]) CccSecMax[i] = d; }
		public static string MarksReport()
		{
			var s = string.Join(" ", Marks.Select(m => $"{m.Name}=+{Ms(m.At - NavT0):0}"));
			s += $" ccc={Ms(Ccc):0}ms/{CccCount}/r{CccRecycle} itf={Ms(Itf):0}ms/{ItfCount} sb={Ms(Sb):0}ms/{SbCount}[{Ms(Sb1):0}/{Ms(Sb2):0}/{Ms(Sb3):0}] sfp={Ms(Sfp):0}ms/{SfpCount} sff={Ms(Sff):0}ms/{SffCount} cccmax={Ms(CccMax):0}ms[{CccMaxWhere}] cccsec={CccSec()} {GcReport()} cccphase={string.Join("/", CccNewByPhase)} cccagain={CccAgain} cccdistinct={CccSeen.Count}"; System.Array.Clear(CccNewByPhase); CccAgain = 0; CccSeen.Clear(); CccMax = 0; CccMaxWhere = ""; System.Array.Clear(CccSecs); Ccc = 0; CccCount = 0; CccRecycle = 0; Frames = 0; Itf = 0; ItfCount = 0; Sb = 0; SbCount = 0; Sb1 = 0; Sb2 = 0; Sb3 = 0; Sfp = 0; SfpCount = 0; Sff = 0; SffCount = 0;
			Marks.Clear(); NavT0 = 0;
			return "MARKS " + s;
		}
		public static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

		[System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
		[System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr h, out long c, out long e, out long k, out long u);
		[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern int GetCurrentThreadId();
		// Current thread's CPU time in 100 ns units
		public static long ThreadCpu() { GetThreadTimes(GetCurrentThread(), out _, out _, out var k, out var u); return k + u; }

		public static string Report()
		{
			var s = $"PROBE folders={Folders} fget={Ms(FGet):0} [fname={Ms(FName):0} floc={Ms(FLoc):0}/{FLocN}] ficon={Ms(FIcon):0} files={Files} loop={Ms(Loop):0} (enumerate={Ms(Loop - GetFile - Icon - Inter):0} getfile={Ms(GetFile):0} [dates={Ms(Dates):0} size={Ms(Size):0} typename={Ms(TypeName):0} library={Ms(Lib):0} zip={Ms(Zip):0} item={Ms(Item):0}] icon={Ms(Icon):0} intermediate={Ms(Inter):0} [sort={Ms(InterSort):0} apply={Ms(InterApply):0}]) finalAdd={Ms(FinalAdd):0} finalSort={Ms(FinalSort):0} [loadcols={Ms(LoadCols):0} tolist={Ms(SortToList):0} names={Ms(SortNames):0} options={Ms(SortOptions):0} order={Ms(SortOrder):0} wrap={Ms(SortWrap):0}] finalApply={Ms(FinalApply):0} uiApply(all)={Ms(UiApply):0}";
			Folders = FGet = FName = FLoc = FLocN = FIcon = 0;
			Loop = GetFile =Dates = Lib = Zip = Item = Icon = Inter = InterApply = InterSort = FinalAdd = FinalSort = FinalApply = UiApply = LoadCols = Files = Size = TypeName = SortToList = SortNames = SortOptions = SortOrder = SortWrap = 0;
			return s;
		}
	}

	// TEMPORARY A/B switches, read once from C:\bench-arke\toggles.txt ("name=1" per line)
	internal static class BenchToggles
	{
		private static readonly HashSet<string> on = Load();
		private static HashSet<string> Load()
		{
			try { return new(System.IO.File.ReadAllLines(@"C:\bench-arke\toggles.txt").Where(l => l.EndsWith("=1")).Select(l => l[..^2].Trim()), StringComparer.OrdinalIgnoreCase); }
			catch { return new(); }
		}
		public static bool ZipName => on.Contains("zipname");
		public static bool ZipOld => on.Contains("zipold");
		public static bool ListHorizontal => on.Contains("listhorizontal");
		public static bool ListGridTemplate => on.Contains("listgridtemplate");
		public static bool OmnibarFlag => on.Contains("omnibarflag");
		public static bool StatusBarMeasure => on.Contains("statusbarmeasure");
		public static bool StatusBarSkip => on.Contains("statusbarskip");
		public static bool StorageBg => on.Contains("storagebg");
		public static bool PropsBg => on.Contains("propsbg");
		public static bool PropsOffUi => on.Contains("propsoffui");
		public static bool LookupNarrow => on.Contains("lookupnarrow");
		public static bool LookupNoCrumb => on.Contains("lookupnocrumb");
		public static bool ListScrollSkip => on.Contains("listscrollskip");
		public static bool ListTplA => on.Contains("listtpla");
		public static bool ListTplB => on.Contains("listtplb");
		public static bool On(string v) => on.Contains(v);
		public static bool ListTpl(string v) => on.Contains("listtpl" + v);

		private static readonly Dictionary<Microsoft.UI.Xaml.Style, Microsoft.UI.Xaml.Style> leanStyles = new();
		// leancont: same container style with the trimmed presenter template
		public static Microsoft.UI.Xaml.Style Lean(Microsoft.UI.Xaml.Style s, Microsoft.UI.Xaml.Controls.ControlTemplate t)
		{
			if (s is null || leanStyles.ContainsValue(s)) return s!;
			if (!leanStyles.TryGetValue(s, out var lean))
			{
				lean = new Microsoft.UI.Xaml.Style(s.TargetType) { BasedOn = s };
				lean.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.TemplateProperty, t));
				leanStyles[s] = lean;
			}
			return lean;
		}

		// Pre-#19317 IsZipPath, for timing only
		public static bool OldIsZipPath(string path)
		{
			var ext = new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".lzh", ".mrpack", ".jar" }.FirstOrDefault(x => path.Contains(x, StringComparison.OrdinalIgnoreCase));
			if (ext is null)
				return false;
			var marker = path.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
			if (marker is -1)
				return false;
			marker += ext.Length;
			return (marker == path.Length && !System.IO.Path.Exists(path + "\\")) || (marker < path.Length && path[marker] is '\\' && !System.IO.Path.Exists(path));
		}
		public static bool SettingsMemo => on.Contains("settingsmemo");
		public static string Report() => "TOGGLES " + string.Join(",", on);
	}

	internal sealed class GcListener : System.Diagnostics.Tracing.EventListener
	{
		private readonly System.Text.StringBuilder sb = new();
		private long suspendT;
		private string cur = "";
		protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
		{
			if (source.Name == "Microsoft-Windows-DotNETRuntime")
				EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational, (System.Diagnostics.Tracing.EventKeywords)0x1);
		}
		protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
		{
			lock (sb)
			{
				switch (e.EventName)
				{
					case "GCStart_V2": cur = $"g{e.Payload![1]}r{e.Payload[2]}t{e.Payload[3]}"; break;
					case "GCSuspendEEBegin_V1": suspendT = Stopwatch.GetTimestamp(); break;
					case "GCRestartEEEnd_V1": if (suspendT != 0) { sb.Append(cur).Append(':').Append(((Stopwatch.GetTimestamp() - suspendT) * 1000.0 / Stopwatch.Frequency).ToString("0")).Append(','); suspendT = 0; } break;
				}
			}
		}
		public void Reset() { lock (sb) sb.Clear(); }
		public string Report() { lock (sb) { var s = sb.ToString(); sb.Clear(); return s.Length == 0 ? "-" : s; } }
	}
}
