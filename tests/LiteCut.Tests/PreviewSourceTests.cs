using System.Diagnostics;
using LiteCut.Core.Config;
using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.Tests;

/// <summary>Alpha_v0.9.2：预览来源（原画 / 代理预设）解析、代理策略、规格文件名与缓存清理。</summary>
public static class PreviewSourceTests
{
    private static Asset Video(string id, string codec, string? pixFmt, int w, int h, int fpsNum = 30, int fpsDen = 1) => new()
    {
        Id = id,
        Path = Path.Combine(Path.GetTempPath(), "litecut-preview-tests", id + ".mp4"),
        Kind = AssetKind.Video,
        Status = AssetStatus.Online,
        HasVideo = true,
        VideoCodec = codec,
        VideoPixFmt = pixFmt,
        Width = w,
        Height = h,
        FpsNum = fpsNum,
        FpsDen = fpsDen
    };

    private static ProxyPreset Preset(string id, int w, int h, int fps = 30) =>
        new() { Id = id, Name = id, Width = w, Height = h, Fps = fps };

    public static void Register()
    {
        TestRunner.Add("preview: 8-bit 像素格式白名单与 ProxyPolicy.NeedsProxy", () =>
        {
            Check.True(ProxyPolicy.IsEightBit("yuv420p"), "yuv420p 是 8-bit");
            Check.True(ProxyPolicy.IsEightBit("YUV420P"), "大小写无关");
            Check.True(ProxyPolicy.IsEightBit("nv12"), "nv12 是 8-bit");
            Check.False(ProxyPolicy.IsEightBit("yuv420p10le"), "10-bit 不是 8-bit");
            Check.False(ProxyPolicy.IsEightBit("p010le"), "p010le 不是 8-bit");
            Check.False(ProxyPolicy.IsEightBit(null), "未知不算 8-bit（保守生成代理）");
            Check.False(ProxyPolicy.IsEightBit("  "), "空白不算 8-bit");

            var p1080 = Preset("1080p", 1920, 1080, 30);
            var p720 = Preset("720p", 1280, 720, 30);
            var p540 = Preset("540p", 854, 480, 30);
            var h264 = Video("a", "h264", "yuv420p", 1280, 720);
            Check.False(ProxyPolicy.NeedsProxy(h264, p1080), "h264 8-bit 720p30 在 1080p 预设内 → 不需要代理");
            Check.False(ProxyPolicy.NeedsProxy(h264, p720), "正好等于 720p 预设 → 不需要代理");
            Check.True(ProxyPolicy.NeedsProxy(h264, p540), "比 540p 预设大 → 需要代理");
            Check.False(ProxyPolicy.NeedsProxy(h264, null), "原画（无预设）→ 不需要");
            Check.False(ProxyPolicy.NeedsProxy(null, p1080), "无素材 → 不需要");

            Check.True(ProxyPolicy.NeedsProxy(Video("b", "hevc", "yuv420p", 1280, 720), p1080), "HEVC → 需要代理");
            Check.True(ProxyPolicy.NeedsProxy(Video("c", "h264", "yuv420p10le", 1280, 720), p1080), "10-bit H.264 → 需要代理");
            Check.True(ProxyPolicy.NeedsProxy(Video("d", "h264", null, 1280, 720), p1080), "像素格式未知 → 需要代理");
            Check.True(ProxyPolicy.NeedsProxy(Video("e", "h264", "yuv420p", 1280, 720, 60, 1), p1080), "60fps 超过 30fps 预设 → 需要代理");
            Check.False(ProxyPolicy.NeedsProxy(Video("f", "h264", "yuv420p", 1280, 720, 30000, 1001), p1080), "29.97fps 不超过 30fps 预设 → 不需要");
            Check.True(ProxyPolicy.NeedsProxy(Video("g", "h264", "yuv420p", 1920, 1080, 30, 1), p720), "1080p 源超过 720p 预设 → 需要代理");
            Check.True(ProxyPolicy.NeedsProxy(Video("h", "h264", "yuv420p", 3840, 1600), p1080), "超宽屏 → 需要代理");
            Check.True(ProxyPolicy.NeedsProxy(Video("i", "h264", "yuv420p", 0, 0), p1080), "尺寸未知 → 需要代理");

            var offline = Video("j", "h264", "yuv420p", 1280, 720);
            offline.Status = AssetStatus.Offline;
            Check.False(ProxyPolicy.NeedsProxy(offline, p1080), "离线素材不转码");
            var audio = new Asset { Id = "k", Kind = AssetKind.Audio, HasVideo = false };
            Check.False(ProxyPolicy.NeedsProxy(audio, p1080), "非视频不转码");
        });

        TestRunner.Add("preview: 解析器——原画直接用原素材，选中预设时用对应代理 / 缺代理先回退原画并标记生成", () =>
        {
            var dir = CoreTests.TempDir();
            try
            {
                var proxiesDir = Path.Combine(dir, "proxies");
                Directory.CreateDirectory(proxiesDir);
                var prefs = new Preferences();
                prefs.Normalize();
                var asset = Video("ast_1", "hevc", "yuv420p10le", 2580, 1080, 60000, 1000);
                asset.Path = Path.Combine(dir, "src.mp4");
                File.WriteAllBytes(asset.Path, new byte[] { 1, 2, 3 });

                // 1) 原画：直接原文件，不需要生成
                var orig = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.Equal(asset.Path, orig.Path, "原画解码原文件");
                Check.False(orig.IsProxy, "原画不是代理");
                Check.False(orig.NeedsBuild, "原画不需要生成");
                Check.False(orig.DirectOriginal, "原画不算「源已满足预设」");
                Check.Equal(2580, orig.CanvasWidth, "原画画布宽=素材宽");
                Check.Equal(1080, orig.CanvasHeight, "原画画布高=素材高");

                // 2) 选中 720p 预设但还没有代理：回退原画 + NeedsBuild
                prefs.PreviewSource = "720p";
                prefs.Normalize();
                var need = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.Equal(asset.Path, need.Path, "缺代理先回退原画");
                Check.True(need.NeedsBuild, "标记需要后台生成");
                Check.False(need.IsProxy, "还不是代理");
                Check.Equal("720p", need.PresetId, "命中预设 Id");
                Check.False(need.DirectOriginal, "源不满足预设（HEVC）不算直接原画");

                // 3) 代理文件与规格都登记好：用代理，画布按素材比例适配预设框（2580×1080 → 1280×536）
                var preset = prefs.ActivePreset!;
                var proxyPath = ProxyService.ProxyPathFor(dir, asset.Id, preset);
                Check.Equal("ast_1-1280x720@30.mp4", Path.GetFileName(proxyPath), "代理文件名带规格键");
                File.WriteAllBytes(proxyPath, new byte[] { 9, 9 });
                asset.Proxies = new Dictionary<string, string> { ["720p"] = proxyPath };
                var ready = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.True(ready.IsProxy, "代理就绪用代理");
                Check.False(ready.NeedsBuild, "代理就绪不再生成");
                Check.Equal(proxyPath, ready.Path, "解码代理文件");
                Check.Equal(1280, ready.CanvasWidth, "代理画布宽 1280");
                Check.Equal(536, ready.CanvasHeight, "代理画布高 536（不补边）");

                // 4) 登记的路径不是当前规格的规范路径（旧规格/别处文件）：视为没就绪
                asset.Proxies["720p"] = Path.Combine(dir, "elsewhere.mp4");
                var wrongPath = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.False(wrongPath.IsProxy, "非规范路径的旧代理不算就绪");
                Check.True(wrongPath.NeedsBuild, "仍需按当前规格生成");

                // 5) 登记了但文件被删：视为没就绪
                asset.Proxies["720p"] = proxyPath;
                File.Delete(proxyPath);
                var missing = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.False(missing.IsProxy, "代理文件缺失不算就绪");
                Check.True(missing.NeedsBuild, "重新生成");

                // 6) 源本身就是 H.264 8-bit 且装得进预设框：直接原画，不生成也不标记 NeedsBuild
                prefs.PreviewSource = "1080p";
                prefs.Normalize();
                var h264 = Video("ast_2", "h264", "yuv420p", 1280, 720, 30, 1);
                h264.Path = Path.Combine(dir, "h264.mp4");
                File.WriteAllBytes(h264.Path, new byte[] { 4 });
                var direct = PreviewSourceResolver.Resolve(h264, prefs, proxiesDir);
                Check.True(direct.DirectOriginal, "源已满足 1080p 预设 → 直接原画");
                Check.False(direct.NeedsBuild, "不需要生成");
                Check.False(direct.IsProxy, "不是代理");
                Check.Equal(h264.Path, direct.Path, "仍旧解原素材");
                Check.Equal("1080p", direct.PresetId, "仍记录命中的预设");

                // 7) 预设改名但规格不变：按规格键命名的代理仍就绪
                var renamed = Preset("my-preset", 1280, 720, 30);
                renamed.Name = "我的 720";
                prefs.ProxyPresets.Add(renamed);
                prefs.PreviewSource = "my-preset";
                prefs.Normalize();
                var proxyForRenamed = ProxyService.ProxyPathFor(dir, asset.Id, renamed);
                Check.Equal("ast_1-1280x720@30.mp4", Path.GetFileName(proxyForRenamed), "改名不改规格键");
                File.WriteAllBytes(proxyForRenamed, new byte[] { 7 });
                asset.Proxies = new Dictionary<string, string> { ["my-preset"] = proxyForRenamed };
                var afterRename = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.True(afterRename.IsProxy, "改名后同规格代理仍可用于新预设");

                // 8) 改帧率 → 规格键变化 → 旧代理作废
                prefs.ProxyPresets.Single(p => p.Id == "my-preset").Fps = 60;
                prefs.Normalize();
                var afterEdit = PreviewSourceResolver.Resolve(asset, prefs, proxiesDir);
                Check.False(afterEdit.IsProxy, "改帧率后旧代理不作数");
                Check.True(afterEdit.NeedsBuild, "按新规格重新生成");
            }
            finally { CoreTests.Cleanup(dir); }
        });

        TestRunner.Add("preview: 代理规格文件名判定与缓存清理（只删未被任何现存预设引用的 mp4）", () =>
        {
            var p720 = Preset("720p", 1280, 720, 30);
            var p1080 = Preset("1080p", 1920, 1080, 30);
            Check.Equal("1280x720@30", ProxyService.SpecKey(p720), "规格键 宽x高@帧率");
            Check.Equal("ast_9-1280x720@30.mp4", ProxyService.ProxyFileName("ast_9", p720), "规格文件名");
            Check.True(ProxyService.IsReferencedByPreset("ast_9-1280x720@30.mp4", new[] { p720 }), "规格匹配则被引用");
            Check.True(ProxyService.IsReferencedByPreset("AST_9-1280X720@30.MP4", new[] { p720 }), "大小写无关");
            Check.False(ProxyService.IsReferencedByPreset("ast_9-1920x1080@30.mp4", new[] { p720 }), "其它规格未被引用");
            Check.False(ProxyService.IsReferencedByPreset("ast_9.mp4", new[] { p720 }), "旧版无规格代理不被引用");
            Check.False(ProxyService.IsReferencedByPreset("ast_9-1280x720@30.mp4.part.mp4", new[] { p720 }), "半成品不算有效代理");
            Check.False(ProxyService.IsReferencedByPreset("ast_9-1280x720@30.mkv", new[] { p720 }), "非 mp4 不算");
            Check.False(ProxyService.IsReferencedByPreset("-1280x720@30.mp4", new[] { p720 }), "缺素材 Id 不算");
            Check.False(ProxyService.IsReferencedByPreset("ast_9-1280x720@30.mp4", Array.Empty<ProxyPreset>()), "预设为空不引用任何文件");

            var dir = CoreTests.TempDir();
            try
            {
                var proxies = Path.Combine(dir, "proxies");
                Check.Equal((0, 0L), ProxyService.GetDirectoryUsage(proxies), "目录不存在用量为 0");
                Check.Equal((0, 0L), ProxyService.CleanupUnused(proxies, new[] { p720 }), "目录不存在清理为 0");
                Directory.CreateDirectory(proxies);

                string Make(string name, int size)
                {
                    var path = Path.Combine(proxies, name);
                    File.WriteAllBytes(path, new byte[size]);
                    return path;
                }

                var keepA = Make("ast_1-1280x720@30.mp4", 10);
                var keepB = Make("ast_2-1280x720@30.mp4", 20);
                var staleSpec = Make("ast_1-1920x1080@30.mp4", 30);
                var oldFlat = Make("ast_3.mp4", 40);
                var part = Make("ast_1-1280x720@30.mp4.part.mp4", 50);
                var other = Make("notes.txt", 60);

                var usage = ProxyService.GetDirectoryUsage(proxies);
                Check.Equal(6, usage.Files, "统计全部文件数");
                Check.Equal(210L, usage.Bytes, "统计全部字节数");

                var (removed, bytes) = ProxyService.CleanupUnused(proxies, new[] { p720 });
                Check.Equal(3, removed, "删掉换规格 / 旧版无规格 / 半成品三个 mp4");
                Check.Equal(120L, bytes, "释放 30+40+50 字节");
                Check.True(File.Exists(keepA) && File.Exists(keepB), "被任一现存预设规格引用的代理保留");
                Check.False(File.Exists(staleSpec), "不再被引用的规格被清理");
                Check.False(File.Exists(oldFlat), "旧版无规格代理被清理");
                Check.False(File.Exists(part), "半成品被清理");
                Check.True(File.Exists(other), "非 mp4 文件不动");

                var second = ProxyService.CleanupUnused(proxies, new[] { p720 });
                Check.Equal(0, second.Files, "再次清理无文件可删");
                Check.Equal(0L, second.Bytes, "再次清理释放 0 字节");
                Check.Equal(90L, ProxyService.GetDirectoryUsage(proxies).Bytes, "剩余 10+20+60 字节");
            }
            finally { CoreTests.Cleanup(dir); }
        });

        // 端到端：真实 ffmpeg 生成 21:9（2580×1080）源 → 720p 预设转码 → 代理文件必须是 1280×536（不补边成 16:9），
        // 且解析器算出的画布与真实文件一致（否则帧泵按尺寸读原始帧会错位）。I-121 / Alpha_v0.9.2 回归。
        TestRunner.Add("preview: 真实 ffmpeg 按 720p 预设生成 21:9 代理（等比 1280×536、不补边），解析器命中且画布与真实文件一致", () =>
        {
            var ffmpeg = TestPaths.FindFfmpeg();
            if (!File.Exists(ffmpeg)) { Console.WriteLine("        （跳过：缺少 ffmpeg）"); return; }
            var dir = CoreTests.TempDir();
            try
            {
                var input = Path.Combine(dir, "wide-2580x1080.mp4");
                using (var gen = Process.Start(new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = $"-hide_banner -loglevel error -y -f lavfi -i \"color=c=royalblue:s=2580x1080:r=30\" -f lavfi -i \"sine=f=440:sample_rate=44100\" -t 2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -shortest \"{input}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                })!)
                {
                    var genErr = gen.StandardError.ReadToEnd();
                    gen.WaitForExit();
                    Check.Equal(0, gen.ExitCode, "生成 2580×1080 测试源：" + genErr);
                }

                var preset = Preset("720p", 1280, 720, 30);
                var asset = Video("ast_e2e", "hevc", "yuv420p", 2580, 1080, 30, 1);
                var output = ProxyService.ProxyPathFor(dir, asset.Id, preset);
                var ok = ProxyService.TranscodeAsync(ffmpeg, input, output, 2_000_000, null, CancellationToken.None,
                    preset.Width, preset.Height, preset.Fps).GetAwaiter().GetResult();
                Check.True(ok, "后台转码成功");
                Check.True(File.Exists(output), "代理文件落在带规格的文件名上");
                Check.False(File.Exists(output + ".part.mp4"), "没有遗留 .part 半成品");

                var probe = new MediaProbe(ffmpeg).Probe(output);
                Check.True(probe.Ok, "代理可探测：" + probe.Error);
                Check.Equal(1280, probe.Width, "21:9 内容在 16:9 预设框内按宽适配：宽 1280");
                Check.Equal(536, probe.Height, "高度等比缩到 536（不补边到 720）");
                Check.Equal("h264", probe.VideoCodec, "代理编码 H.264");
                Check.Equal("yuv420p", probe.VideoPixFmt, "代理像素格式 8-bit");
                Check.InRange(probe.DurationUs, 1_900_000, 2_100_000, "代理时长约 2s");

                asset.Proxies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [preset.Id] = output };
                var prefs = new Preferences { PreviewSource = "720p" };
                prefs.Normalize();
                var res = PreviewSourceResolver.Resolve(asset, prefs, ProxyService.ProxiesDir(dir));
                Check.True(res.IsProxy, "预设有对应文件 → 走代理");
                Check.False(res.NeedsBuild, "已有代理无需重建");
                Check.Equal(probe.Width, res.CanvasWidth, "解析出的画布宽与真实代理文件一致");
                Check.Equal(probe.Height, res.CanvasHeight, "解析出的画布高与真实代理文件一致");
            }
            finally { CoreTests.Cleanup(dir); }
        });
    }
}
