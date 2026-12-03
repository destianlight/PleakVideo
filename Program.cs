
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

            var requestedTimes = new[]
            {
                Math.Min(0.5, Math.Max(0, durationSeconds * 0.10)),
                Math.Min(2.0, Math.Max(0, durationSeconds * 0.60))
            }.Distinct().ToArray();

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
