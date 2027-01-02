using System.Globalization;
using LiteCut.Core.Model;

namespace LiteCut.Core.Export;

/// <summary>一次导出的全部可调参数（D18）。预设只是初始值，本对象只作用于本次任务。</summary>
public sealed class ExportSettings
{
    public ExportPreset Preset { get; init; } = ExportPresets.All[0];
    public string OutputPath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int FpsNum { get; set; } = 30;
    public int FpsDen { get; set; } = 1;
    public int Crf { get; set; } = 23;
    public bool UseBitrate { get; set; }
    public int VideoBitrateKbps { get; set; }
    public int AudioBitrateKbps { get; set; } = 192;
    /// <summary>视频编码器覆盖（ffmpeg -c:v）。空 = 按预设（CPU）；"auto" 由界面解析为推荐硬件编码器。</summary>
    public string VideoEncoder { get; set; } = "";
    /// <summary>对支持的输入用 -hwaccel auto 让 ffmpeg 优先硬件解码；滤镜图仍为软件滤镜。</summary>
    public bool HardwareDecode { get; set; }
    public long StartUs { get; set; }
    public long EndUs { get; set; }

    public long DurationUs => Math.Max(0, EndUs - StartUs);

    public string FpsText
    {
        get
        {
            // 素材探测回来的 60000/1000、30000/1000 直接展示成 60000/1000 很怪；约分后 60/1 显示 60，
            // 30000/1001 这类真正的小数帧率保持原分数。
            var num = Math.Max(1, FpsNum);
            var den = Math.Max(1, FpsDen);
            var gcd = Gcd(num, den);
            num /= gcd;
            den /= gcd;
            return den == 1
                ? num.ToString(CultureInfo.InvariantCulture)
                : string.Format(CultureInfo.InvariantCulture, "{0}/{1}", num, den);
        }
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    public static ExportSettings Create(ExportPreset preset, ProjectDocument doc, string outputPath, bool useInOut)
    {
        var seq = doc.Sequence;
        var width = preset.Kind == ExportKind.Audio ? seq.Width : preset.DefaultWidth;
        var height = preset.Kind == ExportKind.Audio ? seq.Height : preset.DefaultHeight;
        var fpsNum = preset.DefaultFpsNum;
        var fpsDen = preset.DefaultFpsDen;
        if (preset.UseSourceSpecs && preset.Kind == ExportKind.Video)
        {
            var spec = SourceSpecs(doc);
            width = spec.Width;
            height = spec.Height;
            fpsNum = spec.FpsNum;
            fpsDen = spec.FpsDen;
        }
        var settings = new ExportSettings
        {
            Preset = preset,
            OutputPath = outputPath,
            Width = width,
            Height = height,
            FpsNum = fpsNum,
            FpsDen = fpsDen,
            Crf = preset.DefaultCrf ?? 23,
            AudioBitrateKbps = preset.DefaultAudioKbps > 0 ? preset.DefaultAudioKbps : 192,
            StartUs = 0,
            EndUs = doc.SequenceEndUs,
        };
        if (preset.IsStill)
        {
            var at = doc.Timeline.PlayheadUs;
            settings.Width = preset.DefaultWidth;
            settings.Height = preset.DefaultHeight;
            settings.FpsNum = seq.FpsNum;
            settings.FpsDen = seq.FpsDen;
            settings.StartUs = at;
            settings.EndUs = at + doc.FrameRate.FrameDurationUs;
        }
        else if (preset.Kind == ExportKind.Audio)
        {
            settings.FpsNum = seq.FpsNum;
            settings.FpsDen = seq.FpsDen;
        }
        if (useInOut && seq.InPointUs.HasValue && seq.OutPointUs.HasValue && seq.OutPointUs > seq.InPointUs)
        {
            settings.StartUs = seq.InPointUs.Value;
            settings.EndUs = seq.OutPointUs.Value;
        }
        return settings;
    }

    /// <summary>
    /// “使用素材规格”默认档：按时间轴顺序取第一条有画面、尺寸有效的视频/图片素材，返回其原始宽高与帧率；
    /// 帧率缺失（如图片素材）时退回序列帧率；没有任何可用画面素材时整体退回序列规格。
    /// </summary>
    public static (int Width, int Height, int FpsNum, int FpsDen) SourceSpecs(ProjectDocument doc)
    {
        var seq = doc.Sequence;
        var fallback = (seq.Width, seq.Height, Math.Max(1, seq.FpsNum), Math.Max(1, seq.FpsDen));
        foreach (var track in doc.Tracks.Where(t => t.Kind == TrackKind.Video && !t.Muted).OrderBy(t => t.Index))
        {
            foreach (var clip in track.Clips.OrderBy(c => c.StartUs))
            {
                if (clip.Kind is not (ClipKind.Video or ClipKind.Image)) continue;
                var asset = doc.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                if (asset is null || asset.Status == AssetStatus.Offline) continue;
                if (asset.Width is not int w || asset.Height is not int h || w <= 0 || h <= 0) continue;
                var fn = asset.FpsNum is int an && an > 0 ? an : seq.FpsNum;
                var fd = asset.FpsDen is int ad && ad > 0 ? ad : seq.FpsDen;
                var fps = (double)fn / fd;
                if (fps < 1 || fps > 120) { fn = seq.FpsNum; fd = seq.FpsDen; }
                return (w, h, Math.Max(1, fn), Math.Max(1, fd));
            }
        }
        return fallback;
    }

    /// <summary>按 §5.7 第 8 条夹取，返回被夹取的说明（用于界面标黄）。</summary>
    public List<string> Normalize()
    {
        var notes = new List<string>();
        if (Preset.Kind != ExportKind.Audio)
        {
            var w = ClampEven(Width, 2, 7680);
            var h = ClampEven(Height, 2, 7680);
            if (w != Width) notes.Add("width");
            if (h != Height) notes.Add("height");
            Width = w;
            Height = h;
        }

        var fps = FpsDen <= 0 ? 0 : (double)FpsNum / FpsDen;
        if (fps < 1 || fps > 120)
        {
            notes.Add("fps");
            FpsNum = Math.Clamp(FpsNum <= 0 ? 30 : FpsNum, 1, 120);
            FpsDen = 1;
        }
        if (Crf < 0 || Crf > 51)
        {
            notes.Add("crf");
            Crf = Math.Clamp(Crf, 0, 51);
        }
        if (UseBitrate && (VideoBitrateKbps < 100 || VideoBitrateKbps > 200_000))
        {
            notes.Add("vb");
            VideoBitrateKbps = Math.Clamp(VideoBitrateKbps, 100, 200_000);
        }
        if (AudioBitrateKbps < 32 || AudioBitrateKbps > 512)
        {
            notes.Add("ab");
            AudioBitrateKbps = Math.Clamp(AudioBitrateKbps, 32, 512);
        }
        if (EndUs <= StartUs) EndUs = StartUs + 1;
        return notes;
    }

    private static int ClampEven(int value, int min, int max)
    {
        var v = Math.Clamp(value, min, max);
        if (v % 2 != 0) v = Math.Min(max, v + 1);
        return v;
    }
}
