Replace your existing Program.cs with the included Program.cs.
This revision addresses the latest compiler errors:
- AudioData.GetChannelData receives a uint channel index.
- VideoEncoderSettings receives int width and height.
- ImageSharp LoadPixelData receives a Bgr24 span via MemoryMarshal.Cast.
The ImageData output constructor uses System.Drawing.Size and row stride.
Target package versions discussed: FFMediaToolkit 4.8.1 and ImageSharp 3.1.11.
I cannot run your GitHub Actions build here; the next build is needed to verify it.
