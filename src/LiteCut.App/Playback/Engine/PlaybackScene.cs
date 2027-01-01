using LiteCut.Core.Playback;

namespace LiteCut.App.Playback.Engine;

/// <summary>M5（计划 §10）：某一时刻可见图层集合的快照。tick 线程构建，展示器锁内消费。</summary>
public sealed class SceneLayer
{
    public required PlaybackClip Clip { get; init; }
    /// <summary>视频层当前已显示的帧（该层尚未出帧时为 null）。图片/文字层为 null。</summary>
    public VideoFrame? Frame { get; init; }
    /// <summary>M6：原生解码帧未应用容器旋转时要补的顺时针角度（0/90/180/270）；ffmpeg pipe 已自动旋转 → 0。</summary>
    public int RotationCwDegrees { get; init; }
}

/// <summary>图层按顶层在前排列（与 PlaybackSnapshot.VisibleClipsAt 一致）。</summary>
public sealed class PlaybackScene
{
    public required IReadOnlyList<SceneLayer> Layers { get; init; }
    public int SequenceWidth { get; init; }
    public int SequenceHeight { get; init; }
    public long TimelineUs { get; init; }
    /// <summary>内容指纹（场景 composer 用），只出现在场景图层/帧发生变化时递增。</summary>
    public long Signature { get; init; }
    public override string ToString() => $"scene({Signature}:{Layers.Count} layers @{SequenceWidth}x{SequenceHeight})";
}
