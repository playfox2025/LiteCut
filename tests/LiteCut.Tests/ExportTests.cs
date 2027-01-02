using LiteCut.Core.Export;
using LiteCut.Core.Model;
using LiteCut.Core.Serialization;
using LiteCut.Core.Config;
using System.Globalization;

namespace LiteCut.Tests;

internal static class ExportTests
{
    public static void Register()
    {
        TestRunner.Add("export: 进度解析把 out_time_us/out_time_ms 都当微秒（不放大 1000 倍）", () =>
        {
            var f = ExportService.ParseProgress("out_time_us=1300000", 8_000_000, out var us);
            Check.Equal(1_300_000L, us, "out_time_us 原值");
            Check.Equal(0.1625, Math.Round(f ?? -1, 4), "1.3s/8s");
            var m = ExportService.ParseProgress("out_time_ms=1300000", 8_000_000, out var us2);
            Check.Equal(1_300_000L, us2, "out_time_ms 也是微秒");
            Check.Equal(0.1625, Math.Round(m ?? -1, 4), "不能一过 8ms 就 100%");
            var end = ExportService.ParseProgress("out_time_ms=8000000", 8_000_000, out _);
            Check.Equal(1.0, Math.Round(end ?? -1, 4), "真正播到 8s 才 100%");
            Check.True(ExportService.ParseProgress("speed=1.0x", 8_000_000, out _) == null, "无关行返回 null");
        });

        TestRunner.Add("export: 帧率显示约分，整数帧率不带 /1000", () =>
        {
            Check.Equal("60", new ExportSettings { FpsNum = 60000, FpsDen = 1000 }.FpsText, "60000/1000 显示 60");
            Check.Equal("30", new ExportSettings { FpsNum = 30000, FpsDen = 1000 }.FpsText, "30000/1000 显示 30");
            Check.Equal("30000/1001", new ExportSettings { FpsNum = 30000, FpsDen = 1001 }.FpsText, "29.97 保持分数");
            Check.Equal("25", new ExportSettings { FpsNum = 25, FpsDen = 1 }.FpsText, "25 显示 25");
        });

        TestRunner.Add("export: 13 个预设（含默认素材规格档）的容器与编码器齐全", () =>
        {
            Check.Equal(13, ExportPresets.All.Count, "预设数量");
            var ids = ExportPresets.All.Select(p => p.Id).ToHashSet();
            Check.Equal(13, ids.Count, "预设 ID 唯一");
            Check.Equal("mp4-auto-source", ExportPresets.All[0].Id, "默认档排第一");
            Check.True(ExportPresets.All[0].UseSourceSpecs, "默认档使用素材规格");
            foreach (var p in ExportPresets.All)
            {
                Check.True(!string.IsNullOrEmpty(p.Extension), p.Id + " 有扩展名");
                Check.True(p.Kind != ExportKind.Video || (p.VideoCodec != null && p.AudioCodec != null), p.Id + " 视频含音视频编码");
            }
        });

        TestRunner.Add("export: 默认档用素材规格（21:9 原样，空序列退回序列规格）", () =>
        {
            var empty = ProjectDocument.CreateNew();
            var fallback = ExportSettings.Create(ExportPresets.Get("mp4-auto-source"), empty, "out.mp4", false);
            Check.Equal(empty.Sequence.Width, fallback.Width, "空序列宽回退");
            Check.Equal(empty.Sequence.FpsNum, fallback.FpsNum, "空序列帧率回退");

            var doc = ProjectDocument.CreateNew();
            doc.Assets.Add(new Asset
            {
                Id = "a1", Name = "wide.mp4", Path = "x.mp4", Kind = AssetKind.Video,
                Width = 2560, Height = 1080, FpsNum = 25, FpsDen = 1, HasVideo = true, DurationUs = 10_000_000
            });
            var v1 = doc.Tracks.First(t => t.Kind == TrackKind.Video);
            v1.Clips.Add(new Clip { AssetId = "a1", Kind = ClipKind.Video, StartUs = 0, SourceInUs = 0, DurationUs = 10_000_000 });
            var s = ExportSettings.Create(ExportPresets.Get("mp4-auto-source"), doc, "out.mp4", false);
            Check.Equal(2560, s.Width, "素材宽 2560");
            Check.Equal(1080, s.Height, "素材高 1080");
            Check.Equal(25, s.FpsNum, "素材帧率 25");
            Check.Equal(1, s.FpsDen, "素材帧率分母");
            var explicit1080 = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            Check.Equal(1920, explicit1080.Width, "其他预设不受影响");
        });

        TestRunner.Add("export: 参数越界夹取并给出说明", () =>
        {
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), new ProjectDocument(), "out.mp4", false);
            settings.Width = 1279;
            settings.Height = 3;
            settings.FpsNum = 0;
            settings.Crf = 60;
            settings.AudioBitrateKbps = 1024;
            var notes = settings.Normalize();
            Check.Equal(1280, settings.Width, "宽取偶");
            Check.True(settings.Height is 2 or 4, "高夹到 2..4 偶");
            Check.True(settings.FpsNum >= 1 && settings.FpsNum <= 120, "帧率夹取");
            Check.Equal(51, settings.Crf, "CRF 上限");
            Check.Equal(512, settings.AudioBitrateKbps, "音频码率上限");
            Check.True(notes.Count >= 4, "至少 4 条说明");
        });

        TestRunner.Add("export: 视频图包含 overlay/音频链与显式 map", () =>
        {
            var doc = BuildDoc(withAudio: true);
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            settings.Width = 320;
            settings.Height = 180;
            settings.Normalize();
            var plan = ExportPlanner.Build(doc, settings);
            Check.True(plan.FilterScript!.Contains("overlay=x=") && plan.FilterScript.Contains("eof_action=pass"), "overlay");
            Check.True(plan.FilterScript!.Contains("amix=inputs=1") || plan.FilterScript!.Contains("alimiter"), "音频限幅");
            Check.True(plan.Arguments.Contains("-map") && plan.Arguments.Contains("[vout]"), "显式映射视频");
            Check.True(plan.Arguments.Contains("[aout]"), "显式映射音频");
            Check.True(plan.Arguments.Contains("-c:v") && plan.Arguments.Contains("libx264"), "H.264 编码器");
            Check.True(plan.HasAudio, "计划含音频");
        });

        TestRunner.Add("export: 无音频序列输出 -an", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            settings.Normalize();
            var plan = ExportPlanner.Build(doc, settings);
            Check.True(plan.Arguments.Contains("-an"), "无音轨用 -an");
            Check.False(plan.HasAudio, "计划无音频");
        });

        TestRunner.Add("export: 范围截断改写输入起点", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var clip = doc.Tracks.First(t => t.Id == "V1").Clips[0];
            clip.StartUs = 1_000_000;
            clip.SourceInUs = 500_000;
            clip.DurationUs = 2_000_000;
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            settings.StartUs = 1_500_000;
            settings.EndUs = 2_000_000;
            settings.Normalize();
            var plan = ExportPlanner.Build(doc, settings);
            var ss = plan.Arguments[plan.Arguments.IndexOf("-ss") + 1];
            Check.Equal("1.000000", ss, "源内起点=500ms+500ms");
            Check.Equal(500_000L, plan.DurationUs, "范围时长");
        });

        TestRunner.Add("export: 静帧取 1 帧，GIF 走调色板", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var jpg = ExportSettings.Create(ExportPresets.Get("jpg-still"), doc, "out.jpg", false);
            jpg.Normalize();
            var plan = ExportPlanner.Build(doc, jpg);
            Check.True(plan.Arguments.Contains("-frames:v"), "静帧 -frames:v");
            Check.True(plan.FilterScript!.Contains("[vout]"), "静帧有画面输出");

            var gif = ExportSettings.Create(ExportPresets.Get("gif-15fps"), doc, "out.gif", false);
            gif.Normalize();
            var gifPlan = ExportPlanner.Build(doc, gif);
            Check.True(gifPlan.FilterScript!.Contains("palettegen"), "GIF palettegen");
            Check.True(gifPlan.FilterScript!.Contains("paletteuse"), "GIF paletteuse");
        });

        TestRunner.Add("export: 真实 ffmpeg 跑通附录 C 全部 12 个预设 + 默认档", () =>
        {
            var ffmpeg = TestPaths.FindFfmpeg();
            Check.True(File.Exists(ffmpeg), "找到 ffmpeg");
            var fixture = TestPaths.FixtureProject();
            Check.True(File.Exists(fixture), "fixture 工程存在");
            var loaded = ProjectStore.Load(fixture);
            var doc = loaded.Document;
            TestPaths.RelocateFixtureAssets(doc);
            foreach (var track in doc.Tracks.Where(t => t.Kind == TrackKind.Audio))
            {
                foreach (var clip in track.Clips) clip.Muted = false;
            }
            var dir = Path.Combine(TestPaths.TempRoot, "export-tests-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            var service = new ExportService(ffmpeg);
            var report = new List<string>();
            try
            {
                foreach (var preset in ExportPresets.All)
                {
                    var output = Path.Combine(dir, preset.Id + "." + preset.Extension);
                    var settings = ExportSettings.Create(preset, doc, output, false);
                    settings.Width = 320;
                    settings.Height = 180;
                    settings.Crf = 32;
                    settings.AudioBitrateKbps = 128;
                    if (preset.Id == "mp4-h264-1080p")
                    {
                        settings.FpsNum = 25;
                        settings.FpsDen = 1;
                    }
                    settings.Normalize();
                    var result = service.RunAsync(doc, settings, Path.Combine(dir, "temp"),
                        Path.Combine(dir, "logs"), null, CancellationToken.None).GetAwaiter().GetResult();
                    Check.True(result.Ok, preset.Id + " 导出成功: " + result.Error);
                    Check.True(File.Exists(output) && new FileInfo(output).Length > 0, preset.Id + " 文件非空");
                    var tempDir = Path.Combine(dir, "temp");
                    Check.True(!Directory.Exists(tempDir) || !Directory.EnumerateFileSystemEntries(tempDir).Any(),
                        preset.Id + " 临时目录已清理");
                    report.Add(preset.Id + "=" + new FileInfo(output).Length);
                }

                TestPaths.Log("真实导出: " + string.Join(", ", report));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });

        TestRunner.Add("export: 取消导出会杀进程并清理半成品", () =>
        {
            var ffmpeg = TestPaths.FindFfmpeg();
            if (ffmpeg is null) return;
            var fixture = TestPaths.FixtureProject();
            if (!File.Exists(fixture)) return;
            var doc = ProjectStore.Load(fixture).Document;
            TestPaths.RelocateFixtureAssets(doc);
            var preset = ExportPresets.Get("mp4-h264-1080p")!;
            var output = Path.Combine(TestPaths.TempRoot, "cancel-" + Guid.NewGuid().ToString("N")[..6] + ".mp4");
            var settings = ExportSettings.Create(preset, doc, output, useInOut: false);
            settings.Width = 1280;
            settings.Height = 720;
            var service = new ExportService(ffmpeg);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            var result = service.RunAsync(doc, settings, TestPaths.TempRoot, TestPaths.TempRoot, null, cts.Token)
                .GetAwaiter().GetResult();
            Check.True(result.Canceled, "取消标记应为 true，实际 ok=" + result.Ok + " err=" + result.Error);
            Check.False(File.Exists(output), "取消后不得留下半成品");
        });

        TestRunner.Add("export: 缺少 ffmpeg 时明确报错且不留文件", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var preset = ExportPresets.Get("mp4-h264-1080p")!;
            var output = Path.Combine(TestPaths.TempRoot, "missing-" + Guid.NewGuid().ToString("N")[..6] + ".mp4");
            var settings = ExportSettings.Create(preset, doc, output, useInOut: false);
            settings.Width = 320;
            settings.Height = 180;
            var service = new ExportService(Path.Combine(TestPaths.TempRoot, "no-such-ffmpeg.exe"));
            var result = service.RunAsync(doc, settings, TestPaths.TempRoot, TestPaths.TempRoot, null, CancellationToken.None)
                .GetAwaiter().GetResult();
            Check.False(result.Ok, "缺少 ffmpeg 必须失败");
            Check.True(result.Error?.StartsWith("ffmpeg-missing") == true, "错误码应为 ffmpeg-missing，实际：" + result.Error);
            Check.False(File.Exists(output), "失败时不得留下输出文件");
        });

        TestRunner.Add("export: 文字层用 PNG 循环输入并给出缺失警告", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var track = Track.CreateVideo(2);
            track.Clips.Add(new Clip
            {
                Id = "clp_t", Kind = ClipKind.Text, Name = "字幕", StartUs = 500_000, DurationUs = 1_000_000,
                Text = new TextState { Content = "字幕" }, Transform = TransformState.Center(320, 180),
            });
            doc.Tracks.Add(track);
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            settings.Width = 320;
            settings.Height = 180;
            settings.Normalize();
            var png = Path.Combine(TestPaths.TempRoot, "t-layer.png");
            File.WriteAllBytes(png, new byte[] { 1 });
            var plan = ExportPlanner.Build(doc, settings, new Dictionary<string, string> { ["clp_t"] = png });
            Check.True(plan.Arguments.Contains("-loop") && plan.Arguments.Contains(png), "文字图用 -loop 1 循环输入");
            Check.True(plan.FilterScript!.Contains("overlay=x=0:y=0"), "文字 PNG 已烘焙变换，直接 0,0 叠放");
            Check.False(plan.Warnings.Any(w => w.StartsWith("text-not-rendered")), "有 PNG 时不应有缺失警告");
            var missing = ExportPlanner.Build(doc, settings);
            Check.True(missing.Warnings.Any(w => w.StartsWith("text-not-rendered")), "缺文字图片时给出警告");
        });

        TestRunner.Add("export: 图片/视频 Transform 生成缩放/透明度/旋转滤镜", () =>
        {
            var doc = BuildDoc(withAudio: false);
            var clip = doc.Tracks.First(t => t.Id == "V1").Clips[0];
            clip.Transform = new TransformState { X = 160, Y = 90, ScaleX = 0.5, ScaleY = 0.5, Rotation = 15, Opacity = 0.5 };
            var settings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            settings.Width = 320;
            settings.Height = 180;
            settings.Normalize();
            var plan = ExportPlanner.Build(doc, settings);
            var f = plan.FilterScript!;
            Check.True(f.Contains("colorchannelmixer=aa=0.5"), "不透明度滤镜");
            Check.True(f.Contains("rotate="), "旋转滤镜");
            Check.True(f.Contains("scale=160:90"), "缩放滤镜");
            Check.True(f.Contains("overlay=x="), "位置走 overlay 偏移");
        });

        TestRunner.Add("export: GPU 编码器参数（NVENC/QSV/AMF/跨代 x265）与硬件解码开关", () =>
        {
            var doc = BuildDoc(withAudio: true);
            ExportPlan Plan(string presetId, string encoder, bool hwDecode = true, Action<ExportSettings>? tweak = null)
            {
                var s = ExportSettings.Create(ExportPresets.Get(presetId), doc, "out.mp4", false);
                s.Width = 320;
                s.Height = 180;
                s.VideoEncoder = encoder;
                s.HardwareDecode = hwDecode;
                tweak?.Invoke(s);
                s.Normalize();
                return ExportPlanner.Build(doc, s);
            }

            var nvencSettings = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc, "out.mp4", false);
            nvencSettings.Width = 320;
            nvencSettings.Height = 180;
            nvencSettings.Normalize();
            var crf = nvencSettings.Crf.ToString(CultureInfo.InvariantCulture);
            var nv = Plan("mp4-h264-1080p", "h264_nvenc").Arguments.ToList();
            Check.True(HasPair(nv, "-c:v", "h264_nvenc"), "NVENC H.264 编码器");
            Check.True(HasPair(nv, "-preset", "p5") && HasPair(nv, "-tune", "hq") && HasPair(nv, "-rc", "vbr"), "NVENC 质量预设");
            Check.True(HasPair(nv, "-cq", crf) && HasPair(nv, "-b:v", "0"), "NVENC CRF 用 -cq，不混用 CPU -crf");
            Check.False(nv.Contains("-crf"), "硬件编码不传 -crf");
            Check.True(HasPair(nv, "-movflags", "+faststart"), "MP4 收尾参数");
            var hwIndex = nv.IndexOf("-hwaccel");
            Check.True(hwIndex >= 0 && nv[hwIndex + 1] == "auto", "硬件解码开关传 -hwaccel auto");
            Check.True(nv.IndexOf("-i", hwIndex) > hwIndex, "硬件解码开关紧挨在对应视频输入之前（音频输入可在其前）");

            var nvHevc = Plan("mp4-h265-1080p", "hevc_nvenc").Arguments.ToList();
            Check.True(HasPair(nvHevc, "-c:v", "hevc_nvenc") && HasPair(nvHevc, "-tag:v", "hvc1"), "HEVC NVENC 带 hvc1 标签");
            Check.False(HasPair(nvHevc, "-preset", "medium"), "不再叠加 x265 的 medium 预设");

            var qsv = Plan("mp4-h264-1080p", "h264_qsv").Arguments.ToList();
            Check.True(HasPair(qsv, "-c:v", "h264_qsv") && HasPair(qsv, "-global_quality", crf), "QSV 质量模式用 global_quality");
            Check.False(qsv.Contains("-crf"), "QSV 不传 -crf");

            var amfSettings = ExportSettings.Create(ExportPresets.Get("mp4-h265-1080p"), doc, "out.mp4", false);
            amfSettings.Width = 320;
            amfSettings.Height = 180;
            amfSettings.Normalize();
            var amfCrf = amfSettings.Crf.ToString(CultureInfo.InvariantCulture);
            var amf = Plan("mp4-h265-1080p", "hevc_amf").Arguments.ToList();
            Check.True(HasPair(amf, "-c:v", "hevc_amf") && HasPair(amf, "-rc", "cqp"), "AMF 质量模式用 CQP");
            Check.True(HasPair(amf, "-qp_i", amfCrf) && HasPair(amf, "-qp_p", amfCrf), "AMF QP 与 CRF 数值对应");
            Check.True(HasPair(amf, "-tag:v", "hvc1"), "AMF HEVC 带 hvc1 标签");

            var cross = Plan("mp4-h264-1080p", "libx265").Arguments.ToList();
            Check.True(HasPair(cross, "-c:v", "libx265") && HasPair(cross, "-crf", crf), "x264 预设可切 x265 并沿用 CRF");
            Check.True(HasPair(cross, "-tag:v", "hvc1") && HasPair(cross, "-preset", "medium"), "x265 切换补标签与预设");

            var vp9 = Plan("webm-vp9-1080p", "h264_nvenc").Arguments.ToList();
            Check.True(HasPair(vp9, "-c:v", "libvpx-vp9") && !vp9.Contains("h264_nvenc"), "非 x264/x265 预设忽略编码器覆盖");

            var noDecode = Plan("mp4-h264-1080p", "libx264", hwDecode: false).Arguments.ToList();
            Check.False(noDecode.Contains("-hwaccel"), "关闭硬件解码后不传 -hwaccel");
        });

        TestRunner.Add("export: 硬件能力检测与编码器解析（读真实 ffmpeg，不虚构加速能力）", () =>
        {
            var ffmpeg = TestPaths.FindFfmpeg();
            if (!File.Exists(ffmpeg)) { Check.True(true, "无 ffmpeg 时跳过探测"); return; }
            var report = ExportHardware.Detect(ffmpeg);
            Check.Equal(9, report.Options.Count, "9 个选项（auto + 6 个硬件 + 2 个软件）");
            Check.Equal("auto", report.Options[0].Id, "auto 排第一");
            Check.True(report.Options.First(o => o.Id == "auto").IsAvailable, "auto 永远可用");
            Check.True(report.Options.First(o => o.Id == "libx264").IsAvailable, "CPU x264 可用");
            Check.True(report.Options.First(o => o.Id == "libx265").IsAvailable, "CPU x265 可用");
            Check.Equal(report.RecommendedEncoder, ExportHardware.Resolve("auto", ffmpeg), "auto 解析为推荐编码器");
            Check.Equal(report.RecommendedEncoder, ExportHardware.Resolve("", ffmpeg), "空值解析为推荐编码器");
            var nv = report.Options.First(o => o.Id == "h264_nvenc");
            if (nv.IsAvailable) Check.Equal("h264_nvenc", report.RecommendedEncoder, "NVENC 可用时优先推荐");
            var qsv = report.Options.First(o => o.Id == "h264_qsv");
            Check.Equal(qsv.IsAvailable ? "h264_qsv" : "libx264", ExportHardware.Resolve("h264_qsv", ffmpeg), "不可用编码器回退 CPU");
            Check.Equal("libx264", ExportHardware.Resolve("nonsense", ffmpeg), "未知编码器回退 CPU");
            Check.True(ExportHardware.IsAvailable("auto", ffmpeg) && ExportHardware.IsAvailable("libx264", ffmpeg), "IsAvailable 对可用项为真");
        });

        TestRunner.Add("export: 编码器与硬件解码偏好默认、迁移与非法回退", () =>
        {
            var fresh = new Preferences();
            Check.Equal("auto", fresh.ExportEncoder, "默认自动");
            Check.True(fresh.ExportHardwareDecode, "默认开启硬件解码");
            var bad = new Preferences { ExportEncoder = "bogus" };
            bad.Normalize();
            Check.Equal("auto", bad.ExportEncoder, "非法编码器回退 auto");
            var keep = new Preferences { ExportEncoder = "hevc_nvenc", ExportHardwareDecode = false };
            keep.Normalize();
            Check.Equal("hevc_nvenc", keep.ExportEncoder, "合法编码器保留");
            Check.False(keep.ExportHardwareDecode, "硬件解码开关保留");
            var dir = Path.Combine(TestPaths.TempRoot, "prefs-export-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "preferences.json");
                File.WriteAllText(path, "{\"schema\":\"litecut.preferences\",\"version\":1,\"previewSource\":\"original\"}");
                var loaded = Preferences.Load(path, out _, out _);
                Check.Equal("auto", loaded.ExportEncoder, "旧偏好没有编码器字段 → auto");
                Check.True(loaded.ExportHardwareDecode, "旧偏好没有硬解字段 → 开");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        });
    }

    private static bool HasPair(IReadOnlyList<string> args, string a, string b)
    {
        for (var i = 0; i + 1 < args.Count; i++) if (args[i] == a && args[i + 1] == b) return true;
        return false;
    }

    private static ProjectDocument BuildDoc(bool withAudio)
    {
        var doc = new ProjectDocument { Sequence = new SequenceSettings { Width = 320, Height = 180 } };
        var video = new Asset
        {
            Id = "ast_v", Name = "v.mp4", Kind = AssetKind.Video, HasVideo = true, HasAudio = withAudio,
            DurationUs = 2_000_000, Path = "v.mp4",
        };
        doc.Assets.Add(video);
        var track = Track.CreateVideo(1);
        track.Clips.Add(new Clip
        {
            Id = "clp_v", AssetId = "ast_v", Kind = ClipKind.Video,
            StartUs = 0, DurationUs = 2_000_000, SourceInUs = 0, Name = "v",
        });
        doc.Tracks.Add(track);
        if (withAudio)
        {
            var audio = new Asset
            {
                Id = "ast_a", Name = "a.mp3", Kind = AssetKind.Audio, HasAudio = true,
                DurationUs = 2_000_000, Path = "a.mp3",
            };
            doc.Assets.Add(audio);
            var atrack = Track.CreateAudio(1);
            atrack.Clips.Add(new Clip
            {
                Id = "clp_a", AssetId = "ast_a", Kind = ClipKind.Audio,
                StartUs = 0, DurationUs = 2_000_000, SourceInUs = 0, Name = "a",
            });
            doc.Tracks.Add(atrack);
        }

        return doc;
    }
}
