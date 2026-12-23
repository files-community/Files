param([string]$Tag = 'x1')
. "$PSScriptRoot\lib.ps1"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$global:FilesOnlyCheck = $true
$out = "$PSScriptRoot\res-$Tag.txt"
function Stop-Files { foreach ($id in Get-FilesPids) { try { [Diagnostics.Process]::GetProcessById($id).Kill() } catch {} }; Start-Sleep -Milliseconds 500 }
$deep = "$D\deep"
$files = @(Get-ChildItem $deep -Directory | Sort-Object Name | Select-Object -First 2)
$lcs = [ordered]@{ ListView = 'LayoutList'; DetailsView = 'LayoutDetails'; GridView = 'LayoutGrid'; CardsView = 'LayoutCards' }
function Invoke-Step([string]$v, [string]$lay, [string]$step, [string[]]$cmds) {
	$o = Send-Hook $cmds 300
	foreach ($l in $o | Where-Object { $_ -match '^(CB|TAG|CLOUD|DRAG|HC|KEY|ERR)' -or $_ -match 'APP GONE|TIMEOUT|rror' }) { Add-Content $out "v=$v`t$lay`t$step`t$l" }
}
foreach ($v in @('', 'cbeager')) {
	Set-Content "$B\toggles.txt" (($v -split ',') | Where-Object { $_ } | ForEach-Object { "$_=1" })
	Stop-Files; Get-ChildItem $HookDir -File | Remove-Item
	Start-Files "$D\empty" | Out-Null
	$end = (Get-Date).AddSeconds(120); while (-not (Test-Path "$HookDir\hookstart.txt")) { if ((Get-Date) -gt $end) { Stop-Files; throw 'no hook' }; Start-Sleep -Milliseconds 50 }
	Start-Sleep 3
	foreach ($pass in 'normal', 'hc') {
		if ($pass -eq 'hc') { Invoke-Step $v '-' 'hc' @("hc") }
		foreach ($lay in $lcs.Keys) {
			Invoke-Step $v $lay "$pass-open" @("nav`t$deep`t-1`tt", "wait`t500", "cmd`t$($lcs[$lay])", "wait`t1500", "act`tclearsel`t300", "cbsnap`t$pass-idle`t3")
			Invoke-Step $v $lay "$pass-hover" @("cbhover`t1`tenter", "cbsnap`t$pass-hover`t3", "cbhover`t1`texit")
			Invoke-Step $v $lay "$pass-sel" @("cbtoggle`t2", "cbsnap`t$pass-checked`t3", "cbsetting`tfalse", "wait`t2000", "cbtoggle`t2", "cbsnap`t$pass-settingoff`t3", "act`tclearsel`t300", "cbsetting`ttrue", "wait`t2000")
			if ($pass -eq 'normal') {
				Invoke-Step $v $lay 'tags' @("tagset`t$($files[0].Name)`ton", "tagset`t$($files[1].Name)`ton", "wait`t800", "cbdump`ttagged", "act`tselectall`t800", "cbdump`ttagged-selall", "act`tclearsel`t300", "tagset`t$($files[0].Name)`toff", "tagset`t$($files[1].Name)`toff")
				Invoke-Step $v $lay 'cloud' @("cloudset`t$($files[0].Name)`tFolderOnline", "cloudset`t$($files[1].Name)`tFolderOfflineFull", "wait`t800", "cbdump`tcloud", "act`tselectall`t800", "cbdump`tcloud-selall", "act`tclearsel`t300", "cloudset`t$($files[0].Name)`tnone", "cloudset`t$($files[1].Name)`tnone")
				Invoke-Step $v $lay 'drag' @("act`tselectfirst`t300", "cbtoggle`t3", "dragsim", "cbdump`tafter-drag", "act`tclearsel`t300")
			}
		}
	}
	Invoke-Step $v '-' 'tagclean' @("tagclean")
	Send-Hook @('exit') 15 | Out-Null; Start-Sleep 2; Stop-Files
}
Set-Content "$B\toggles.txt" ''
"done"
