param([string[]]$Variants = @('', 'cbeager'), [string[]]$Layouts = @('ListView', 'DetailsView', 'GridView', 'CardsView'), [string]$Tag = 'b1')
. "$PSScriptRoot\lib.ps1"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$global:FilesOnlyCheck = $true
$out = "$PSScriptRoot\res-$Tag.txt"
function Stop-Files { foreach ($id in Get-FilesPids) { try { [Diagnostics.Process]::GetProcessById($id).Kill() } catch {} }; Start-Sleep -Milliseconds 500 }
$deep = "$D\deep"
$file = (Get-ChildItem $deep -File | Select-Object -Last 1)
function Invoke-Step([string]$v, [string]$lay, [string]$step, [string[]]$cmds) {
	$o = Send-Hook $cmds 300
	foreach ($l in $o | Where-Object { $_ -match '^(EXT|CB|SEL|SCROLL|ACT|TAG|GROUP|RENAME|NAV|KEY|CMD)' -or $_ -match 'APP GONE|TIMEOUT|EXC|rror' }) { Add-Content $out "v=$v`t$lay`t$step`t$l" }
}
foreach ($v in $Variants) {
	Set-Content "$B\toggles.txt" (($v -split ',') | Where-Object { $_ } | ForEach-Object { "$_=1" })
	Stop-Files; Get-ChildItem $HookDir -File | Remove-Item
	Start-Files "$D\empty" | Out-Null
	$end = (Get-Date).AddSeconds(120); while (-not (Test-Path "$HookDir\hookstart.txt")) { if (Test-Hidden -FilesOnly) { Stop-Files; throw 'visible' }; if ((Get-Date) -gt $end) { Stop-Files; throw 'no hook' }; Start-Sleep -Milliseconds 50 }
	Start-Sleep 3
	Invoke-Step $v '-' 'setting' @("cbsetting`ttrue")
	foreach ($lay in $Layouts) {
		$lc = @{ ListView = 'LayoutList'; DetailsView = 'LayoutDetails'; GridView = 'LayoutGrid'; CardsView = 'LayoutCards' }[$lay]
		foreach ($fo in @(@('deep', "$D\deep", 2500), @('photos', "$D\photos2000", 3500), @('onedrive', $env:OneDrive, 3500))) {
			Invoke-Step $v $lay "ext-$($fo[0])" @("nav`t$D\empty`t0", "wait`t500", "extreset", "nav`t$($fo[1])`t-1", "cmd`t$lc", "wait`t$($fo[2])", "extdump`t$($fo[0])")
		}
		Invoke-Step $v $lay 'selall1k' @("nav`t$D\empty`t0", "wait`t500", "extreset", "nav`t$D\f1000`t1000", "cmd`t$lc", "act`tselectall`t0", "wait`t150", "extdump`tsel-150ms", "wait`t1500", "extdump`tsel-1.6s", "cbdump`tsel", "scrollto`t500`t100", "extdump`tscroll-100ms", "wait`t1500", "extdump`tscroll-1.6s", "cbdump`tscroll", "scrollto`t999`t1500", "extdump`tend", "act`tclearsel`t300")	}
	Send-Hook @('exit') 15 | Out-Null; Start-Sleep 2; Stop-Files
}
Set-Content "$B\toggles.txt" ''
if (Test-Path "$deep\renamed_cb.bin") { Move-Item "$deep\renamed_cb.bin" $file.FullName }
"done violations=$Violations"
