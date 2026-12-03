PleakVideo Program.cs patch

Replace your existing Program.cs with the included file.

Encoding timestamp fix:
- The decoded video's source timestamps are retained when they are later than
  the last written timestamp.
- If a timestamp is duplicate or moves backwards, the code advances it by
  the estimated average frame duration.
- Audio catch-up now compares audio timestamps against the corrected video
  timestamp used by the output stream.

This prevents FFMediaToolkit's "Cannot add a frame that occurs chronologically
before the most recently written frame" exception.

Build with:
dotnet build FFmpegNativeProbe.csproj -c Release

This source has not been compiled or run against your hosted FFmpeg DLLs here.
