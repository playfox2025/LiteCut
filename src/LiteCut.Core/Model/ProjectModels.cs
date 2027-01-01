using System.Text.Json.Serialization;
using LiteCut.Core.Time;

namespace LiteCut.Core.Model;

public enum AssetKind { Video, Audio, Image }

public enum ClipKind { Video, Audio, Image, Text }

public enum TrackKind { Video, Audio }

public enum AssetStatus { Online, Offline }

public sealed class AppRef
{
    public string Name { get; set; } = AppInfo.Name;
    public string Version { get; set; } = AppInfo.Version;
}

public sealed class ProjectMeta
{
    public string Id { get; set; } = Ids.New("prj");
    public string Name { get; set; } = "未命名";
    public string CreatedAt { get; set; } = DateTime.UtcNow.ToString("O");
    public string ModifiedAt { get; set; } = DateTime.UtcNow.ToString("O");
}

public sealed class SequenceSettings
{
    public string Id { get; set; } = "seq_1";
    public string Name { get; set; } = "序列 01";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int FpsNum { get; set; } = 30;
    public int FpsDen { get; set; } = 1;
    public int SampleRate { get; set; } = 48000;
    public int Channels { get; set; } = 2;
    public long? InPointUs { get; set; }
    public long? OutPointUs { get; set; }
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extensions { get; set; }
}

public sealed class Track
{
    public string Id { get; set; } = "V1";
    public TrackKind Kind { get; set; } = TrackKind.Video;
    public int Index { get; set; } = 1;
    public string Name { get; set; } = "V1";
    public bool Muted { get; set; }
    public List<Clip> Clips { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extensions { get; set; }

    public static Track CreateVideo(int index) => new()
    { Id = "V" + index, Kind = TrackKind.Video, Index = index, Name = "V" + index };

    public static Track CreateAudio(int index) => new()
    { Id = "A" + index, Kind = TrackKind.Audio, Index = index, Name = "A" + index };
}

public sealed class Clip
{
    public string Id { get; set; } = Ids.New("clp");
    public string AssetId { get; set; } = "";
    public ClipKind Kind { get; set; } = ClipKind.Video;
    public long StartUs { get; set; }
    public long DurationUs { get; set; }
    public long SourceInUs { get; set; }
    public string Name { get; set; } = "";
    public double VolumeDb { get; set; }
    public bool Muted { get; set; }
    public double Opacity { get; set; } = 1;
    /// <summary>变速预留（A10）：1 = 原速。素材消耗 = 时间线时长 × Speed；当前只保留字段与通用公式，不渲染变速。</summary>
    public double Speed { get; set; } = 1;
    public string? DetachedFrom { get; set; }
    public string? OriginClipId { get; set; }
    /// <summary>视频剪辑的音频已分离到独立音频剪辑（混音时跳过本剪辑的声音）。</summary>
    public bool AudioDetached { get; set; }
    /// <summary>画面变换（v0.2.0）：位置/缩放/旋转/锚点/不透明度。缺省时 Normalize 填画面中心默认值。</summary>
    public TransformState? Transform { get; set; }
    /// <summary>文字图层内容与样式（仅 Kind == Text 使用）。</summary>
    public TextState? Text { get; set; }
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extensions { get; set; }

    public long End => StartUs + DurationUs;

    public bool Contains(long us) => us > StartUs && us < End;

    /// <summary>变速预留：为 1 时等于 DurationUs。v0.3 变速渲染前只用它写通用公式。</summary>
    public long SourceSpanUs => (long)Math.Round(DurationUs * Speed);
}

public sealed class Asset
{
    public string Id { get; set; } = Ids.New("ast");
    public string Path { get; set; } = "";
    public string? RelPath { get; set; }
    /// <summary>旧版代理路径（单文件，无规格）。保留读写兼容；新预览链路不再使用它。</summary>
    public string? ProxyPath { get; set; }
    /// <summary>预览代理：预设 Id → 代理文件路径（文件名带规格，改规格即换文件）。</summary>
    public Dictionary<string, string>? Proxies { get; set; }
    /// <summary>探测到的视频编码（如 h264 / hevc），用于 ProxyPolicy 跳过无意义转码。</summary>
    public string? VideoCodec { get; set; }
    /// <summary>探测到的像素格式（如 yuv420p / yuv420p10le），用于判断是否 8-bit。</summary>
    public string? VideoPixFmt { get; set; }
    public AssetKind Kind { get; set; } = AssetKind.Video;
    public string Name { get; set; } = "";
    public long DurationUs { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? FpsNum { get; set; }
    public int? FpsDen { get; set; }
    /// <summary>容器旋转元数据（度，ffmpeg -i 的 displaymatrix rotation）。0=无。</summary>
    public double RotationDeg { get; set; }
    public bool HasVideo { get; set; } = true;
    public bool HasAudio { get; set; }
    public int? SampleRate { get; set; }
    public int? Channels { get; set; }
    public long SizeBytes { get; set; }
    public string MtimeUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public AssetStatus Status { get; set; } = AssetStatus.Online;
    public string AddedAt { get; set; } = DateTime.UtcNow.ToString("O");
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extensions { get; set; }
}

public sealed class TimelineState
{
    public long PlayheadUs { get; set; }
    public double ZoomPxPerSec { get; set; } = 24;
    public long ScrollUs { get; set; }
    public bool SnapEnabled { get; set; } = true;
    public bool ShowWaveforms { get; set; } = true;
    /// <summary>轨道目标（A7）：InsertAt / 粘贴插入落到的视频轨编号（默认 V1）。</summary>
    public int TargetVideo { get; set; } = 1;
    /// <summary>轨道目标（A7）：音频插入落到的音频轨编号（默认 A1）。</summary>
    public int TargetAudio { get; set; } = 1;
}

public sealed class ExportSettingsRecord
{
    public string LastPresetId { get; set; } = "h264-1080p";
    public string Range { get; set; } = "sequence";
    public ExportLastSettings? LastSettings { get; set; }
}

public sealed class ExportLastSettings
{
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int FpsNum { get; set; } = 30;
    public int FpsDen { get; set; } = 1;
    public int Crf { get; set; } = 23;
    public int VideoBitrateKbps { get; set; } = 0;
    public int AudioBitrateKbps { get; set; } = 192;
}

public sealed class UiState
{
    public string Language { get; set; } = "zh-CN";
}

public sealed class ProjectDocument
{
    public string Schema { get; set; } = AppInfo.ProjectSchema;
    public int SchemaVersion { get; set; } = AppInfo.ProjectSchemaVersion;
    public int MinReaderVersion { get; set; } = AppInfo.MinReaderVersion;
    public AppRef App { get; set; } = new();
    public ProjectMeta Project { get; set; } = new();
    public SequenceSettings Sequence { get; set; } = new();
    public List<Track> Tracks { get; set; } = new();
    public List<Asset> Assets { get; set; } = new();
    public TimelineState Timeline { get; set; } = new();
    public ExportSettingsRecord? Export { get; set; }
    public UiState? Ui { get; set; }
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extensions { get; set; }

    public FrameRate FrameRate => new(Sequence.FpsNum, Sequence.FpsDen);

    public static ProjectDocument CreateNew(string name = "未命名")
    {
        var doc = new ProjectDocument
        {
            Project = new ProjectMeta { Name = name },
            Sequence = new SequenceSettings { Name = "序列 01" },
            Timeline = new TimelineState(),
            Export = new ExportSettingsRecord { LastSettings = new ExportLastSettings() },
            Ui = new UiState()
        };
        doc.Tracks.Add(Track.CreateVideo(2));
        doc.Tracks.Add(Track.CreateVideo(1));
        doc.Tracks.Add(Track.CreateAudio(1));
        doc.Tracks.Add(Track.CreateAudio(2));
        return doc;
    }

    public Track? FindTrack(TrackKind kind, int index) =>
        Tracks.FirstOrDefault(t => t.Kind == kind && t.Index == index);

    public Clip? FindClip(string clipId) =>
        Tracks.SelectMany(t => t.Clips).FirstOrDefault(c => c.Id == clipId);

    public Track? TrackOf(Clip clip) =>
        Tracks.FirstOrDefault(t => t.Clips.Contains(clip));

    public long SequenceEndUs =>
        Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();

    public bool HasClips => Tracks.Any(t => t.Clips.Count > 0);

    public void Normalize()
    {
        Tracks ??= new List<Track>();
        Assets ??= new List<Asset>();
        Timeline ??= new TimelineState();
        Sequence ??= new SequenceSettings();
        Project ??= new ProjectMeta();
        if (Tracks.Count == 0)
        {
            Tracks.Add(Track.CreateVideo(2));
            Tracks.Add(Track.CreateVideo(1));
            Tracks.Add(Track.CreateAudio(1));
            Tracks.Add(Track.CreateAudio(2));
        }

        foreach (var track in Tracks)
        {
            track.Clips ??= new List<Clip>();
            foreach (var clip in track.Clips)
            {
                if (clip.StartUs < 0) clip.StartUs = 0;
                if (clip.DurationUs <= 0) clip.DurationUs = 1;
                if (clip.SourceInUs < 0) clip.SourceInUs = 0;
                clip.VolumeDb = ClipVolume.Clamp(clip.VolumeDb);
                if (double.IsNaN(clip.Speed) || double.IsInfinity(clip.Speed) || clip.Speed <= 0) clip.Speed = 1;
                clip.Speed = Math.Round(Math.Clamp(clip.Speed, 0.1, 20), 4);
                clip.Name ??= "";
                if (clip.Transform is null) clip.Transform = TransformState.Center(Sequence.Width, Sequence.Height);
                clip.Transform.Clamp();
                if (clip.Kind == ClipKind.Text)
                {
                    clip.Text ??= new TextState();
                    clip.Text.Clamp();
                    if (string.IsNullOrWhiteSpace(clip.Name))
                    {
                        var first = (clip.Text.Content ?? "").Split('\n');
                        clip.Name = first.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "文字";
                    }
                }
            }
            track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        }

        if (Timeline.TargetVideo < 1) Timeline.TargetVideo = 1;
        if (Timeline.TargetAudio < 1) Timeline.TargetAudio = 1;

        // 时间轴显示顺序对齐 PR：视频轨编号大的在上（V8..V1），音频轨编号小的在上（A1..A8）。
        // 手写或旧工程文件的轨道顺序可能不一致，这里统一按 PR 叠放序排列。
        var ordered = Tracks.Where(t => t.Kind == TrackKind.Video).OrderByDescending(t => t.Index)
            .Concat(Tracks.Where(t => t.Kind == TrackKind.Audio).OrderBy(t => t.Index)).ToList();
        if (ordered.Count == Tracks.Count)
        {
            Tracks.Clear();
            Tracks.AddRange(ordered);
        }
    }
}

public static class Ids
{
    public static string New(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..8];
}
