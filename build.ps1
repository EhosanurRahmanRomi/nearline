#!/usr/bin/env pwsh
# Run from a source checkout. No installation, network reconfiguration or publishing.
[CmdletBinding()]
param(
    [switch]$Test,
    [switch]$ExplorerTests,
    [switch]$Screenshots,
    [switch]$Installer,
    [switch]$Portable,
    [string]$Iscc = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'The Windows solution requires Windows. For Android, run android/build.ps1.' }
function Invoke-NearlineTool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool exited with code $LASTEXITCODE." }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    Invoke-NearlineTool dotnet @('build', 'Nearline.slnx', '-c', 'Release')
    $runs = @()
    if ($Test) { $runs += 'CoreChecks', 'tests', 'tools/DriveBench' }
    if ($ExplorerTests) { $runs += 'DriveChecks/ui', 'DriveChecks/qa' }
    if ($Screenshots) { $runs += 'tools/Showcase' }
    foreach ($project in $runs) {
        Invoke-NearlineTool dotnet @('run', '--project', $project, '-c', 'Release', '--no-build')
    }
    if ($Portable) {
        $version = ([xml](Get-Content -Raw Nearline.Desktop/Nearline.Desktop.csproj)).Project.PropertyGroup.Version
        $stage = Join-Path $PSScriptRoot ('artifacts/portable-' + [guid]::NewGuid().ToString('N'))
        Invoke-NearlineTool dotnet @('publish', 'Nearline.Desktop/Nearline.Desktop.csproj',
            '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true', '-p:DebugSymbols=false', '-p:DebugType=none', '-o', $stage)
        $file = "Nearline-$version-win-x64.exe"
        Rename-Item -LiteralPath (Join-Path $stage 'Nearline.exe') -NewName $file
        $exe = Join-Path $stage $file
        if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -ne "$version.0") {
            throw 'Unexpected version in the portable executable.'
        }
        $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $file" | Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Encoding ascii
        Write-Output "Built $exe"
        Write-Output "SHA-256 $hash"
    }
    if ($Installer) {
        $compiler = (Get-Command -Name $Iscc -CommandType Application -ErrorAction Stop).Source
        $version = ([xml](Get-Content -Raw Nearline.Desktop/Nearline.Desktop.csproj)).Project.PropertyGroup.Version
        $definition = '#define ProductVersion "' + $version + '"'
        if (!(Get-Content installer/Nearline.iss).Contains($definition)) {
            throw 'Set the same product version in the desktop project and installer.'
        }
        & ./installer/Get-Dokan.ps1
        # Isolate the payload so a stale or unrelated file cannot enter the installer.
        $stage = Join-Path $PSScriptRoot ('artifacts/windows-' + [guid]::NewGuid().ToString('N'))
        $payload = Join-Path $stage 'publish'
        Invoke-NearlineTool dotnet @('publish', 'Nearline.Desktop/Nearline.Desktop.csproj',
            '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:DebugSymbols=false', '-p:DebugType=none', '-o', $payload)
        Invoke-NearlineTool $compiler @('/Q', "/DPublishDir=$payload", "/O$stage", 'installer/Nearline.iss')
        $exe = Join-Path $stage 'Nearline-Setup-x64.exe'
        if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion.Trim() -ne $version) {
            throw 'Unexpected version in the setup executable.'
        }
        $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  Nearline-Setup-x64.exe" | Set-Content -Path (Join-Path $stage 'SHA256SUMS.txt') -Encoding ascii
        Write-Output "Built $exe"
        Write-Output "SHA-256 $hash"
    }
} finally {
    Pop-Location
}
