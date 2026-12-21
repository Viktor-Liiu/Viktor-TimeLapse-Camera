# Viktor's TimeLapse Camera 1.3

**[Download for Windows x64](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.3/ViktorTimeLapse-1.3-Setup.exe)** · [Guide and screenshots](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/blob/v1.3/README.md) · [SHA-256 checksums](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.3/SHA256SUMS.txt)

This Windows x64 build adds tools for reviewing long shoots, choosing an interval and watching multiple cameras. The interface supports English, Simplified Chinese, Traditional Chinese, Russian and Japanese in light and dark themes.

## Review a day

Open [Playback](screenshots/playback.png) and hover over the timeline to see a thumbnail, time and change score. Roll the wheel to zoom in to seconds. Use **Ctrl + ←** and **Ctrl + →** to move between changes. Try **Skip similar** or **Adaptive speed** for a faster review. Pin photo A and move to another day to compare it with B.

The calendar can show photo count, change activity, capture span or storage used. The local SQLite index records new saves and fills in scores for existing photos as you view them. Choose **Settings → Analyze archive** to process older dates in bulk. Stopping the analysis preserves completed batches.

## Plan and monitor a shoot

- The six [camera presets](screenshots/cameras.png) cover sunrise and sunset, plants, art and crafts, sky and clouds, construction and 3D printing. Save custom presets per camera.
- Adaptive intervals have three profiles and adjustable bounds. Periodic checks release the camera between shots. Continuous checks use small previews once per second and keep the camera open.
- The [dashboard](screenshots/dashboard.png) shows daily counts, space saved, recent trends, camera status and an estimate of remaining storage time.
- [Multi-camera view](screenshots/multi-camera.png) shows 1, 2, 4 or 9 tiles. It opens with saved photos. Start live previews when you need them.
- The app retries unavailable cameras and refreshes connections after wake. Camera health checks can flag a dark or frozen view. Notifications for camera and storage problems are on by default. Daily summary notifications are optional.

## Upgrade notes

**Existing users** can finish any active export, open **Settings → Software updates → Check now** and approve the download and restart. To update manually, exit the app from its tray icon, run `ViktorTimeLapse-1.3-Setup.exe` and choose **Update**. The app restores its previous running or paused state when relaunched. Your schedules and Smart Capture settings carry over. Adaptive intervals stay off until you enable them or apply a scene preset.

**New users** can run the installer and choose **Install**. Select a photo folder in **Storage**, configure a camera in **Cameras** and press **Start** in **Capture** when ready.

The installer is unsigned. Windows may show an unknown publisher warning. Compare the downloaded file's SHA-256 hash with the installer entry in **SHA256SUMS.txt**.

The long-session image processing and concurrent archive scan fixes from 1.2.1 are included. The index is stored on the PC even when photos live on a network drive. The first scan can take time. Keep a backup of important photos, especially if you enable automatic storage cleanup.

[User guide](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/blob/v1.3/README.md) · [Matching FFmpeg source](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.3/FFmpeg-9.1-source.tar.gz) · [Third-party notices](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/blob/v1.3/THIRD_PARTY_NOTICES.md)
