using LiteCut.Core.Config;
using LiteCut.Core.I18n;
using LiteCut.Core.Model;
using LiteCut.Core.Paths;
using LiteCut.Core.Serialization;
using LiteCut.Core.Skin;
using LiteCut.Core.Time;
using LiteCut.Core.Util;

namespace LiteCut.Tests;

public static class CoreTests
{
    public static void Register()
    {
        // ---------- 时间码 ----------
        TestRunner.Add("time: 帧与微秒互转（30/25/24）", () =>
        {
            var f30 = new FrameRate(30, 1);
            Check.Equal(33_333L, f30.FrameDurationUs, "30fps 单帧 33333us");
            Check.Equal(0L, f30.FrameToUs(0), "第 0 帧");
            Check.Equal(1_000_000L, f30.FrameToUs(30), "第 30 帧=1s");
            Check.Equal(30L, f30.UsToFrame(1_000_000), "1s=第 30 帧");
            Check.Equal(966_666L, f30.SnapUs(980_000), "吸附到最近帧（29 帧）");
            Check.Equal(1_533_333L, f30.SnapUs(1_520_000), "吸附到最近帧（46 帧）");
            Check.Equal(1L, f30.UsToFrameRounded(33_333), "截断后的第 1 帧微秒仍算第 1 帧");
            Check.Equal(2L, f30.UsToFrameRounded(66_666), "截断后的第 2 帧微秒仍算第 2 帧");

            var f25 = new FrameRate(25, 1);
            Check.Equal(40_000L, f25.FrameDurationUs, "25fps 单帧");
            var f24 = new FrameRate(24, 1);
            Check.Equal(24L, f24.UsToFrame(1_000_000), "24fps 帧号");
            var f2997 = new FrameRate(30000, 1001);
            Check.True(f2997.IsValid, "29.97 有效");
            Check.Equal(30, f2997.Nominal, "29.97 标称 30");
        });

        TestRunner.Add("time: 格式化与解析", () =>
        {
            var fps = FrameRate.Fps30;
            Check.Equal("00:00:00:00", Timecode.Format(0, fps), "零点");
            Check.Equal("00:00:01:00", Timecode.Format(1_000_000, fps), "1 秒");
            Check.Equal("00:01:00:15", Timecode.Format(60_500_000, fps), "60.5 秒");
            Check.Equal("00:02", Timecode.FormatDuration(2_000_000), "时长格式 mm:ss");

            Check.True(Timecode.TryParse("00:00:01:15", fps, out var us), "解析成功");
            Check.Equal(1_500_000L, us, "1s15f=1.5s");
            Check.False(Timecode.TryParse("bad", fps, out _), "非法输入");
            Check.False(Timecode.TryParse("00:00:01:30", fps, out _), "帧号越界");
            Check.False(new FrameRate(0, 1).IsValid, "0fps 无效");
        });

        // ---------- 工程模型与读写 ----------
        TestRunner.Add("store: 新建工程默认值", () =>
        {
            var doc = ProjectDocument.CreateNew("测试工程");
            Check.Equal(2, doc.Tracks.Count(t => t.Kind == TrackKind.Video), "V1/V2");
            Check.Equal(2, doc.Tracks.Count(t => t.Kind == TrackKind.Audio), "A1/A2");
            Check.Equal("seq_1", doc.Sequence.Id, "默认序列");
            Check.True(doc.Tracks.All(t => t.Clips.Count == 0), "轨道为空");
            Check.False(doc.HasClips, "空工程");
            Check.Equal(0L, doc.SequenceEndUs, "空工程时长");
        });

        TestRunner.Add("store: 保存读取往返一致", () =>
        {
            var dir = TempDir();
            try
            {
                var doc = ProjectDocument.CreateNew("往返");
                var asset = new Asset { Path = Path.Combine(dir, "a.mp4"), Name = "a.mp4", Kind = AssetKind.Video, DurationUs = 5_000_000 };
                doc.Assets.Add(asset);
                var v1 = doc.Tracks.First(t => t.Id == "V1");
                v1.Clips.Add(new Clip { AssetId = asset.Id, Kind = ClipKind.Video, StartUs = 0, DurationUs = 2_000_000, Name = "a" });
                doc.Timeline.PlayheadUs = 1_000_000;

                var path = Path.Combine(dir, "p.lcproj");
                ProjectStore.Save(doc, path);
                Check.True(File.Exists(path), "文件已写入");
                Check.True(File.Exists(path + ".bak") == false, "首次保存不产生 .bak");

                var loaded = ProjectStore.Load(path);
                Check.Equal(0, loaded.Warnings.Count, "无警告");
                Check.Equal(doc.Project.Id, loaded.Document.Project.Id, "工程 id");
                Check.Equal(1, loaded.Document.Assets.Count, "素材数量");
                Check.Equal(2_000_000L, loaded.Document.Tracks.First(t => t.Id == "V1").Clips[0].DurationUs, "剪辑时长");
                Check.Equal(1_000_000L, loaded.Document.Timeline.PlayheadUs, "播放头");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("store: 损坏 JSON 报格式错误", () =>
        {
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "bad.lcproj");
                File.WriteAllText(path, "{ not json");
                Check.Throws<ProjectFormatException>(() => ProjectStore.Load(path), "应报 ProjectFormatException");
                File.WriteAllText(path, "{\"schema\":\"other\",\"schemaVersion\":1}");
                Check.Throws<ProjectFormatException>(() => ProjectStore.Load(path), "schema 不符");
                File.WriteAllText(path, "{\"schema\":\"litecut.project\",\"schemaVersion\":9,\"minReaderVersion\":9}");
                Check.Throws<ProjectFormatException>(() => ProjectStore.Load(path), "版本过高");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("store: 同名轨道自动覆盖（一步归一）", () =>
        {
            var doc = ProjectDocument.CreateNew("重叠");
            var asset = new Asset { Path = "/tmp/a.mp4", Name = "a", Kind = AssetKind.Video, DurationUs = 10_000_000 };
            doc.Assets.Add(asset);
            var v1 = doc.Tracks.First(t => t.Id == "V1");
            v1.Clips.Add(new Clip { StartUs = 0, DurationUs = 4_000_000, AssetId = asset.Id, Kind = ClipKind.Video });
            v1.Clips.Add(new Clip { StartUs = 3_000_000, DurationUs = 4_000_000, AssetId = asset.Id, Kind = ClipKind.Video });
            var path = Path.Combine(TempDir(), "overlap.lcproj");
            ProjectStore.Save(doc, path);
            var loaded = ProjectStore.Load(path).Document;
            var v1Loaded = loaded.Tracks.First(t => t.Id == "V1");
            Check.Equal(2, v1Loaded.Clips.Count, "两段截断后剩两段（0–4s + 4–7s）");
            Check.Equal(0L, v1Loaded.Clips[0].StartUs, "第一段起点");
            Check.Equal(4_000_000L, v1Loaded.Clips[0].DurationUs, "先开始的一段保持不动");
            Check.Equal(4_000_000L, v1Loaded.Clips[1].StartUs, "后开始的一段左边缘被切掉");
            Check.Equal(3_000_000L, v1Loaded.Clips[1].DurationUs, "后开始的一段剩余时长");
        });

        // ---------- 偏好 ----------
        TestRunner.Add("prefs: 损坏文件自动隔离并恢复默认", () =>
        {
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "preferences.json");
                File.WriteAllText(path, "???");
                var prefs = Preferences.Load(path, out var recovered, out var error);
                Check.True(recovered, "标记 recovered");
                Check.True(!string.IsNullOrWhiteSpace(error), "带错误原因");
                Check.True(File.Exists(path + ".bad"), "坏文件被改名保留");
                Check.Equal("zh-CN", prefs.Language, "默认语言");
                Check.Equal("dark-pro", prefs.Skin, "默认皮肤");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("prefs: 最近工程去重与上限", () =>
        {
            var prefs = new Preferences();
            for (var i = 0; i < 20; i++) prefs.AddRecent($@"C:\p{i}.lcproj");
            Check.Equal(10, prefs.RecentProjects.Count, "上限 10");
            Check.Equal(@"C:\p19.lcproj", prefs.RecentProjects[0], "最新在前");
            prefs.AddRecent(@"C:\p10.lcproj");
            Check.Equal(1, prefs.RecentProjects.Count(p => p == @"C:\p10.lcproj"), "不重复");
            Check.Equal(@"C:\p10.lcproj", prefs.RecentProjects[0], "重复项提到最前");
        });

        TestRunner.Add("prefs: 预览来源默认原画，旧画质/旧预设只迁移一次", () =>
        {
            var d = new Preferences();
            d.Normalize();
            Check.Equal(Preferences.SourceOriginal, d.PreviewSource, "默认原画");
            Check.True(d.IsOriginalSource, "默认原画来源");
            Check.True(d.ActivePreset is null, "原画时无当前预设");
            Check.Equal(3, d.ProxyPresets.Count, "默认三档预设");
            Check.Equal("1080p", d.ProxyPresets[0].Id, "首档 1080p");
            Check.Equal("720p", d.ProxyPresets[1].Id, "第二档 720p");
            Check.Equal("540p", d.ProxyPresets[2].Id, "第三档 540p");
            Check.Equal(1920, d.ProxyWidth, "原画时兼容字段取首档宽");
            Check.Equal(1080, d.ProxyHeight, "原画时兼容字段取首档高");
            Check.Equal(30, d.ProxyFps, "原画时兼容字段取首档帧率");

            var med = new Preferences { PreviewQuality = "medium" };
            med.Normalize();
            Check.Equal(Preferences.SourceOriginal, med.PreviewSource, "旧「中」抽帧画质迁回原画，不自动选 720p 代理");
            Check.True(med.ActivePreset is null, "迁回原画后不起代理");
            Check.Equal(2, med.Version, "偏好升级到 v2");
            Check.True(med.PreviewQuality is null, "迁移后旧画质字段清空");
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "preferences.json");
                med.Save(path);
                var loaded = Preferences.Load(path, out _, out _);
                Check.Equal(Preferences.SourceOriginal, loaded.PreviewSource, "迁移结果保存后再读仍是原画");
            }
            finally { Cleanup(dir); }

            var high = new Preferences { PreviewQuality = "high" }; high.Normalize();
            Check.Equal(Preferences.SourceOriginal, high.PreviewSource, "旧「高」迁回原画");
            var low = new Preferences { PreviewQuality = "low" }; low.Normalize();
            Check.Equal(Preferences.SourceOriginal, low.PreviewSource, "旧「低」迁回原画");
            var auto = new Preferences { PreviewQuality = "auto" }; auto.Normalize();
            Check.Equal(Preferences.SourceOriginal, auto.PreviewSource, "旧「自动」迁移为原画");

            var byPreset = new Preferences { ProxyPresetId = "720p" }; byPreset.Normalize();
            Check.Equal("720p", byPreset.PreviewSource, "更早只有预设 Id 的旧文件沿用所选预设");

            var bad = new Preferences { PreviewSource = "missing" }; bad.Normalize();
            Check.Equal(Preferences.SourceOriginal, bad.PreviewSource, "失效来源回退原画");

            var flat = new Preferences { ProxyWidth = 1280, ProxyHeight = 720, ProxyFps = 60, ProxyPresetId = "" };
            flat.Normalize();
            Check.Equal(4, flat.ProxyPresets.Count, "三档内置 + 手填自定义 = 4 个预设");
            Check.True(flat.ProxyPresets.Any(p => p.Id == "custom" && p.Width == 1280 && p.Height == 720 && p.Fps == 60), "旧版手填数值保留为自定义预设");
            var curated = new Preferences { ProxyWidth = 1280, ProxyHeight = 720, ProxyFps = 30 };
            curated.Normalize();
            Check.Equal(3, curated.ProxyPresets.Count, "与内置档重复的旧值不再另建自定义");
        });

        TestRunner.Add("prefs: v1 落盘的 720p 自动迁移在升级后重置一次，v2 手选保持", () =>
        {
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "preferences.json");
                File.WriteAllText(path,
                    "{\"schema\":\"litecut.preferences\",\"version\":1,\"previewSource\":\"720p\",\"proxyPresetId\":\"720p\"}");
                var v1 = Preferences.Load(path, out var recovered, out var error);
                Check.False(recovered, "v1 文件正常读取: " + error);
                Check.Equal(Preferences.SourceOriginal, v1.PreviewSource, "v1 残留的 720p 重置为原画");
                Check.Equal(2, v1.Version, "升级后版本为 2");

                v1.PreviewSource = "720p";
                v1.Save(path);
                var chosen = Preferences.Load(path, out _, out _);
                Check.Equal("720p", chosen.PreviewSource, "v2 用户手选的 720p 保存后保持");
                Check.Equal("720p", chosen.ActivePreset?.Id, "v2 当前预设 720p");

                var legacyPath = Path.Combine(dir, "legacy.json");
                File.WriteAllText(legacyPath,
                    "{\"schema\":\"litecut.preferences\",\"previewQuality\":\"medium\"}");
                var legacy = Preferences.Load(legacyPath, out _, out _);
                Check.Equal(Preferences.SourceOriginal, legacy.PreviewSource, "旧文件只有抽帧画质时迁回原画");
                Check.True(legacy.PreviewQuality is null, "旧字段清洗");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("prefs: 预览代理预设列表、排序与保存往返", () =>
        {
            var p = new Preferences();
            p.Normalize();
            p.ProxyPresets.Add(new ProxyPreset { Id = "4k", Name = "4K", Width = 3840, Height = 2160, Fps = 30 });
            p.PreviewSource = "4k";
            p.Normalize();
            Check.Equal("4k", p.PreviewSource, "选中新预设保持");
            Check.Equal(3840, p.ActivePreset?.Width, "ActivePreset 跟随来源");
            Check.Equal(3840, p.ProxyWidth, "兼容宽取所选预设");
            Check.Equal(2160, p.ProxyHeight, "兼容高取所选预设");

            Check.True(Preferences.MovePreset(p.ProxyPresets, 3, 1), "4k 前移到第二");
            Check.Equal("1080p,4k,720p,540p", string.Join(",", p.ProxyPresets.Select(x => x.Id)), "排序结果");
            Check.Equal("4k", p.PreviewSource, "排序不改选中");
            Check.False(Preferences.MovePreset(p.ProxyPresets, 1, 1), "原位返回 false");
            Check.False(Preferences.MovePreset(p.ProxyPresets, -1, 0), "from 越界返回 false");
            Check.False(Preferences.MovePreset(p.ProxyPresets, 9, 0), "from 越界返回 false（2）");
            Check.True(Preferences.MovePreset(p.ProxyPresets, 0, 99), "to 越界夹到末尾");
            Check.Equal("4k,720p,540p,1080p", string.Join(",", p.ProxyPresets.Select(x => x.Id)), "夹取后排序");

            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "preferences.json");
                p.Save(path);
                var loaded = Preferences.Load(path, out _, out _);
                Check.Equal("4k,720p,540p,1080p", string.Join(",", loaded.ProxyPresets.Select(x => x.Id)), "顺序往返");
                Check.Equal("4k", loaded.PreviewSource, "来源往返");
            }
            finally { Cleanup(dir); }

            var many = new Preferences { ProxyPresets = new List<ProxyPreset>() };
            for (var i = 0; i < 20; i++) many.ProxyPresets.Add(new ProxyPreset { Id = $"p{i}", Name = "", Width = 1280, Height = 720, Fps = 30 });
            many.Normalize();
            Check.Equal(12, many.ProxyPresets.Count, "最多 12 个预设");
            many.ProxyPresets = new List<ProxyPreset>
            {
                new() { Id = "a", Name = "A", Width = 1281, Height = 721, Fps = 60 },
                new() { Id = "A", Name = "dup", Width = 640, Height = 360, Fps = 30 },
                new() { Id = "", Name = "", Width = 10, Height = 99999, Fps = 0 }
            };
            many.Normalize();
            Check.Equal(2, many.ProxyPresets.Count, "重复 Id 去掉");
            Check.Equal(1280, many.ProxyPresets[0].Width, "奇数宽取偶");
            Check.Equal(720, many.ProxyPresets[0].Height, "奇数高取偶");
            Check.Equal(1920, many.ProxyPresets[1].Width, "过小尺寸回默认");
            Check.Equal(1080, many.ProxyPresets[1].Height, "过大尺寸回默认");
            Check.Equal(30, many.ProxyPresets[1].Fps, "非法帧率回默认 30");
            Check.Equal("1080p", many.ProxyPresets[1].Name, "空名用高度命名");
            Check.True(many.ProxyPresets[1].Id.Length > 0, "空 Id 自动补");
        });

        // ---------- 语言包 ----------
        TestRunner.Add("i18n: 内置包完整且键集一致", () =>
        {
            var service = new LanguageService(Array.Empty<string>());
            Check.Equal(3, service.Packs.Count, "内置 zh-CN + en-US + zh-TC");
            var zh = service.Packs.First(p => p.Locale == "zh-CN");
            var en = service.Packs.First(p => p.Locale == "en-US");
            var tw = service.Packs.First(p => p.Locale == "zh-TC");
            Check.True(zh.Strings.Count > 150, "zh 键数量 " + zh.Strings.Count);
            Check.Equal(zh.Strings.Count, en.Strings.Count, "中英键数一致");
            Check.Equal(zh.Strings.Count, tw.Strings.Count, "简繁键数一致");
            foreach (var key in zh.Strings.Keys)
            {
                Check.True(en.Strings.ContainsKey(key), "en 缺键 " + key);
                Check.True(tw.Strings.ContainsKey(key), "zh-TC 缺键 " + key);
            }
            Check.Equal("繁體中文", tw.NativeName, "繁体中文原生名");
            Check.Equal("zh-CN", tw.Fallback, "繁体回退简体");
            Check.True(service.Set("zh-TC"), "切繁体");
            Check.Equal("設置…", service.Get("menu.edit.settings"), "繁体菜单");
            Check.True(service.Set("en-US"), "切英文");
            Check.Equal("File", service.Get("menu.file"), "英文菜单");
            Check.True(service.Set("zh-CN"), "切中文");
            Check.Equal("文件", service.Get("menu.file"), "中文菜单");
        });

        TestRunner.Add("i18n: 旧偏好 zh-TW 自动迁移为 zh-TC", () =>
        {
            var prefs = new Preferences { Language = "zh-TW" };
            prefs.Normalize();
            Check.Equal("zh-TC", prefs.Language, "旧 zh-TW 迁移到 zh-TC");
            var service = new LanguageService(Array.Empty<string>());
            Check.True(service.Set(prefs.Language), "迁移后的 zh-TC 可切换");
            Check.Equal("繁體中文", service.Current.NativeName, "选中繁中包");
        });
        TestRunner.Add("i18n: 外部包覆盖内置，坏包被跳过", () =>
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "zh-CN.json"), """
                {
                  "schema": "litecut.lang", "version": 1, "locale": "zh-CN",
                  "nativeName": "简体中文", "fallback": "en-US",
                  "strings": { "menu.file": "文件(外部)" }
                }
                """);
                File.WriteAllText(Path.Combine(dir, "xx.json"), """{"schema":"wrong","locale":"xx"}""");
                var service = new LanguageService(new[] { dir });
                Check.Equal(1, service.Issues.Count, "坏包产生 issue：" + string.Join("|", service.Issues.Select(i => i.File + ":" + i.Reason)));
                Check.True(service.Set("zh-CN"), "仍可设置");
                Check.Equal("文件(外部)", service.Get("menu.file"), "外部包覆盖内置");
                Check.Equal("Edit", service.Get("menu.edit"), "未覆盖键按 fallback(en-US) 回退");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("i18n: 内置包文件覆盖仍算内置，简繁相邻", () =>
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "zh-CN.json"), """
                {
                  "schema": "litecut.lang", "version": 1, "locale": "zh-CN",
                  "nativeName": "简体中文（文件）", "fallback": "en-US",
                  "strings": { "menu.file": "文件(包)" }
                }
                """);
                var service = new LanguageService(new[] { dir });
                Check.Equal(3, service.Packs.Count, "仍是 3 个内置");
                Check.Equal("zh-CN", service.Packs[0].Locale, "简体第一");
                Check.Equal("zh-TC", service.Packs[1].Locale, "繁体紧跟简体");
                Check.Equal("en-US", service.Packs[2].Locale, "英文最后");
                var zh = service.Packs.First(p => p.Locale == "zh-CN");
                Check.True(zh.BuiltIn, "文件覆盖的内置包仍算内置");
                Check.Equal("简体中文（文件）", zh.NativeName, "名称取自文件");
                Check.Equal("简体中文（文件）", zh.DisplayName, "内置不加星号");
                Check.Equal("文件(包)", zh.Strings["menu.file"], "内容取自文件");
                Check.True(service.Issues.Count == 0, "合法包无 issue");
            }
            finally { Cleanup(dir); }
        });

        // ---------- 皮肤 ----------
        TestRunner.Add("skin: 八套内置（含六套参考配色）并支持外部包", () =>
        {
            var dir = TempDir();
            try
            {
                var service = new SkinService(Array.Empty<string>());
                Check.Equal(8, service.Packs.Count, "dark-pro/light + 六套参考配色");
                Check.Equal("深色", service.Packs.First(p => p.Id == "dark-pro").NativeName, "深色皮肤名去掉 ·PR");
                foreach (var id in new[] { "steel-shadow", "lime-flash", "lava-orange", "sky-breeze", "lilac-dream", "obsidian-gold" })
                    Check.True(service.Packs.Any(p => p.Id == id), "缺参考配色 " + id);
                foreach (var pack in service.Packs)
                {
                    var t = pack.Tokens;
                    Check.True(ColorUtil.ContrastRatio(t.TextPrimary, t.WindowBg) >= 4.5, pack.Id + " 正文对比度不足");
                    Check.True(ColorUtil.ContrastRatio(t.TextSecondary, t.WindowBg) >= 3.0, pack.Id + " 次要文字对比度不足");
                    Check.True(ColorUtil.ContrastRatio(t.AccentText, t.Accent) >= 3.0, pack.Id + " 强调按钮文字对比度不足");
                }
                Check.Equal("#00d4ff", service.Packs.First(p => p.Id == "steel-shadow").Tokens.Accent, "电光蓝强调色");
                Check.Equal("#bfff00", service.Packs.First(p => p.Id == "lime-flash").Tokens.Accent, "青柠绿强调色");
                Check.Equal("#ff4500", service.Packs.First(p => p.Id == "lava-orange").Tokens.Accent, "烈焰橙强调色");
                Check.Equal("#89c2ff", service.Packs.First(p => p.Id == "sky-breeze").Tokens.Accent, "晴空蓝强调色");
                Check.Equal("#b19cd9", service.Packs.First(p => p.Id == "lilac-dream").Tokens.Accent, "丁香紫强调色");
                Check.Equal("#ffd700", service.Packs.First(p => p.Id == "obsidian-gold").Tokens.Accent, "荣耀金强调色");
                Check.Equal("#e9eaec", service.Packs.First(p => p.Id == "light").Tokens.WindowBg, "浅色压暗一档");
                // I-103：英文界面显示英文名，中文界面保持中文名。
                Check.Equal("Steel Shadow · Neon Cyan", service.Packs.First(p => p.Id == "steel-shadow").DisplayName("en-US"), "英文皮肤名");
                Check.Equal("Dark", service.Packs.First(p => p.Id == "dark-pro").DisplayName("en-US"), "Dark 英文名");
                Check.Equal("Light", service.Packs.First(p => p.Id == "light").DisplayName("en-US"), "Light 英文名");
                Check.Equal("Obsidian Black · Prestige Gold", service.Packs.First(p => p.Id == "obsidian-gold").DisplayName("en-US"), "Obsidian 英文名");
                Check.Equal("机架灰 · 电光蓝", service.Packs.First(p => p.Id == "steel-shadow").DisplayName("zh-CN"), "中文界面仍中文");
                Check.Equal("丁香紫 · 晨雾灰", service.Packs.First(p => p.Id == "lilac-dream").DisplayName("zh-TC"), "繁体界面仍中文");
                Check.True(service.Set("steel-shadow"), "切参考配色");
                Check.Equal("steel-shadow", service.Current.Id, "当前参考配色");
                Check.True(service.Set("light"), "切浅色");
                Check.Equal("light", service.Current.Id, "当前浅色");

                File.WriteAllText(Path.Combine(dir, "ocean.json"), """
                {
                  "schema": "litecut.skin", "version": 1, "id": "ocean", "nativeName": "海蓝", "nameEn": "Ocean Blue",
                  "basedOn": "dark", "tokens": { "accent": "#2aa9ff", "density": "compact" }
                }
                """);
                var service2 = new SkinService(new[] { dir });
                Check.True(service2.Set("ocean"), "外部包可切换");
                Check.Equal("#2aa9ff", service2.Current.Tokens.Accent, "令牌合并");
                Check.Equal(SkinDensity.Compact, service2.Current.Tokens.Density, "密度");
                Check.Equal("Ocean Blue", service2.Current.DisplayName("en-US"), "外部包英文名");
                Check.Equal("海蓝", service2.Current.DisplayName("zh-CN"), "外部包无英文名回退中文");
                Check.True(service2.Issues.Count == 0, "无 issue");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("skin: 内置皮肤文件覆盖仍算内置", () =>
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "dark-pro.json"), """
                {"schema":"litecut.skin","version":1,"id":"dark-pro","nativeName":"深色（文件）","base":"dark","tokens":{"accent":"#112233"}}
                """);
                var service = new SkinService(new[] { dir });
                Check.Equal(8, service.Packs.Count, "仍 8 套");
                Check.Equal("dark-pro", service.Packs[0].Id, "内置顺序不变");
                var p = service.Packs.First(x => x.Id == "dark-pro");
                Check.True(p.BuiltIn, "覆盖的内置皮肤仍算内置");
                Check.Equal("深色（文件）", p.NativeName, "名称取自文件");
                Check.Equal("#112233", p.Tokens.Accent, "令牌取自文件");
                Check.True(service.Issues.Count == 0, "无 issue");
            }
            finally { Cleanup(dir); }
        });

        TestRunner.Add("skin: 非法令牌被拒绝且不崩溃", () =>
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "bad.json"), """
                {"schema":"litecut.skin","version":1,"id":"bad","nativeName":"坏","basedOn":"dark","tokens":{"accent":"blue"}}
                """);
                var service = new SkinService(new[] { dir });
                Check.True(service.Set("bad"), "令牌非法仍可加载（仅告警）");
                Check.True(service.Current.Warnings.Any(w => w.Contains("accent")), "记录非法颜色告警");
                Check.True(service.Issues.Count == 0, "结构合法不产生 issue");
            }
            finally { Cleanup(dir); }
        });

        // ---------- 原子写 ----------
    TestRunner.Add("工程：Asset.ProxyPath 往返保存", () =>
    {
        var doc = ProjectDocument.CreateNew();
        doc.Assets.Add(new Asset { Name = "a.mp4", Path = "C:/x/a.mp4", ProxyPath = "C:/proxies/ast_1.mp4", Kind = AssetKind.Video });
        var json = ProjectStore.Serialize(doc);
        Check.Contains(json, "\"proxyPath\"", "工程 JSON 应包含 proxyPath");
        var back = ProjectStore.Deserialize(json);
        Check.Equal("C:/proxies/ast_1.mp4", back.Document.Assets[0].ProxyPath, "proxyPath 应原样读回");
    });

        TestRunner.Add("atomic: 写失败不破坏原文件", () =>
        {
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, "a.txt");
                AtomicFile.WriteAtomic(path, "第一版");
                Check.Equal("第一版", File.ReadAllText(path), "首次写入");
                AtomicFile.WriteAtomic(path, "第二版");
                Check.Equal("第二版", File.ReadAllText(path), "覆盖写入");
                Check.Equal("第一版", File.ReadAllText(path + ".bak"), "旧版本成为 .bak");
            }
            finally { Cleanup(dir); }
        });
    }

    internal static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "litecut-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}
