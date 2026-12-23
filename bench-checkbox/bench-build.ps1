param([string]$Log, [ValidateSet('arm64','x64')][string]$Platform = 'x64', [switch]$Restore)
$ErrorActionPreference = 'Continue'
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$env:PATH = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer;' + $env:PATH
Import-Module 'C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\Microsoft.VisualStudio.DevShell.dll'
Enter-VsDevShell -VsInstallPath 'C:\Program Files\Microsoft Visual Studio\18\Community' -SkipAutomaticLocation -DevCmdArguments "-arch=$Platform -host_arch=$Platform" | Out-Null
$repo = Split-Path $PSScriptRoot
$env:NUGET_PACKAGES = "$repo\.nugetcache"
"=== head $(git -C $repo rev-parse HEAD)" | Out-File $Log -Encoding utf8
"=== restore $(Get-Date -Format o)" | Out-File $Log -Append -Encoding utf8
if ($Restore) { msbuild "$repo\Files.slnx" -t:Restore -p:Platform=$Platform -p:Configuration=Release -p:PublishReadyToRun=true -v:quiet -nologo *>> $Log }
"=== restore exit $LASTEXITCODE" | Out-File $Log -Append -Encoding utf8
"=== build $(Get-Date -Format o)" | Out-File $Log -Append -Encoding utf8
msbuild -m:2 "$repo\src\Files.App\Files.App.csproj" -t:Build -p:Configuration=Release -p:Platform=$Platform -p:AppxBundle=Never -p:GenerateAppxPackageOnBuild=false -v:quiet -nologo *>> $Log
"=== build exit $LASTEXITCODE $(Get-Date -Format o)" | Out-File $Log -Append -Encoding utf8

