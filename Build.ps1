# Build and verify a self-contained per-user Windows installer.
[CmdletBinding()]
param(
    [string]$FfmpegZip,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl,
    [string]$SignToolPath,
    [string]$AzureDlib,
    [string]$AzureMetadata
)
$ErrorActionPreference = 'Stop'
$sign = @{}
foreach ($k in 'CertificateThumbprint','TimestampUrl','SignToolPath','AzureDlib','AzureMetadata') {
    if ($PSBoundParameters.ContainsKey($k)) { $sign[$k] = $PSBoundParameters[$k] }
}
$project = Join-Path $PSScriptRoot 'src\Viktor.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+(\.\d+)?$') { throw 'Expected a major.minor or major.minor.patch version.' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$cache = Join-Path $PSScriptRoot '.cache'
$null = New-Item -ItemType Directory -Force -Path $cache
$file = 'ffmpeg-9.1-essentials_build.zip'
$expected = 'B9BBBB3ACECE000CBEEC994F856649354E52C773807841E78908374B24D658FD'
if (!$FfmpegZip) {
    $FfmpegZip = Join-Path $cache $file
    if (!(Test-Path -LiteralPath $FfmpegZip -PathType Leaf)) {
        $partial = Join-Path $cache ([Guid]::NewGuid().ToString('N') + '.download')
        try {
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -UseBasicParsing -Uri "https://www.gyan.dev/ffmpeg/builds/packages/$file" -OutFile $partial
            if ((Get-FileHash $partial).Hash -ne $expected) { throw 'FFmpeg archive checksum mismatch.' }
            [IO.File]::Move($partial, $FfmpegZip)
        } finally { if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial } }
    }
}
$FfmpegZip = (Get-Item -LiteralPath $FfmpegZip).FullName
if ((Get-FileHash -LiteralPath $FfmpegZip).Hash -ne $expected) { throw 'FFmpeg archive checksum mismatch.' }
# A fresh staging directory keeps previous releases and stray files out of the installer.
$publish = Join-Path $cache ('app-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $publish
try {
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw 'Application build failed.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($FfmpegZip)
    try {
        $entry = $zip.GetEntry('ffmpeg-9.1-essentials_build/bin/ffmpeg.exe')
        if (!$entry) { throw 'Missing FFmpeg encoder.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $publish 'ffmpeg.exe'))
    } finally { $zip.Dispose() }
    if ((Get-FileHash (Join-Path $publish 'ffmpeg.exe')).Hash -ne 'ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07') { throw 'Unexpected encoder digest.' }
    $notices = Join-Path $publish 'Notices'
    $null = New-Item -ItemType Directory -Path $notices
    Copy-Item (Join-Path $PSScriptRoot 'third-party\*.txt') $notices
    Copy-Item (Join-Path $PSScriptRoot 'LICENSE') (Join-Path $notices 'TimeLapse-MIT.txt')
    Copy-Item (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md') $notices
    Copy-Item (Join-Path $PSScriptRoot 'README.md') $publish
    $dest = Join-Path $PSScriptRoot "dist\ViktorTimeLapse-$version-Setup.exe"
    & (Join-Path $PSScriptRoot 'package.ps1') -SourceDirectory $publish -OutputPath $dest -Verify @sign
    # Keep the verified encoder for the local, camera-free integration tests.
    Copy-Item (Join-Path $publish 'ffmpeg.exe') (Join-Path $cache 'ffmpeg.exe') -Force
} finally {
    $item = Get-Item -LiteralPath $publish
    if ($item.Parent.FullName -eq (Get-Item -LiteralPath $cache).FullName -and $item.Name -match '^app-[a-f0-9]{32}$' -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}
