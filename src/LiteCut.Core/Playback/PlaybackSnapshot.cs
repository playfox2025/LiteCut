using LiteCut.Core.Config;
using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.Core.Playback;

/// <summary>播放快照里的一个画面剪辑（纯数据，不引用 ProjectDocument，可跨线程只读使用）。</summary>
public sealed class PlaybackClip
{
    public required string ClipId { get; init; }
    public required string TrackId { get; init; }
    public int TrackIndex { get; init; }
    public ClipKind Kind { get; init; }
    public long StartUs { get; init; }
    public long EndUs { get; init; }
    public long SourceInUs { get; init; }
    public double Speed { get; init; } = 1;
    public double Opacity { get; init; } = 1;
    /// <summary>素材旋转元数据（度，displaymatrix 口径；原生引擎 MF 路径解码帧未旋转时由合成器应用）。</summary>
    public double RotationDeg { get; init; }
    public string? AssetId { get; init; }
    /// <summary>实际要解码的文件（原画或代理）；文字与离线素材为 null/原路径。</summary>
    public string? AssetPath { get; init; }
    public bool IsProxy { get; init; }
    public bool IsOnline { get; init; }
    public bool IsImage { get; init; }
    public bool IsText => Kind == ClipKind.Text;
    public int Width { get; init; }
    public int Height { get; init; }
    public int FpsNum { get; init; }
    public int FpsDen { get; init; } = 1;
    public TransformState? Transform { get; init; }
    public TextState? Text { get; init; }
    public long DurationUs => EndUs - StartUs;
    public bool Contains(long timelineUs) => timelineUs >= StartUs && timelineUs < EndUs;
    /// <summary>素材一帧的时长（微秒）；帧率未知时为 0。</summary>
    public double FrameDurationUs => FpsNum > 0 && FpsDen > 0 ? FpsDen * 1_000_000.0 / FpsNum : 0;
}

/// <summary>播放快照里的一条视频轨（Clips 按时间升序）。</summary>
public sealed class PlaybackTrack
{
    public required string TrackId { get; init; }
    public int TrackIndex { get; init; }
    public string Name { get; init; } = "";
    public bool Muted { get; init; }
    public IReadOnlyList<PlaybackClip> Clips { get; init; } = Array.Empty<PlaybackClip>();
}

/// <summary>
/// 播放快照：一次播放/走带会话的输入（序列规格 + 可见画面图层 + 音频混音计划）。
/// 线程模型：发布后只读；播放开始时由 UI 线程 Compile 一份，引擎线程只读它。
/// </summary>
public sealed class PlaybackSnapshot
{
    public int SequenceWidth { get; init; } = 1920;
    public int SequenceHeight { get; init; } = 1080;
    public int FpsNum { get; init; } = 30;
    public int FpsDen { get; init; } = 1;
    public int SampleRate { get; init; } = 48000;
    public int Channels { get; init; } = 2;
    public long FromUs { get; init; }
    public long? ToUs { get; init; }
    /// <summary>视频轨，按 Index 从高到低（越靠前越上层）。</summary>
    public IReadOnlyList<PlaybackTrack> VideoTracks { get; init; } = Array.Empty<PlaybackTrack>();
    /// <summary>整段音频的 ffmpeg 混音计划；null = 纯静音（用 QPC 时钟）。</summary>
    public AudioMixPlan? AudioPlan { get; init; }

    public double SequenceFrameDurationUs =>
        FpsNum > 0 && FpsDen > 0 ? FpsDen * 1_000_000.0 / FpsNum : 0;

    /// <summary>从工程文档编译播放快照。不修改文档；快照不持有文档引用。</summary>
    public static PlaybackSnapshot Compile(
        ProjectDocument document,
        Preferences? prefs = null,
        string? proxiesDir = null,
        long fromUs = 0,
        long? toUs = null)
    {
        var seq = document.Sequence ?? new SequenceSettings();
        var tracks = new List<PlaybackTrack>();
        foreach (var track in document.Tracks.Where(t => t.Kind == TrackKind.Video).OrderByDescending(t => t.Index))
        {
            var clips = new List<PlaybackClip>();
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Kind == ClipKind.Audio) continue;
                var asset = clip.Kind == ClipKind.Text
                    ? null
                    : document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);

                string? path = null;
                var isProxy = false;
                var isOnline = false;
                int width = 0, height = 0;
                int fpsNum = seq.FpsNum, fpsDen = seq.FpsDen;
                var isImage = false;

                if (clip.Kind != ClipKind.Text)
                {
                    if (asset is not null)
                    {
                        isOnline = asset.Status == AssetStatus.Online;
                        path = asset.Path;
                        width = asset.Width ?? 0;
                        height = asset.Height ?? 0;
                        fpsNum = asset.FpsNum ?? seq.FpsNum;
                        fpsDen = asset.FpsDen ?? seq.FpsDen;
                        isImage = asset.Kind == AssetKind.Image || !asset.HasVideo;

                        if (prefs is not null && proxiesDir is not null && asset.Kind == AssetKind.Video && asset.HasVideo)
                        {
                            var res = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                            path = res.Path;
                            isProxy = res.IsProxy;
                            width = res.CanvasWidth;
                            height = res.CanvasHeight;
                        }
                    }
                    else
                    {
                        isOnline = false;
                    }
                }

                clips.Add(new PlaybackClip
                {
                    ClipId = clip.Id,
                    TrackId = track.Id,
                    TrackIndex = track.Index,
                    Kind = clip.Kind,
                    StartUs = clip.StartUs,
                    EndUs = clip.End,
                    SourceInUs = clip.SourceInUs,
                    Speed = clip.Speed,
                    Opacity = clip.Opacity,
                    RotationDeg = asset?.RotationDeg ?? 0,
                    AssetId = clip.AssetId,
                    AssetPath = path,
                    IsProxy = isProxy,
                    IsOnline = isOnline,
                    IsImage = isImage,
                    Width = width,
                    Height = height,
                    FpsNum = fpsNum,
                    FpsDen = fpsDen,
                    Transform = clip.Transform?.Clone(),
                    Text = clip.Text?.Clone()
                });
            }
            tracks.Add(new PlaybackTrack
            {
                TrackId = track.Id,
                TrackIndex = track.Index,
                Name = track.Name,
                Muted = track.Muted,
                Clips = clips
            });
        }

        return new PlaybackSnapshot
        {
            SequenceWidth = seq.Width,
            SequenceHeight = seq.Height,
            FpsNum = seq.FpsNum,
            FpsDen = seq.FpsDen,
            SampleRate = seq.SampleRate,
            Channels = seq.Channels,
            FromUs = fromUs,
            ToUs = toUs,
            VideoTracks = tracks,
            AudioPlan = SequenceComposition.BuildAudioMix(document, fromUs, toUs)
        };
    }

    /// <summary>某视频轨在 timelineUs 时刻的剪辑（[StartUs, EndUs) 半开区间）。</summary>
    public static PlaybackClip? ClipAt(PlaybackTrack track, long timelineUs)
    {
        foreach (var clip in track.Clips)
        {
            if (clip.Contains(timelineUs)) return clip;
        }
        return null;
    }

    /// <summary>
    /// timelineUs 时刻要参与合成的图层，按轨道 Index 从高到低（越靠前越上层）。
    /// 静音轨、离线/缺失素材不上屏；文字图层照常返回。顺序与 SequenceComposition.VisualLayersAt 一致。
    /// </summary>
    public IReadOnlyList<PlaybackClip> VisibleClipsAt(long timelineUs)
    {
        var list = new List<PlaybackClip>();
        foreach (var track in VideoTracks)
        {
            if (track.Muted) continue;
            var clip = ClipAt(track, timelineUs);
            if (clip is null) continue;
            if (!clip.IsText && (!clip.IsOnline || string.IsNullOrEmpty(clip.AssetPath))) continue;
            list.Add(clip);
        }
        return list;
    }

    /// <summary>timelineUs 时刻是否有可见的媒体剪辑处于离线/缺失状态。</summary>
    public bool HasOfflineAt(long timelineUs)
    {
        foreach (var track in VideoTracks)
        {
            if (track.Muted) continue;
            var clip = ClipAt(track, timelineUs);
            if (clip is null || clip.IsText) continue;
            if (!clip.IsOnline || string.IsNullOrEmpty(clip.AssetPath)) return true;
        }
        return false;
    }

    /// <summary>该剪辑在 timelineUs 时刻对应的素材源位置（与 SequenceComposition.SourcePosition 同一口径）。</summary>
    public static long TimelineUsToSourceUs(PlaybackClip clip, long timelineUs) =>
        clip.SourceInUs + Math.Max(0, timelineUs - clip.StartUs);
}
