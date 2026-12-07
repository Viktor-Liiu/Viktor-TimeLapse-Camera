# Publishing the next Windows release

The first public release is **1.1**. The update feed is the latest stable GitHub Release for [Viktor-Liiu/Viktor-TimeLapse-Camera](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases). A commit or a tag by itself does not trigger an update.

## Prepare a build

1. Set the single `<Version>` value in `src/Viktor.csproj` to a higher version, such as `1.2` or `1.1.1`. The app, installer, uninstaller and Windows Installed apps entry use this value. Keep the application name, data location and install path unchanged.
2. Update the English README, release notes and any changed screenshots. If you change the bundled FFmpeg build, update the pinned checksums, license notices, matching source archive and source links.
3. On Windows x64, install the .NET 10 SDK. Build and test from a clean checkout in PowerShell. The setup compiler comes with the Windows .NET Framework. The build downloads the pinned encoder unless it is already in the local cache. Use `-FfmpegZip` to supply the exact archive offline.

```powershell
.\Build.ps1
dotnet run --project updatecheck/Check.csproj --runtime win-x64 --self-contained true
.\qa.ps1
```

The updater tests deliberately use a fixed 1.1 client with simulated feeds. The application tests use virtual devices and synthetic photos. Neither test installs software or starts a webcam. The build also exercises the installer's extraction mode and verifies its payload against the file catalog.

4. On a test account, try both a fresh install and an update from the previous release. Verify capture, playback, export, restart, settings, preservation of an unrelated file and rollback after an interrupted installation. Check the final package hash. The example below assumes version 1.2.

```powershell
Get-FileHash .\dist\ViktorTimeLapse-1.2-Setup.exe -Algorithm SHA256
```

## Publish on GitHub

1. Push the reviewed source commit. Create a **draft** release targeting that commit with tag `v1.2`. Match the exact version digits in the tag and filename. Attach `ViktorTimeLapse-1.2-Setup.exe` and its SHA-256 checksum. Include the link to the matching encoder source. Keep previous release assets available.
2. Verify that GitHub reports the correct asset size and SHA-256 digest. Publish the draft as the latest stable release when the assets are ready. The application ignores drafts and prereleases.
3. From the previous installed version, choose **Settings → Software updates → Check now**. Verify the release number, download, restart and retained data. After the upgrade, check again to confirm there is no second prompt.

Only repository maintainers should publish binaries. Protect publishing access with two-factor authentication. The application validates the repository, release URL, HTTPS download hosts, file size and GitHub SHA-256 digest. This relies on GitHub and repository security. It does not provide independent Windows publisher verification.

## Optional code signing

The default build is free and unsigned. Optional signing is available for maintainers with a trusted local certificate or an Azure Artifact Signing profile. Supply either `-CertificateThumbprint` and `-TimestampUrl`, or `-AzureDlib` and `-AzureMetadata`, when calling `Build.ps1`. Keep credentials, signing configurations and private keys out of the repository. Use the final signed installer's digest if signing is enabled.
