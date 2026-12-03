using System.Diagnostics;
using System.Runtime.InteropServices;
using FFMediaToolkit;
using FFMediaToolkit.Audio;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Encoding;
using FFMediaToolkit.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<VideoProbeService>();
var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", async (VideoProbeService p) => Results.Ok(await p.GetInfoAsync()));

app.MapPost("/api/video", async (VideoProbeService p) =>
{
    try { return Results.Ok(await p.ExtractPreviewFramesAsync()); }
    catch (Exception ex) { return Results.Problem(title: "Video decoding failed", detail: ex.ToString(), statusCode: 500); }
});

app.MapPost("/api/watermark", async (VideoProbeService p) =>
{
    try { return Results.Ok(await p.CreateWatermarkedPreviewAsync()); }
    catch (Exception ex) { return Results.Problem(title: "Watermark preview failed", detail: ex.ToString(), statusCode: 500); }
});

app.MapPost("/api/audio", async (VideoProbeService p) =>
{
    try { return Results.Ok(await p.ExtractAudioAsync()); }
    catch (Exception ex) { return Results.Problem(title: "Audio extraction failed", detail: ex.ToString(), statusCode: 500); }
});

app.MapPost("/api/encode", async (VideoProbeService p) =>
{
    try { return Results.Ok(await p.CreateWatermarkedVideoAsync()); }
    catch (Exception ex) { return Results.Problem(title: "Video encoding failed", detail: ex.ToString(), statusCode: 500); }
});

app.MapFallbackToFile("index.html");
app.Run();

public sealed class VideoProbeService
{
    private static readonly string[] RequiredDlls =
    [
        "avcodec-61.dll", "avformat-61.dll", "avutil-59.dll",
        "swresample-5.dll", "swscale-8.dll"
    ];

    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['A'] = ["01110","10001","10001","11111","10001","10001","10001"],
        ['C'] = ["01111","10000","10000","10000","10000","10000","01111"],
        ['D'] = ["11110","10001","10001","10001","10001","10001","11110"],
        ['E'] = ["11111","10000","10000","11110","10000","10000","11111"],
        ['G'] = ["01111","10000","10000","10111","10001","10001","01111"],
        ['L'] = ["10000","10000","10000","10000","10000","10000","11111"],
        ['N'] = ["10001","11001","11001","10101","10011","10011","10001"],
        ['O'] = ["01110","10001","10001","10001","10001","10001","01110"],
        ['R'] = ["11110","10001","10001","11110","10100","10010","10001"],
        ['S'] = ["01111","10000","10000","01110","00001","00001","11110"],
        ['T'] = ["11111","00100","00100","00100","00100","00100","00100"],
        ['0'] = ["01110","10001","10011","10101","11001","10001","01110"],
        ['1'] = ["00100","01100","00100","00100","00100","00100","01110"],
        ['2'] = ["01110","10001","00001","00010","00100","01000","11111"],
        ['3'] = ["11110","00001","00001","01110","00001","00001","11110"],
        ['4'] = ["00010","00110","01010","10010","11111","00010","00010"],
        ['5'] = ["11111","10000","10000","11110","00001","00001","11110"],
        ['6'] = ["01110","10000","10000","11110","10001","10001","01110"],
        ['7'] = ["11111","00001","00010","00100","01000","01000","01000"],
        ['8'] = ["01110","10001","10001","01110","10001","10001","01110"],
        ['9'] = ["01110","10001","10001","01111","00001","00001","11110"],
        ['-'] = ["00000","00000","00000","11111","00000","00000","00000"],
        [':'] = ["00000","00100","00100","00000","00100","00100","00000"],
        [' '] = ["00000","00000","00000","00000","00000","00000","00000"]
    };

    private readonly string ffmpegDir, videoDir, framesDir, outputDir;
    private readonly SemaphoreSlim gate = new(1, 1);

    public VideoProbeService(IWebHostEnvironment env)
    {
        var root = env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot");
        ffmpegDir = Path.Combine(env.ContentRootPath, "ffmpeg");
        videoDir = Path.Combine(root, "video");
        framesDir = Path.Combine(root, "frames");
        outputDir = Path.Combine(root, "outputs");
        Directory.CreateDirectory(ffmpegDir);
        Directory.CreateDirectory(videoDir);
        Directory.CreateDirectory(framesDir);
        Directory.CreateDirectory(outputDir);
        FFmpegLoader.FFmpegPath = ffmpegDir;
    }

    public async Task<object> GetInfoAsync()
    {
        await gate.WaitAsync();
        try
        {
            var video = FindVideo();
            var dlls = RequiredDlls.Select(n => new { name = n, exists = File.Exists(Path.Combine(ffmpegDir, n)) }).ToArray();
            var missing = dlls.Where(x => !x.exists).Select(x => x.name).ToArray();
            var result = new Dictionary<string, object?>
            {
                ["serverTimeUtc"] = DateTimeOffset.UtcNow,
                ["framework"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ["operatingSystem"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                ["processArchitecture"] = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                ["is64BitProcess"] = Environment.Is64BitProcess,
                ["ffmpegDirectory"] = ffmpegDir,
                ["nativeLibraries"] = dlls,
                ["videoDirectory"] = videoDir,
                ["videoFile"] = video == null ? null : new { name = Path.GetFileName(video), sizeBytes = new FileInfo(video).Length },
                ["ffmpegNativeLibrariesPresent"] = missing.Length == 0,
                ["missingLibraries"] = missing
            };
            if (missing.Length > 0) { result["result"] = "FFmpeg 7.x shared-build DLLs are missing."; return result; }
            if (video == null) { result["result"] = "Native DLLs are present, but no video was found in wwwroot/video."; return result; }

            try
            {
                using var media = MediaFile.Open(video, new MediaOptions { StreamsToLoad = MediaMode.Video, VideoPixelFormat = ImagePixelFormat.Bgr24 });
                var vi = media.Video.Info;
                result["ffmpegLoadedAndVideoOpened"] = true;
                result["video"] = new
                {
                    codec = vi.CodecName, duration = vi.Duration.ToString(),
                    durationSeconds = vi.Duration.TotalSeconds,
                    width = vi.FrameSize.Width, height = vi.FrameSize.Height,
                    frameRate = vi.AvgFrameRate.ToString(), frameCount = vi.NumberOfFrames,
                    pixelFormat = vi.PixelFormat.ToString(), isVariableFrameRate = vi.IsVariableFrameRate,
                    bitrateKbps = media.Info.Bitrate / 1000.0
                };
                result["result"] = "SUCCESS: FFmpeg loaded and the video opened.";
            }
            catch (Exception ex)
            {
                result["ffmpegLoadedAndVideoOpened"] = false;
                result["loadOrOpenError"] = ex.ToString();
                result["result"] = "DLLs found, but FFmpeg could not open the video.";
            }
            return result;
        }
        finally { gate.Release(); }
    }

    public async Task<object> ExtractPreviewFramesAsync()
    {
        await gate.WaitAsync();
        try
        {
            var path = FindVideo() ?? throw new FileNotFoundException("Place a supported video in wwwroot/video.");
            EnsureDlls();
            using var media = MediaFile.Open(path, new MediaOptions { StreamsToLoad = MediaMode.Video, VideoPixelFormat = ImagePixelFormat.Bgr24 });
            var info = media.Video.Info;
            var duration = Math.Max(0.1, info.Duration.TotalSeconds);
            var low = duration * 0.10;
            var range = duration * 0.80;
            var times = new[] { low + Random.Shared.NextDouble() * range, low + Random.Shared.NextDouble() * range }.OrderBy(x => x).ToArray();
            var frames = new List<object>();
            foreach (var seconds in times)
            {
                var decoded = DecodeFrame(media, seconds);
                using var image = decoded.Image;
                var name = $"frame-{Guid.NewGuid():N}.jpg";
                await image.SaveAsJpegAsync(Path.Combine(framesDir, name));
                frames.Add(new { timeSeconds = Math.Round(seconds, 3), width = decoded.Width, height = decoded.Height, url = "/frames/" + name });
            }
            return new { success = true, videoFile = Path.GetFileName(path), codec = info.CodecName, duration = info.Duration.ToString(), frameSize = $"{info.FrameSize.Width} x {info.FrameSize.Height}", frames };
        }
        finally { gate.Release(); }
    }

    public async Task<object> CreateWatermarkedPreviewAsync()
    {
        await gate.WaitAsync();
        try
        {
            var source = Directory.EnumerateFiles(framesDir, "frame-*.jpg").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                ?? throw new FileNotFoundException("Decode video frames first.");
            using var image = await Image.LoadAsync<Bgr24>(source);
            DrawWatermark(image);
            var name = $"watermarked-{Guid.NewGuid():N}.jpg";
            await image.SaveAsJpegAsync(Path.Combine(framesDir, name));
            return new { success = true, source = "/frames/" + Path.GetFileName(source), url = "/frames/" + name, width = image.Width, height = image.Height, watermark = "TRANSLOG", message = "A separate watermarked preview was created; the source frame is unchanged." };
        }
        finally { gate.Release(); }
    }

    public async Task<object> ExtractAudioAsync()
    {
        await gate.WaitAsync();
        try
        {
            EnsureDlls();
            var source = FindVideo() ?? throw new FileNotFoundException("No video found in wwwroot/video.");
            var timer = Stopwatch.StartNew();
            using var input = MediaFile.Open(source, new MediaOptions { StreamsToLoad = MediaMode.Audio });
            var ai = input.Audio.Info;
            if (ai.NumChannels < 1 || ai.SampleRate < 1) throw new InvalidOperationException("The source has no usable audio stream.");
            var name = $"audio-{Guid.NewGuid():N}.wav";
            var outputPath = Path.Combine(outputDir, name);
            long dataBytes = 0;
            using (var fs = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var writer = new BinaryWriter(fs))
            {
                WriteWavHeader(writer, ai.SampleRate, ai.NumChannels, 0);
                while (input.Audio.TryGetNextFrame(out AudioData audioFrame))
                {
                    // FFMediaToolkit returns Span<float>; copy each channel into an array
                    // so the channel buffers can be indexed together below.
                    var channels = new float[ai.NumChannels][];
                    for (var ch = 0; ch < ai.NumChannels; ch++)
                        channels[ch] = audioFrame.GetChannelData((uint)ch).ToArray();

                    var count = channels[0].Length;
                    for (var i = 0; i < count; i++)
                    for (var ch = 0; ch < ai.NumChannels; ch++)
                    {
                        var sample = Math.Clamp(channels[ch][i], -1f, 1f);
                        var pcm = (short)Math.Round(sample < 0 ? sample * 32768f : sample * 32767f);
                        writer.Write(pcm);
                        dataBytes += 2;
                    }
                }
                if (dataBytes == 0) throw new InvalidOperationException("The audio stream decoded no samples.");
                fs.Position = 0;
                WriteWavHeader(writer, ai.SampleRate, ai.NumChannels, checked((int)dataBytes));
            }
            timer.Stop();
            return new { success = true, sourceFile = Path.GetFileName(source), url = "/outputs/" + name, fileName = name, sampleRate = ai.SampleRate, channels = ai.NumChannels, bitsPerSample = 16, format = "PCM WAV", sizeBytes = new FileInfo(outputPath).Length, elapsedSeconds = Math.Round(timer.Elapsed.TotalSeconds, 3) };
        }
        finally { gate.Release(); }
    }

    public async Task<object> CreateWatermarkedVideoAsync()
    {
        await gate.WaitAsync();
        try
        {
            EnsureDlls();
            var source = FindVideo() ?? throw new FileNotFoundException("No video found in wwwroot/video.");
            var timer = Stopwatch.StartNew();
            var name = $"translog-watermarked-{Guid.NewGuid():N}.mp4";
            var outputPath = Path.Combine(outputDir, name);
            double sourceDuration;
            int outWidth = 0, outHeight = 0, frameCount = 0, droppedFrames = 0, audioAdjusted = 0;
            double fps = 30;
            int targetVideoBps = 0;
            double sourceBps = 0;

            using (var input = MediaFile.Open(source, new MediaOptions
            {
                StreamsToLoad = MediaMode.Audio | MediaMode.Video,
                VideoPixelFormat = ImagePixelFormat.Bgr24
            }))
            {
                var vi = input.Video.Info;
                sourceDuration = vi.Duration.TotalSeconds;
                var width = checked((int)vi.FrameSize.Width);
                var height = checked((int)vi.FrameSize.Height);
                outWidth = width;
                outHeight = height;

                // Phone videos are often variable frame rate; RealFrameRate can be
                // a nonsense value such as 1000/1 or 90000/1. Use the average rate,
                // and fall back to 30 fps when it is missing or out of range.
                // Whole-number rate keeps the time base simple (1/fps).
                fps = Math.Round(vi.AvgFrameRate);
                if (double.IsNaN(fps) || fps < 1 || fps > 60) fps = 30;

                // Match the size of the original: take the source's overall bitrate,
                // minus the 64 kbps sound, and ask the encoder for that. (CRF was
                // not giving small files: the encoder's default bitrate won.)
                // Kept between 300 kbps and 2 Mbps; 1 Mbps if the source gives none.
                double sourceTotalBps = input.Info.Bitrate;
                targetVideoBps = sourceTotalBps > 0
                    ? (int)Math.Clamp(sourceTotalBps - 64_000, 300_000, 2_000_000)
                    : 1_000_000;
                sourceBps = sourceTotalBps;

                var videoSettings = new VideoEncoderSettings(width, height)
                {
                    Framerate = (int)fps,
                    EncoderPreset = EncoderPreset.Fast,
                    Bitrate = targetVideoBps
                };

                var audioInfo = input.Audio.Info;
                using var output = MediaBuilder.CreateContainer(outputPath)
                    .WithVideo(videoSettings)
                    .WithAudio(new AudioEncoderSettings(audioInfo.SampleRate, audioInfo.NumChannels, AudioCodec.AAC)
                    {
                        SampleFormat = audioInfo.SampleFormat,
                        SamplesPerFrame = audioInfo.SamplesPerFrame,
                        // Same rate the phone records at (6f1). Sample rate and
                        // channels stay as the source, so no resampling is needed.
                        Bitrate = 64_000
                    })
                    .Create();

                var videoIn = input.Video;
                var audioIn = input.Audio;
                var audioStillAvailable = true;
                var sampleRate = audioInfo.SampleRate;
                long nextAudioPts = 0;
                // The encoder's time base is 1/fps, so every frame lands in a whole
                // "frame slot" (PTS). Two source frames closer together than one slot
                // round to the same PTS, which FFMediaToolkit rejects. We work out the
                // slot ourselves and skip a frame whose slot is already used (keeps
                // the video in step with the sound, unlike pushing frames forward).
                long lastPts = -1;

                while (videoIn.TryGetNextFrame(out ImageData imageData))
                {
                    var frameTimestamp = videoIn.Position;
                    var pts = (long)Math.Round(frameTimestamp.TotalSeconds * fps);

                    if (pts <= lastPts)
                    {
                        droppedFrames++;
                        continue;
                    }

                    var frameBytes = imageData.Data.ToArray();
                    using (var frameImage = Image.LoadPixelData<Bgr24>(
                        MemoryMarshal.Cast<byte, Bgr24>(frameBytes.AsSpan()), width, height))
                    {
                        DrawWatermark(frameImage);
                        var pixels = new byte[checked(width * height * 3)];
                        frameImage.CopyPixelDataTo(MemoryMarshal.Cast<byte, Bgr24>(pixels.AsSpan()));

                        // FFMediaToolkit 4.8.1 ImageData uses pixel buffer + System.Drawing.Size + stride.
                        var imageDataOut = new ImageData(
                            pixels,
                            ImagePixelFormat.Bgr24,
                            new System.Drawing.Size(width, height),
                            checked(width * 3));

                        output.Video.AddFrame(imageDataOut, pts);
                    }

                    lastPts = pts;
                    frameCount++;

                    while (audioStillAvailable && audioIn.Position < frameTimestamp &&
                           (audioStillAvailable = audioIn.TryGetNextFrame(out AudioData audioData)))
                    {
                        WriteAudio(audioData);
                    }
                }

                // Sound left over after the last video frame.
                while (audioStillAvailable &&
                       (audioStillAvailable = audioIn.TryGetNextFrame(out AudioData tail)))
                {
                    WriteAudio(tail);
                }

                // Audio time base is 1/sample rate, so the PTS is counted in samples.
                // Phone audio often has small overlaps or a negative start, which gives
                // a PTS equal to or before the last one and FFMediaToolkit refuses it.
                // Keep the source time when it is ahead, otherwise carry on straight
                // after the last written samples (no sound is dropped).
                void WriteAudio(AudioData data)
                {
                    var sourcePts = (long)Math.Round(audioIn.Position.TotalSeconds * sampleRate);
                    var audioPts = Math.Max(Math.Max(sourcePts, 0), nextAudioPts);
                    if (audioPts != sourcePts) audioAdjusted++;
                    output.Audio.AddFrame(data, audioPts);
                    nextAudioPts = audioPts + data.NumSamples;
                }
            }

            timer.Stop();
            var size = new FileInfo(outputPath).Length;
            var factor = timer.Elapsed.TotalSeconds > 0 ? sourceDuration / timer.Elapsed.TotalSeconds : 0;
            return new
            {
                success = true, sourceFile = Path.GetFileName(source), url = "/outputs/" + name,
                fileName = name, codec = "H.264 video (source bitrate) + AAC audio 64 kbps", sourceBitrateKbps = Math.Round(sourceBps / 1000), targetVideoKbps = targetVideoBps / 1000, sourceSizeMB = Math.Round(new FileInfo(source).Length / 1024d / 1024d, 2), width = outWidth, height = outHeight,
                framesEncoded = frameCount, framesSkipped = droppedFrames, audioFramesShifted = audioAdjusted, outputFps = Math.Round(fps, 3), sourceDurationSeconds = Math.Round(sourceDuration, 3),
                elapsedSeconds = Math.Round(timer.Elapsed.TotalSeconds, 3), realTimeFactor = Math.Round(factor, 2),
                outputSizeBytes = size, outputSizeMB = Math.Round(size / 1024d / 1024d, 2),
                watermark = "TRANSLOG", message = "The new MP4 was created. The source video was not modified."
            };
        }
        finally { gate.Release(); }
    }

    private static void WriteWavHeader(BinaryWriter w, int rate, int channels, int length)
    {
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + length);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        w.Write(length);
    }

    private void EnsureDlls()
    {
        var missing = RequiredDlls.Where(n => !File.Exists(Path.Combine(ffmpegDir, n))).ToArray();
        if (missing.Length > 0) throw new FileNotFoundException("Missing FFmpeg DLLs: " + string.Join(", ", missing));
    }

    private static (Image<Bgr24> Image, int Width, int Height) DecodeFrame(MediaFile media, double seconds)
    {
        using var frame = media.Video.GetFrame(TimeSpan.FromSeconds(seconds));
        var w = checked((int)frame.ImageSize.Width);
        var h = checked((int)frame.ImageSize.Height);
        var bytes = frame.Data.ToArray();
        return (Image.LoadPixelData<Bgr24>(MemoryMarshal.Cast<byte, Bgr24>(bytes.AsSpan()), w, h), w, h);
    }

    private static void DrawWatermark(Image<Bgr24> image)
    {
        var scale = Math.Max(1, Math.Min(image.Width, image.Height) / 600);
        var pad = 8 * scale;
        var title = "TRANSLOG";
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        var textWidth = Math.Max(TextWidth(title), TextWidth(stamp)) * scale;
        var panelWidth = textWidth + pad * 2 + 4 * scale;
        var panelHeight = 20 * scale + pad * 2;
        var margin = 10 * scale;
        var left = Math.Max(0, image.Width - panelWidth - margin);
        var top = Math.Max(0, image.Height - panelHeight - margin);
        FillRect(image, left, top, panelWidth, panelHeight, 8, 20, 38, 205);
        FillRect(image, left, top, 4 * scale, panelHeight, 249, 115, 22, 255);
        var tx = left + pad + 4 * scale;
        var ty = top + pad;
        DrawText(image, title, tx, ty, scale, 249, 115, 22, 255);
        DrawText(image, stamp, tx, ty + 10 * scale, scale, 245, 247, 250, 255);
    }

    private static int TextWidth(string s) => s.Length == 0 ? 0 : s.Length * 6 - 1;

    private static void DrawText(Image<Bgr24> image, string text, int x, int y, int scale, byte r, byte g, byte b, byte alpha)
    {
        var cursor = x;
        foreach (var c in text)
        {
            if (Font.TryGetValue(char.ToUpperInvariant(c), out var rows))
            for (var row = 0; row < rows.Length; row++)
            for (var col = 0; col < rows[row].Length; col++)
                if (rows[row][col] == '1')
                    FillRect(image, cursor + col * scale, y + row * scale, scale, scale, r, g, b, alpha);
            cursor += 6 * scale;
        }
    }

    private static void FillRect(Image<Bgr24> image, int x, int y, int w, int h, byte r, byte g, byte b, byte alpha)
    {
        var xs = Math.Clamp(x, 0, image.Width);
        var ys = Math.Clamp(y, 0, image.Height);
        var xe = Math.Clamp(x + w, 0, image.Width);
        var ye = Math.Clamp(y + h, 0, image.Height);
        var a = alpha / 255f;
        for (var py = ys; py < ye; py++)
        for (var px = xs; px < xe; px++)
        {
            var old = image[px, py];
            // Bgr24 constructor order: B, G, R.
            image[px, py] = new Bgr24(
                (byte)(old.B * (1 - a) + b * a),
                (byte)(old.G * (1 - a) + g * a),
                (byte)(old.R * (1 - a) + r * a));
        }
    }

    private string? FindVideo()
    {
        if (!Directory.Exists(videoDir)) return null;
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".mpeg", ".mpg"
        };
        return Directory.EnumerateFiles(videoDir)
            .Where(p => extensions.Contains(Path.GetExtension(p)))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }
}
