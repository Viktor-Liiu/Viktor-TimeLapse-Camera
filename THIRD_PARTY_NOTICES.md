# Third-party components

The [MIT license](LICENSE) covers the original application code. The installer also delivers the components below under their respective terms.

## FFmpeg

TimeLapse Camera runs a separate, unmodified `ffmpeg.exe` for video export. It passes JPEG images through a local pipe. FFmpeg is a project of the [FFmpeg developers](https://ffmpeg.org/). The Windows executable is the [Gyan 9.1 essentials build](https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip), distributed under [GNU GPL version 3](third-party/FFmpeg-GPLv3.txt). Third-party libraries in that build retain their licenses.

- [Source tree at the exact upstream revision](https://github.com/FFmpeg/FFmpeg/tree/74e4393595cf2b5857f0da925c4e0dd74ea306e5)
- [Download the matching FFmpeg source archive](https://github.com/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/download/v1.2/FFmpeg-9.1-source.tar.gz)
- [Upstream build details and external libraries](third-party/FFmpeg-build.txt) and [configuration flags](third-party/FFmpeg-configure.txt)
- SHA-256 of the upstream ZIP is `b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd`.
- SHA-256 of the encoder is `ed8f66cb877087a96f5bbb40a2944f0e764f2ad8870d5cb647360d912e62bc07`.

## Microsoft .NET

The self-contained Windows build includes the .NET runtime, Windows Desktop runtime and Windows SDK projections. See the [runtime license](third-party/Dotnet-Runtime.txt), [Windows Desktop license](third-party/Dotnet-Desktop.txt), [third-party notices](third-party/Dotnet-Third-Party.txt) and [Windows SDK package](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57).

## Screenshots

See [image credits](docs/screenshots/CREDITS.md) for the demonstration scenery. No example landscape or user library is installed with the application.
