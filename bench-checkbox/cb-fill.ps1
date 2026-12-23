param([string]$Tag = 'fill1', [int]$Reps = 3)
. "$PSScriptRoot\lib.ps1"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$global:FilesOnlyCheck = $true
$out = "$PSScriptRoot\res-$Tag.txt"
function Stop-Files { foreach ($id in Get-FilesPids) { try { [Diagnostics.Process]::GetProcessById($id).Kill() } catch {} }; Start-Sleep -Milliseconds 500 }
$deep = "$D\deep"
for ($r = 0; $r -lt $Reps; $r++) {
	foreach ($v in @('', 'cbeager')) {
		Set-Content "$B\toggles.txt" (($v -split ',') | Where-Object { $_ } | ForEach-Object { "$_=1" })
		Stop-Files; Get-ChildItem $HookDir -File | Remove-Item
		Start-Files "$D\empty" | Out-Null
		$end = (Get-Date).AddSeconds(120); while (-not (Test-Path "$HookDir\hookstart.txt")) { if ((Get-Date) -gt $end) { Stop-Files; throw 'no hook' }; Start-Sleep -Milliseconds 50 }
		Start-Sleep 3
		foreach ($lay in 'GridView', 'CardsView', 'ListView') {
			$lc = @{ ListView = 'LayoutList'; GridView = 'LayoutGrid'; CardsView = 'LayoutCards' }[$lay]
			$o0 = Send-Hook @("nav`t$deep`t-1`tt", "wait`t500", "cmd`t$lc", "wait`t2000") 120; Add-Content $out "v=$v`t$lay`tsetup`t$r`t$(($o0 | Select-Object -Last 2) -join ' | ')"
			foreach ($trig in 'refresh', 'setting') {
				[string[]]$cmds = if ($trig -eq 'refresh') { @("cmd`tRefreshItems") } else { @("cbsetting`tfalse") }
				$cmds += @("wait`t100", "cbdump`t100", "wait`t200", "cbdump`t300", "wait`t300", "cbdump`t600", "wait`t400", "cbdump`t1000", "wait`t1000", "cbdump`t2000", "wait`t2000", "cbdump`t4000", "cbsetting`ttrue", "wait`t2500")
				$o = Send-Hook $cmds 120
				foreach ($l in $o | Where-Object { $_ -match 'CBDUMP|rror|APP GONE|TIMEOUT|EXC' }) { Add-Content $out "v=$v`t$lay`t$trig`t$r`t$l" }
			}
		}
		Send-Hook @('exit') 15 | Out-Null; Start-Sleep 2; Stop-Files
	}
}
Set-Content "$B\toggles.txt" ''
"done"
