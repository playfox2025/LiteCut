namespace LiteCut.Core.Export;

public enum ExportKind
{
    Video,
    Audio,
    Image,
}

/// <summary>一个导出预设：容器、编码器与默认参数（附录 C）。</summary>
public sealed record ExportPreset(
    string Id,
    ExportKind Kind,
    string Extension,
    string? VideoCodec,
    string? AudioCodec,
    int DefaultWidth,
    int DefaultHeight,
    int DefaultFpsNum,
    int DefaultFpsDen,
    int? DefaultCrf,
    int DefaultAudioKbps,
    string PixelFormat,
    string? VideoExtraArgs,
    string? AudioExtraArgs,
    bool SupportsBitrate,
    bool IsStill,
    bool IsGif = false,
    bool UseSourceSpecs = false)
{
    public string NameKey => "export.preset." + Id;
}

public static class ExportPresets
{
    public static IReadOnlyList<ExportPreset> All { get; } = new[]
    {
        // 默认档（2026-12-19 用户需求）：不套 1080p，直接采用时间轴上主视频素材的分辨率与帧率。
        new ExportPreset("mp4-auto-source", ExportKind.Video, "mp4", "libx264", "aac",
            1920, 1080, 30, 1, 20, 192, "yuv420p",
            "-preset medium -movflags +faststart", null, false, false, false, true),
        new ExportPreset("mp4-h264-1080p", ExportKind.Video, "mp4", "libx264", "aac",
            1920, 1080, 30, 1, 20, 192, "yuv420p",
            "-preset medium -movflags +faststart", null, false, false),
        new ExportPreset("mp4-h265-1080p", ExportKind.Video, "mp4", "libx265", "aac",
            1920, 1080, 30, 1, 24, 192, "yuv420p",
            "-preset medium -tag:v hvc1 -movflags +faststart", null, false, false),
        new ExportPreset("mkv-h264-1080p", ExportKind.Video, "mkv", "libx264", "aac",
            1920, 1080, 30, 1, 20, 192, "yuv420p",
            "-preset medium", null, false, false),
        new ExportPreset("webm-vp9-1080p", ExportKind.Video, "webm", "libvpx-vp9", "libopus",
            1920, 1080, 30, 1, 32, 128, "yuv420p",
            "-b:v 0 -row-mt 1", null, false, false),
        new ExportPreset("mov-prores422hq", ExportKind.Video, "mov", "prores_ks", "pcm_s16le",
            1920, 1080, 30, 1, null, 0, "yuv422p10le",
            "-profile:v 3", "-ar 48000", true, false),
        new ExportPreset("mp3-320", ExportKind.Audio, "mp3", null, "libmp3lame",
            0, 0, 30, 1, null, 320, "", null, null, true, false),
        new ExportPreset("flac", ExportKind.Audio, "flac", null, "flac",
            0, 0, 30, 1, null, 0, "", null, "-compression_level 5", false, false),
        new ExportPreset("wav-16", ExportKind.Audio, "wav", null, "pcm_s16le",
            0, 0, 30, 1, null, 0, "", null, null, false, false),
        new ExportPreset("m4a-aac-256", ExportKind.Audio, "m4a", null, "aac",
            0, 0, 30, 1, null, 256, "", null, "-movflags +faststart", true, false),
        new ExportPreset("jpg-still", ExportKind.Image, "jpg", "mjpeg", null,
            1920, 1080, 30, 1, null, 0, "yuvj420p",
            "-q:v 2", null, false, true),
        new ExportPreset("png-still", ExportKind.Image, "png", "png", null,
            1920, 1080, 30, 1, null, 0, "rgb24",
            null, null, false, true),
        new ExportPreset("gif-15fps", ExportKind.Image, "gif", "gif", null,
            1920, 1080, 15, 1, null, 0, "rgb24",
            null, null, false, true, true),
    };

    public static ExportPreset Get(string id) =>
        All.FirstOrDefault(p => p.Id == id) ?? All[0];
}
