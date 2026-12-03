PleakVideo Program.cs patch

Replace your existing Program.cs with the included file.

Fixes included:
- AudioData.GetChannelData(uint) returns Span<float>; each channel is copied with ToArray().
- ImageSharp pixel loading uses MemoryMarshal.Cast<byte, Bgr24>().
- ImageSharp CopyPixelDataTo receives a Span<Bgr24>, not a byte[].
- DecodeFrame uses the same byte-to-Bgr24 cast.

This ZIP contains Program.cs only (plus this README). It has not been compiled against your exact project/package restore in this environment, so run:
dotnet build FFmpegNativeProbe.csproj -c Release

If the compiler reports another error, send the complete error output.
