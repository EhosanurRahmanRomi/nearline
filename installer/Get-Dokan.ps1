# Download the exact unmodified driver distributed in the Windows installer.
# This script never runs the MSI. It can be rerun to check a local copy.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$expected = '69ff8cb37bfec3a75921c85ffd1c6370b50a9ec4ecef2cf3a009d488dcbf5465'
$url = 'https://github.com/dokan-dev/dokany/releases/download/v2.3.1.1000/Dokan_x64.msi'
$folder = Join-Path $PSScriptRoot 'Extras'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$dest = Join-Path $folder 'Dokan_x64.msi'

function Assert-DokanInstaller([string]$Path) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $expected) {
        throw "Unexpected Dokan installer SHA-256 at $Path"
    }
    if ((Get-AuthenticodeSignature -LiteralPath $Path).Status -ne 'Valid') {
        throw "Could not validate the Dokan signature at $Path"
    }
}

if (Test-Path -LiteralPath $dest) {
    Assert-DokanInstaller $dest
} else {
    $temp = Join-Path $folder ("download-{0}.msi" -f [guid]::NewGuid())
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp
        Assert-DokanInstaller $temp
        Move-Item -LiteralPath $temp -Destination $dest
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}
Write-Output "Verified Dokan x64 v2.3.1.1000 at $dest"
