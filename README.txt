FFmpeg 7.1.1 / FFMediaToolkit 4.8.1 test update

Files:
- Program.cs
- wwwroot/index.html

Keep your existing .csproj and FFmpeg DLL deployment step.
Required native DLLs (from the ZIP's bin folder):
 avcodec-61.dll
 avformat-61.dll
 avutil-59.dll
 swresample-5.dll
 swscale-8.dll

Place the DLLs in the application's ffmpeg folder, and one source video in wwwroot/video.
The app creates wwwroot/frames and wwwroot/outputs automatically.

New endpoints:
POST /api/audio  -> extracts audio to 16-bit PCM WAV
POST /api/encode -> encodes a new H.264/AAC MP4 with TransLog watermark

The encoding endpoint uses a server-side Stopwatch and reports elapsedSeconds,
sourceDurationSeconds, realTimeFactor, output size, and frames encoded.
The browser also shows a live elapsed timer while requests are running.

IMPORTANT: This environment did not have the .NET SDK installed, so this update
could not be compiled or run here. Please build in GitHub Actions before deploying.
