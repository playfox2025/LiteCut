using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiteCut.Core.Media;

public enum MediaKind
{
    Unknown = 0,
    Video = 1,
    Audio = 2,
    Image = 3
}

public sealed class MediaInfo
{
    public required string Path { get; init; }
    public MediaKind Kind { get; init; } = MediaKind.Unknown;
    public long SizeBytes { get; init; }
    public long DurationUs { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double Fps { get; init; }
    /// <summary>容器旋转元数据（displaymatrix 的 rotation，ffmpeg 口径：正值为逆时针校正才能正放）。</summary>
    public double RotationDeg { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    public string? VideoCodec { get; init; }
    public string? VideoPixFmt { get; init; }
    public string? AudioCodec { get; init; }
    public string? Error { get; init; }
    public bool Ok => Error is null && Kind != MediaKind.Unknown;
}

public static class MediaExtensions
{
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".3gp", ".wmv", ".flv"
    };

    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aiff", ".aif"
    };

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff"
    };

    public static MediaKind KindOf(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        if (VideoExt.Contains(ext)) return MediaKind.Video;
        if (AudioExt.Contains(ext)) return MediaKind.Audio;
        if (ImageExt.Contains(ext)) return MediaKind.Image;
        return MediaKind.Unknown;
    }

    public static bool IsSupported(string path) => KindOf(path) != MediaKind.Unknown;

    public static string SupportedFileDialogFilter { get; } =
        "支持的文件|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.mpg;*.mpeg;*.ts;*.mts;*.m2ts;*.3gp;*.wmv;*.flv;" +
        "*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff;*.aif;" +
        "*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff" +
        "|视频文件|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.mpg;*.mpeg;*.ts;*.mts;*.m2ts;*.3gp;*.wmv;*.flv" +
        "|音频文件|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff;*.aif" +
        "|图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff" +
        "|所有文件|*.*";
}

/// <summary>
/// 通过外部 ffmpeg 读取媒体元数据（-i 的 stderr 输出），不链接任何解码库。
/// </summary>
public sealed class MediaProbe
{
    private static readonly Regex DurationRx = new(@"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VideoRx = new(@"Stream #\d+:\d+.*?Video:\s*([a-zA-Z0-9_\-]+).*", RegexOptions.Compiled);
    private static readonly Regex SizeRx = new(@"(\d{2,5})x(\d{2,5})(?:[,\s])", RegexOptions.Compiled);
    private static readonly Regex FpsRx = new(@"([\d.]+)\s*fps", RegexOptions.Compiled);
    private static readonly Regex AudioRx = new(@"Stream #\d+:\d+.*?Audio:\s*([a-zA-Z0-9_\-]+)", RegexOptions.Compiled);
    private static readonly Regex RotateRx = new(@"rotation of\s*(-?[\d.]+)\s*degrees", RegexOptions.Compiled);
    // h264 的流行通常带两组括号（profile + fourcc），所以括号组要允许重复任意次，否则抓不到像素格式。
    private static readonly Regex PixFmtRx = new(@"Video:\s*[a-zA-Z0-9_\-]+(?:\s*\([^)]*\))*,\s*([a-zA-Z0-9_]+)", RegexOptions.Compiled);

    private readonly string _ffmpegPath;

    public MediaProbe(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    public MediaInfo Probe(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }

        if (!File.Exists(path))
            return new MediaInfo { Path = path, Kind = MediaKind.Unknown, SizeBytes = size, Error = "文件不存在" };

        var kindByExt = MediaExtensions.KindOf(path);
        if (kindByExt == MediaKind.Unknown)
            return new MediaInfo { Path = path, Kind = MediaKind.Unknown, SizeBytes = size, Error = "不支持的扩展名 " + ext };

        var (code, stdout, stderr) = Run(_ffmpegPath, $"-hide_banner -nostdin -i {Quote(path)}", TimeSpan.FromSeconds(20));
        var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;

        if (code != 0 && text.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase))
            return new MediaInfo { Path = path, Kind = kindByExt, SizeBytes = size, Error = "文件损坏或无法解码" };
        if (code != 0 && text.Contains("No such file", StringComparison.OrdinalIgnoreCase))
            return new MediaInfo { Path = path, Kind = kindByExt, SizeBytes = size, Error = "文件不存在" };
        if (!text.Contains("Duration:", StringComparison.Ordinal) && !text.Contains("Stream #", StringComparison.Ordinal))
            return new MediaInfo { Path = path, Kind = kindByExt, SizeBytes = size, Error = "未识别到媒体流" };

        long durationUs = 0;
        var dm = DurationRx.Match(text);
        if (dm.Success)
        {
            var h = int.Parse(dm.Groups[1].Value, CultureInfo.InvariantCulture);
            var m = int.Parse(dm.Groups[2].Value, CultureInfo.InvariantCulture);
            var sec = double.Parse(dm.Groups[3].Value, CultureInfo.InvariantCulture);
            durationUs = (long)Math.Round(((h * 3600 + m * 60) * 1_000_000) + sec * 1_000_000);
        }

        string? videoCodec = null, videoPixFmt = null, audioCodec = null;
        int width = 0, height = 0;
        double fps = 0;
        var vm = VideoRx.Match(text);
        if (vm.Success)
        {
            videoCodec = vm.Groups[1].Value;
            var line = LineContaining(text, "Video:");
            var sm = SizeRx.Match(line);
            if (sm.Success)
            {
                width = int.Parse(sm.Groups[1].Value, CultureInfo.InvariantCulture);
                height = int.Parse(sm.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            var fm = FpsRx.Match(line);
            if (fm.Success) fps = double.Parse(fm.Groups[1].Value, CultureInfo.InvariantCulture);
            var pm = PixFmtRx.Match(line);
            if (pm.Success) videoPixFmt = pm.Groups[1].Value;
        }
        var am = AudioRx.Match(text);
        if (am.Success) audioCodec = am.Groups[1].Value;
        double rotationDeg = 0;
        var rm = RotateRx.Match(text);
        if (rm.Success) rotationDeg = double.Parse(rm.Groups[1].Value, CultureInfo.InvariantCulture);

        MediaKind kind = kindByExt;
        if (kind == MediaKind.Unknown)
            kind = audioCodec is not null && videoCodec is null ? MediaKind.Audio : videoCodec is not null ? MediaKind.Video : MediaKind.Unknown;

        if (kind == MediaKind.Image && durationUs <= 0) durationUs = 0;

        return new MediaInfo
        {
            Path = path,
            Kind = kind,
            SizeBytes = size,
            DurationUs = durationUs,
            Width = width,
            Height = height,
            Fps = fps,
            RotationDeg = rotationDeg,
            HasVideo = videoCodec is not null,
            HasAudio = audioCodec is not null,
            VideoCodec = videoCodec,
            VideoPixFmt = videoPixFmt,
            AudioCodec = audioCodec
        };
    }

    /// <summary>抽取一帧 JPEG（视频）或整图缩放（图片）；失败返回 null。</summary>
    public byte[]? ExtractThumbnail(string path, int maxWidth = 320)
    {
        var kind = MediaExtensions.KindOf(path);
        if (kind == MediaKind.Audio) return null;
        var args = kind == MediaKind.Image
            ? $"-hide_banner -nostdin -i {Quote(path)} -frames:v 1 -vf \"scale={maxWidth}:-1\" -f image2pipe -vcodec mjpeg pipe:1"
            : $"-hide_banner -nostdin -ss 0.5 -i {Quote(path)} -frames:v 1 -vf \"scale={maxWidth}:-1\" -f image2pipe -vcodec mjpeg pipe:1";
        return RunBinary(_ffmpegPath, args, TimeSpan.FromSeconds(25), belowNormal: true);
    }

    private static string LineContaining(string text, string token)
    {
        foreach (var line in text.Split('\n'))
            if (line.Contains(token, StringComparison.Ordinal)) return line;
        return "";
    }

    internal static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    internal static (int Code, string StdOut, string StdErr) Run(string exe, string args, TimeSpan timeout)
    {
        try
        {
            return RunCore(exe, args, timeout, redirectOutput: true);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static byte[]? RunBinary(string exe, string args, TimeSpan timeout, bool belowNormal = false)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            p.Start();
            if (belowNormal)
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            }
            using var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            var err = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            copy.GetAwaiter().GetResult();
            err.GetAwaiter().GetResult();
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch { return null; }
    }

    private static (int Code, string StdOut, string StdErr) RunCore(string exe, string args, TimeSpan timeout, bool redirectOutput)
    {
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = redirectOutput,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        p.Start();
        var stdout = redirectOutput ? p.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-1, "", "超时");
        }
        return (p.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
