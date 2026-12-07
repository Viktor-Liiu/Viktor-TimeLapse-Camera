param(
  [string]$SourceDirectory = (Join-Path $PSScriptRoot 'publish'),
  [string]$OutputPath,
  [switch]$Verify,
  [string]$CertificateThumbprint,
  [string]$TimestampUrl,
  [string]$SignToolPath,
  [string]$AzureDlib,
  [string]$AzureMetadata
)
$ErrorActionPreference = 'Stop'
$cloud = $PSBoundParameters.ContainsKey('AzureDlib') -or $PSBoundParameters.ContainsKey('AzureMetadata')
$signing = $cloud -or $PSBoundParameters.ContainsKey('CertificateThumbprint') -or $PSBoundParameters.ContainsKey('TimestampUrl') -or $PSBoundParameters.ContainsKey('SignToolPath')
if ($signing) {
  if ($cloud) {
    if ($PSBoundParameters.ContainsKey('CertificateThumbprint') -or $PSBoundParameters.ContainsKey('TimestampUrl')) { throw 'Select either Azure Artifact Signing or local certificate signing.' }
    if (!$AzureDlib -or !$AzureMetadata -or !(Test-Path -LiteralPath $AzureDlib -PathType Leaf) -or !(Test-Path -LiteralPath $AzureMetadata -PathType Leaf) -or [IO.Path]::GetFileName($AzureDlib) -ne 'Azure.CodeSigning.Dlib.dll') { throw 'Pass both -AzureDlib and -AzureMetadata for Azure Artifact Signing.' }
    $AzureDlib = (Get-Item -LiteralPath $AzureDlib).FullName
    $AzureMetadata = (Get-Item -LiteralPath $AzureMetadata).FullName
    $metadata = Get-Content -LiteralPath $AzureMetadata -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($metadata.Endpoint -notmatch '^https://[a-z0-9-]+\.codesigning\.azure\.net/?$' -or !$metadata.CodeSigningAccountName -or !$metadata.CertificateProfileName) { throw 'Check the Azure signing endpoint, account name and certificate profile in your metadata JSON.' }
  } else {
  $CertificateThumbprint = ($CertificateThumbprint -replace '\s', '').ToUpperInvariant()
  if ($CertificateThumbprint -cnotmatch '\A[0-9A-F]{40}\z') { throw 'Specify -CertificateThumbprint with the exact 40-hex-digit SHA-1 thumbprint of the code-signing certificate in CurrentUser\My.' }
  [uri]$tsa = $null
  if (![uri]::TryCreate($TimestampUrl, [UriKind]::Absolute, [ref]$tsa) -or $tsa.Scheme -ne 'https' -or !$tsa.Host -or $tsa.UserInfo -or $tsa.Fragment -or $TimestampUrl -match '[\s"]') {
    throw 'Specify -TimestampUrl with the HTTPS URL of an RFC 3161 timestamp server.'
  }
  }
  if ($PSBoundParameters.ContainsKey('SignToolPath')) {
    if (!$SignToolPath -or !(Test-Path -LiteralPath $SignToolPath -PathType Leaf) -or [IO.Path]::GetFileName($SignToolPath) -ne 'signtool.exe') { throw 'Specify -SignToolPath with the path to signtool.exe.' }
    $SignToolPath = (Get-Item -LiteralPath $SignToolPath).FullName
  } else {
    $kits = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
    $SignToolPath = Get-ChildItem -Path "$kits\*\x64\signtool.exe" -File -ErrorAction SilentlyContinue |
      Where-Object { $_.Directory.Parent.Name -match '^\d+(\.\d+){1,3}$' } |
      Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
      Select-Object -First 1 -ExpandProperty FullName
    if (!$SignToolPath) { $SignToolPath = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }
    if (!$SignToolPath) { throw 'Install Windows SDK SignTool or supply -SignToolPath.' }
  }
}
function Sign-StagedFile([string]$Path) {
  $file = Get-Item -LiteralPath $Path
  if (!$signing -or $file.DirectoryName -ne $stage -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Signing is restricted to the private staging directory.' }
  # /s My without /sm selects the current user's personal store. Do not use /a.
  if ($cloud) {
    & $SignToolPath sign /fd SHA256 /tr 'http://timestamp.acs.microsoft.com' /td SHA256 /dlib $AzureDlib /dmdf $AzureMetadata $file.FullName
  } else {
    & $SignToolPath sign /sha1 $CertificateThumbprint /s My /fd SHA256 /tr $TimestampUrl /td SHA256 $file.FullName
  }
  if ($LASTEXITCODE -ne 0) { throw "Authenticode signing or timestamping failed for $($file.Name)." }
  & $SignToolPath verify /pa /tw $file.FullName
  if ($LASTEXITCODE -ne 0) { throw "Authenticode verification failed for $($file.Name)." }
}
$root = (Get-Item -LiteralPath $SourceDirectory).FullName.TrimEnd('\')
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\Viktor.csproj') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+(\.\d+)?$') { throw 'Invalid application version' }
$parsed = [version]$version
$numeric = '{0}.{1}.{2}.0' -f $parsed.Major,$parsed.Minor,[Math]::Max(0,$parsed.Build)
if (!$OutputPath) { $OutputPath = Join-Path $PSScriptRoot "dist\ViktorTimeLapse-$version-Setup.exe" }
$dest = [IO.Path]::GetFullPath($OutputPath)
$installer = Join-Path $PSScriptRoot 'installer'
$build = Join-Path $installer 'build'
$icon = Join-Path $PSScriptRoot 'src\Camera.ico'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$null = New-Item -Type Directory -Force -Path $build
$null = New-Item -Type Directory -Force -Path (Split-Path -Parent $dest)
if ($dest.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Installer output must be outside the publish directory.' }
foreach ($file in 'ViktorTimeLapse.exe','ffmpeg.exe') {
  if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) { throw "Missing $file" }
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = $null
$setup = $dest
try {
if ($signing) {
  # Never sign in the input tree, even when it points at an installed application.
  $stagePath = Join-Path $build ('sign-' + [guid]::NewGuid().ToString('N'))
  if ($stagePath.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Signing stage must be outside the source directory.' }
  $stage = (New-Item -ItemType Directory -Path $stagePath).FullName
  $build = $stage
  $setup = Join-Path $stage "ViktorTimeLapse-$version-Setup.exe"
  $stagedApp = Join-Path $stage 'ViktorTimeLapse.exe'
  [IO.File]::Copy((Join-Path $root 'ViktorTimeLapse.exe'), $stagedApp, $false)
  [IO.File]::SetAttributes($stagedApp, [IO.FileAttributes]::Normal)
  Sign-StagedFile $stagedApp
}
$zip = Join-Path $build 'payload.zip'
$table = Join-Path $build 'catalog.txt'
$uninstall = Join-Path $build 'Uninstall.exe'
$entries = New-Object 'System.Collections.Generic.List[string]'
$files = Get-ChildItem -LiteralPath $root -File -Recurse -Force
foreach ($f in $files) {
  $path = $f.FullName.Substring($root.Length + 1).Replace('\','/')
  if ($path -eq 'Uninstall.exe') {throw 'Unexpected Uninstall.exe in publish directory.'}
  $payloadFile = if ($signing -and $path -eq 'ViktorTimeLapse.exe') { $stagedApp } else { $f.FullName }
  $entries.Add((Get-FileHash -LiteralPath $payloadFile -Algorithm SHA256).Hash + ' ' + $path)
}
[IO.File]::WriteAllLines($table, $entries, (New-Object Text.UTF8Encoding($false)))
$options = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',"/win32icon:$icon",'/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll',"/resource:$table,catalog")
$code = Join-Path $installer 'Setup.cs'
$versionCode = Join-Path $build 'BuildVersion.cs'
[IO.File]::WriteAllText($versionCode, ('internal static class BuildVersion { internal const string Display="' + $version + '"; internal const string Assembly="' + $numeric + '"; }'))
& $compiler @options '/define:REMOVE' "/out:$uninstall" $code $versionCode
if ($LASTEXITCODE -ne 0) { throw 'Uninstaller compilation failed.' }
if ($signing) { Sign-StagedFile $uninstall }
$entries.Add((Get-FileHash -LiteralPath $uninstall -Algorithm SHA256).Hash + ' Uninstall.exe')
[IO.File]::WriteAllLines($table, $entries, (New-Object Text.UTF8Encoding($false)))
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
  foreach ($f in $files) {
    $path = $f.FullName.Substring($root.Length + 1).Replace('\','/')
    $payloadFile = if ($signing -and $path -eq 'ViktorTimeLapse.exe') { $stagedApp } else { $f.FullName }
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $payloadFile, $path, [IO.Compression.CompressionLevel]::Optimal)
  }
  [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $uninstall, 'Uninstall.exe')
} finally { $archive.Dispose() }
& $compiler @options "/resource:$zip,payload" "/out:$setup" $code $versionCode
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
if ($signing) { Sign-StagedFile $setup }
if ($Verify) {
  $verifyRoot = Join-Path $build ('verify-' + [guid]::NewGuid().ToString('N'))
  $process = Start-Process -FilePath $setup -ArgumentList @('/verify', ('"' + $verifyRoot + '"')) -WindowStyle Hidden -PassThru -Wait
  if ($process.ExitCode -ne 0) { throw "Setup verification failed ($($process.ExitCode))." }
  if (@(Get-ChildItem -LiteralPath $verifyRoot -File -Recurse -Force).Count -ne $entries.Count) { throw 'File count mismatch' }
  foreach ($line in $entries) {
    $file = Join-Path $verifyRoot $line.Substring(65)
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $line.Substring(0,64)) { throw "Hash mismatch: $file" }
  }
  Write-Output "Verified extraction and hashes of $($entries.Count) files."
  $resolved = (Get-Item -LiteralPath $verifyRoot).FullName
  if ((Split-Path -Parent $resolved) -ne (Get-Item -LiteralPath $build).FullName -or (Split-Path -Leaf $resolved) -notmatch '^verify-[0-9a-f]{32}$') { throw 'Unsafe temporary extraction path' }
  Remove-Item -LiteralPath $resolved -Recurse -Force
}
if ($signing) { [IO.File]::Copy($setup, $dest, $true) }
Get-FileHash -LiteralPath $dest -Algorithm SHA256 | Format-List
} finally {
  if ($stage -and (Test-Path -LiteralPath $stage)) {
    $item = Get-Item -LiteralPath $stage
    if ($item.Parent.FullName -ne (Get-Item -LiteralPath (Join-Path $installer 'build')).FullName -or $item.Name -notmatch '^sign-[0-9a-f]{32}$' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe signing stage path.' }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
  }
}
