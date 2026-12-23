# Creates the folders the checkbox runs use under C:\bench-arke\data, plus the hook folder.
$B = 'C:\bench-arke'; $D = "$B\data"
New-Item -ItemType Directory -Force "$B\hook", "$D\empty", "$D\deep", "$D\f1000", "$D\f10000" | Out-Null
if (-not (Test-Path "$B\toggles.txt")) { [IO.File]::WriteAllText("$B\toggles.txt", '') }
for ($i = 0; $i -lt 50; $i++) { New-Item -ItemType Directory -Force ("$D\deep\folder_{0:D2}" -f $i) | Out-Null; [IO.File]::WriteAllText(("$D\deep\file_{0:D2}.txt" -f $i), 'x') }
$ext = 'txt','pdf','docx','jpg','png','xlsx','zip','cs','mp3','json'
foreach ($n in 1000, 10000) { $dir = "$D\f$n"; if ((Get-ChildItem $dir).Count -ge $n) { continue }; for ($i = 0; $i -lt $n; $i++) { [IO.File]::WriteAllText(("$dir\file_{0:D7}.{1}" -f $i, $ext[$i % 10]), 'x') } }