PleakVideo Program.cs patch

Replace your existing Program.cs with the included file.

Latest fix:
- VideoInfo.NumberOfFrames is nullable in this FFMediaToolkit API.
- The average-frame-duration calculation now uses GetValueOrDefault()
  and converts the result to double before passing it to TimeSpan.FromSeconds.

Previous fixes retained:
- Audio channel Span<float> copied to arrays.
- ImageSharp pixel spans use mutable Span<Bgr24>.
- Output video timestamps are forced to increase when the source timestamp
  repeats or moves backwards.
- Audio catch-up compares against the corrected video timestamp.

Build with:
dotnet build FFmpegNativeProbe.csproj -c Release

Not compiled against your exact restored package set in this environment.
