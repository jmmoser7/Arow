#Requires -Version 5.1
<#
.SYNOPSIS
  Set up the FluidX3D backend for AeroGH natively on Windows, using the GPU.

.DESCRIPTION
  This is the fast path. FluidX3D talks to the GPU through OpenCL, and on Windows that
  runtime ships inside the graphics driver, so nothing has to be installed for it. What is
  missing on a machine without Visual Studio is a C++ compiler, which this script supplies
  by unpacking w64devkit - a self-contained MinGW-w64 toolchain that needs no installer and
  no administrator.

  Prefer this over scripts\setup-fluidx3d-wsl.ps1. A build inside WSL cannot reach the GPU:
  the Nvidia WSL driver exposes CUDA but no OpenCL device, so the simulation falls back to
  the CPU and runs roughly an order of magnitude slower.

  Safe to re-run; each step is skipped when it is already done.
#>

param(
    [string]$FluidRoot = "$env:USERPROFILE\source\FluidX3D",
    [string]$ToolkitRoot = "$env:USERPROFILE\tools",
    [string]$W64DevkitVersion = "2.9.0"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$IniPath = Join-Path $env:APPDATA "AeroGH\engines.ini"
$CompilerPath = Join-Path $ToolkitRoot "w64devkit\bin\g++.exe"

function Write-Step($message) { Write-Host "`n==> $message" -ForegroundColor Cyan }

Write-Step "Checking for an OpenCL device"
# The loader lives in system32 once a graphics driver is installed. Enumerating through it
# is the only honest way to know a device exists; a driver version proves nothing.
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ClSetupProbe {
  [DllImport("OpenCL.dll")] public static extern int clGetPlatformIDs(uint n, [Out] IntPtr[] p, out uint found);
  [DllImport("OpenCL.dll")] public static extern int clGetDeviceIDs(IntPtr p, ulong t, uint n, [Out] IntPtr[] d, out uint found);
  [DllImport("OpenCL.dll")] public static extern int clGetDeviceInfo(IntPtr d, uint k, IntPtr size, StringBuilder v, out IntPtr written);
}
"@

$deviceCount = 0
try {
    $platforms = New-Object IntPtr[] 16
    $platformCount = 0
    $null = [ClSetupProbe]::clGetPlatformIDs(16, $platforms, [ref]$platformCount)
    for ($i = 0; $i -lt $platformCount; $i++) {
        $devices = New-Object IntPtr[] 16
        $found = 0
        if ([ClSetupProbe]::clGetDeviceIDs($platforms[$i], [uint64]4294967295, 16, $devices, [ref]$found) -ne 0) { continue }
        for ($j = 0; $j -lt $found; $j++) {
            $name = New-Object System.Text.StringBuilder 1024
            $written = [IntPtr]::Zero
            $null = [ClSetupProbe]::clGetDeviceInfo($devices[$j], 0x102B, [IntPtr]1024, $name, [ref]$written)
            Write-Host "  $($name.ToString().Trim())"
            $deviceCount++
        }
    }
}
catch {
    Write-Host "  OpenCL.dll could not be loaded." -ForegroundColor Yellow
}

if ($deviceCount -eq 0) {
    Write-Host "No OpenCL device found. Install your GPU vendor's Windows driver, then re-run." -ForegroundColor Red
    exit 1
}

Write-Step "Installing a C++ compiler (w64devkit)"
if (Test-Path $CompilerPath) {
    Write-Host "  Already present: $CompilerPath"
}
else {
    $archive = Join-Path $env:TEMP "w64devkit-x64-$W64DevkitVersion.7z.exe"
    $url = "https://github.com/skeeto/w64devkit/releases/download/v$W64DevkitVersion/w64devkit-x64-$W64DevkitVersion.7z.exe"

    if (-not (Test-Path $archive)) {
        Write-Host "  Downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
    }

    New-Item -ItemType Directory -Force -Path $ToolkitRoot | Out-Null
    Write-Host "  Extracting to $ToolkitRoot"
    & $archive -y "-o$ToolkitRoot" | Out-Null

    if (-not (Test-Path $CompilerPath)) {
        Write-Host "Extraction did not produce $CompilerPath." -ForegroundColor Red
        exit 1
    }
}
& $CompilerPath --version | Select-Object -First 1

Write-Step "Cloning FluidX3D"
if (Test-Path (Join-Path $FluidRoot "make.sh")) {
    Write-Host "  Already present: $FluidRoot"
}
else {
    git clone --depth 1 https://github.com/ProjectPhysX/FluidX3D $FluidRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

foreach ($marker in @("src\defines.hpp", "src\setup.cpp", "make.sh")) {
    if (-not (Test-Path (Join-Path $FluidRoot $marker))) {
        Write-Host "$FluidRoot is not a complete checkout: missing $marker" -ForegroundColor Red
        exit 1
    }
}

Write-Step "Pointing AeroGH at both"
New-Item -ItemType Directory -Force -Path (Split-Path $IniPath) | Out-Null
@"
# AeroGH engine locations
fluidx3d.root=$FluidRoot
fluidx3d.compiler=$CompilerPath
"@ | Set-Content -Path $IniPath -Encoding UTF8
Get-Content $IniPath | ForEach-Object { "  $_" }

Write-Host "`nFluidX3D is ready to build against the GPU." -ForegroundColor Green
Write-Host "In Grasshopper: Install Engines -> Engine=FluidX3D. It should report Build host NativeWindows."
Write-Host "The first solve of a given configuration compiles for about half a minute; after that the"
Write-Host "binary is cached beside the case and reused."
