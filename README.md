# FFmpeg Native DLL Probe (.NET 10)

A small ASP.NET Core test site to determine whether the hosting server can load and use FFmpeg's **native shared DLLs inside the .NET process**. It does not start `ffmpeg.exe` or `ffprobe.exe`.

## What it does

The home page has two buttons:

1. **Test info / DLL loading** — reports the server/runtime architecture, checks the expected native DLL files, finds the first video in `wwwroot/video`, then attempts to open it through FFMediaToolkit. Opening the file is the real native-library load/decode-path test.
2. **Decode video frames** — opens the first supported video in `wwwroot/video`, decodes two frames at different timestamps, saves them as JPEGs in `wwwroot/frames`, and displays them in the browser.

## 1. Add a test video

Copy one video into:

```text
wwwroot/video/
```

The app checks the first alphabetically named file with one of these extensions: `.mp4`, `.m4v`, `.mov`, `.mkv`, `.avi`, `.webm`, `.wmv`, `.mpeg`, `.mpg`.

## 2. Add FFmpeg native DLLs

This project uses **FFMediaToolkit 4.8.1**, which documents support for FFmpeg **7.x shared builds**. The FFMediaToolkit NuGet package does not include the native FFmpeg DLLs.

Download a Windows **shared** FFmpeg 7.x build (not a static-only build), extract it, and copy the DLL files from its `bin` directory into this project's `ffmpeg` folder:

```text
FFmpegNativeProbe/
  ffmpeg/
    avcodec-61.dll
    avformat-61.dll
    avutil-59.dll
    swresample-5.dll
    swscale-8.dll
    ...other DLLs from the same bin directory...
```

Copying all DLLs from that `bin` folder is recommended because FFmpeg builds can have additional runtime dependencies. Do not mix DLLs from different FFmpeg builds or versions. The app checks for the five core DLL names above and points FFMediaToolkit at this folder.

The DLL directory is deliberately **outside `wwwroot`**, so the native libraries are not exposed as public static files.

## 3. Build and run

Requires the .NET 10 SDK.

```bash
dotnet restore
dotnet build -c Release
dotnet run -c Release
```

Open the local URL printed by ASP.NET Core.

## 4. Publish for Windows x64 hosting

```bash
dotnet publish -c Release -r win-x64 --self-contained false -o publish
```

Make sure the published deployment contains the `ffmpeg` folder and its DLLs, plus `wwwroot/video` and the test video. Depending on the deployment method, confirm the folder is copied alongside the published application files. The project copies the `ffmpeg/.gitkeep` marker, but native DLLs you add to that folder should also be included in the publish output.

For Plesk/IIS, deploy the published output and browse to the application. This test can prove whether the application identity is permitted to load native DLLs and decode the selected file. It cannot guarantee that production-scale video processing will fit the host's CPU, memory, or request-time limits.

## Expected results

- **All core DLLs missing:** the DLL files were not deployed to the expected folder.
- **DLLs found, load fails:** likely wrong FFmpeg major version, x86/x64 mismatch, missing dependent DLL, blocked native loading, or incompatible runtime build.
- **Info succeeds and video frames display:** native FFmpeg DLL loading and actual video decoding work in the hosting environment.

## Notes

- Target framework: `net10.0`.
- Process target: x64.
- Managed wrapper: FFMediaToolkit 4.8.1.
- Native dependency: FFmpeg 7.x shared Windows DLLs.
- Frame image output: SixLabors.ImageSharp.
- This is a diagnostic proof of concept, not a production upload or job-queue system.
- FFMediaToolkit is MIT-licensed; the FFmpeg binary build has its own LGPL/GPL licensing terms. Check the chosen build's license and enabled codecs before redistribution.
