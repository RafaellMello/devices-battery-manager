# Builds the app and the installer.
#   .\build.ps1                 -> dist\DevicesBatteryManager-Setup-<versão>.exe
#   .\build.ps1 -Version 1.2.0
param([string]$Version = "1.1.0")

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$project = Join-Path $root "src\DevicesBatteryManager\DevicesBatteryManager.csproj"
$publish = Join-Path $root "publish"

# Self-contained single file: the PC does not need .NET installed.
# No single-file compression: it unpacks everything into RAM (~160 MB instead of ~80 MB);
# the installer is compressed anyway.
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:Version=$Version `
    -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou" }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup não encontrado. Instale com: winget install JRSoftware.InnoSetup" }

& $iscc "/DAppVersion=$Version" (Join-Path $root "installer\DevicesBatteryManager.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC falhou" }

Get-ChildItem (Join-Path $root "dist") -Filter *.exe | Select-Object Name, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
