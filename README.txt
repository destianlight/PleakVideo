PleakVideo Program.cs patch

Replace your existing Program.cs with the included file.

Changes:
- AudioData.GetChannelData(uint) returns Span<float>; each channel is copied with ToArray().
- ImageSharp pixel loading explicitly casts mutable byte-array spans to Span<Bgr24> using AsSpan().
- ImageSharp CopyPixelDataTo receives a Span<Bgr24>.
- DecodeFrame uses the same explicit mutable-span conversion.

Build with:
dotnet build FFmpegNativeProbe.csproj -c Release

This source has not been compiled against your exact restored package set in this environment.
