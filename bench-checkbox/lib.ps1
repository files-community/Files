Add-Type -TypeDefinition @"
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class HDB {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] public struct STARTUPINFO { public int cb; public string lpReserved; public string lpDesktop; public string lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
  [StructLayout(LayoutKind.Sequential)] public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateDesktopW(string name, IntPtr dev, IntPtr devmode, int flags, uint access, IntPtr sa);
  [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr OpenDesktopW(string name, int flags, bool inherit, uint access);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumDesktopWindows(IntPtr desk, EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
  public static IntPtr Desk(string name) { var h = OpenDesktopW(name, 0, false, 0x10000000); if (h == IntPtr.Zero) h = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); return h; }
  public static int Start(string desktop, string cmdline, string dir) { var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO)); si.lpDesktop = "WinSta0\\" + desktop; PROCESS_INFORMATION pi; if (!CreateProcessW(null, new StringBuilder(cmdline), IntPtr.Zero, IntPtr.Zero, false, 0x08000000 | 0x4000, IntPtr.Zero, dir, ref si, out pi)) return -Marshal.GetLastWin32Error(); CloseHandle(pi.hProcess); CloseHandle(pi.hThread); return pi.dwProcessId; }
  public static int Pid(IntPtr h) { int p; GetWindowThreadProcessId(h, out p); return p; }
  public static int VisibleOnUserDesktop(int[] pids) { var set = new HashSet<int>(pids); int n = 0; EnumWindows((h, l) => { if (IsWindowVisible(h) && set.Contains(Pid(h))) n++; return true; }, IntPtr.Zero); return n; }
  public static IntPtr FindOnDesk(IntPtr desk, string cls) { IntPtr found = IntPtr.Zero; EnumDesktopWindows(desk, (h, l) => { var sb = new StringBuilder(256); GetClassNameW(h, sb, 256); if (sb.ToString() == cls) { found = h; return false; } return true; }, IntPtr.Zero); return found; }
}
"@
$global:S = $PSScriptRoot
$global:B = 'C:\bench-arke'
$global:HookDir = "$B\hook"
$global:D = "$B\data"
$global:DeskName = 'BenchArke'
$global:DeskH = [HDB]::Desk($DeskName)
$global:ArkeExe = "$B\arke\arke.exe" # unused for the checkbox runs
$env:ARKE_NO_FOLDER_HANDLER = '1'
function Get-FilesPids { @(foreach ($n in 'Files','Files.App.Server') { foreach ($p in [Diagnostics.Process]::GetProcessesByName($n)) { try { if ($p.MainModule.FileName -like "$(Split-Path $PSScriptRoot)\*") { $p.Id } } catch {} } }) }
function Get-ArkePids { @([Diagnostics.Process]::GetProcessesByName('arke-arm64') | ForEach-Object Id) }
function Test-Hidden([switch]$FilesOnly) { $p = if ($FilesOnly) { [int[]]@(Get-FilesPids) } else { [int[]]@((Get-FilesPids) + (Get-ArkePids)) }; if (-not $p.Count) { return 0 }; $fg = [HDB]::Pid([HDB]::GetForegroundWindow()); [int]($p -contains $fg) + [HDB]::VisibleOnUserDesktop($p) }
function Start-Files([string]$Dir) { [HDB]::Start($DeskName, "`"$env:LOCALAPPDATA\Microsoft\WindowsApps\files-bench.exe`" -Directory `"$Dir`"", $env:TEMP) }
function Start-Arke([string[]]$ArgList) { [HDB]::Start($DeskName, "`"$ArkeExe`" " + ($ArgList -join ' '), $B) }
function Set-LowPri { foreach ($id in @((Get-FilesPids) + (Get-ArkePids))) { try { $p = [Diagnostics.Process]::GetProcessById($id); if ($p.PriorityClass -ne 'BelowNormal') { $p.PriorityClass = 'BelowNormal' } } catch {} } }
$global:Violations = 0
function Send-Hook([string[]]$Lines, [int]$TimeoutSec = 600) {
	Remove-Item "$HookDir\out.txt" -ErrorAction SilentlyContinue
	[IO.File]::WriteAllLines("$HookDir\cmd.tmp", $Lines); Move-Item "$HookDir\cmd.tmp" "$HookDir\cmd.txt" -Force
	$end = (Get-Date).AddSeconds($TimeoutSec)
	while (-not (Test-Path "$HookDir\out.txt") -and (Get-Date) -lt $end) { if (-not @(Get-FilesPids).Count) { Start-Sleep -Milliseconds 300; if (-not (Test-Path "$HookDir\out.txt")) { return "APP GONE" } } $global:Violations += Test-Hidden -FilesOnly:$global:FilesOnlyCheck; Start-Sleep -Milliseconds 50 }
	if (Test-Path "$HookDir\out.txt") { Get-Content "$HookDir\out.txt" } else { "TIMEOUT waiting for hook" }
}
function Invoke-ArkeApi([string]$Json) { $Json | & $ArkeExe --api - }
function Get-Median([double[]]$x) { $s = $x | Sort-Object; $m = [int][math]::Floor($s.Count / 2); if ($s.Count % 2) { $s[$m] } else { ($s[$m - 1] + $s[$m]) / 2 } }
