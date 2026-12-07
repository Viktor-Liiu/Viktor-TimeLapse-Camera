# Viktor's TimeLapse Camera

A free Windows app that turns webcam photos into a time-lapse. Set a schedule for each camera, find a moment on the timeline, then export an MP4. Your original JPEGs stay in ordinary folders you can open in File Explorer.

**New in 1.2** · [Smart Capture](#choose-when-to-skip-similar-photos) can save disk space as you shoot. [Smart export](#find-a-moment-and-make-a-video) can shorten quiet stretches in a video while keeping every original photo. Both features run locally and are off on a fresh install.

**[Download the latest release for Windows x64](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest)** · [What's new in 1.2](docs/RELEASE-1.2.md) · [Build from source](#build-from-source)

[![Dark theme playback showing a sunrise over Lake McDonald, a calendar of available photos and a selected three-hour time range](docs/screenshots/playback.png)](docs/screenshots/playback.png)

## Install and take your first photo

1. On the [Releases page](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest), open **Assets** and download the file ending in `-Setup.exe`. For version 1.2, use [ViktorTimeLapse-1.2-Setup.exe](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.2/ViktorTimeLapse-1.2-Setup.exe).
2. Run the installer and select **Install**. It installs for your Windows account and includes the .NET runtime and FFmpeg.
3. Open **Viktor's TimeLapse Camera** from the Start menu. In **Storage**, choose your photo folder. In **Cameras**, choose a device, interval and schedule. Select **Save changes** on each page.
4. In **Capture**, use **Preview** to check the framing. Choose **Capture now** for one photo or **Start** to begin scheduled capture.

> **Windows SmartScreen** may show an unknown publisher warning because the 1.2 installer is unsigned. Download from this project's GitHub release and compare the file's SHA-256 hash with the digest shown for the release asset. If the hashes differ, discard the file.

```powershell
Get-FileHash .\ViktorTimeLapse-1.2-Setup.exe -Algorithm SHA256
```

On a fresh install, scheduled capture waits for you to press **Start**. The first use of **Start** or **Capture now** applies the Windows sign-in preference, which is on by default. You can turn it off in **Settings** before your first photo. Closing the window leaves the app in the system tray. Right-click the tray icon to pause capture or choose **Exit**.

## Plan a shoot

| [Capture](docs/screenshots/capture.png) | [Camera settings](docs/screenshots/cameras.png) |
| --- | --- |
| [![Capture screen with the latest photo, countdown, resolution and estimated daily storage](docs/screenshots/capture.png)](docs/screenshots/capture.png) | [![Camera settings with automatic access, weekday schedule and Smart Capture](docs/screenshots/cameras.png)](docs/screenshots/cameras.png) |

- **Multiple cameras.** Enable each camera separately and save its settings before switching devices. Each has its own resolution, schedule, JPEG quality, rotation and mirror controls.
- **Flexible timing.** Start with one photo per minute or choose any whole interval from 2 seconds to 24 hours. Matching start and end times mean all day. Overnight sessions follow the weekday on which they start.
- **Camera access.** Automatic mode keeps the stream open for intervals under 30 seconds and releases it between longer shots. You can also choose either behavior explicitly. Maximum resolution uses the largest color video format Windows exposes.

The interface starts in English. **Settings** offers Simplified Chinese, Traditional Chinese, Russian and Japanese, plus light, dark and system themes.

## Choose when to skip similar photos

| Your goal | What to enable | What happens to the archive |
| --- | --- | --- |
| Keep every scheduled photo and decide later | **Video export → Skip similar photos** | All JPEGs stay available for playback and future exports. |
| Save disk space while shooting | **Cameras → Smart Capture → Enable for this camera** | The app skips writing similar frames. You cannot recover skipped photos later. |
| Save disk space and trim the remaining pauses | Both options | The video filter works with the photos that made it into the archive. |

[![Smart Capture preview with an included region in blue, an excluded region in orange and a detected change in yellow](docs/screenshots/smart-capture.png)](docs/screenshots/smart-capture.png)

### Try Smart Capture

1. Choose a camera and start with **Automatic** sensitivity. Open **Preview & test**. The live readout shows whether the app would keep the current frame.
2. Drag a blue **Include** box around the part you care about. Use an orange **Exclude** box to ignore a clock or swaying tree. You can draw several boxes. Without an include box, the app checks the whole frame except for exclusions.
3. Keep the scene still and select **Calibrate noise** for 10 seconds. Automatic sensitivity uses this camera's noise profile. Run the **60-second detection test** and move something through the scene. Yellow tiles mark changes. The trial samples once per second and estimates savings by frame count. The test saves no images. Any regular capture schedule continues.
4. If small changes go unnoticed, raise sensitivity. If too many similar photos would be kept, lower it. Choose **Use these settings**, enable Smart Capture and select **Save changes**. Repeat for each camera.

Smart Capture keeps the first scheduled photo of a session, then compares each frame with the last successful save. Manual photos always go through. By default, after 15 minutes without a save the next scheduled check keeps a photo even in a still scene. Choose 5, 15, 30 or 60 minutes, enter a custom interval or turn periodic saves off. This never adds extra camera checks.

The detector compares structural similarity (SSIM) across an 8 × 6 grid. The score describes a change in image structure and brightness. A 5% score does **not** mean 5% of the pixels moved. The detector does not identify people or objects. Subtle color shifts can go unnoticed. For sunsets, try turning off **Ignore lighting shifts**. **Advanced settings** also lets you adjust noise reduction, use a whole-frame comparison or enter a custom score threshold. Leave the threshold blank to use the sensitivity menu.

## Find a moment and make a video

In **Playback**, select a marked day and drag the timeline, or type a time and press **Enter** to find the closest photo. Use the arrow keys to step through frames, **Space** to play or pause, and **F11** for full screen. Choose **Set start**, **Set end**, then **Export video** to carry that selection into the editor.

| [Video export](docs/screenshots/export.png) | [Storage estimates](docs/screenshots/storage.png) |
| --- | --- |
| [![Video export with Smart export, a three-hour selection and MP4 settings](docs/screenshots/export.png)](docs/screenshots/export.png) | [![Dark theme storage page showing Smart Capture savings, seven intervals and storage limits](docs/screenshots/storage.png)](docs/screenshots/storage.png) |

One photo per minute for 12 hours gives **720 photos**, or **24 seconds of video at 30 fps**. Choose a target length to distribute frames evenly, or leave the length at zero and take every Nth photo.

- Select one camera or combine photos from all cameras in time order. You can repeat a daily time window across several dates.
- Enable **Skip similar photos** and select **Analyze photos** to see how many frames would remain and how long the video would be. Each camera has its own reference photo. The first photo from each camera passes the filter. You can reuse its current regions if the archived photos have the same framing.
- Export checks the archive again, filters similar photos, then applies the frame step or target length. A fixed duration can repeat frames. Smart export has its own sensitivity, noise and lighting controls and works on photos taken before 1.2.
- Choose H.264 or H.265, 15–60 fps, three quality levels and original size, 4K, 1080p or 720p. An optional date and time overlay appears only on the video.
- Turn on daily, weekly or monthly export to create a separate MP4 for each camera after the period ends. Automatic export is off by default. It writes to `Videos` in your archive.

## Storage and privacy

Photos go into year, month and day folders under the location you choose. Keep the folder structure and filenames intact for playback. Changing the destination leaves earlier photos where they are.

```text
TimeLapse/
  2026/04/2026-04-16/2026-04-16_07-16-00-000_VTC_00ADFA6E7ABA.jpg
  Videos/
```

**Storage** compares intervals using resolution and JPEG quality, then refines the estimate with up to 30 recent JPEG samples. The table assumes every scheduled frame is saved. **Smart Capture savings** shows the number of checks, skips and periodic saves for each camera across sessions. It measures skipped JPEGs in memory to report the bytes saved. Manual shots and preview tests are excluded.

Automatic deletion is off by default. If enabled, it permanently removes the oldest matching photos to enforce the age or size limits. Keep originals you want to preserve in a separate backup.

Capture, playback and encoding work offline. The app records no audio and never uploads your images. A folder managed by a cloud sync service still follows that service's rules. Update checks contact GitHub and send the app version in the request. Settings and capture logs are stored in `%LOCALAPPDATA%\ViktorTimeLapse\Data`. Only photograph people and places where you have permission.

## Updates and removal

**Coming from 1.1?** Choose **Settings → Software updates → Check now**. No uninstall is required. A zero change threshold keeps Smart Capture off. A positive threshold is mapped to a sensitivity preset with periodic saves off. The new score uses a different scale, so review **Preview & test** before your next important shoot. Smart export starts off.

Open **Settings** to check for a newer stable release or turn off automatic checks. By default the app checks GitHub at startup and once a day while running. The app asks for your approval before downloading the installer and restarting. The updater checks the installer size and SHA-256 digest before launching it.

**To update manually**, let any export finish, choose **Exit** from the tray, run the [latest installer](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest) and select **Update**. It upgrades in place and preserves your settings and archive. On launch the app restores the previous running or paused state.

To remove the app, exit it from the tray and uninstall it from **Installed apps** in Windows Settings. Uninstalling removes the sign-in entry and keeps photos, videos and settings.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No camera or no picture | Allow desktop apps to access the camera in Windows privacy settings. Reconnect the device, select **Refresh** in **Cameras** and try a lower resolution. |
| Capture pauses during a video call | When the app detects another camera client, it tries to release all cameras. Simultaneous starts can still conflict. Before an important call, pause capture and stop the live preview. |
| Missing photos | Check **Capture log**, the weekday schedule, Smart Capture settings and free space. The computer cannot take photos while asleep. **Settings** can keep it awake during scheduled capture. |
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
