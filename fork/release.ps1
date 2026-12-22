# Builds the installer other people download: dist\PearUI-Setup-<version>.exe. The "Fork release" workflow on GitHub runs this.
#   powershell -ExecutionPolicy Bypass -File fork\release.ps1 -Version 1.6.9.1
# The version is the original release this is based on, and a count of our own after it.
# Needs what fork\install.ps1 needs, and Inno Setup 6.
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$Version, [string]$Repo = 'Googleholic/PearlUI-Plus')

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root 'dist\release'

$iscc = @("$env:ProgramFiles\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found.' }

& (Join-Path $root 'native\PearHook\build.ps1')
& (Join-Path $root 'native\PearGlass\build.ps1')
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $root 'src\PearUI\PearUI.csproj') -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true `
    -p:Version=$Version -p:PearUIVersionLocked=true -p:PearUIForkRelease=$Repo -p:DebugType=none -p:DebugSymbols=false -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

$built = (Get-Item (Join-Path $publish 'PearUI.exe')).VersionInfo.FileVersion
if ($built -ne $Version) { throw "Asked for $Version but PearUI.exe is $built." }
if (-not (Test-Path (Join-Path $publish 'PearGlass64.dll'))) { throw 'PearGlass64.dll is missing from the build.' }

# Nothing in it may say where on this PC it was built. Text in a program is stored in one-byte or two-byte letters.
foreach ($file in Get-ChildItem $publish -Recurse -File -Include 'Pear*.dll', 'Pear*.exe', 'Pear*.json') {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    foreach ($text in [Text.Encoding]::GetEncoding(28591).GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)) {
        if ($text.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($file.Name) contains the folder it was built in ($root)." }
    }
}

$owner = $Repo.Split('/')[0]
& $iscc "/DAppVersion=$Version" "/DAppVersionNumeric=$Version" "/DSourceDir=$publish" "/DPublisher=$owner" "/DDisplayName=PearlUI+" (Join-Path $root 'installer\PearUI.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
Write-Host "Built dist\PearUI-Setup-$Version.exe" -ForegroundColor Green
