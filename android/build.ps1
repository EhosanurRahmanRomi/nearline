[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Jdk,
    [Parameter(Mandatory)][string]$PlatformJar,
    [Parameter(Mandatory)][string]$BuildTools,
    [Parameter(Mandatory)][string]$Out,
    [string]$KeyStore,
    [string]$KeyAlias = 'nearline'
)

$ErrorActionPreference = 'Stop'
$jdkBin = Join-Path (Resolve-Path -LiteralPath $Jdk).Path 'bin'
$PlatformJar = (Resolve-Path -LiteralPath $PlatformJar).Path
$BuildTools = (Resolve-Path -LiteralPath $BuildTools).Path
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$scratch = Join-Path $PSScriptRoot ('.build\' + [Guid]::NewGuid().ToString('N'))
$classes = Join-Path $scratch 'classes'
$generated = Join-Path $scratch 'generated'
$dex = Join-Path $scratch 'dex'
New-Item -ItemType Directory -Force -Path $classes,$generated,$dex,(Split-Path -Parent $Out) | Out-Null

function Invoke-BuildTool ([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path -Leaf $Program) exited with code $LASTEXITCODE." }
}

$aapt = Join-Path $BuildTools 'aapt2.exe'
$java = Join-Path $jdkBin 'java.exe'
$resources = Join-Path $scratch 'resources.zip'
$base = Join-Path $scratch 'base.apk'
$aligned = Join-Path $scratch 'aligned.apk'
Invoke-BuildTool $aapt @('compile','--dir',(Join-Path $PSScriptRoot 'res'),'-o',$resources)
Invoke-BuildTool $aapt @('link','-o',$base,'-I',$PlatformJar,'--manifest',(Join-Path $PSScriptRoot 'AndroidManifest.xml'),'--java',$generated,$resources)
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src'),$generated -Recurse -Filter '*.java' | ForEach-Object FullName)
Invoke-BuildTool (Join-Path $jdkBin 'javac.exe') (@('--release','8','-encoding','UTF-8','-cp',$PlatformJar,'-d',$classes) + $sources)
$bytecode = @(Get-ChildItem -LiteralPath $classes -Recurse -Filter '*.class' | ForEach-Object FullName)
Invoke-BuildTool $java (@('-cp',(Join-Path $BuildTools 'lib\d8.jar'),'com.android.tools.r8.D8','--min-api','29','--lib',$PlatformJar,'--output',$dex) + $bytecode)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$apk = [IO.Compression.ZipFile]::Open($base, [IO.Compression.ZipArchiveMode]::Update)
try {
    foreach ($file in Get-ChildItem -LiteralPath $dex -Filter 'classes*.dex') {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($apk,$file.FullName,$file.Name) | Out-Null
    }
} finally { $apk.Dispose() }
Invoke-BuildTool (Join-Path $BuildTools 'zipalign.exe') @('-f','4',$base,$aligned)
if ($KeyStore) {
    if (-not $env:NEARLINE_APK_PASSWORD) { throw 'Set NEARLINE_APK_PASSWORD to the signing keystore password.' }
    Invoke-BuildTool $java @('-jar',(Join-Path $BuildTools 'lib\apksigner.jar'),'sign','--ks',$KeyStore,'--ks-key-alias',$KeyAlias,
        '--ks-pass','env:NEARLINE_APK_PASSWORD','--key-pass','env:NEARLINE_APK_PASSWORD','--out',$Out,$aligned)
    Invoke-BuildTool $java @('-jar',(Join-Path $BuildTools 'lib\apksigner.jar'),'verify','--min-sdk-version','29','--verbose',$Out)
    if (Test-Path -LiteralPath ($Out + '.idsig')) { Remove-Item -LiteralPath ($Out + '.idsig') }
} else {
    Copy-Item -LiteralPath $aligned -Destination $Out -Force
}
Get-Item -LiteralPath $Out
