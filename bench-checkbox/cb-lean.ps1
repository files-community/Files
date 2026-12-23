param([string[]]$Variants = @('', 'leancont'), [string[]]$Layouts = @('ListView', 'DetailsView', 'GridView', 'CardsView'), [string]$Tag = 'b1')
. "$PSScriptRoot\lib.ps1"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$global:FilesOnlyCheck = $true
$out = "$PSScriptRoot\res-$Tag.txt"
function Stop-Files { foreach ($id in Get-FilesPids) { try { [Diagnostics.Process]::GetProcessById($id).Kill() } catch {} }; Start-Sleep -Milliseconds 500 }
$deep = "$D\deep"
$file = (Get-ChildItem $deep -File | Select-Object -Last 1)
function Invoke-Step([string]$v, [string]$lay, [string]$step, [string[]]$cmds) {
	$o = Send-Hook $cmds 300
	foreach ($l in $o | Where-Object { $_ -match '^(ROWSNAP|CB|SEL|SCROLL|ACT|TAG|GROUP|RENAME|NAV|KEY|CMD)' -or $_ -match 'APP GONE|TIMEOUT|EXC|rror' }) { Add-Content $out "v=$v`t$lay`t$step`t$l" }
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
		Invoke-Step $v $lay 'open' @("layout`t$lay", "wait`t1000", "nav`t$deep`t-1`tt", "wait`t500", "cmd`t$lc", "wait`t1500", "cbdump`topen")
		Invoke-Step $v $lay 'snap' @("act`tclearsel`t500", "rowsnap`tn`t6`tNormal", "rowsnap`ts`t6`tSelected", "rowsnap`tf`t4`tFocused", "rowsnap`tpo`t4`tvsm:PointerOver", "rowsnap`tn2`t6`tNormal", "act`tclearsel`t300")
		Invoke-Step $v $lay 'hover' @("cbhover`t2`tenter", "cbdump`thover-in", "cbhover`t2`texit", "cbdump`thover-out")
		Invoke-Step $v $lay 'click' @("act`tclearsel`t300", "cbtoggle`t1", "cbtoggle`t3", "cbdump`tclick2", "cbtoggle`t3", "cbdump`tunclick1")
		Invoke-Step $v $lay 'keys' @("act`tclearsel`t300", "act`tselectfirst`t300", "cbdump`tsingle", "selrange`t0`t4", "cbdump`trange0-4")
		Invoke-Step $v $lay 'keyb' @("act`tclearsel`t300", "act`tselectfirst`t300", "key`t28", "cbdump`tkey-down", "key`t20", "cbdump`tkey-space", "key`t28`t28", "cbdump`tkey-down2", "cmd`tSelectAll", "wait`t800", "cbdump`tctrl-a", "act`tclearsel`t300")
		Invoke-Step $v $lay 'selall' @("act`tselectall`t800", "cbdump`tselectall", "act`tclearsel`t500", "cbdump`tclear")
		Invoke-Step $v $lay 'setting' @("cbsetting`tfalse", "act`tselectall`t800", "cbdump`toff-selall", "cbhover`t1`tenter", "cbdump`toff-hover", "cbhover`t1`texit", "act`tclearsel`t300", "cbsetting`ttrue", "act`tselectall`t800", "cbdump`ton-selall", "act`tclearsel`t300")
		Invoke-Step $v $lay 'group' @("group`tFileType", "wait`t1500", "cbdump`tgrouped", "act`tselectall`t800", "cbdump`tgrouped-selall", "act`tclearsel`t300", "group`tNone", "wait`t1500", "cbdump`tungrouped")
		Invoke-Step $v $lay 'rename' @("rename`t$($file.FullName)`t$deep\renamed_cb.bin", "wait`t1500", "selname`trenamed_cb.bin", "wait`t300", "cbdump`trenamed", "rename`t$deep\renamed_cb.bin`t$($file.FullName)", "wait`t1500", "act`tclearsel`t300", "cbdump`trenamed-back")
		Invoke-Step $v $lay 'tags' @("tagset`t$($file.Name)`ton", "wait`t800", "cbdump`ttagged", "tagset`t$($file.Name)`toff")
		Invoke-Step $v $lay 'race' @("nav`t$D\empty`t0", "wait`t500", "nav`t$D\f1000`t1000", "cmd`t$lc", "act`tselectall`t0", "wait`t1500", "cbdump`trace-selall", "act`tclearsel`t300")
		Invoke-Step $v $lay 'scroll1k' @("scrollto`t999`t1500", "cbdump`tf1k-end", "act`tselectall`t800", "scrollto`t0`t1500", "cbdump`tf1k-top-selall", "act`tclearsel`t500", "scrollto`t500`t1500", "cbdump`tf1k-mid-clear")
		Invoke-Step $v $lay 'scroll10k' @("nav`t$D\f10000`t10000", "cmd`t$lc", "wait`t1500", "scrollto`t5000`t1500", "cbdump`tf10k-mid", "selname`t$((Get-ChildItem "$D\f10000" | Sort-Object Name | Select-Object -Index 5001).Name)", "scrollto`t9999`t1500", "scrollto`t5000`t1500", "cbdump`tf10k-back", "act`tclearsel`t300")
	}
	Send-Hook @('exit') 15 | Out-Null; Start-Sleep 2; Stop-Files
}
Set-Content "$B\toggles.txt" ''
if (Test-Path "$deep\renamed_cb.bin") { Move-Item "$deep\renamed_cb.bin" $file.FullName }
"done violations=$Violations"
