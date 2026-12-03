PleakVideo Program.cs patch

Replace your existing Program.cs with the included file.

Latest correction:
- At the video-frame copy step, pixels.AsSpan() is passed to MemoryMarshal.Cast.
  This selects the mutable Span<Bgr24> overload required by ImageSharp's
  CopyPixelDataTo method, rather than producing ReadOnlySpan<Bgr24>.

Earlier corrections retained:
- AudioData.GetChannelData(uint) Span<float> channel data is copied with ToArray().
- ImageSharp frame loading uses a mutable Bgr24 span.
- DecodeFrame uses a mutable Bgr24 span.

Build with:
dotnet build FFmpegNativeProbe.csproj -c Release

Not compiled against your exact NuGet restore in this environment.
