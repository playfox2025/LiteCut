using System.Globalization;
using LiteCut.Core.Model;

namespace LiteCut.Core.Media;

/// <summary>某一时刻被合成到预览/导出画面上的一个画面图层（视频/图片/文字）。文字图层的 Asset 为 null。</summary>
public sealed class FrameSource
{
    public required Clip Clip { get; init; }
    public required Track Track { get; init; }
    public required Asset? Asset { get; init; }
    public bool IsText => Clip.Kind == ClipKind.Text;
}

/// <summary>音频混音的 ffmpeg 输入与滤镜描述。</summary>
public sealed class AudioMixPlan
{
    public required IReadOnlyList<string> InputArguments { get; init; }
    public required string FilterComplex { get; init; }
    public int SampleRate { get; init; } = 48000;
    public int Channels { get; init; } = 2;
}

/// <summary>序列合成规则：画面取最高视频轨、音频求和限幅。所有时间单位微秒。</summary>
public static class SequenceComposition
{
    /// <summary>
    /// 某时刻所有可见的画面图层，按轨道 Index 从高到低（越靠前越上层）。
    /// 含文字图层；离线素材按黑场处理、不参与合成（HasOfflineMediaAt 用于给提示）。
    /// </summary>
    public static IReadOnlyList<FrameSource> VisualLayersAt(ProjectDocument document, long us)
    {
        var layers = new List<FrameSource>();
        foreach (var track in document.Tracks.Where(t => t.Kind == TrackKind.Video).OrderByDescending(t => t.Index))
        {
            if (track.Muted) continue;
            foreach (var clip in track.Clips)
            {
                if (us < clip.StartUs || us >= clip.End) continue;
                if (clip.Kind == ClipKind.Audio) continue;
                Asset? asset = null;
                if (clip.Kind != ClipKind.Text)
                {
                    asset = document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                    if (asset is null || asset.Status != AssetStatus.Online) continue;
                }
                layers.Add(new FrameSource { Clip = clip, Track = track, Asset = asset });
            }
        }
        return layers;
    }

    /// <summary>某时刻是否有可见的媒体剪辑处于离线/缺失状态（用于预览提示）。</summary>
    public static bool HasOfflineMediaAt(ProjectDocument document, long us)
    {
        foreach (var track in document.Tracks.Where(t => t.Kind == TrackKind.Video && !t.Muted))
        {
            foreach (var clip in track.Clips)
            {
                if (us < clip.StartUs || us >= clip.End) continue;
                if (clip.Kind is ClipKind.Audio or ClipKind.Text) continue;
                var asset = document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                if (asset is null || asset.Status != AssetStatus.Online) return true;
            }
        }
        return false;
    }

    /// <summary>最高层的媒体图层（视频/图片，不含文字）：预览基准画面与播放泵用它。离线也返回。</summary>
    public static FrameSource? MediaAt(ProjectDocument document, long us) =>
        VisualLayersAt(document, us).FirstOrDefault(l => !l.IsText);

    /// <summary>取某时刻的画面素材：按轨道 Index 从高到低，第一条命中的视频轨（旧接口，含文字图层）。</summary>
    public static FrameSource? VideoAt(ProjectDocument document, long us)
    {
        return VisualLayersAt(document, us).FirstOrDefault();
    }

    /// <summary>该素材在素材时间轴上的源位置。</summary>
    public static long SourcePosition(FrameSource source, long us) =>
        source.Clip.SourceInUs + Math.Max(0, us - source.Clip.StartUs);

    public static bool IsImage(FrameSource source) =>
        source.Asset is not null && (source.Asset.Kind == AssetKind.Image || !source.Asset.HasVideo);

    /// <summary>
    /// 构造 [fromUs, toUs) 窗口内所有音频剪辑的混音计划；无音频时返回 null（静音）。
    /// 视频轨上的剪辑只有在素材含音频且未静音时参与混音（分离音频后原剪辑置静音）。
    /// padSilence=true 且给了 toUs 时在混音末尾补静音到窗口长度（原生引擎音频主时钟要求行长与窗口一致）。
    /// </summary>
    public static AudioMixPlan? BuildAudioMix(ProjectDocument document, long fromUs, long? toUs = null, bool padSilence = false)
    {
        var windowEnd = toUs ?? document.Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();
        if (windowEnd <= fromUs) return null;

        var inputs = new List<string>();
        var chains = new List<string>();
        var index = 0;

        foreach (var track in document.Tracks)
        {
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Muted || clip.DurationUs <= 0) continue;
                if (clip.AudioDetached) continue;
                if (clip.StartUs >= windowEnd || clip.End <= fromUs) continue;
                if (clip.Kind == ClipKind.Text) continue;
                var asset = document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                if (asset is null || asset.Status != AssetStatus.Online || asset.Kind == AssetKind.Image) continue;
                if (!asset.HasAudio) continue;

                var winStart = Math.Max(fromUs, clip.StartUs);
                var winEnd = Math.Min(windowEnd, clip.End);
                if (winEnd <= winStart) continue;

                var srcStart = clip.SourceInUs + (winStart - clip.StartUs);
                var duration = winEnd - winStart;
                var delayMs = (winStart - fromUs) / 1000.0;
                var gain = Math.Pow(10, ClipVolume.Clamp(clip.VolumeDb) / 20.0);

                inputs.Add("-ss");
                inputs.Add(Seconds(srcStart));
                inputs.Add("-t");
                inputs.Add(Seconds(duration));
                inputs.Add("-i");
                inputs.Add("\"" + asset.Path + "\"");

                chains.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "[{0}:a]aresample={1},aformat=sample_fmts=s16:channel_layouts=stereo,volume={2:0.####},adelay={3:0}|{3:0}[a{0}]",
                    index, 48000, gain, delayMs));
                index++;
            }
        }

        if (index == 0) return null;

        var mixed = string.Join(";", chains) + ";" +
                    string.Join("", Enumerable.Range(0, index).Select(i => $"[a{i}]")) +
                    $"amix=inputs={index}:duration=longest:normalize=0,alimiter=limit=0.95";
        if (padSilence && toUs.HasValue)
            mixed += $",apad=whole_dur={((windowEnd - fromUs) / 1_000_000.0).ToString("0.######", CultureInfo.InvariantCulture)}";
        mixed += "[mix]";

        return new AudioMixPlan { InputArguments = inputs, FilterComplex = mixed };
    }

    /// <summary>
    /// 窗口内是否有「含音频轨」的剪辑——不论静音、分离或音量。原生引擎用它区分：
    /// 有音频轨（哪怕静音）→ 设备照常输出静音流、时钟照走；完全没有 → QPC 走带。
    /// </summary>
    public static bool HasAudioContent(ProjectDocument document, long fromUs, long? toUs = null)
    {
        var windowEnd = toUs ?? document.Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();
        if (windowEnd <= fromUs) return false;
        foreach (var track in document.Tracks)
        {
            foreach (var clip in track.Clips)
            {
                if (clip.DurationUs <= 0) continue;
                if (clip.StartUs >= windowEnd || clip.End <= fromUs) continue;
                if (clip.Kind is ClipKind.Text or ClipKind.Image) continue;
                var asset = document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                if (asset is null || asset.Status != AssetStatus.Online || asset.Kind == AssetKind.Image) continue;
                if (!asset.HasAudio) continue;
                return true;
            }
        }
        return false;
    }

    private static string Seconds(long us) =>
        (us / 1_000_000.0).ToString("0.######", CultureInfo.InvariantCulture);
}
