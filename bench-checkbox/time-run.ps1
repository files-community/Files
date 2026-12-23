param([string]$Tag = 'l', [string[]]$Variants = @(''), [int]$Rounds = 3, [int]$Reps = 4, [string[]]$Layouts = @('ListView'), [string[]]$Scenarios = @('open100', 'open1k', 'open10k'))
. "$PSScriptRoot\lib.ps1"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$global:FilesOnlyCheck = $true
$N = $PSScriptRoot
$out = "$N\res-$Tag.txt"
function Stop-Files { foreach ($id in Get-FilesPids) { try { [Diagnostics.Process]::GetProcessById($id).Kill() } catch {} }; Start-Sleep -Milliseconds 500 }
$sc = @{
	open100 = @("nav`t$D\empty`t0", "wait`t500", "nav`t$D\deep`t-1`tt")
	open1k  = @("nav`t$D\empty`t0", "wait`t500", "nav`t$D\f1000`t1000`tt")
	open10k = @("nav`t$D\empty`t0", "wait`t500", "nav`t$D\f10000`t10000`tt")
}
for ($r = 0; $r -lt $Rounds; $r++) {
	foreach ($v in $Variants) {
		$gate = (Get-Date).AddMinutes(20); while ((Get-Date) -lt $gate) { $ls = 1..10 | % { (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average; Start-Sleep 2 }; $avg = ($ls | Measure-Object -Average).Average; if ($avg -lt 40) { break } }; Add-Content $out "GATE v=$v r=$r load=$([int]$avg)"
		Set-Content "$B\toggles.txt" (($v -split ',') | Where-Object { $_ } | ForEach-Object { "$_=1" })
		Stop-Files; Get-ChildItem $HookDir -File | Remove-Item
		if ($v -match 'gen0big') { $env:DOTNET_GCgen0size = '0x20000000' } else { Remove-Item Env:DOTNET_GCgen0size -ErrorAction SilentlyContinue }; if ($v -match 'lohbig') { $env:DOTNET_GCLOHThreshold = '0x2000000' } else { Remove-Item Env:DOTNET_GCLOHThreshold -ErrorAction SilentlyContinue }; Start-Files "$D\empty" | Out-Null
		$end = (Get-Date).AddSeconds(120); while (-not (Test-Path "$HookDir\hookstart.txt")) { if (Test-Hidden -FilesOnly) { Stop-Files; throw 'visible' }; if ((Get-Date) -gt $end) { Stop-Files; throw 'no hook' }; Start-Sleep -Milliseconds 50 }
		Start-Sleep 3; Set-LowPri
		foreach ($lay in $Layouts) {
			$lc = @{ ListView = 'LayoutList'; DetailsView = 'LayoutDetails'; GridView = 'LayoutGrid'; CardsView = 'LayoutCards' }[$lay]; $lf = if ($Scenarios -contains 'open1k') { @("nav`t$D\f1000`t1000`tt") } else { @("nav`t$D\deep`t-1`tt") }; $lo = Send-Hook ($lf + @("wait`t500", "cmd`t$lc", "wait`t1500", "cbdump`tlay")) 120; Add-Content $out "LAY v=$v $lay $(($lo | Where-Object { $_ -match 'CBDUMP' }) -replace ' setting=.*','')"
			foreach ($s in $Scenarios) { Send-Hook $sc[$s] 600 | Out-Null }  # warm-up
			for ($i = 0; $i -lt $Reps; $i++) {
				foreach ($s in $Scenarios) {
					$o = Send-Hook $sc[$s] 600
					if ($o -eq 'APP GONE') { Add-Content $out "APP GONE v=$v $lay $s r=$r"; break }
					foreach ($l in $o | Where-Object { $_ -match '^NAV ' -and $_ -match ' first=' }) { Add-Content $out "v=$v`t$lay`t$s`t$r`t$l" }
				}
			}
		}
		Send-Hook @('exit') 15 | Out-Null; Start-Sleep 2; Stop-Files; if (Test-Path "$HookDir\trim.log") { Get-Content "$HookDir\trim.log" | % { Add-Content $out "TRIM v=$v r=$r $_" } }
	}
}
Set-Content "$B\toggles.txt" ''
"done violations=$Violations"





