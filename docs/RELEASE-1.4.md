# Viktor's TimeLapse Camera 1.4

**[Download for Windows x64](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/ViktorTimeLapse-1.4-Setup.exe)** · [Guide and screenshots](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/blob/v1.4/README.md) · [SHA-256 checksums](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/SHA256SUMS.txt)

Version 1.4 adds a video editor with short previews, motion-based timing and a background export queue. FFmpeg and the .NET runtime are included in the installer. No separate download is required.

## Preview and adjust your video

- **Preview a segment** for up to five seconds. Choose a quick sample or a higher-quality view, drag the divider to compare the two sides and check the luminance graph.
- **Smooth exposure changes** with automatic, light, standard, strong or custom deflicker settings.
- **Stabilize the frame** to compensate for small shifts and rotations. Preview edge cropping and limit how much of the image can be trimmed.
- **Adjust color and detail** with automatic white balance, highlights, shadows, brightness, contrast, saturation, temperature, tint, sharpening and noise reduction.
- **Reframe a shot** for 16:9, 9:16, square, 4:3, 21:9 or custom dimensions. Choose which part of the image stays in view.
- **Layer watermarks** with dates, times, elapsed time, day and photo numbers, camera names, text and logos. Drag the position marker and save reusable templates. Export leaves original JPEGs untouched.

## Control timing and encoding

- **Adapt speed to motion** to shorten quiet stretches and linger on activity. Set a target duration to fit a fixed length.
- **Choose an export preset** for 1080p, 4K, 60 fps, smaller files, social video or original size. Custom settings remain available.
- **Test hardware encoders** for NVIDIA NVENC, Intel Quick Sync and AMD AMF. Automatic mode can fall back to CPU encoding.
- **Batch by date, camera or both.** Queue multiple jobs, pause, resume, cancel or retry, and receive a completion notification. Keep the app running in the tray to finish the queue.

Analysis and rendering run in a separate, lower-priority process. The app feeds frames to FFmpeg as it encodes them. Pause export if you need more resources on a busy PC. If automatic cleanup is enabled, your photo quota still applies during an export.

## Install or update

Existing users can finish any active export and select **Settings → Software updates → Check now**. Approve the download and restart. For a manual update, exit the app from its tray icon, run the installer and choose **Update**. Your schedules and archive carry over.

For a first installation, select **Install**, choose the archive folder in **Storage**, configure a camera and select **Start** in **Capture**.

The interface supports English, Simplified Chinese, Traditional Chinese, Russian and Japanese. The installer is unsigned. Compare the SHA-256 hash with **SHA256SUMS.txt** before manual installation.

[Matching FFmpeg source](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.4/FFmpeg-9.1-source.tar.gz) · [Third-party notices](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/blob/v1.4/THIRD_PARTY_NOTICES.md)
