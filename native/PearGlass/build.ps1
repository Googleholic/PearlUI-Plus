# Builds PearGlass64.dll (draws the glass behind PearUI's menus, see PearGlass.cpp) into native\PearGlass\out.
# Needs the same tools as native\PearHook\build.ps1.
#
#   powershell -ExecutionPolicy Bypass -File native\PearGlass\build.ps1 [-OutDir path]

param([string]$OutDir)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $OutDir) { $OutDir = Join-Path $here 'out' }
New-Item -ItemType Directory -Force $OutDir | Out-Null

# Find vcvars64.bat through vswhere, which both Build Tools and a full Visual Studio install.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio Build Tools were not found. See the top of this file for the install command.' }
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'The C++ tools are missing. Install the "Desktop development with C++" workload.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$obj = Join-Path $OutDir 'obj'
New-Item -ItemType Directory -Force $obj | Out-Null

# The shaders are compiled into headers first. /MT: no separate C++ runtime has to be installed.
$shaders = (@(@('Full', 'vs_5_0'), @('Blur', 'ps_5_0'), @('Draw', 'ps_5_0'), @('Differs', 'ps_5_0')) | ForEach-Object {
    "fxc /nologo /O3 /WX /T $($_[1]) /E $($_[0]) /Fh `"$obj\$($_[0]).h`" `"$here\PearGlass.hlsl`" >nul"
}) -join ' && '
$compile = "`"$vcvars`" >nul && $shaders && cl /nologo /utf-8 /std:c++17 /LD /MT /O2 /W4 /WX /EHsc /DUNICODE /D_UNICODE /I`"$obj`" /Fo`"$obj\\`" /Fe`"$OutDir\PearGlass64.dll`" `"$here\PearGlass.cpp`" /link d3d11.lib dxgi.lib dxguid.lib /DYNAMICBASE /NXCOMPAT /Brepro /OPT:REF /OPT:ICF"
cmd /c $compile
if ($LASTEXITCODE -ne 0) { throw 'Compiling PearGlass failed.' }
Write-Host "Built $OutDir\PearGlass64.dll ($([math]::Round((Get-Item "$OutDir\PearGlass64.dll").Length / 1KB, 1)) KB)" -ForegroundColor Green
