# Builds this fork and installs it over the PearUI on this PC. Settings (%APPDATA%\PearUI) are not touched.
#   powershell -ExecutionPolicy Bypass -File fork\install.ps1 [-BuildOnly]
# The official app is copied to dist\backup the first time; fork\install.ps1 -Restore puts it back.
param([switch]$BuildOnly, [switch]$Restore)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root 'dist\publish'
$backup  = Join-Path $root 'dist\backup'
$app     = Join-Path $env:LOCALAPPDATA 'PearUI\app'
$exe     = Join-Path $app 'PearUI.exe'
$new     = "$app.new"   # the build is made ready here, then changes places with $app
$old     = "$app.old"
$keep    = 'unins000.exe', 'unins000.dat', 'aliases.doskey', 'configure.ps1', 'PearUI.ico'   # written by the installer, not by the build

function Copy-Mirror($from, $to, [string[]]$exclude = @()) {
    $a = @($from, $to, '/MIR', '/R:5', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    if ($exclude) { $a += '/XF'; $a += $exclude }
    robocopy @a | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying to $to failed (robocopy $LASTEXITCODE)." }
    $global:LASTEXITCODE = 0
}

# Changes $to for $from in two renames, so it is never part old and part new. False when a program holds the folder: then nothing has changed.
function Switch-Folder($from, $to, $aside) {
    if (Test-Path $aside) { Remove-Item $aside -Recurse -Force }
    try { [IO.Directory]::Move($to, $aside) } catch { return $false }
    try { [IO.Directory]::Move($from, $to) } catch { [IO.Directory]::Move($aside, $to); return $false }
    Remove-Item $aside -Recurse -Force -ErrorAction SilentlyContinue
    return $true
}

function Stop-PearUI {
    if ((Test-Path $exe) -and (Get-Process PearUI -ErrorAction SilentlyContinue)) {
        Start-Process $exe -ArgumentList '--quit' -Wait -WindowStyle Hidden
        for ($i = 0; $i -lt 40 -and (Get-Process PearUI -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
        if (Get-Process PearUI -ErrorAction SilentlyContinue) { throw 'PearUI did not quit. Nothing was changed.' }
    }
}

if ($Restore) {
    if (-not (Test-Path (Join-Path $backup 'PearUI.exe'))) { throw 'There is no backup to restore.' }
    Stop-PearUI
    try { Copy-Mirror $backup $app }
    finally { if (Test-Path $exe) { Start-Process $exe -WorkingDirectory $app } }
    Write-Host "Restored PearUI $((Get-Item $exe).VersionInfo.ProductVersion)" -ForegroundColor Green
    return
}

Write-Host '==> Building' -ForegroundColor Cyan
& (Join-Path $root 'native\PearHook\build.ps1')
& (Join-Path $root 'native\PearGlass\build.ps1')
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
& $dotnet publish (Join-Path $root 'src\PearUI\PearUI.csproj') -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o $publish --nologo -v minimal
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $publish 'PearUI.exe'))) { throw 'The build failed. The installed PearUI was not changed.' }
if ($BuildOnly) { Write-Host "Built $publish" -ForegroundColor Green; return }

Write-Host '==> Installing' -ForegroundColor Cyan
if (-not (Test-Path $app) -and (Test-Path $old)) { [IO.Directory]::Move($old, $app) }   # the PC went off between the two renames
Copy-Mirror $publish $new   # the slow part, while PearUI still runs
Stop-PearUI
try {
    # Only the first time: the backup is the official app, and must not be replaced by an earlier build of ours.
    if ((Test-Path $exe) -and -not (Test-Path (Join-Path $backup 'PearUI.exe'))) { Copy-Mirror $app $backup }
    $done = $false
    if (Test-Path $app) {
        foreach ($name in $keep) { $file = Join-Path $app $name; if (Test-Path $file) { Copy-Item $file $new -Force } }
        $done = Switch-Folder $new $app $old
    }
    if (-not $done) { Copy-Mirror $publish $app $keep }   # the first install, or a program (a Command Prompt, say) is using the folder: copy over it
}
catch { throw "$($_.Exception.Message) The installed PearUI may be part old and part new: run this again, or fork\install.ps1 -Restore for the official one." }
finally {
    if (Test-Path $exe) { Start-Process $exe -WorkingDirectory $app }   # the taskbar is hidden without it, so always start again
    if (Test-Path $new) { Remove-Item $new -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host "Installed PearUI $((Get-Item $exe).VersionInfo.ProductVersion)" -ForegroundColor Green
