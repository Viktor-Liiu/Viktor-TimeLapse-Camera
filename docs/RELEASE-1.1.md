# Viktor's TimeLapse Camera 1.1

**Windows x64** · [Download ViktorTimeLapse-1.1-Setup.exe](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.1/ViktorTimeLapse-1.1-Setup.exe)

Version 1.1 is the first public release of Viktor's TimeLapse Camera, a free Windows app that turns scheduled webcam photos into MP4 videos.

## Release highlights

- **Schedule each camera independently.** Choose a resolution, capture interval and days of the week. Skip near-identical frames or save every photo.
- **Find a moment on the timeline.** Pick a date, scrub through the day and mark a range for export.
- **Make a time-lapse.** Export H.264 or H.265 at up to 4K, add a timestamp or specify a target length. Schedule daily, weekly or monthly videos for each camera.
- **Plan disk space.** Compare capture intervals using recent JPEG sizes and set a free-space reserve. Automatic deletion starts disabled.
- **Choose your interface.** Switch between English, Simplified Chinese, Traditional Chinese, Russian and Japanese, with light and dark themes.

## Install or upgrade

**New installation** — Download the setup file under **Assets**, select **Install**, then launch the app from the Start menu. The runtime and video encoder are included. Choose your storage folder and camera before selecting **Start**.

**Upgrading an earlier local installation** — Finish any video export, right-click the tray icon and choose **Exit**. Run the 1.1 installer and select **Update**. Your settings, photos and videos stay in place. Pause capture before exiting if you want it to stay paused.

**Future releases** — Check manually in **Settings** or let the app check GitHub at startup and once a day while running. You decide when to download and restart. The app verifies the installer's size and SHA-256 digest against GitHub's release metadata.

The installer is unsigned. Windows SmartScreen may warn that the publisher is unknown. Compare the SHA-256 hash with the digest for the [official release asset](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/tag/v1.1) before running the installer.

```powershell
Get-FileHash .\ViktorTimeLapse-1.1-Setup.exe -Algorithm SHA256
```

## Things to know

- Capture, playback and MP4 export work offline. Checking for a release or downloading it requires GitHub access.
- Camera access depends on the driver. Before an important video call, pause scheduled capture and stop preview to avoid competing for the device.
- Windows cannot capture frames while asleep. Enable the keep-awake option during long sessions if needed.

[Getting started, screenshots and troubleshooting](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera#readme)
