using LiteCut.Core.Editing;
using LiteCut.Core.Export;
using LiteCut.Core.Model;

namespace LiteCut.Tests;

/// <summary>v0.9.0 阶段 B：PR 编辑模型 A 级的 Core 测试（A7 / A9 / A6 / A5 / A3 / A4 / A10）。</summary>
public static class PrModelTests
{
    private static (EditSession Session, Asset Asset, Track V1, Track V2, Track A1, Track A2) Setup()
    {
        var doc = ProjectDocument.CreateNew("PR 模型");
        var asset = new Asset
        {
            Path = @"C:\media\a.mp4", Name = "a.mp4", Kind = AssetKind.Video,
            DurationUs = 60_000_000, HasVideo = true, HasAudio = true
        };
        doc.Assets.Add(asset);
        var session = new EditSession(doc);
        return (session, asset, doc.Tracks.First(t => t.Id == "V1"), doc.Tracks.First(t => t.Id == "V2"),
            doc.Tracks.First(t => t.Id == "A1"), doc.Tracks.First(t => t.Id == "A2"));
    }

    private static Clip MakeClip(Asset asset, long startUs, long durationUs, long sourceIn = 0, ClipKind kind = ClipKind.Video) => new()
    {
        AssetId = asset.Id,
        Kind = kind,
        Name = asset.Name,
        StartUs = startUs,
        DurationUs = durationUs,
        SourceInUs = sourceIn
    };

    private static Clip ByName(EditSession s, string name) =>
        s.Document.Tracks.SelectMany(t => t.Clips).First(c => c.Name == name);

    public static void Register()
    {
        // ---------------- A7 轨道目标 ----------------
        TestRunner.Add("pr: A7 切换目标轨可撤销，粘贴插入落目标轨", () =>
        {
            var (s, asset, v1, v2, _, _) = Setup();
            var origin = MakeClip(asset, 0, 2_000_000, 0, ClipKind.Text);
            origin.Name = "T1";
            s.AddClip(v1.Id, origin);
            s.SelectOnly(new ClipRef(origin.Id, v1.Id));
            s.CopySelection();
            s.PasteAt(10_000_000, insert: true);
            var first = v1.Clips.Last();
            Check.Equal(v1.Id, s.Document.TrackOf(first)!.Id, "默认目标 V1");
            Check.Equal(2, v1.Clips.Count, "默认插入落 V1");
            Check.Equal(0, v2.Clips.Count, "V2 未被动");

            Check.True(s.SetTarget(TrackKind.Video, 2), "切到 V2 返回变化");
            Check.Equal(2, s.Document.Timeline.TargetVideo, "TargetVideo=2");
            Check.Equal(v2.Id, s.TargetTrack(TrackKind.Video)!.Id, "TargetTrack 指向 V2");

            // 点选 V1 上的剪辑后，目标轨（蓝色目标条）跟到 V1（用户反馈：选 V1 素材蓝条应移下来）
            s.SelectOnly(new ClipRef(origin.Id, v1.Id));
            Check.Equal(1, s.Document.Timeline.TargetVideo, "选中 V1 剪辑 → 目标轨跟随到 V1");
            s.CopySelection();
            Check.True(s.SetTarget(TrackKind.Video, 2), "再切到 V2");
            s.PasteAt(20_000_000, insert: true);
            var inserted = v2.Clips.FirstOrDefault();
            Check.True(inserted is not null, "插入粘贴落到 V2");
            Check.Equal(20_000_000L, inserted!.StartUs, "落在播放头");
            Check.Equal(2, v1.Clips.Count, "V1 未被再写入");

            s.Undo();
            Check.Equal(2, s.Document.Timeline.TargetVideo, "撤销粘贴后目标仍是 V2");
            s.Undo();
            Check.Equal(1, s.Document.Timeline.TargetVideo, "撤销再次切目标轨（回到跟随选择后的 V1）");
            Check.True(s.SetTarget(TrackKind.Video, 99) == false, "不存在的轨道拒绝");
        });

        TestRunner.Add("pr: A7 目标轨跟随选择（V1/V2 视频与 A1 音频），清空选择不改目标", () =>
        {
            var (s, asset, v1, v2, a1, _) = Setup();
            var c1 = MakeClip(asset, 0, 1_000_000, 0, ClipKind.Video); c1.Name = "v1clip";
            var c2 = MakeClip(asset, 0, 1_000_000, 0, ClipKind.Video); c2.Name = "v2clip";
            var au = MakeClip(asset, 0, 1_000_000, 0, ClipKind.Audio); au.Name = "auclip";
            s.AddClip(v2.Id, c2);
            s.AddClip(a1.Id, au);
            Check.Equal(2, s.Document.Timeline.TargetVideo, "放入 V2 剪辑后视频目标 V2");
            Check.Equal(1, s.Document.Timeline.TargetAudio, "放入 A1 音频后音频目标 A1");
            s.AddClip(v1.Id, c1);
            Check.Equal(1, s.Document.Timeline.TargetVideo, "选中 V1 剪辑后视频目标回到 V1");
            s.SelectOnly(new ClipRef(c2.Id, v2.Id));
            Check.Equal(2, s.Document.Timeline.TargetVideo, "选中 V2 剪辑 → 目标 V2");
            s.ToggleSelection(new ClipRef(au.Id, a1.Id));
            Check.Equal(2, s.Document.Timeline.TargetVideo, "加选音频不影响视频目标");
            Check.Equal(1, s.Document.Timeline.TargetAudio, "加选音频 → 音频目标 A1");
            s.ClearSelection();
            Check.Equal(2, s.Document.Timeline.TargetVideo, "清空选择不清目标");
            Check.Equal(1, s.Document.Timeline.TargetAudio, "清空选择不清音频目标");
        });

        TestRunner.Add("pr: A7 删除目标轨后目标回退，音频目标独立", () =>
        {
            var (s, asset, v1, v2, a1, a2) = Setup();
            Check.True(s.SetTarget(TrackKind.Video, 2), "切 V2");
            Check.True(s.SetTarget(TrackKind.Audio, 2), "切 A2");
            s.DeleteTrack(v2.Id);
            Check.Equal(1, s.Document.Timeline.TargetVideo, "V2 被删后目标回退 V1");
            Check.Equal(2, s.Document.Timeline.TargetAudio, "音频目标仍为 A2");
            Check.Equal(a2.Id, s.TargetTrack(TrackKind.Audio)!.Id, "音频目标轨 A2");
            s.Undo();
            Check.Equal(2, s.Document.Timeline.TargetVideo, "撤销后目标恢复 V2");

            var a1b = s.Document.Tracks.First(t => t.Id == a1.Id);
            var a2b = s.Document.Tracks.First(t => t.Id == a2.Id);
            var audio = MakeClip(asset, 0, 1_000_000, 0, ClipKind.Audio);
            audio.Name = "A";
            s.AddClip(a1b.Id, audio);
            s.SelectOnly(new ClipRef(audio.Id, a1.Id));
            Check.Equal(1, s.Document.Timeline.TargetAudio, "选中 A1 剪辑后音频目标跟随到 A1");
            s.SetTarget(TrackKind.Audio, 2); // 再手动点目标轨 A2，插入粘贴才落 A2
            s.CopySelection();
            s.PasteAt(5_000_000, insert: true);
            Check.Equal(1, a1b.Clips.Count, "音频插入不落 A1");
            Check.Equal(1, a2b.Clips.Count, "音频插入落目标轨 A2");
            Check.Equal(5_000_000L, a2b.Clips[0].StartUs, "落点=播放头");
            Check.Equal(2, s.Document.Timeline.TargetVideo, "视频目标仍是 V2（撤销删除后恢复）");
        });

        // ---------------- A9 空隙 ----------------
        TestRunner.Add("pr: A9 空隙导航（并集占用、前后查找、边界 null）", () =>
        {
            var (s, asset, v1, v2, _, _) = Setup();
            var a = MakeClip(asset, 0, 2_000_000); a.Name = "A";
            var b = MakeClip(asset, 4_000_000, 2_000_000); b.Name = "B";
            var c = MakeClip(asset, 3_000_000, 2_000_000); c.Name = "C";
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.AddClip(v2.Id, c);
            var gaps = s.Gaps();
            Check.Equal(1, gaps.Count, "并集 [0,2)+[3,6) → 唯一空隙 [2,3)");
            Check.Equal(2_000_000L, gaps[0].StartUs, "空隙起点");
            Check.Equal(3_000_000L, gaps[0].EndUs, "空隙终点（V2 覆盖段不算空隙）");
            Check.Equal(2_000_000L, s.FindNextGap(0)!.Value, "从 0 找下一个空隙");
            Check.Equal(2_000_000L, s.FindNextGap(1_500_000)!.Value, "从剪辑 A 内部找下一个空隙");
            Check.Equal(null, s.FindNextGap(2_000_000), "播放头在空隙起点：已走过当前空隙");
            Check.Equal(null, s.FindNextGap(2_500_000), "播放头在空隙内部：下一个为 null");
            Check.Equal(2_000_000L, s.FindPrevGap(4_000_000)!.Value, "从 4s 找上一个空隙");
            Check.Equal(2_000_000L, s.FindPrevGap(3_000_000)!.Value, "空隙结束处的上一个空隙");
            Check.Equal(null, s.FindPrevGap(2_500_000), "播放头在空隙内部：上一个为 null");
            Check.Equal(null, s.FindPrevGap(2_000_000), "播放头在空隙起点：没有更早的空隙");
            Check.Equal(null, s.FindPrevGap(0), "0 之前没有空隙");
        });

        TestRunner.Add("pr: A9 多段空隙与分号键导航顺序", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 1_000_000); a.Name = "A";
            var b = MakeClip(asset, 3_000_000, 1_000_000); b.Name = "B";
            var c = MakeClip(asset, 7_000_000, 1_000_000); c.Name = "C";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b); s.AddClip(v1.Id, c);
            var gaps = s.Gaps();
            Check.Equal(2, gaps.Count, "两段空隙");
            Check.Equal(1_000_000L, gaps[0].StartUs, "空隙 1 起点");
            Check.Equal(3_000_000L, gaps[0].EndUs, "空隙 1 终点");
            Check.Equal(4_000_000L, gaps[1].StartUs, "空隙 2 起点");
            Check.Equal(7_000_000L, gaps[1].EndUs, "空隙 2 终点");
            long? at = 0;
            var forward = new List<long>();
            while ((at = s.FindNextGap(at!.Value)) is { } n) forward.Add(n);
            Check.Equal("1000000,4000000", string.Join(",", forward), "向后依次跳到 1s、4s");
            long? back = 8_000_000;
            var backward = new List<long>();
            while ((back = s.FindPrevGap(back!.Value)) is { } n) backward.Add(n);
            Check.Equal("4000000,1000000", string.Join(",", backward), "向前依次回到 4s、1s");
            Check.Equal(null, s.FindNextGap(8_000_000), "末尾之后无空隙");
        });

        // ---------------- A6 逐帧修剪（波纹） ----------------
        TestRunner.Add("pr: A6 波纹修剪出点，同轨下游同量平移且可撤销", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            var b = MakeClip(asset, 5_000_000, 2_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            Check.True(s.RippleTrimEnd(a.Id, 1_000_000), "延长 1s");
            Check.Equal(6_000_000L, a.DurationUs, "A 时长 +1s");
            Check.Equal(6_000_000L, b.StartUs, "B 跟着右移");
            Check.Equal(2_000_000L, b.DurationUs, "B 时长不变");
            Check.True(s.RippleTrimEnd(a.Id, -2_000_000), "缩短 2s");
            Check.Equal(4_000_000L, a.DurationUs, "A 时长 −2s");
            Check.Equal(4_000_000L, b.StartUs, "B 跟着左移");
            s.Undo();
            Check.Equal(6_000_000L, ByName(s, "A").DurationUs, "撤销一步回到延长后");
            Check.Equal(6_000_000L, ByName(s, "B").StartUs, "B 也恢复");
        });

        TestRunner.Add("pr: A6 逐帧修剪出点素材上限与 1 帧下限", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            s.AddClip(v1.Id, a);
            var frame = s.Document.FrameRate.FrameDurationUs;
            Check.True(s.RippleTrimEnd(a.Id, 100_000_000), "超大延长被夹取");
            Check.Equal(60_000_000L, a.DurationUs, "素材 60s 封顶");
            Check.True(s.RippleTrimEnd(a.Id, -100_000_000), "超大缩短被夹取");
            Check.Equal(frame, a.DurationUs, "至少留 1 帧");
            Check.False(s.RippleTrimEnd(a.Id, -frame), "已经 1 帧时再缩无效");
        });

        TestRunner.Add("pr: A6 波纹修剪入点（Start 锚定、源入点随动、下游左移）", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 2_000_000, 5_000_000, 3_000_000); a.Name = "A";
            var b = MakeClip(asset, 7_000_000, 3_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            Check.True(s.RippleTrimStart(a.Id, 1_000_000), "入点右移 1s");
            Check.Equal(2_000_000L, a.StartUs, "A 仍在原位");
            Check.Equal(4_000_000L, a.DurationUs, "A 时长 −1s");
            Check.Equal(4_000_000L, a.SourceInUs, "源入点 +1s");
            Check.Equal(6_000_000L, b.StartUs, "下游左移 1s");
            Check.True(s.RippleTrimStart(a.Id, -1_000_000), "入点左移 1s");
            Check.Equal(5_000_000L, a.DurationUs, "时长恢复");
            Check.Equal(3_000_000L, a.SourceInUs, "源入点恢复");
            Check.Equal(7_000_000L, b.StartUs, "下游恢复");
            Check.True(s.RippleTrimStart(a.Id, -10_000_000), "入点左移被夹到源起点 0");
            Check.Equal(0L, a.SourceInUs, "源入点夹到 0（−10s 被夹到 −3s）");
            Check.Equal(8_000_000L, a.DurationUs, "时长 5s + 3s");
            Check.Equal(2_000_000L, a.StartUs, "Start 锚定不变");
            Check.Equal(10_000_000L, b.StartUs, "下游随延长右移 3s");
            Check.False(s.RippleTrimStart(a.Id, -1), "源入点已在 0，再左移无效");
        });

        TestRunner.Add("pr: A6 逐帧步进用帧长（Ctrl+←/→ 的 Core 等价）", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var frame = s.Document.FrameRate.FrameDurationUs;
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            s.AddClip(v1.Id, a);
            for (var i = 0; i < 3; i++) Check.True(s.RippleTrimEnd(a.Id, -frame), $"第 {i + 1} 次逐帧缩出点");
            Check.Equal(5_000_000L - 3 * frame, a.DurationUs, "3 次逐帧 = 3 帧");
            s.Undo();
            Check.Equal(5_000_000L - 2 * frame, ByName(s, "A").DurationUs, "每次按键独立撤销步");
        });

        // ---------------- A5 Q / W / E ----------------
        TestRunner.Add("pr: A5 Q 播放头在空隙里延长左侧剪辑出点，下游右移", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            var b = MakeClip(asset, 10_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            s.Document.Timeline.PlayheadUs = 7_000_000;
            Check.True(s.RippleTrimPrevEditToPlayhead(), "Q 有变化");
            Check.Equal(7_000_000L, a.End, "A 出点到播放头");
            Check.Equal(12_000_000L, b.StartUs, "B 右移同样时长");
            Check.Equal(2_000_000L, b.DurationUs, "B 时长不变");
        });

        TestRunner.Add("pr: A5 Q 播放头在剪辑内部 → 波纹裁头（源入点前移、下游左移）", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 2_000_000, 6_000_000, 3_000_000); a.Name = "A";
            var b = MakeClip(asset, 8_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            s.Document.Timeline.PlayheadUs = 4_000_000;
            Check.True(s.RippleTrimPrevEditToPlayhead(), "Q 裁头");
            Check.Equal(2_000_000L, a.StartUs, "A 锚定原位");
            Check.Equal(4_000_000L, a.DurationUs, "A 时长 6s−2s");
            Check.Equal(5_000_000L, a.SourceInUs, "源入点 +2s");
            Check.Equal(6_000_000L, b.StartUs, "B 左移 2s");
            s.Undo();
            Check.Equal(8_000_000L, ByName(s, "B").StartUs, "Q 可一步撤销");
            Check.Equal(3_000_000L, ByName(s, "A").SourceInUs, "源入点也恢复");
        });

        TestRunner.Add("pr: A5 W 播放头在剪辑内部 → 波纹裁尾并带动下游", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 6_000_000); a.Name = "A";
            var b = MakeClip(asset, 6_000_000, 4_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            s.Document.Timeline.PlayheadUs = 4_000_000;
            Check.True(s.RippleTrimNextEditToPlayhead(), "W 裁尾");
            Check.Equal(4_000_000L, a.End, "A 出点到播放头");
            Check.Equal(4_000_000L, b.StartUs, "B 左移");
            Check.Equal(4_000_000L, b.DurationUs, "B 时长不变");
            Check.Equal(8_000_000L, s.Document.SequenceEndUs - 0, "序列总长 8s");
        });

        TestRunner.Add("pr: A5 W 播放头在空隙里 → 下一剪辑起点移到播放头，后续跟随", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 2_000_000); a.Name = "A";
            var b = MakeClip(asset, 5_000_000, 3_000_000, 2_000_000); b.Name = "B";
            var c = MakeClip(asset, 8_000_000, 2_000_000); c.Name = "C";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b); s.AddClip(v1.Id, c);
            s.Document.Timeline.PlayheadUs = 3_500_000;
            Check.True(s.RippleTrimNextEditToPlayhead(), "W 移动下一编辑点");
            Check.Equal(3_500_000L, b.StartUs, "B 起点到播放头");
            Check.Equal(3_000_000L, b.DurationUs, "B 时长不变");
            Check.Equal(500_000L, b.SourceInUs, "B 源入点提前 1.5s（露出更早素材）");
            Check.Equal(6_500_000L, c.StartUs, "C 跟着前移");
            Check.Equal(8_500_000L, s.Document.SequenceEndUs, "序列缩短 1.5s");
        });

        TestRunner.Add("pr: A5 W 不会把下一剪辑拉进前一条剪辑里", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 6_000_000); a.Name = "A";
            var b = MakeClip(asset, 8_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            s.Document.Timeline.PlayheadUs = 3_000_000; // 在 A 内部
            Check.True(s.RippleTrimNextEditToPlayhead(), "内部裁尾 A");
            Check.Equal(3_000_000L, a.End, "A 裁到播放头");
            Check.Equal(5_000_000L, b.StartUs, "B 同量左移（2s 空隙保留，不拉进 A）");
            Check.Equal(2_000_000L, b.DurationUs, "B 时长不变");
            Check.Equal(7_000_000L, b.End, "B 尾部 10s−3s");
        });

        TestRunner.Add("pr: A5 E 扩展选中到播放头（覆盖不波纹）与向前延长", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 3_000_000); a.Name = "A";
            var b = MakeClip(asset, 4_000_000, 2_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            s.SelectOnly(new ClipRef(a.Id, v1.Id));
            s.Document.Timeline.PlayheadUs = 5_000_000;
            Check.Equal(1, s.ExtendSelectedToPlayhead(), "E 变更 1 条");
            Check.Equal(5_000_000L, a.End, "A 延到播放头");
            Check.Equal(5_000_000L, b.StartUs, "B 起点被裁到 A 的新出点");
            Check.Equal(1_000_000L, b.DurationUs, "B 只剩 1s（6s 尾）");
            Check.Equal(6_000_000L, s.Document.SequenceEndUs, "没有波纹，序列仍 6s");

            s.Document.Timeline.PlayheadUs = 3_500_000;
            s.SelectOnly(new ClipRef(b.Id, v1.Id));
            Check.Equal(1, s.ExtendSelectedToPlayhead(), "B 向左延长回 3.5s");
            Check.Equal(3_500_000L, b.StartUs, "B 起点回到 3.5s");
            Check.Equal(2_500_000L, b.DurationUs, "B 时长 2.5s（3.5→6）");
        });

        // ---------------- A3 Roll ----------------
        TestRunner.Add("pr: A3 RollAt 交界两侧一起动，总时长不变", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            var b = MakeClip(asset, 5_000_000, 5_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            Check.True(s.RollAt(v1.Id, 5_000_000, 1_000_000), "交界 +1s");
            Check.Equal(6_000_000L, a.DurationUs, "A 出点 +1s");
            Check.Equal(6_000_000L, b.StartUs, "B 起点 +1s");
            Check.Equal(1_000_000L, b.SourceInUs, "B 源入点 +1s");
            Check.Equal(4_000_000L, b.DurationUs, "B 时长 −1s");
            Check.Equal(10_000_000L, s.Document.SequenceEndUs, "总时长不变");
            Check.True(s.RollAt(v1.Id, 6_000_000, -1_000_000), "交界 −1s 回原位");
            Check.Equal(5_000_000L, a.DurationUs, "A 回来");
            Check.Equal(5_000_000L, b.StartUs, "B 回来");
            Check.Equal(0L, b.SourceInUs, "B 源入点回来");
            Check.False(s.RollAt(v1.Id, 5_000_000, -1_000_000), "B 源入点已在 0：不能再左滚");
            Check.False(s.RollAt(v1.Id, 2_000_000, 1_000_000), "不是交界点返回 false");
            s.Undo();
            Check.Equal(6_000_000L, ByName(s, "A").DurationUs, "RollAt 可撤销");
        });

        TestRunner.Add("pr: A3 RollAt 夹取：A 素材尾封顶、B 至少 1 帧", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 58_000_000); a.Name = "A";
            var b = MakeClip(asset, 58_000_000, 2_000_000); b.Name = "B";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b);
            var frame = s.Document.FrameRate.FrameDurationUs;
            Check.True(s.RollAt(v1.Id, 58_000_000, 100_000_000), "超大右滚被夹取");
            Check.Equal(60_000_000L - frame, a.DurationUs, "A 受 B 至少留 1 帧限制 → 60s−frame");
            Check.Equal(60_000_000L - frame, b.StartUs, "B 起点 = 60s−frame");
            Check.Equal(frame, b.DurationUs, "B 只剩 1 帧");
        });

        // ---------------- A4 Slip / Slide ----------------
        TestRunner.Add("pr: A4 Slip 只改源入点，位置时长不变并夹取", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 10_000_000, 5_000_000, 2_000_000); a.Name = "A";
            s.AddClip(v1.Id, a);
            Check.True(s.Slip(a.Id, 3_000_000), "Slip +3s");
            Check.Equal(5_000_000L, a.SourceInUs, "源入点 +3s");
            Check.Equal(10_000_000L, a.StartUs, "位置不变");
            Check.Equal(5_000_000L, a.DurationUs, "时长不变");
            Check.True(s.Slip(a.Id, 100_000_000), "超大正向夹取");
            Check.Equal(55_000_000L, a.SourceInUs, "上限 = 素材 60s − 时长 5s");
            Check.True(s.Slip(a.Id, -100_000_000), "超大负向夹取");
            Check.Equal(0L, a.SourceInUs, "下限 0");
            Check.False(s.Slip(a.Id, -1), "已在 0 时再负向无效");
            s.Undo();
            Check.Equal(55_000_000L, ByName(s, "A").SourceInUs, "Slip 可撤销");
        });

        TestRunner.Add("pr: A4 Slide 需左右紧邻，移动中间剪辑并带动两侧", () =>
        {
            var (s, asset, v1, _, _, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000); a.Name = "A";
            var b = MakeClip(asset, 5_000_000, 5_000_000, 2_000_000); b.Name = "B";
            var c = MakeClip(asset, 10_000_000, 5_000_000, 3_000_000); c.Name = "C";
            s.AddClip(v1.Id, a); s.AddClip(v1.Id, b); s.AddClip(v1.Id, c);
            Check.True(s.Slide(b.Id, 1_000_000), "Slide B +1s");
            Check.Equal(6_000_000L, b.StartUs, "B 起点 +1s");
            Check.Equal(2_000_000L, b.SourceInUs, "B 素材入点不变");
            Check.Equal(6_000_000L, a.DurationUs, "A 出点 +1s（左邻让出）");
            Check.Equal(11_000_000L, c.StartUs, "C 起点 +1s（右邻跟着）");
            Check.Equal(4_000_000L, c.SourceInUs, "C 源入点 +1s");
            Check.Equal(4_000_000L, c.DurationUs, "C 时长 −1s");
            Check.Equal(15_000_000L, s.Document.SequenceEndUs, "右邻尾部不动，序列总长不变");
            s.Undo();
            Check.Equal(5_000_000L, ByName(s, "B").StartUs, "Slide 可撤销");
            Check.Equal(10_000_000L, ByName(s, "C").StartUs, "C 也恢复");

            var d = MakeClip(asset, 20_000_000, 2_000_000); d.Name = "D";
            s.AddClip(v1.Id, d);
            Check.False(s.Slide(d.Id, 1_000_000), "没有紧邻剪辑时 Slide 不可用");
        });

        // ---------------- A10 Speed ----------------
        TestRunner.Add("pr: A10 Speed 默认 1、归一化夹取、SourceSpan 通用式与复制", () =>
        {
            var doc = ProjectDocument.CreateNew("Speed");
            var asset = new Asset { Path = @"C:\m\a.mp4", Name = "a.mp4", DurationUs = 60_000_000 };
            doc.Assets.Add(asset);
            var clip = new Clip { AssetId = asset.Id, Kind = ClipKind.Video, StartUs = 0, DurationUs = 2_000_000, Speed = 2 };
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(clip);
            Check.Equal(2.0, clip.Speed, "Speed=2 保留");
            Check.Equal(4_000_000L, clip.SourceSpanUs, "素材跨度 = 时长 × Speed");
            doc.Normalize();
            Check.Equal(2.0, clip.Speed, "合法 Speed 归一化后不变");
            clip.Speed = 0;
            doc.Normalize();
            Check.Equal(1.0, clip.Speed, "0 → 1");
            clip.Speed = 100;
            doc.Normalize();
            Check.Equal(20.0, clip.Speed, "上限 20");
            clip.Speed = 0.05;
            doc.Normalize();
            Check.Equal(0.1, clip.Speed, "下限 0.1");
            clip.Speed = double.NaN;
            doc.Normalize();
            Check.Equal(1.0, clip.Speed, "NaN → 1");

            var session = new EditSession(doc);
            var original = new Clip { AssetId = asset.Id, Kind = ClipKind.Video, StartUs = 10_000_000, DurationUs = 2_000_000, Speed = 2 };
            session.AddClip("V1", original);
            session.SelectOnly(new ClipRef(original.Id, "V1"));
            session.DuplicateSelection();
            var copy = doc.Tracks.First(t => t.Id == "V1").Clips.Last();
            Check.Equal(2.0, copy.Speed, "Clone/复制保留 Speed");
            Check.Equal(4_000_000L, copy.SourceSpanUs, "副本 SourceSpan 同步");

            // A10：Speed≠1 尚未渲染变速 —— 导出计划给出警告（按 1× 导出），Speed=1 无该警告。
            var doc2 = ProjectDocument.CreateNew("Speed export");
            var a2 = new Asset { Path = @"C:\m\a.mp4", Name = "a.mp4", Kind = AssetKind.Video, DurationUs = 60_000_000, HasVideo = true };
            doc2.Assets.Add(a2);
            var c2 = new Clip { AssetId = a2.Id, Kind = ClipKind.Video, StartUs = 0, DurationUs = 2_000_000, Speed = 2 };
            doc2.Tracks.First(t => t.Id == "V1").Clips.Add(c2);
            var es = ExportSettings.Create(ExportPresets.Get("mp4-h264-1080p"), doc2, "out.mp4", false);
            es.Normalize();
            var plan2 = ExportPlanner.Build(doc2, es);
            Check.True(plan2.Warnings.Any(w => w == "speed-not-rendered:" + c2.Id), "Speed=2 导出计划带 speed-not-rendered 警告");
            c2.Speed = 1.0;
            var plan3 = ExportPlanner.Build(doc2, es);
            Check.False(plan3.Warnings.Any(w => w.StartsWith("speed-not-rendered")), "Speed=1 无该警告");
        });

        // ---------------- 轨道显示顺序（PR 叠放序） ----------------
        TestRunner.Add("model: Normalize 按 PR 叠放序排列轨道（V 降序在前、A 升序在后）", () =>
        {
            var doc = ProjectDocument.CreateNew("Order");
            Check.Equal("V2,V1,A1,A2", string.Join(",", doc.Tracks.Select(t => t.Id)), "新工程默认 V2 在 V1 上");
            // 模拟手写/旧工程：轨道按 V1,V2,A1,A2 升序写回，Normalize 应纠正为 PR 顺序
            doc.Tracks.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            Check.Equal("A1,A2,V1,V2", string.Join(",", doc.Tracks.Select(t => t.Id)), "乱序准备");
            doc.Normalize();
            Check.Equal("V2,V1,A1,A2", string.Join(",", doc.Tracks.Select(t => t.Id)), "Normalize 后 V2 在 V1 上、A1 在 A2 上");
            doc.Tracks.Reverse();
            doc.Normalize();
            Check.Equal("V2,V1,A1,A2", string.Join(",", doc.Tracks.Select(t => t.Id)), "反向乱序同样归一");
            // 加轨仍插在视频组最上：V3,V2,V1,...
            var s = new EditSession(doc);
            s.CreateTrack(TrackKind.Video);
            Check.Equal("V3,V2,V1,A1,A2", string.Join(",", doc.Tracks.Select(t => t.Id)), "V+ 新轨在视频组最上");
            doc.Normalize();
            Check.Equal("V3,V2,V1,A1,A2", string.Join(",", doc.Tracks.Select(t => t.Id)), "归一化后顺序稳定");
        });
    }
}
