$ErrorActionPreference="Stop"
$root=$PSScriptRoot
$env:DOTNET_CLI_HOME=$root
$env:DOTNET_NOLOGO=1
$env:DOTNET_CLI_TELEMETRY_OPTOUT=1
Push-Location "$root/qa"
try {
Copy-Item ../src/*.cs,../src/*.lang,../src/*.ico . -Force
$version=([xml](Get-Content ../src/Viktor.csproj -Raw)).Project.PropertyGroup.Version
$Engine=(Get-Content Engine.cs -Raw -Encoding utf8).Replace("CamSession","FakeSession")
Set-Content Engine.cs -Value $Engine -Encoding UTF8
$code=(Get-Content Hub.cs -Raw -Encoding utf8) -replace 'Path.Combine\(Environment.GetFolderPath\(Environment.SpecialFolder.LocalApplicationData\),"ViktorTimeLapse","Data"\)','Path.Combine(Directory.GetCurrentDirectory(),"qa-data")'
Set-Content Hub.cs -Value $code -Encoding UTF8
& dotnet build QA.csproj --nologo -p:Version=$version
if($LASTEXITCODE -ne 0){throw "QA build failed"}
$bin='bin/Debug/net10.0-windows10.0.19041.0/win-x64'
Copy-Item ../.cache/ffmpeg.exe $bin -Force
& "$bin/CheckApp.exe"
if ($LASTEXITCODE) { throw "Camera-free tests failed" }
} finally { Pop-Location }
