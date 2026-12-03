
using System.Diagnostics;
using System.Buffers.Binary;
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

app.MapGet("/api/info", async (VideoProbeService probe) =>
    Results.Ok(await probe.GetInfoAsync()));

app.MapPost("/api/video", async (VideoProbeService probe) =>
{
    try
    {
        return Results.Ok(await probe.ExtractPreviewFramesAsync());
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Video decoding failed",
            detail: ex.ToString(),
            statusCode: 500);
    }
});

app.MapPost("/api/watermark", async (VideoProbeService probe) =>
{
    try
    {
        return Results.Ok(await probe.CreateWatermarkedPreviewAsync());
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Watermark preview failed",
            detail: ex.ToString(),
            statusCode: 500);
    }
});

app.MapPost("/api/audio", async (VideoProbeService probe) =>
{
    try
    {
        return Results.Ok(await probe.ExtractAudioAsync());
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Audio extraction failed",
            detail: ex.ToString(),
            statusCode: 500);
    }
});

app.MapPost("/api/encode", async (VideoProbeService probe) =>
{
    try
    {
        return Results.Ok(await probe.CreateWatermarkedVideoAsync());
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Video encoding failed",
            detail: ex.ToString(),
            statusCode: 500);
    }
});

app.MapFallbackToFile("index.html");

app.Run();

public sealed class VideoProbeService
{
    private static readonly string[] RequiredDlls =
    [
        "avcodec-61.dll",
        "avformat-61.dll",
        "avutil-59.dll",
        "swresample-5.dll",
        "swscale-8.dll"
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

    private readonly string _ffmpegDirectory;
    private readonly string _videoDirectory;
    private readonly string _framesDirectory;
    private readonly string _outputDirectory;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public VideoProbeService(IWebHostEnvironment env)
    {
        var webRoot = env.WebRootPath
            ?? Path.Combine(env.ContentRootPath, "wwwroot");

        _ffmpegDirectory = Path.Combine(env.ContentRootPath, "ffmpeg");
        _videoDirectory = Path.Combine(webRoot, "video");
        _framesDirectory = Path.Combine(webRoot, "frames");
        _outputDirectory = Path.Combine(webRoot, "outputs");

        Directory.CreateDirectory(_ffmpegDirectory);
        Directory.CreateDirectory(_videoDirectory);
        Directory.CreateDirectory(_framesDirectory);
        Directory.CreateDirectory(_outputDirectory);

        FFmpegLoader.FFmpegPath = _ffmpegDirectory;
    }

    public async Task<object> GetInfoAsync()
    {
        await _gate.WaitAsync();

        try
        {
            var video = FindVideo();

            var dlls = RequiredDlls
                .Select(n => new
                {
                    name = n,
                    exists = File.Exists(Path.Combine(_ffmpegDirectory, n))
                })
                .ToArray();

            var missing = dlls
                .Where(x => !x.exists)
                .Select(x => x.name)
                .ToArray();

            var result = new Dictionary<string, object?>
            {
                ["serverTimeUtc"] = DateTimeOffset.UtcNow,
                ["framework"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ["operatingSystem"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                ["processArchitecture"] = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                ["is64BitProcess"] = Environment.Is64BitProcess,
                ["ffmpegDirectory"] = _ffmpegDirectory,
                ["nativeLibraries"] = dlls,
                ["videoDirectory"] = _videoDirectory,
                ["videoFile"] = video == null
                    ? null
                    : new
                    {
                        name = Path.GetFileName(video),
                        sizeBytes = new FileInfo(video).Length
                    },
                ["ffmpegNativeLibrariesPresent"] = missing.Length == 0,
                ["missingLibraries"] = missing
            };

            if (missing.Length > 0)
            {
                result["result"] = "FFmpeg 7.x shared-build DLLs are missing.";
                return result;
            }

            if (video == null)
            {
                result["result"] = "Native DLLs are present, but no video was found in wwwroot/video.";
                return result;
            }

            try
            {
                using var media = MediaFile.Open(video, new MediaOptions
                {
                    StreamsToLoad = MediaMode.Video,
                    VideoPixelFormat = ImagePixelFormat.Bgr24
                });

                var vi = media.Video.Info;

                result["ffmpegLoadedAndVideoOpened"] = true;

                result["video"] = new
                {
                    codec = vi.CodecName,
                    duration = vi.Duration.ToString(),
                    durationSeconds = vi.Duration.TotalSeconds,
                    width = vi.FrameSize.Width,
                    height = vi.FrameSize.Height,
                    frameRate = vi.AvgFrameRate.ToString(),
                    frameCount = vi.NumberOfFrames,
                    pixelFormat = vi.PixelFormat.ToString(),
                    isVariableFrameRate = vi.IsVariableFrameRate,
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
        finally
        {
            _gate.Release();
        }
    }

    public async Task<object> ExtractPreviewFramesAsync()
    {
        await _gate.WaitAsync();

        try
        {
            var path = FindVideo()
                ?? throw new FileNotFoundException(
                    "Place a supported video in wwwroot/video.");

            EnsureDlls();

            using var media = MediaFile.Open(path, new MediaOptions
            {
                StreamsToLoad = MediaMode.Video,
                VideoPixelFormat = ImagePixelFormat.Bgr24
            });

            var info = media.Video.Info;
            var duration = Math.Max(0.1, info.Duration.TotalSeconds);

            var low = duration * 0.10;
            var range = duration * 0.80;

            var times = new[]
            {
                low + Random.Shared.NextDouble() * range,
                low + Random.Shared.NextDouble() * range
            }
            .OrderBy(x => x)
            .ToArray();

            var frames = new List<object>();

            foreach (var seconds in times)
            {
                var decoded = DecodeFrame(media, seconds);

                using var image = decoded.Image;

                var name = $"frame-{Guid.NewGuid():N}.jpg";

                await image.SaveAsJpegAsync(
                    Path.Combine(_framesDirectory, name));

                frames.Add(new
                {
                    timeSeconds = Math.Round(seconds, 3),
                    width = decoded.Width,
                    height = decoded.Height,
                    url = "/frames/" + name
                });
            }

            return new
            {
                success = true,
                videoFile = Path.GetFileName(path),
                codec = info.CodecName,
                duration = info.Duration.ToString(),
                frameSize = $"{info.FrameSize.Width} x {info.FrameSize.Height}",
                frames
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<object> CreateWatermarkedPreviewAsync()
    {
        await _gate.WaitAsync();

        try
        {
            var source = Directory
                .EnumerateFiles(_framesDirectory, "frame-*.jpg")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
                ?? throw new FileNotFoundException(
                    "Decode video frames first.");

            using var image = await Image.LoadAsync<Bgr24>(source);

            DrawTransLogWatermark(image);

            var name = $"watermarked-{Guid.NewGuid():N}.jpg";

            await image.SaveAsJpegAsync(
                Path.Combine(_framesDirectory, name));

            return new
            {
                success = true,
                source = "/frames/" + Path.GetFileName(source),
                url = "/frames/" + name,
                width = image.Width,
                height = image.Height,
                watermark = "TRANSLOG",
                message = "A separate watermarked preview was created; the source frame is unchanged."
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    // Extract decoded audio to standard 16-bit PCM WAV.
    public async Task<object> ExtractAudioAsync()
    {
        await _gate.WaitAsync();

        try
        {
            EnsureDlls();

            var source = FindVideo()
                ?? throw new FileNotFoundException(
                    "No video found in wwwroot/video.");

            var timer = Stopwatch.StartNew();

            using var input = MediaFile.Open(source, new MediaOptions
            {
                StreamsToLoad = MediaMode.Audio
            });

            var ai = input.Audio.Info;

            if (ai.NumChannels < 1 || ai.SampleRate < 1)
            {
                throw new InvalidOperationException(
                    "The source has no usable audio stream.");
            }

            var name = $"audio-{Guid.NewGuid():N}.wav";
            var outputPath = Path.Combine(_outputDirectory, name);

            long dataBytes = 0;

            using (var fs = new FileStream(
                outputPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None))
            using (var writer = new BinaryWriter(fs))
            {
                WriteWavHeader(
                    writer,
                    ai.SampleRate,
                    ai.NumChannels,
                    0);

                while (input.Audio.TryGetNextFrame(out AudioData audioFrame))
                {
                    var channels = new float[ai.NumChannels][];

                    for (var ch = 0; ch < ai.NumChannels; ch++)
                    {
                        channels[ch] = audioFrame.GetChannelData(ch);
                    }

                    var count = channels[0].Length;

                    for (var i = 0; i < count; i++)
                    {
                        for (var ch = 0; ch < ai.NumChannels; ch++)
                        {
                            var sample = Math.Clamp(
                                channels[ch][i],
                                -1f,
                                1f);

                            var pcm = (short)Math.Round(
                                sample < 0
                                    ? sample * 32768f
                                    : sample * 32767f);

                            writer.Write(pcm);
                            dataBytes += 2;
                        }
                    }
                }

                if (dataBytes == 0)
                {
                    throw new InvalidOperationException(
                        "The audio stream decoded no samples.");
                }

                fs.Position = 0;

                WriteWavHeader(
                    writer,
                    ai.SampleRate,
                    ai.NumChannels,
                    checked((int)dataBytes));
            }

            timer.Stop();

            return new
            {
                success = true,
                sourceFile = Path.GetFileName(source),
                url = "/outputs/" + name,
                fileName = name,
                sampleRate = ai.SampleRate,
                channels = ai.NumChannels,
                bitsPerSample = 16,
                format = "PCM WAV",
                sizeBytes = new FileInfo(outputPath).Length,
                elapsedSeconds = Math.Round(
                    timer.Elapsed.TotalSeconds,
                    3)
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    // Decode every source frame, burn the TransLog watermark,
    // then encode H.264/AAC MP4.
    public async Task<object> CreateWatermarkedVideoAsync()
    {
        await _gate.WaitAsync();

        try
        {
            EnsureDlls();

            var source = FindVideo()
                ?? throw new FileNotFoundException(
                    "No video found in wwwroot/video.");

            var timer = Stopwatch.StartNew();

            var name = $"translog-watermarked-{Guid.NewGuid():N}.mp4";
            var outputPath = Path.Combine(_outputDirectory, name);

            double sourceDuration;

            int outputWidth = 0;
            int outputHeight = 0;
            int frameCount = 0;

            using (var input = MediaFile.Open(source, new MediaOptions
            {
                StreamsToLoad = MediaMode.Audio | MediaMode.Video,
                VideoPixelFormat = ImagePixelFormat.Bgr24
            }))
            {
                var vi = input.Video.Info;

                sourceDuration = vi.Duration.TotalSeconds;

                // Convert FFMediaToolkit dimensions to ImageSharp int dimensions.
                var width = checked((int)vi.FrameSize.Width);
                var height = checked((int)vi.FrameSize.Height);

                outputWidth = width;
                outputHeight = height;

                // FFMediaToolkit encoder expects unsigned dimensions.
                var videoSettings = new VideoEncoderSettings(
                    (uint)width,
                    (uint)height)
                {
                    FramerateRational = vi.RealFrameRate,
                    EncoderPreset = EncoderPreset.Fast,
                    CRF = 23
                };

                var audioInfo = input.Audio.Info;

                using var output = MediaBuilder.CreateContainer(outputPath)
                    .WithVideo(videoSettings)
                    .WithAudio(new AudioEncoderSettings(
                        audioInfo.SampleRate,
                        audioInfo.NumChannels,
                        AudioCodec.AAC)
                    {
                        SampleFormat = audioInfo.SampleFormat,
                        SamplesPerFrame = audioInfo.SamplesPerFrame
                    })
                    .Create();

                var videoIn = input.Video;
                var audioIn = input.Audio;

                var audioStillAvailable = true;

                while (videoIn.TryGetNextFrame(out ImageData imageData))
                {
                    // ImageData is a ref struct. Consume synchronously.
                    var frameBytes = imageData.Data.ToArray();

                    using (var frameImage =
                        Image.LoadPixelData<Bgr24>(
                            frameBytes,
                            width,
                            height))
                    {
                        DrawTransLogWatermark(frameImage);

                        var pixels = new byte[
                            checked(width * height * 3)];

                        frameImage.CopyPixelDataTo(pixels);

                        // FFMediaToolkit ImageData expects uint dimensions.
                        var watermarkedData = new ImageData(
                            pixels,
                            ImagePixelFormat.Bgr24,
                            (uint)width,
                            (uint)height);

                        output.Video.AddFrame(
                            watermarkedData,
                            videoIn.Position);
                    }

                    frameCount++;

                    while (
                        audioStillAvailable &&
                        audioIn.Position < videoIn.Position &&
                        (audioStillAvailable =
                            audioIn.TryGetNextFrame(out AudioData audioData)))
                    {
                        output.Audio.AddFrame(
                            audioData,
                            audioIn.Position);
                    }
                }
            }

            timer.Stop();

            var size = new FileInfo(outputPath).Length;

            var realtime = timer.Elapsed.TotalSeconds > 0
                ? sourceDuration / timer.Elapsed.TotalSeconds
                : 0;

            return new
            {
                success = true,
                sourceFile = Path.GetFileName(source),
                url = "/outputs/" + name,
                fileName = name,
                codec = "H.264 video + AAC audio",
                width = outputWidth,
                height = outputHeight,
                framesEncoded = frameCount,
                sourceDurationSeconds = Math.Round(sourceDuration, 3),
                elapsedSeconds = Math.Round(
                    timer.Elapsed.TotalSeconds,
                    3),
                realTimeFactor = Math.Round(realtime, 2),
                outputSizeBytes = size,
                outputSizeMB = Math.Round(
                    size / 1024d / 1024d,
                    2),
                watermark = "TRANSLOG",
                message = "The new MP4 was created. The source video was not modified."
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void WriteWavHeader(
        BinaryWriter writer,
        int sampleRate,
        int channels,
        int dataLength)
    {
        writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
    }

    private void EnsureDlls()
    {
        var missing = RequiredDlls
            .Where(n => !File.Exists(
                Path.Combine(_ffmpegDirectory, n)))
            .ToArray();

        if (missing.Length > 0)
        {
            throw new FileNotFoundException(
                "Missing FFmpeg DLLs: " +
                string.Join(", ", missing));
        }
    }

    private static (
        Image<Bgr24> Image,
        int Width,
        int Height) DecodeFrame(
            MediaFile media,
            double seconds)
    {
        using var frame = media.Video.GetFrame(
            TimeSpan.FromSeconds(seconds));

        // FFMediaToolkit frame dimensions are uint.
        // ImageSharp requires int.
        var width = checked((int)frame.ImageSize.Width);
        var height = checked((int)frame.ImageSize.Height);

        return (
            Image.LoadPixelData<Bgr24>(
                frame.Data.ToArray(),
                width,
                height),
            width,
            height);
    }

    private static void DrawTransLogWatermark(Image<Bgr24> image)
    {
        var scale = Math.Max(
            1,
            Math.Min(image.Width, image.Height) / 600);

        var pad = 8 * scale;

        var title = "TRANSLOG";
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        var textWidth = Math.Max(
            TextWidth(title),
            TextWidth(stamp)) * scale;

        var panelWidth = textWidth + pad * 2 + 4 * scale;
        var panelHeight = 20 * scale + pad * 2;

        var margin = 10 * scale;

        var left = Math.Max(
            0,
            image.Width - panelWidth - margin);

        var top = Math.Max(
            0,
            image.Height - panelHeight - margin);

        FillRect(
            image,
            left,
            top,
            panelWidth,
            panelHeight,
            8,
            20,
            38,
            205);

        FillRect(
            image,
            left,
            top,
            4 * scale,
            panelHeight,
            249,
            115,
            22,
            255);

        var tx = left + pad + 4 * scale;
        var ty = top + pad;

        DrawText(
            image,
            title,
            tx,
            ty,
            scale,
            249,
            115,
            22,
            255);

        DrawText(
            image,
            stamp,
            tx,
            ty + 10 * scale,
            scale,
            245,
            247,
            250,
            255);
    }

    private static int TextWidth(string s)
    {
        return s.Length == 0
            ? 0
            : s.Length * 6 - 1;
    }

    private static void DrawText(
        Image<Bgr24> image,
        string text,
        int x,
        int y,
        int scale,
        byte r,
        byte g,
        byte b,
        byte alpha)
    {
        var cursor = x;

        foreach (var c in text)
        {
            if (Font.TryGetValue(
                char.ToUpperInvariant(c),
                out var rows))
            {
                for (var row = 0; row < rows.Length; row++)
                {
                    for (var col = 0; col < rows[row].Length; col++)
                    {
                        if (rows[row][col] == '1')
                        {
                            FillRect(
                                image,
                                cursor + col * scale,
                                y + row * scale,
                                scale,
                                scale,
                                r,
                                g,
                                b,
                                alpha);
                        }
                    }
                }
            }

            cursor += 6 * scale;
        }
    }

    private static void FillRect(
        Image<Bgr24> image,
        int x,
        int y,
        int w,
        int h,
        byte r,
        byte g,
        byte b,
        byte alpha)
    {
        var xs = Math.Clamp(x, 0, image.Width);
        var ys = Math.Clamp(y, 0, image.Height);
        var xe = Math.Clamp(x + w, 0, image.Width);
        var ye = Math.Clamp(y + h, 0, image.Height);

        var a = alpha / 255f;

        for (var py = ys; py < ye; py++)
        {
            for (var px = xs; px < xe; px++)
            {
                var old = image[px, py];

                // Bgr24 constructor order is B, G, R.
                image[px, py] = new Bgr24(
                    (byte)(old.B * (1 - a) + b * a),
                    (byte)(old.G * (1 - a) + g * a),
                    (byte)(old.R * (1 - a) + r * a));
            }
        }
    }

    private string? FindVideo()
    {
        if (!Directory.Exists(_videoDirectory))
        {
            return null;
        }

        var extensions = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4v", ".mov", ".mkv", ".avi",
            ".webm", ".wmv", ".mpeg", ".mpg"
        };

        return Directory
            .EnumerateFiles(_videoDirectory)
            .Where(p => extensions.Contains(
                Path.GetExtension(p)))
            .OrderBy(
                Path.GetFileName,
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }
}
