# Viktor's TimeLapse Camera

A free Windows app that turns webcam photos into a time-lapse. Set a schedule for each camera, find a moment on the timeline, then export an MP4. Your original JPEGs stay in ordinary folders you can open in File Explorer.

**[Download the latest release for Windows x64](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest)** · [What's new in 1.1](docs/RELEASE-1.1.md) · [Build from source](#build-from-source)

[![Dark theme playback showing a sunrise over Lake McDonald, a calendar of available photos and a selected three-hour time range](docs/screenshots/playback.png)](docs/screenshots/playback.png)

## Install and take your first photo

1. On the [Releases page](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest), open **Assets** and download the file ending in `-Setup.exe`. For version 1.1, use [ViktorTimeLapse-1.1-Setup.exe](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.1/ViktorTimeLapse-1.1-Setup.exe).
2. Run the installer and select **Install**. It installs for your Windows account and includes the .NET runtime and FFmpeg.
3. Open **Viktor's TimeLapse Camera** from the Start menu. In **Storage**, choose your photo folder. In **Cameras**, choose a device, interval and schedule. Select **Save changes** on each page.
4. In **Capture**, use **Preview** to check the framing. Choose **Capture now** for one photo or **Start** to begin scheduled capture.

> **Windows SmartScreen** may show an unknown publisher warning because the 1.1 installer is unsigned. Download from this project's GitHub release and compare the file's SHA-256 hash with the digest shown for the release asset. If the hashes differ, discard the file.

```powershell
Get-FileHash .\ViktorTimeLapse-1.1-Setup.exe -Algorithm SHA256
```

On a fresh install, scheduled capture waits for you to press **Start**. The first use of **Start** or **Capture now** applies the Windows sign-in preference, which is on by default. You can turn it off in **Settings** before your first photo. Closing the window leaves the app in the system tray. Right-click the tray icon to pause capture or choose **Exit**.

## Plan a shoot

| [Capture](docs/screenshots/capture.png) | [Camera settings](docs/screenshots/cameras.png) |
| --- | --- |
| [![Capture screen with the latest photo, countdown, resolution and estimated daily storage](docs/screenshots/capture.png)](docs/screenshots/capture.png) | [![Camera settings with automatic access, weekday schedule and image controls](docs/screenshots/cameras.png)](docs/screenshots/cameras.png) |

- **Multiple cameras.** Enable each camera separately and save its settings before switching devices. Each has its own resolution, schedule, JPEG quality, rotation and mirror controls.
- **Flexible timing.** Start with one photo per minute or choose any whole interval from 2 seconds to 24 hours. Matching start and end times mean all day. Overnight sessions follow the weekday on which they start.
- **Camera access.** Automatic mode keeps the stream open for intervals under 30 seconds and releases it between longer shots. You can also choose either behavior explicitly. Maximum resolution uses the largest color video format Windows exposes.
- **Scene changes.** Set a change threshold to skip near-identical scheduled frames. Leave it at zero to keep every frame. Manual photos always bypass this filter.

The interface starts in English. **Settings** offers Simplified Chinese, Traditional Chinese, Russian and Japanese, plus light, dark and system themes.

## Find a moment and make a video

In **Playback**, select a marked day and drag the timeline, or type a time and press **Enter** to find the closest photo. Use the arrow keys to step through frames, **Space** to play or pause, and **F11** for full screen. Choose **Set start**, **Set end**, then **Export video** to carry that selection into the editor.

| [Video export](docs/screenshots/export.png) | [Storage estimates](docs/screenshots/storage.png) |
| --- | --- |
| [![Video export with a three-hour selection, 1080p, 30 fps and a date stamp](docs/screenshots/export.png)](docs/screenshots/export.png) | [![Dark theme storage page comparing seven intervals and showing free space and retention controls](docs/screenshots/storage.png)](docs/screenshots/storage.png) |

One photo per minute for 12 hours gives **720 photos**, or **24 seconds of video at 30 fps**. Choose a target length to distribute frames evenly, or leave the length at zero and take every Nth photo.

- Select one camera or combine photos from all cameras in time order. You can repeat a daily time window across several dates.
- Choose H.264 or H.265, 15–60 fps, three quality levels and original size, 4K, 1080p or 720p. An optional date and time overlay appears only on the video.
- Turn on daily, weekly or monthly export to create a separate MP4 for each camera after the period ends. Automatic export is off by default. It writes to `Videos` in your archive.

## Storage and privacy

Photos go into year, month and day folders under the location you choose. Keep the folder structure and filenames intact for playback. Changing the destination leaves earlier photos where they are.

```text
TimeLapse/
  2026/04/2026-04-16/2026-04-16_07-16-00-000_VTC_00ADFA6E7ABA.jpg
  Videos/
```

**Storage** compares intervals using resolution and JPEG quality, then refines the estimate with up to 30 recent JPEG samples. The estimate assumes every scheduled frame is saved. Automatic deletion is off by default. If enabled, it permanently removes the oldest matching photos to enforce the age or size limits. Keep originals you want to preserve in a separate backup.

Capture, playback and encoding work offline. The app records no audio and never uploads your images. A folder managed by a cloud sync service still follows that service's rules. Update checks contact GitHub and send the app version in the request. Settings and capture logs are stored in `%LOCALAPPDATA%\ViktorTimeLapse\Data`. Only photograph people and places where you have permission.

## Updates and removal

Open **Settings** to check for a newer stable release or turn off automatic checks. By default the app checks GitHub at startup and once a day while running. The app asks for your approval before downloading the installer and restarting. The updater checks the installer size and SHA-256 digest before launching it.

**To update manually**, let any export finish, choose **Exit** from the tray, run the [latest installer](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest) and select **Update**. It upgrades in place and preserves your settings and archive. On launch the app restores the previous running or paused state.

To remove the app, exit it from the tray and uninstall it from **Installed apps** in Windows Settings. Uninstalling removes the sign-in entry and keeps photos, videos and settings.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No camera or no picture | Allow desktop apps to access the camera in Windows privacy settings. Reconnect the device, select **Refresh** in **Cameras** and try a lower resolution. |
| Capture pauses during a video call | When the app detects another camera client, it tries to release all cameras. Simultaneous starts can still conflict. Before an important call, pause capture and stop the live preview. |
| Missing photos | Check **Capture log**, the weekday schedule, change threshold and free space. The computer cannot take photos while asleep. **Settings** can keep it awake during scheduled capture. |
| An older archive is missing | Select the original root folder again in **Storage**, save and refresh **Playback**. |
| H.265 video will not open | Choose H.264 for wider playback compatibility. |

## Build from source

On Windows x64, install the .NET 10 SDK and run the following command in PowerShell from the repository root. The build script retrieves FFmpeg and creates a self-contained Windows installer in `dist`.

```powershell
.\Build.ps1
```

## Credits and licenses

Created by **Viktor (Xuanyu) Liu**. The original project code is available under the [MIT License](LICENSE). The bundled FFmpeg build runs as a separate process under GPLv3. Other components retain their respective licenses. See [third-party notices](THIRD_PARTY_NOTICES.md).

Screenshots show the Windows app with demonstration data and a [public-domain photograph of Lake McDonald by Jacob W. Frank, National Park Service](docs/screenshots/CREDITS.md).
