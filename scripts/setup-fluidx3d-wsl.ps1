#Requires -Version 5.1
<#
.SYNOPSIS
  Finish FluidX3D backend setup for AeroGH after WSL reboot.

.DESCRIPTION
  Assumes:
    - WSL + Ubuntu 24.04 are installed (winget / wsl --install)
    - FluidX3D is cloned at C:\Users\jmoser\source\FluidX3D
    - %APPDATA%\AeroGH\engines.ini points fluidx3d.root at that clone

  Run this in an elevated PowerShell AFTER rebooting so VirtualMachinePlatform is active.
#>

$ErrorActionPreference = "Stop"
$FluidRoot = "C:\Users\jmoser\source\FluidX3D"
$IniPath = Join-Path $env:APPDATA "AeroGH\engines.ini"

function Write-Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }

Write-Step "Checking WSL"
$wslPing = & wsl.exe -e true 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host "WSL is not usable yet (exit $LASTEXITCODE)." -ForegroundColor Red
    Write-Host "If you just installed it, reboot, then re-run this script."
    Write-Host "Detail: $wslPing"
    exit 1
}

Write-Step "Listing distributions"
& wsl.exe -l -v

# If no distro is registered yet, try to finish Ubuntu first-run as root.
$listFile = Join-Path $env:TEMP "wsl-list-setup.txt"
cmd /c "wsl -l -q > `"$listFile`" 2>&1"
$listText = [IO.File]::ReadAllText($listFile, [Text.Encoding]::Unicode)
if ($listText -match "no installed distributions" -or [string]::IsNullOrWhiteSpace($listText.Trim())) {
    Write-Step "No distro registered — finishing Ubuntu install"
    $ubuntu = Get-Command ubuntu2404.exe -ErrorAction SilentlyContinue
    if (-not $ubuntu) { $ubuntu = Get-Command ubuntu.exe -ErrorAction SilentlyContinue }
    if (-not $ubuntu) {
        Write-Host "Ubuntu launcher not found. Install with: winget install Canonical.Ubuntu.2404" -ForegroundColor Red
        exit 1
    }
    & $ubuntu.Source install --root
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Ubuntu install --root failed (exit $LASTEXITCODE)." -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

Write-Step "Installing build tools + OpenCL inside Ubuntu"
# Run as root so we do not need an interactive sudo password on a fresh distro.
# NVIDIA OpenCL is not usable inside WSL (Windows driver exposes CUDA, not a Linux ICD),
# so PoCL provides a CPU OpenCL device that FluidX3D can actually run on.
$apt = @'
set -e
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y g++ make git ocl-icd-opencl-dev clinfo pciutils pocl-opencl-icd
echo "--- g++ ---"
g++ --version | head -n 1
echo "--- OpenCL loader ---"
ls /usr/lib/x86_64-linux-gnu/libOpenCL.so* 2>/dev/null | head -n 3 || true
echo "--- clinfo --list ---"
clinfo --list || clinfo | grep -i "Device Name" | head -n 8 || true
'@

& wsl.exe -u root -- bash -lc $apt
if ($LASTEXITCODE -ne 0) {
    Write-Host "Package install failed (exit $LASTEXITCODE)." -ForegroundColor Red
    exit $LASTEXITCODE
}

Write-Step "Verifying FluidX3D source tree"
$markers = @(
    (Join-Path $FluidRoot "src\defines.hpp"),
    (Join-Path $FluidRoot "src\setup.cpp"),
    (Join-Path $FluidRoot "make.sh")
)
foreach ($m in $markers) {
    if (-not (Test-Path $m)) {
        Write-Host "Missing FluidX3D marker: $m" -ForegroundColor Red
        Write-Host "Clone with: git clone https://github.com/ProjectPhysX/FluidX3D `"$FluidRoot`""
        exit 1
    }
}
Write-Host "OK: $FluidRoot"

Write-Step "Writing AeroGH engines.ini"
New-Item -ItemType Directory -Force -Path (Split-Path $IniPath) | Out-Null
@"
# AeroGH engine locations
fluidx3d.root=$FluidRoot
"@ | Set-Content -Path $IniPath -Encoding UTF8
Get-Content $IniPath

Write-Step "Smoke-test: can WSL see the FluidX3D tree?"
# Prefer the /mnt/c path AeroGH uses; avoid double-prefix from wslpath on some hosts.
$wslPath = "/mnt/c/Users/jmoser/source/FluidX3D"
Write-Host "WSL path: $wslPath"
& wsl.exe bash -lc "test -f '$wslPath/make.sh' && echo make.sh_OK && g++ --version | head -n 1"

Write-Step "Normalize make.sh line endings (Windows clones ship CRLF)"
& wsl.exe bash -lc "sed -i 's/\r$//' '$wslPath/make.sh' '$wslPath/makefile' && chmod +x '$wslPath/make.sh'"

Write-Host "`nFluidX3D backend prerequisites are in place." -ForegroundColor Green
Write-Host "In Grasshopper: Install Engines -> Engine=FluidX3D (Source Path optional if engines.ini is set)."
Write-Host "AeroGH compiles FluidX3D per case on first run; that first build can take a few minutes."
Write-Host "Note: runs use PoCL CPU OpenCL in WSL (NVIDIA OpenCL is not available under WSL)."
