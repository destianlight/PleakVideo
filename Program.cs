using FFMediaToolkit;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<VideoProbeService>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", async (VideoProbeService probe) =>
{
    var result = await probe.GetInfoAsync();
    return Results.Ok(result);
});

app.MapPost("/api/video", async (VideoProbeService probe) =>
{
    try
    {
        var result = await probe.ExtractPreviewFramesAsync();
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Video decoding failed",
            detail: ex.ToString(),
            statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.MapPost("/api/watermark", async (VideoProbeService probe) =>
{
    try
    {
        var result = await probe.CreateWatermarkedPreviewAsync();
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.Problem(
            title: "Watermark test failed",
            detail: ex.Message,
            statusCode: StatusCodes.Status500InternalServerError);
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

    // Small built-in 5x7 bitmap font. This avoids adding another NuGet dependency.
    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['A'] = ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['C'] = ["01111", "10000", "10000", "10000", "10000", "10000", "01111"],
        ['D'] = ["11110", "10001", "10001", "10001", "10001", "10001", "11110"],
        ['E'] = ["11111", "10000", "10000", "11110", "10000", "10000", "11111"],
        ['G'] = ["01111", "10000", "10000", "10111", "10001", "10001", "01111"],
        ['L'] = ["10000", "10000", "10000", "10000", "10000", "10000", "11111"],
        ['N'] = ["10001", "11001", "11001", "10101", "10011", "10011", "10001"],
        ['O'] = ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['R'] = ["11110", "10001", "10001", "11110", "10100", "10010", "10001"],
        ['S'] = ["01111", "10000", "10000", "01110", "00001", "00001", "11110"],
        ['T'] = ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
        ['0'] = ["01110", "10001", "10011", "10101", "11001", "10001", "01110"],
        ['1'] = ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
        ['2'] = ["01110", "10001", "00001", "00010", "00100", "01000", "11111"],
        ['3'] = ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
        ['4'] = ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
        ['5'] = ["11111", "10000", "10000", "11110", "00001", "00001", "11110"],
        ['6'] = ["01110", "10000", "10000", "11110", "10001", "10001", "01110"],
        ['7'] = ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
        ['8'] = ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
        ['9'] = ["01110", "10001", "10001", "01111", "00001", "00001", "01110"],
        ['-'] = ["00000", "00000", "00000", "11111", "00000", "00000", "00000"],
        [':'] = ["00000", "00100", "00100", "00000", "00100", "00100", "00000"],
        [' '] = ["00000", "00000", "00000", "00000", "00000", "00000", "00000"]
    };

    private readonly IWebHostEnvironment _environment;
    private readonly string _ffmpegDirectory;
    private readonly string _videoDirectory;
    private readonly string _framesDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public VideoProbeService(IWebHostEnvironment environment)
    {
        _environment = environment;

        _ffmpegDirectory = Path.Combine(
            environment.ContentRootPath, "ffmpeg");

        _videoDirectory = Path.Combine(
            environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"),
            "video");

        _framesDirectory = Path.Combine(
            environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"),
            "frames");

        Directory.CreateDirectory(_ffmpegDirectory);
        Directory.CreateDirectory(_videoDirectory);
        Directory.CreateDirectory(_framesDirectory);

        // Configure FFmpeg exactly once, before any FFmpeg operation.
        FFmpegLoader.FFmpegPath = _ffmpegDirectory;
    }

    public async Task<object> GetInfoAsync()
    {
        await _gate.WaitAsync();

        try
        {
            var video = FindVideo();

            var dlls = RequiredDlls.Select(name => new
            {
                name,
                exists = File.Exists(
                    Path.Combine(_ffmpegDirectory, name))
            }).ToArray();

            var missing = dlls
                .Where(x => !x.exists)
                .Select(x => x.name)
                .ToArray();

            var info = new Dictionary<string, object?>
            {
                ["serverTimeUtc"] = DateTimeOffset.UtcNow,
                ["framework"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ["operatingSystem"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                ["processArchitecture"] = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                ["is64BitProcess"] = Environment.Is64BitProcess,
                ["ffmpegDirectory"] = _ffmpegDirectory,
                ["nativeLibraries"] = dlls,
                ["videoDirectory"] = _videoDirectory,
                ["videoFile"] = video is null
                    ? null
                    : new
                    {
                        name = Path.GetFileName(video),
                        fullPath = video,
                        sizeBytes = new FileInfo(video).Length
                    },
                ["ffmpegNativeLibrariesPresent"] = missing.Length == 0,
                ["missingLibraries"] = missing
            };

            if (missing.Length > 0)
            {
                info["result"] =
                    "Native FFmpeg DLLs are missing. Copy the FFmpeg 7.x shared-build DLLs into the ffmpeg folder.";

                return info;
            }

            if (video is null)
            {
                info["result"] =
                    "Native DLL files are present, but no video file was found in wwwroot/video.";

                return info;
            }

            try
            {
                using var media = MediaFile.Open(video, new MediaOptions
                {
                    StreamsToLoad = MediaMode.Video,
                    VideoPixelFormat = ImagePixelFormat.Bgr24
                });

                var videoInfo = media.Video.Info;

                info["ffmpegLoadedAndVideoOpened"] = true;

                info["video"] = new
                {
                    codec = videoInfo.CodecName,
                    duration = videoInfo.Duration.ToString(),
                    width = videoInfo.FrameSize.Width,
                    height = videoInfo.FrameSize.Height,
                    frameRate = videoInfo.AvgFrameRate.ToString(),
                    frameCount = videoInfo.NumberOfFrames,
                    pixelFormat = videoInfo.PixelFormat.ToString(),
                    isVariableFrameRate = videoInfo.IsVariableFrameRate,
                    bitrateKbps = media.Info.Bitrate / 1000.0
                };

                info["result"] =
                    "SUCCESS: FFmpeg native libraries loaded and the video was opened successfully.";
            }
            catch (Exception ex)
            {
                info["ffmpegLoadedAndVideoOpened"] = false;
                info["loadOrOpenError"] = ex.ToString();

                info["result"] =
                    "DLL files were found, but FFmpeg could not load them or open the video.";
            }

            return info;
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
            var video = FindVideo() ?? throw new FileNotFoundException(
                "No video was found. Place an MP4 (or another supported video) in wwwroot/video.");

            var missing = RequiredDlls
                .Where(name => !File.Exists(
                    Path.Combine(_ffmpegDirectory, name)))
                .ToArray();

            if (missing.Length > 0)
            {
                throw new FileNotFoundException(
                    "Missing FFmpeg DLLs: " + string.Join(", ", missing));
            }

            // FFmpegPath was already configured in the constructor.
            // Do not set it again here.
            using var media = MediaFile.Open(video, new MediaOptions
            {
                StreamsToLoad = MediaMode.Video,
                VideoPixelFormat = ImagePixelFormat.Bgr24
            });

            var videoInfo = media.Video.Info;

            var durationSeconds = Math.Max(
                0.1,
                videoInfo.Duration.TotalSeconds);

            // Pick two random positions from the middle 80% of the video.
            // This avoids the opening/closing moments and changes on every request.
            var earliestTime = durationSeconds * 0.10;
            var latestTime = durationSeconds * 0.90;
            var availableRange = latestTime - earliestTime;

            var requestedTimes = new[]
            {
                earliestTime + (Random.Shared.NextDouble() * availableRange),
                earliestTime + (Random.Shared.NextDouble() * availableRange)
            }
            .OrderBy(seconds => seconds)
            .ToArray();

            var frames = new List<object>();

            foreach (var seconds in requestedTimes)
            {
                var decoded = DecodeFrame(media, seconds);

                using var image = decoded.Image;

                var fileName = $"frame-{Guid.NewGuid():N}.jpg";

                var outputPath = Path.Combine(
                    _framesDirectory,
                    fileName);

                await image.SaveAsJpegAsync(outputPath);

                frames.Add(new
                {
                    timeSeconds = Math.Round(seconds, 3),
                    width = decoded.Width,
                    height = decoded.Height,
                    url = "/frames/" + fileName
                });
            }

            return new
            {
                success = true,
                videoFile = Path.GetFileName(video),
                codec = videoInfo.CodecName,
                duration = videoInfo.Duration.ToString(),
                frameSize = $"{videoInfo.FrameSize.Width} x {videoInfo.FrameSize.Height}",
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
            // Only watermark an original decoded frame, never a previous watermark output.
            var sourcePath = Directory.EnumerateFiles(_framesDirectory, "frame-*.jpg")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();

            if (sourcePath is null)
            {
                throw new FileNotFoundException(
                    "No decoded frame is available. Click 'Decode video frames' first.");
            }

            using var image = await Image.LoadAsync<Bgr24>(sourcePath);
            DrawTransLogWatermark(image);

            var fileName = $"watermarked-{Guid.NewGuid():N}.jpg";
            var outputPath = Path.Combine(_framesDirectory, fileName);
            await image.SaveAsJpegAsync(outputPath);

            return new
            {
                success = true,
                source = "/frames/" + Path.GetFileName(sourcePath),
                url = "/frames/" + fileName,
                width = image.Width,
                height = image.Height,
                watermark = "TRANSLOG",
                message = "Watermark added to a separate preview. The original decoded frame was not changed."
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void DrawTransLogWatermark(Image<Bgr24> image)
    {
        var scale = Math.Max(1, Math.Min(image.Width, image.Height) / 600);
        var padding = 8 * scale;
        var title = "TRANSLOG";
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        var titleWidth = TextWidth(title, 5, 1) * scale;
        var timeWidth = TextWidth(timestamp, 5, 1) * scale;
        var panelWidth = Math.Max(titleWidth, timeWidth) + padding * 2;
        var panelHeight = (7 + 3 + 7) * scale + padding * 2;
        var margin = 10 * scale;
        var left = Math.Max(0, image.Width - panelWidth - margin);
        var top = Math.Max(0, image.Height - panelHeight - margin);

        FillRect(image, left, top, panelWidth, panelHeight, 8, 20, 38, 205);
        FillRect(image, left, top, 4 * scale, panelHeight, 249, 115, 22, 255);

        var textX = left + padding + 4 * scale;
        var textY = top + padding;
        DrawText(image, title, textX, textY, scale, 249, 115, 22, 255);
        DrawText(image, timestamp, textX, textY + 10 * scale, scale, 245, 247, 250, 255);
    }

    private static int TextWidth(string text, int glyphWidth, int spacing)
        => text.Length == 0 ? 0 : text.Length * (glyphWidth + spacing) - spacing;

    private static void DrawText(
        Image<Bgr24> image, string text, int x, int y, int scale,
        byte r, byte g, byte b, byte alpha)
    {
        var cursor = x;
        foreach (var character in text)
        {
            if (Font.TryGetValue(char.ToUpperInvariant(character), out var rows))
            {
                for (var row = 0; row < rows.Length; row++)
                {
                    for (var column = 0; column < rows[row].Length; column++)
                    {
                        if (rows[row][column] == '1')
                            FillRect(image, cursor + column * scale, y + row * scale,
                                scale, scale, r, g, b, alpha);
                    }
                }
            }
            cursor += 6 * scale;
        }
    }

    private static void FillRect(
        Image<Bgr24> image, int x, int y, int width, int height,
        byte r, byte g, byte b, byte alpha)
    {
        var xStart = Math.Clamp(x, 0, image.Width);
        var yStart = Math.Clamp(y, 0, image.Height);
        var xEnd = Math.Clamp(x + width, 0, image.Width);
        var yEnd = Math.Clamp(y + height, 0, image.Height);
        var a = alpha / 255f;

        for (var py = yStart; py < yEnd; py++)
        {
            for (var px = xStart; px < xEnd; px++)
            {
                var old = image[px, py];
                image[px, py] = new Bgr24(
                    (byte)(old.R * (1 - a) + r * a),
                    (byte)(old.G * (1 - a) + g * a),
                    (byte)(old.B * (1 - a) + b * a));
            }
        }
    }

    private static (Image<Bgr24> Image, int Width, int Height) DecodeFrame(
        MediaFile media,
        double seconds)
    {
        using var decodedFrame = media.Video.GetFrame(
            TimeSpan.FromSeconds(seconds));

        var width = decodedFrame.ImageSize.Width;
        var height = decodedFrame.ImageSize.Height;

        var pixels = decodedFrame.Data.ToArray();

        var image = Image.LoadPixelData<Bgr24>(
            pixels,
            width,
            height);

        return (image, width, height);
    }

    private string? FindVideo()
    {
        if (!Directory.Exists(_videoDirectory))
            return null;

        var supportedExtensions = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            ".mp4",
            ".m4v",
            ".mov",
            ".mkv",
            ".avi",
            ".webm",
            ".wmv",
            ".mpeg",
            ".mpg"
        };

        return Directory.EnumerateFiles(_videoDirectory)
            .Where(path => supportedExtensions.Contains(
                Path.GetExtension(path)))
            .OrderBy(
                path => Path.GetFileName(path),
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }
}
