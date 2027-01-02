using System.Globalization;
using System.Text;
using LiteCut.Core.Model;

namespace LiteCut.Core.Export;

/// <summary>一条导出命令的完整计划：滤镜图脚本 + ffmpeg 参数（§5.7）。</summary>
public sealed class ExportPlan
{
    public string? FilterScript { get; init; }
    public List<string> Arguments { get; init; } = new();
    public string OutputPath { get; init; } = "";
    public long DurationUs { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    public List<string> Warnings { get; init; } = new();

    public string CommandLineText(string filterScriptPath)
    {
        var sb = new StringBuilder("ffmpeg");
        foreach (var a in Arguments)
        {
            var value = a == ExportPlanner.FilterPlaceholder ? filterScriptPath : a;
            sb.Append(' ').Append(value.Contains(' ') ? "\"" + value + "\"" : value);
        }

        return sb.ToString();
    }
}

public static class ExportPlanner
{
    public const string FilterPlaceholder = "{filter_script}";

    /// <param name="textImages">文字剪辑 Id → 预渲染 PNG（整幅序列尺寸、含变换与样式）；缺省时跳过文字层并给出 warning。</param>
    public static ExportPlan Build(ProjectDocument doc, ExportSettings s, IReadOnlyDictionary<string, string>? textImages = null)
    {
        var warnings = new List<string>();
        // A10（v0.9.0）：Clip.Speed 字段已预留，但变速渲染尚未实现：Speed≠1 的剪辑按 1× 导出并给出警告。
        foreach (var c in doc.Tracks.SelectMany(t => t.Clips).Where(c => Math.Abs(c.Speed - 1) > 1e-6))
            warnings.Add("speed-not-rendered:" + c.Id);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-progress", "pipe:1",
        };
        var filters = new List<string>();
        var fps = s.FpsDen == 1 ? s.FpsNum.ToString(CultureInfo.InvariantCulture)
            : string.Format(CultureInfo.InvariantCulture, "{0}/{1}", s.FpsNum, s.FpsDen);
        var durSec = Sec(s.DurationUs);
        var inputs = 0;
        var wantVideo = s.Preset.Kind != ExportKind.Audio;

        if (wantVideo)
        {
            // 0: 黑底画布（空隙即黑，D05）
            args.AddRange(["-f", "lavfi", "-i", $"color=c=black:s={s.Width}x{s.Height}:r={fps}:d={durSec}"]);
            inputs++;

            // v0.2.0：所有可见画面层（视频/图片/文字，底轨→顶轨）+ 每层 Transform（位置/缩放/旋转/不透明度）。
            var overlays = new List<(string Label, double X, double Y)>();
            var visualIndex = 0;
            foreach (var item in CollectVisualClips(doc, s, warnings, textImages))
            {
                var index = inputs++;
                if (item.IsText)
                {
                    args.AddRange(["-loop", "1", "-framerate", fps, "-t", Sec(item.DurUs), "-i", item.PngPath!]);
                }
                else if (item.Asset!.Kind == AssetKind.Image || !item.Asset.HasVideo)
                {
                    args.AddRange(["-loop", "1", "-framerate", fps, "-t", Sec(item.DurUs), "-i", item.Asset.Path]);
                }
                else
                {
                    if (s.HardwareDecode) args.AddRange(["-hwaccel", "auto"]);
                    args.AddRange(["-ss", Sec(item.SourceStartUs), "-t", Sec(item.DurUs), "-i", item.Asset.Path]);
                }

                var label = "l" + visualIndex++;
                var delaySec = Sec(item.StartUs - s.StartUs);
                var clipDur = Sec(item.DurUs);
                var header = $"[{index}:v]setpts=PTS-STARTPTS,trim=duration={clipDur},setpts=PTS-STARTPTS+{delaySec}/TB";
                if (item.IsText)
                {
                    // 文字层已在序列分辨率上把位置/缩放/旋转/不透明度/样式画进 PNG，这里只负责缩放贴合输出尺寸。
                    filters.Add($"{header},scale={s.Width}:{s.Height}:flags=bicubic,format=rgba[{label}]");
                    overlays.Add((label, 0, 0));
                }
                else
                {
                    var baseChain =
                        $"{header},scale={s.Width}:{s.Height}:force_original_aspect_ratio=decrease," +
                        $"pad={s.Width}:{s.Height}:(ow-iw)/2:(oh-ih)/2:color=black@0.0,setsar=1,format=rgba";
                    var (x, y) = AddTransformFilters(filters, baseChain, item.Clip.Transform, doc.Sequence, s, label);
                    overlays.Add((label, x, y));
                }
            }

            var vprev = "0:v";
            for (var i = 0; i < overlays.Count; i++)
            {
                var next = i == overlays.Count - 1 ? "voutbase" : "ov" + i;
                filters.Add($"[{vprev}][{overlays[i].Label}]overlay=x={overlays[i].X.ToString("0.###", CultureInfo.InvariantCulture)}:y={overlays[i].Y.ToString("0.###", CultureInfo.InvariantCulture)}:eof_action=pass:format=auto[{next}]");
                vprev = next;
            }

            filters.Add($"[{vprev}]format={s.Preset.PixelFormat}[vout]");
        }

        // 音频：独立音频剪辑 + 未分离的视频自带声音（图片预设不建音频链）
        var audioLabels = new List<string>();
        var wantAudio = s.Preset.Kind != ExportKind.Image;
        foreach (var (clip, asset, startUs, durUs) in wantAudio
                     ? CollectAudioSources(doc, s, warnings)
                     : new List<(Clip, Asset, long, long)>())
            {
                var index = inputs++;
                var sourceStartUs = clip.SourceInUs + (startUs - clip.StartUs);
                AddInput(args, asset, s, sourceStartUs, durUs, isImage: false, fps: fps);
            var label = "a" + audioLabels.Count;
            var delayMs = (long)Math.Round((startUs - s.StartUs) / 1000.0);
            var clipDur = Sec(durUs);
            filters.Add(
                $"[{index}:a]atrim=duration={clipDur},asetpts=PTS-STARTPTS," +
                "aresample=48000,aformat=sample_fmts=s16:channel_layouts=stereo," +
                $"volume={ClipVolume.Clamp(clip.VolumeDb).ToString("0.##", CultureInfo.InvariantCulture)}dB," +
                $"adelay={delayMs}|{delayMs}[{label}]");
            audioLabels.Add(label);
        }

        var hasAudio = audioLabels.Count > 0;
        if (audioLabels.Count == 1)
        {
            filters.Add($"[{audioLabels[0]}]alimiter=limit=0.95,atrim=duration={durSec},asetpts=PTS-STARTPTS[aout]");
        }
        else if (audioLabels.Count > 1)
        {
            var joined = string.Concat(audioLabels.Select(l => "[" + l + "]"));
            filters.Add(
                $"{joined}amix=inputs={audioLabels.Count}:normalize=0:duration=longest," +
                $"alimiter=limit=0.95,atrim=duration={durSec},asetpts=PTS-STARTPTS[aout]");
        }

        var gif = s.Preset.IsGif;
        var mapLabel = gif ? "gifout" : "vout";
        if (gif)
        {
            filters.Add("[vout]split[gifA][gifB]");
            filters.Add("[gifA]palettegen[gifPal]");
            filters.Add("[gifB][gifPal]paletteuse[gifout]");
        }

        args.Add("-filter_complex_script");
        args.Add(FilterPlaceholder);

        var hasVideo = s.Preset.Kind != ExportKind.Audio;
        if (hasVideo)
        {
            args.AddRange(["-map", "[" + mapLabel + "]"]);
            if (audioLabels.Count > 0 && s.Preset.AudioCodec != null)
            {
                args.AddRange(["-map", "[aout]"]);
            }
            else
            {
                args.Add("-an");
            }
        }
        else
        {
            args.Add("-vn");
            args.AddRange(["-map", "[aout]"]);
        }

        AppendCodecArgs(args, s, hasVideo, audioLabels.Count > 0);
        if (s.Preset.IsStill)
        {
            args.AddRange(["-frames:v", "1"]);
        }
        args.AddRange(["-t", durSec]);
        args.Add(s.OutputPath);

        return new ExportPlan
        {
            FilterScript = string.Join(";\n", filters),
            Arguments = args,
            OutputPath = s.OutputPath,
            DurationUs = s.DurationUs,
            HasVideo = hasVideo,
            HasAudio = audioLabels.Count > 0,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 给一个已铺满输出画布（outW×outH、rgba）的媒体层追加 缩放→旋转→定位 滤镜，返回 overlay 的 x/y。
    /// 坐标按 TransformState：X/Y 是锚点在序列像素坐标系里的落点，锚点为层内 0..1 比例。
    /// </summary>
    private static (double X, double Y) AddTransformFilters(
        List<string> filters, string baseChain, TransformState? state, SequenceSettings seq, ExportSettings s, string label)
    {
        var t = state ?? TransformState.Center(seq.Width, seq.Height);
        var cx = s.Width / 2.0;
        var cy = s.Height / 2.0;
        var identity = Math.Abs(t.X - seq.Width / 2.0) < 0.01 && Math.Abs(t.Y - seq.Height / 2.0) < 0.01 &&
                       Math.Abs(t.ScaleX - 1) < 0.0001 && Math.Abs(t.ScaleY - 1) < 0.0001 &&
                       Math.Abs(t.Rotation) < 0.0001 && Math.Abs(t.Opacity - 1) < 0.0001 &&
                       Math.Abs(t.AnchorX - 0.5) < 0.0001 && Math.Abs(t.AnchorY - 0.5) < 0.0001;
        if (identity)
        {
            filters.Add($"{baseChain}[{label}]");
            return (0, 0);
        }

        // 位置按序列像素→输出像素比例缩放。输出宽高比与序列不一致时按各自轴向缩放。
        var posPx = (t.X * s.Width / seq.Width, t.Y * s.Height / seq.Height);
        var sw = s.Width * t.ScaleX;
        var sh = s.Height * t.ScaleY;
        var rad = t.Rotation * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var rw = Math.Abs(sw * cos) + Math.Abs(sh * sin);
        var rh = Math.Abs(sw * sin) + Math.Abs(sh * cos);
        // 缩放后图层的中心与锚点向量；旋转（y 向下坐标系，顺时针为正）后锚点在旋转输出图里的位置
        var vx = t.AnchorX * sw - sw / 2.0;
        var vy = t.AnchorY * sh - sh / 2.0;
        var vrx = vx * cos - vy * sin;
        var vry = vx * sin + vy * cos;
        var axRot = rw / 2.0 + vrx;
        var ayRot = rh / 2.0 + vry;
        var ox = posPx.Item1 - axRot;
        var oy = posPx.Item2 - ayRot;

        var chain = $"{baseChain},scale={sw.ToString("0.###", CultureInfo.InvariantCulture)}:{sh.ToString("0.###", CultureInfo.InvariantCulture)}:flags=bicubic";
        if (t.Opacity < 0.9999)
            chain += $",colorchannelmixer=aa={t.Opacity.ToString("0.###", CultureInfo.InvariantCulture)}";
        if (Math.Abs(t.Rotation) > 0.0001)
            chain += $",rotate={rad.ToString("0.######", CultureInfo.InvariantCulture)}:ow=rotw(iw):oh=roth(ih):c=none";
        filters.Add($"{chain}[{label}]");
        return (ox, oy);
    }

    /// <summary>旧签名保留（AddInput 仅用于音频输入仍走它）。</summary>
    private static void AddInput(List<string> args, Asset asset, ExportSettings s, long clipStart, long durUs, bool isImage, string fps)
    {
        var dur = Sec(durUs);
        if (isImage)
        {
            args.AddRange(["-loop", "1", "-framerate", fps, "-t", dur, "-i", asset.Path]);
        }
        else
        {
            var ss = Sec(clipStart);
            if (s.HardwareDecode && asset.HasVideo) args.AddRange(["-hwaccel", "auto"]);
            args.AddRange(["-ss", ss, "-t", dur, "-i", asset.Path]);
        }
    }

    private sealed record VisualEntry(Clip Clip, Asset? Asset, bool IsText, string? PngPath, long StartUs, long DurUs, long SourceStartUs);

    private static List<VisualEntry> CollectVisualClips(
        ProjectDocument doc, ExportSettings s, List<string> warnings, IReadOnlyDictionary<string, string>? textImages)
    {
        var list = new List<VisualEntry>();
        var assets = doc.Assets.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var tracks = doc.Tracks.Where(t => t.Kind == TrackKind.Video).OrderBy(t => t.Index);
        foreach (var track in tracks)
        {
            if (track.Muted) continue;
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Kind == ClipKind.Audio) continue;
                if (!TryIntersect(clip, s, out var sourceStartUs, out var durUs)) continue;
                var startUs = Math.Max(clip.StartUs, s.StartUs);
                if (clip.Kind == ClipKind.Text)
                {
                    if (textImages is null || !textImages.TryGetValue(clip.Id, out var png) || !File.Exists(png))
                    {
                        warnings.Add("text-not-rendered:" + clip.Id);
                        continue;
                    }
                    list.Add(new VisualEntry(clip, null, true, png, startUs, durUs, 0));
                    continue;
                }

                if (!assets.TryGetValue(clip.AssetId, out var asset)) continue;
                if (asset.Status != AssetStatus.Online)
                {
                    warnings.Add("offline:" + asset.Name);
                    continue;
                }
                if (clip.Kind == ClipKind.Video && !asset.HasVideo && asset.Kind != AssetKind.Image) continue;
                list.Add(new VisualEntry(clip, asset, false, null, startUs, durUs, sourceStartUs));
            }
        }

        return list;
    }

    private static List<(Clip Clip, Asset Asset, long StartUs, long DurUs)> CollectAudioSources(
        ProjectDocument doc, ExportSettings s, List<string> warnings)
    {
        var list = new List<(Clip, Asset, long, long)>();
        var assets = doc.Assets.ToDictionary(a => a.Id, StringComparer.Ordinal);
        foreach (var track in doc.Tracks.Where(t => t.Kind == TrackKind.Audio).OrderBy(t => t.Index))
        {
            if (track.Muted) continue;
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Kind != ClipKind.Audio) continue;
                if (!assets.TryGetValue(clip.AssetId, out var asset) || !asset.HasAudio) continue;
                if (asset.Status != AssetStatus.Online || clip.Muted) continue;
                if (!TryIntersect(clip, s, out _, out var durUs)) continue;
                list.Add((clip, asset, Math.Max(clip.StartUs, s.StartUs), durUs));
            }
        }

        foreach (var track in doc.Tracks.Where(t => t.Kind == TrackKind.Video).OrderBy(t => t.Index))
        {
            if (track.Muted) continue;
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Kind != ClipKind.Video || clip.AudioDetached || clip.Muted) continue;
                if (!assets.TryGetValue(clip.AssetId, out var asset) || !asset.HasAudio) continue;
                if (asset.Status != AssetStatus.Online) continue;
                if (!TryIntersect(clip, s, out _, out var durUs)) continue;
                list.Add((clip, asset, Math.Max(clip.StartUs, s.StartUs), durUs));
            }
        }

        return list.OrderBy(x => x.Item3).ToList();
    }

    /// <summary>把剪辑裁到导出范围，并换算出源内起点。</summary>
    private static bool TryIntersect(Clip clip, ExportSettings s, out long sourceStartUs, out long durUs)
    {
        var start = Math.Max(clip.StartUs, s.StartUs);
        var end = Math.Min(clip.End, s.EndUs);
        sourceStartUs = 0;
        durUs = 0;
        if (end <= start) return false;
        sourceStartUs = clip.SourceInUs + (start - clip.StartUs);
        durUs = end - start;
        return true;
    }

    private static void AppendCodecArgs(List<string> args, ExportSettings s, bool hasVideo, bool hasAudio)
    {
        var preset = s.Preset;
        if (hasVideo && preset.VideoCodec != null)
        {
            var requested = preset.VideoCodec is "libx264" or "libx265"
                ? (string.IsNullOrWhiteSpace(s.VideoEncoder) || s.VideoEncoder == "auto" ? preset.VideoCodec : s.VideoEncoder)
                : preset.VideoCodec;
            var family = requested switch
            {
                "h264_nvenc" or "hevc_nvenc" => "nvenc",
                "h264_qsv" or "hevc_qsv" => "qsv",
                "h264_amf" or "hevc_amf" => "amf",
                _ => "cpu",
            };
            if (family == "cpu")
            {
                args.AddRange(["-c:v", requested]);
                if (requested == preset.VideoCodec && preset.VideoExtraArgs != null)
                {
                    args.AddRange(SplitArgs(preset.VideoExtraArgs));
                }
                else
                {
                    // 用户把编码器从 x264 换成 x265（或反之）：沿用同一套 CRF/码率与 MP4 收尾参数。
                    args.AddRange(["-preset", "medium"]);
                    if (requested == "libx265" && preset.Extension is "mp4" or "mov") args.AddRange(["-tag:v", "hvc1"]);
                    if (preset.Extension is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
                }
                if (preset.DefaultCrf.HasValue && !s.UseBitrate)
                    args.AddRange(["-crf", s.Crf.ToString(CultureInfo.InvariantCulture)]);
                else if (s.UseBitrate && s.VideoBitrateKbps > 0 && preset.SupportsBitrate)
                    args.AddRange(["-b:v", s.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k"]);
                if (preset.IsGif) args.AddRange(["-loop", "0"]);
            }
            else
            {
                bool hevc = requested.StartsWith("hevc_", StringComparison.Ordinal);
                bool quality = preset.DefaultCrf.HasValue && !s.UseBitrate;
                string crf = s.Crf.ToString(CultureInfo.InvariantCulture);
                string kbps = s.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k";
                args.AddRange(["-c:v", requested]);
                switch (family)
                {
                    case "nvenc":
                        args.AddRange(["-preset", "p5", "-tune", "hq", "-rc", "vbr"]);
                        if (quality) args.AddRange(["-cq", crf, "-b:v", "0"]);
                        else if (s.VideoBitrateKbps > 0) args.AddRange(["-b:v", kbps, "-maxrate", kbps]);
                        break;
                    case "qsv":
                        args.AddRange(["-preset", "medium"]);
                        if (quality) args.AddRange(["-global_quality", crf]);
                        else if (s.VideoBitrateKbps > 0) args.AddRange(["-b:v", kbps]);
                        break;
                    case "amf":
                        args.AddRange(["-quality", "balanced", "-rc", quality ? "cqp" : "vbr_peak"]);
                        if (quality) args.AddRange(["-qp_i", crf, "-qp_p", crf]);
                        else if (s.VideoBitrateKbps > 0) args.AddRange(["-b:v", kbps]);
                        break;
                }
                if (hevc && preset.Extension is "mp4" or "mov") args.AddRange(["-tag:v", "hvc1"]);
                if (preset.Extension is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
            }
        }

        if (hasAudio && preset.AudioCodec != null)
        {
            args.AddRange(["-c:a", preset.AudioCodec]);
            if (preset.AudioExtraArgs != null) args.AddRange(SplitArgs(preset.AudioExtraArgs));
            if (s.AudioBitrateKbps > 0 && preset.AudioCodec is "aac" or "libmp3lame" or "libopus")
            {
                args.AddRange(["-b:a", s.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k"]);
            }
        }
    }

    private static IEnumerable<string> SplitArgs(string raw) =>
        raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Sec(long us) =>
        (us / 1_000_000.0).ToString("0.000000", CultureInfo.InvariantCulture);
}
