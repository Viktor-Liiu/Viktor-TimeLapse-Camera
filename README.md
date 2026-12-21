# Viktor's TimeLapse Camera 1.4

A free Windows app that turns webcam photos into a time-lapse. Set a schedule for each camera, find a moment on the timeline, then export an MP4. Your original JPEGs stay in ordinary folders you can open in File Explorer.

**New in 1.4** · [Preview a short sequence](#preview-and-export-a-video) before encoding. Drag the divider to compare the original with your crop, exposure smoothing, stabilization and watermarks. Choose a preset, adapt the playback speed to movement or [queue separate videos by date and camera](#batch-and-scheduled-exports).

**[Download 1.4 for Windows x64](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/ViktorTimeLapse-1.4-Setup.exe)** · [Install or upgrade](#install-and-take-your-first-photo) · [Release notes](docs/RELEASE-1.4.md) · [Build from source](#build-from-source) · [All releases](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases)

[![Video export with a draggable before and after comparison, a luminance chart and MP4 settings](docs/screenshots/export.png)](docs/screenshots/export.png)

## Install and take your first photo

**Already using the app?** Finish any active video export, open **Settings → Software updates → Check now** and approve the download and restart. You can also update manually without uninstalling the previous version. The installer includes FFmpeg and the .NET runtime. No separate codec download or PATH setup is required.

1. Download [ViktorTimeLapse-1.4-Setup.exe](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/ViktorTimeLapse-1.4-Setup.exe) from the [1.4 release](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/tag/v1.4) or [build it from source](#build-from-source).
2. For a new installation select **Install**. For an upgrade, finish any exports, choose **Exit** from the tray menu, then run the installer and select **Update**. The installer includes .NET and FFmpeg. Your camera settings and photo folders carry over. Capture pauses while the app is closed.
3. Open **Viktor's TimeLapse Camera** from the Start menu. In **Storage**, choose your photo folder. In **Cameras**, choose a device, interval and schedule. Select **Save changes** on each page.
4. In **Capture**, use **Preview** to check the framing. Choose **Capture now** for one photo or **Start** to begin scheduled capture.

> **Windows SmartScreen** may show an unknown publisher warning for this unsigned installer. Compare its SHA-256 hash with the entry in [SHA256SUMS.txt](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/SHA256SUMS.txt) before installation. If the hashes differ, discard the file.

```powershell
Get-FileHash .\ViktorTimeLapse-1.4-Setup.exe -Algorithm SHA256
```

On a fresh install, scheduled capture waits for you to press **Start**. The first use of **Start** or **Capture now** applies the Windows sign-in preference, which is on by default. You can turn it off in **Settings** before your first photo. Closing the window leaves the app in the system tray. Right-click the tray icon to pause capture or choose **Exit**.

## Plan a shoot

| [Capture](docs/screenshots/capture.png) | [Camera settings](docs/screenshots/cameras.png) |
| --- | --- |
| [![Capture screen with the latest photo, countdown, resolution and estimated daily storage](docs/screenshots/capture.png)](docs/screenshots/capture.png) | [![Camera settings with automatic access, weekday schedule and Smart Capture](docs/screenshots/cameras.png)](docs/screenshots/cameras.png) |

- **Multiple cameras.** Enable each camera separately and save its settings before switching devices. Each has its own resolution, schedule, JPEG quality, rotation and mirror controls.
- **Flexible timing.** Start with one photo per minute or choose any whole interval from 2 seconds to 24 hours. Matching start and end times mean all day. Overnight sessions follow the weekday on which they start.
- **Camera access.** At fixed intervals, Automatic mode keeps the stream open for intervals under 30 seconds and releases it between longer shots. You can also choose either behavior explicitly. Maximum resolution uses the largest color video format Windows exposes.

The interface starts in English. **Settings** offers Simplified Chinese, Traditional Chinese, Russian and Japanese, plus light, dark and system themes.

### Tune the interval to the scene

In **Cameras → Scene presets**, choose **Sunrise / sunset**, **Plants**, **Art and crafts**, **Sky and clouds**, **Construction** or **3D printing**. Select **Use preset** and review the settings before selecting **Save changes**. Each built-in preset enables adaptive intervals and Smart Capture. Turn Smart Capture off if you want to keep every scheduled frame. To reuse your own combination for this camera, enter a name, choose **Save to presets** and save the changes.

**Adaptive capture interval** is off by default. When enabled, it reacts to motion within the minimum and maximum you set. Choose **Save space**, **Balanced** or **Prioritize detail** to start. For example, Balanced can shorten the interval to 2 seconds during strong motion and extend it to 5 minutes after a long quiet spell.

| Motion checks | When to use them |
| --- | --- |
| Periodic | Release the camera between checks. A brief event may pass before the next check. |
| Continuous | Keep the camera open and analyze a small preview once per second. Photos still use your selected capture resolution. |

## Monitor a shoot

| [Dashboard](docs/screenshots/dashboard.png) | [Multi-camera view](docs/screenshots/multi-camera.png) |
| --- | --- |
| [![Daily counts, seven-day history and camera health](docs/screenshots/dashboard.png)](docs/screenshots/dashboard.png) | [![Two cameras shown together using their most recent photos](docs/screenshots/multi-camera.png)](docs/screenshots/multi-camera.png) |

- **Dashboard** shows photos saved, frames skipped, storage saved and remaining space. Switch between 7 and 30 days of history. The estimate of days remaining uses recent storage consumption.
- **Multi-camera view** displays the last saved photo from each camera. Choose 1, 2, 4 or 9 tiles and assign a camera to each. Select **Start live previews** to open the visible feeds. Stop previews when you finish to release cameras that do not need to stay open for capture.
- **Camera health** can warn about prolonged darkness or identical frames. A dark room or a motionless subject can produce a warning. Adjust the limits in **Cameras**. The app retries disconnected cameras, checks devices again after wake and offers a manual retry.
- **Settings** controls Windows notifications for camera and storage issues. The previous day's capture summary appears in the log when data is available. Its desktop notification is optional and starts off.

## Choose when to skip similar photos

| Your goal | What to enable | What happens to the archive |
| --- | --- | --- |
| Keep every scheduled photo and decide later | **Video export → Speed and filtering → Skip similar photos** | All JPEGs stay available for playback and future exports. |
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

1. Open **Playback** and choose a camera. Shade the calendar by photo count, change activity, capture span or storage used. Capture span measures the time between the first and last photos of the day, including gaps.
2. Pick a day and hover over the timeline for a thumbnail, timestamp and change score. Gray marks gaps, shades of blue show quiet and changing scenes, and orange marks peaks. Use the mouse wheel to zoom around the pointer or **24 h** to return to the full day. Type a time and press **Enter** to find the closest photo.
3. Step through frames with the arrow keys, or press **Ctrl + ←** and **Ctrl + →** to jump between changes. **Space** plays or pauses and **F11** toggles full screen. **Skip similar** and **Adaptive speed** affect playback only.
4. Choose **Compare A/B** to pin the current photo. Move to another time or date for a side-by-side comparison.
5. Choose **Set start**, **Set end**, then **Export video** to carry that selection into the editor.

| [Playback](docs/screenshots/playback.png) | [Storage estimates](docs/screenshots/storage.png) |
| --- | --- |
| [![Playback with calendar shading, a change timeline and a three-hour selection](docs/screenshots/playback.png)](docs/screenshots/playback.png) | [![Dark theme storage page showing Smart Capture savings, ten intervals and storage limits](docs/screenshots/storage.png)](docs/screenshots/storage.png) |

## Preview and export a video

1. In **Video export → Photos and MP4**, choose dates, times and a camera. Combine cameras in capture order or repeat a daily time window across several dates.
2. Choose a preset. **Recommended** starts at 1080p, 30 fps and H.264. Other presets include 4K, smooth 60 fps, smaller H.265 files, vertical 9:16 and original size. Fine-tune resolution, frame rate and quality using **Custom**.
3. Use the menu above the settings to switch between speed, image adjustments, watermarks and scheduling. **Save settings** saves the current export options and schedule.
4. Move **Segment start** and choose **Quick preview** for a smaller sample or **High-quality preview** for every frame of the selected segment. The preview spans up to five seconds. Drag the divider to compare, or switch to the original or processed view. The graph shows sampled luminance before and after exposure smoothing. Refresh the preview after changing settings.
5. Review the frame count, duration and approximate file size. Select **Export MP4** to choose a destination. The preview uses temporary JPEGs up to 1920 pixels on the long side. Final detail and file size depend on the selected encoder and scene.

| [Image and crop](docs/screenshots/effects.png) | [Watermark layers](docs/screenshots/watermarks.png) |
| --- | --- |
| [![Exposure smoothing and stabilization controls with a before and after comparison](docs/screenshots/effects.png)](docs/screenshots/effects.png) | [![Day and time overlay with a draggable position and nine anchors](docs/screenshots/watermarks.png)](docs/screenshots/watermarks.png) |

### Choose a pace

One photo per minute for 12 hours gives **720 photos**, or **24 seconds of video at 30 fps**. In **Speed and filtering**, leave target length at zero to take every Nth photo. A positive duration distributes frames across the requested time and can repeat photos.

- **Skip similar photos** compares each camera separately. The first photo from each camera is retained. Reuse detection regions when the framing matches. Choose **Analyze photos** for the filtered count and duration. The app rechecks the archive at export.
- **Adapt speed to motion** gives quiet frames less time and active scenes more time. Still, slight, normal and strong motion use relative speeds of 16×, 4×, 1× and 0.5×. Set a target duration to fit these proportions into a fixed length.

### Adjust the image

- **Framing** keeps the original aspect ratio or crops to 16:9, 9:16, 1:1, 4:3, 21:9 or custom dimensions. Move the horizontal and vertical crop positions to keep the subject in view. Preset resolutions bound the frame. Custom dimensions override the resolution menu and are rounded to even pixels for video.
- **Exposure smoothing** reduces flicker while following gradual lighting changes. Start with Automatic or choose Light, Standard, Strong or Custom. Custom lets you adjust strength and the number of neighboring photos.
- **Stabilization** corrects small shifts and rotations from a fixed camera. Limit the crop or disable automatic cropping to retain more of the edges. Large camera movements or scenes without distinct features may be left uncorrected.
- **Color and detail** includes automatic white balance, brightness, contrast, saturation, temperature, tint, highlights, shadows, sharpening and noise reduction. Reset this section with one click.
- **Watermarks** can show the date, time, camera, elapsed time, day number, photo number, text or a logo. Add layers, choose a font, color, outline, background and opacity, then drag the position marker or choose one of nine anchors. Save reusable templates. Logos are stored locally as PNGs up to 1024 pixels on the long side.

### Batch and scheduled exports

Select **Batch export** to split the selected range by day, camera or both. Batch files go to `Videos` inside your archive. In **Batch and schedule**, choose daily, weekly or monthly automatic export for a separate full-period video from each camera. Scheduling starts off.

**Export queue** shows progress and remaining time. Pause, resume or cancel a job, retry after a failure and enable completion notifications. Each entry keeps the settings you chose when adding it. The queue runs one job at a time and stays active in the tray. Exiting the app cancels unfinished jobs. Save your preferred settings before closing.

The app runs analysis and rendering in a separate, lower-priority process. It keeps photo paths and compact measurements in memory, then feeds frames to FFmpeg one at a time. Capture has priority. If automatic cleanup is enabled and a hard archive limit is reached, the configured retention rule still applies. An export that loses a required photo may need to be retried.

Use **Test encoders** to check the selected codec with a short test encode. Automatic mode tries NVIDIA NVENC, Intel Quick Sync and AMD AMF, then falls back to CPU encoding when needed. Select CPU directly to avoid using the GPU. H.264 offers broad playback compatibility.

## Storage and privacy

Photos go into year, month and day folders under the location you choose. Keep the folder structure and filenames intact for playback. Changing the destination leaves earlier photos where they are.

```text
TimeLapse/
  2026/04/2026-04-16/2026-04-16_07-16-00-000_VTC_00ADFA6E7ABA.jpg
  Videos/
```

**Storage** compares intervals using resolution and JPEG quality, then refines the estimate with up to 30 recent JPEG samples. The table assumes every scheduled frame is saved. **Smart Capture savings** shows the number of checks, skips and periodic saves for each camera across sessions. It measures skipped JPEGs in memory to report the bytes saved. Manual shots and preview tests are excluded.

Automatic deletion is off by default. If enabled, it permanently removes the oldest matching photos to enforce the age or size limits. Keep originals you want to preserve in a separate backup.

**Local photo index.** A SQLite database under `%LOCALAPPDATA%\ViktorTimeLapse\Data\Index` caches metadata separately for each archive. Playback fills in missing activity scores when you open an older day. **Settings → Local photo index → Analyze archive** processes all dates, newest first. Stop and resume this work as needed, especially on a network drive. Analysis leaves JPEGs untouched. A damaged index is set aside so the app can rebuild photo metadata. Skipped frames and their historical savings cannot be reconstructed from saved photos.

Capture, playback and encoding work offline. The app records no audio and never uploads your images. A folder managed by a cloud sync service still follows that service's rules. Update checks contact GitHub and send the app version in the request. Settings and capture logs are stored in `%LOCALAPPDATA%\ViktorTimeLapse\Data`. Only photograph people and places where you have permission.

## Updates and removal

**Coming from 1.1?** A zero change threshold keeps Smart Capture off. A positive threshold is mapped to a sensitivity preset with periodic saves off. The current score uses a different scale, so review **Preview & test** before your next important shoot. Smart export starts off.

Open **Settings** to check for a newer stable release or turn off automatic checks. By default the app checks GitHub at startup and once a day while running. The app asks for your approval before downloading the installer and restarting. The updater checks the installer size and SHA-256 digest before launching it.

Follow the [manual upgrade steps](#install-and-take-your-first-photo) to update in place. On launch the app restores the previous running or paused state.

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

After building, run `.\qa.ps1` for the camera-free integration tests and `dotnet run --project updatecheck/Check.csproj --runtime win-x64 --self-contained true` for the updater tests.

## Credits and licenses

Created by **Viktor (Xuanyu) Liu**. The original project code is available under the [MIT License](LICENSE). The bundled FFmpeg build runs as a separate process under GPLv3. Other components retain their respective licenses. See [third-party notices](THIRD_PARTY_NOTICES.md).

Screenshots show the Windows app with demonstration data and a [public-domain photograph of Lake McDonald by Jacob W. Frank, National Park Service](docs/screenshots/CREDITS.md).
