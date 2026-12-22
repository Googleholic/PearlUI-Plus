# Tries the installer on a PC without PearUI (GitHub's build machine): install, start, install over it, remove.
param([Parameter(Mandatory)][string]$Installer, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'This would replace the PearUI on this PC. It is only for the build machine.' }
$Installer = (Resolve-Path $Installer).Path
$app = Join-Path $env:LOCALAPPDATA 'PearUI\app'
$exe = Join-Path $app 'PearUI.exe'
function Invoke-Setup($file, $arguments) {
    $p = Start-Process $file -ArgumentList $arguments -PassThru
    if (-not $p.WaitForExit(300000)) { throw "$file did not finish" }
    if ($p.ExitCode -ne 0) { throw "$file ended with $($p.ExitCode)" }
}
function Assert-Running($what) {
    Start-Sleep -Seconds 25
    $p = @(Get-Process PearUI -ErrorAction SilentlyContinue)
    $log = Join-Path $env:APPDATA 'PearUI\error.log'
    if ($p.Count -ne 1) { if (Test-Path $log) { Get-Content $log -Tail 40 }; throw "$what`: expected one PearUI, found $($p.Count)" }
    Write-Host "OK  $what (process $($p[0].Id), $([math]::Round($p[0].WorkingSet64 / 1MB)) MB)"
}

Invoke-Setup $Installer '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS='
$is = (Get-Item $exe).VersionInfo.FileVersion
if ($is -ne $Version) { throw "Installed $is, expected $Version" }
foreach ($f in 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'DOTNET-THIRD-PARTY-NOTICES.txt') { if (-not (Test-Path (Join-Path $app $f))) { throw "$f was not installed" } }
Write-Host "OK  installed $is"
Start-Process $exe -WorkingDirectory $app
Assert-Running 'it starts and stays up'
Invoke-Setup $Installer '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS= /restart=1'   # what the app's own update does
Assert-Running 'an update installs over it and starts it again'
Start-Process $exe -ArgumentList '--quit' -Wait
Start-Sleep -Seconds 5
Invoke-Setup (Join-Path $app 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
Start-Sleep -Seconds 5
if (Test-Path $exe) { throw 'PearUI.exe is still there after removing it' }
Write-Host 'OK  removed'
