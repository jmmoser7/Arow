# Reports what FluidX3dToolchain detects on this machine, by loading a built AeroGH.gha.
# Useful for checking the FluidX3D backend without opening Grasshopper.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tests\probe-fluidx3d.ps1 [path-to-AeroGH.gha]

param(
    [string]$Gha = "$PSScriptRoot\..\bin\Debug\net48\AeroGH.gha"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $Gha)) {
    Write-Error "No plugin at $Gha. Build it first: dotnet build AeroGH.csproj"
    exit 1
}

# The .gha is built against Grasshopper and RhinoCommon. Only engine types are touched
# here, but the loader still resolves them if a signature mentions one.
$nugetRoot = Join-Path $env:USERPROFILE ".nuget\packages"
$resolved = @{}
foreach ($package in @("grasshopper", "rhinocommon")) {
    $packageRoot = Join-Path $nugetRoot $package
    if (-not (Test-Path $packageRoot)) { continue }
    foreach ($version in Get-ChildItem $packageRoot -Directory) {
        foreach ($dll in Get-ChildItem (Join-Path $version.FullName "lib\net48") -Filter *.dll -ErrorAction SilentlyContinue) {
            if (-not $resolved.ContainsKey($dll.BaseName)) { $resolved[$dll.BaseName] = $dll.FullName }
        }
    }
}

$handler = [System.ResolveEventHandler] {
    param($sender, $eventArgs)
    $simple = (New-Object System.Reflection.AssemblyName($eventArgs.Name)).Name
    if ($resolved.ContainsKey($simple)) { return [Reflection.Assembly]::LoadFrom($resolved[$simple]) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($handler)

try {
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $Gha))

    $toolchainType = $assembly.GetType("AeroGH.Engines.FluidX3D.FluidX3dToolchain", $true)
    $toolchain = [Activator]::CreateInstance($toolchainType, $true)

    Write-Output "=== FluidX3D toolchain ==="
    Write-Output ($toolchainType.GetMethod("Describe").Invoke($toolchain, @()))

    $runtime = $toolchainType.GetProperty("Runtime").GetValue($toolchain)
    $runtimeType = $runtime.GetType()

    Write-Output ""
    Write-Output "=== Detected ==="
    foreach ($name in @("Host", "SourceRoot", "CompilerPath", "HasCompiler", "HasOpenCl", "IsUsable")) {
        Write-Output ("  {0,-13} {1}" -f $name, $runtimeType.GetProperty($name).GetValue($runtime))
    }

    $builderType = $assembly.GetType("AeroGH.Engines.FluidX3D.FluidX3dBuilder", $true)
    $hostKind = $runtimeType.GetProperty("Host").GetValue($runtime)
    Write-Output ("  {0,-13} {1}" -f "Binary", $builderType.GetMethod("BinaryNameFor").Invoke($null, @($hostKind)))
}
finally {
    [AppDomain]::CurrentDomain.remove_AssemblyResolve($handler)
}
