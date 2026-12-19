using LiteCut.Core.Editing;
using LiteCut.Core.Model;
using LiteCut.Core.Serialization;

namespace LiteCut.Tests;

public static class EditingTests
{
    private static (EditSession Session, Asset Asset, Track V1, Track V2) Setup()
    {
        var doc = ProjectDocument.CreateNew("编辑");
        var asset = new Asset { Path = @"C:\media\a.mp4", Name = "a.mp4", Kind = AssetKind.Video, DurationUs = 60_000_000, HasVideo = true, HasAudio = true };
        doc.Assets.Add(asset);
        var session = new EditSession(doc);
        return (session, asset, doc.Tracks.First(t => t.Id == "V1"), doc.Tracks.First(t => t.Id == "V2"));
    }

    private static Clip MakeClip(Asset asset, long startUs, long durationUs, long sourceIn = 0) => new()
    {
        AssetId = asset.Id,
        Kind = ClipKind.Video,
        Name = asset.Name,
        StartUs = startUs,
        DurationUs = durationUs,
        SourceInUs = sourceIn
    };

    public static void Register()
    {
        TestRunner.Add("edit: 添加剪辑并按时间排序", () =>
        {
            var (s, asset, v1, _) = Setup();
            s.AddClip(v1.Id, MakeClip(asset, 5_000_000, 2_000_000));
            s.AddClip(v1.Id, MakeClip(asset, 1_000_000, 2_000_000));
            Check.Equal(2, v1.Clips.Count, "两条剪辑");
            Check.Equal(1_000_000L, v1.Clips[0].StartUs, "按起点排序");
            Check.True(s.IsDirty, "标记脏");
            Check.True(s.CanUndo, "可撤销");
        });

        TestRunner.Add("edit: 重叠时后放的覆盖先放的", () =>
        {
            var (s, asset, v1, _) = Setup();
            s.AddClip(v1.Id, MakeClip(asset, 0, 3_000_000));
            var inner = MakeClip(asset, 1_000_000, 1_000_000);
            s.AddClip(v1.Id, inner);
            Check.Equal(2, v1.Clips.Count, "内部覆盖仅裁掉重叠段");
            var first = v1.Clips.First(c => c.Id != inner.Id);
            Check.Equal(0L, first.StartUs, "原剪辑起点不变");
            Check.Equal(1_000_000L, first.DurationUs, "原剪辑被截到覆盖点");
        });

        TestRunner.Add("edit: 视频与音频轨道不可互换", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 1_000_000);
            s.AddClip(v1.Id, clip);
            var a1 = s.Document.Tracks.First(t => t.Id == "A1");
            Check.Throws<InvalidOperationException>(() => s.MoveClip(clip.Id, a1.Id, 0), "应拒绝跨类型移动");
        });

        TestRunner.Add("edit: 换轨移动保留素材入点", () =>
        {
            var (s, asset, v1, v2) = Setup();
            var clip = MakeClip(asset, 1_000_000, 2_000_000, 500_000);
            s.AddClip(v1.Id, clip);
            s.MoveClip(clip.Id, v2.Id, 7_000_000);
            Check.Equal(1, v2.Clips.Count, "已到 V2");
            Check.Equal(0, v1.Clips.Count, "V1 不再有它");
            Check.Equal(500_000L, v2.Clips[0].SourceInUs, "素材入点不变");
        });

        TestRunner.Add("edit: 裁剪入点同步素材偏移", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 2_000_000, 4_000_000, 1_000_000);
            s.AddClip(v1.Id, clip);
            s.TrimStart(clip.Id, 3_000_000);
            var edited = v1.Clips[0];
            Check.Equal(3_000_000L, edited.StartUs, "起点右移");
            Check.Equal(3_000_000L, edited.DurationUs, "时长缩短");
            Check.Equal(2_000_000L, edited.SourceInUs, "素材入点右移");
        });

        TestRunner.Add("edit: 裁剪不越过素材头", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 2_000_000, 4_000_000, 1_000_000);
            s.AddClip(v1.Id, clip);
            s.TrimStart(clip.Id, 0);
            var edited = s.Document.Tracks.First(t => t.Id == "V1").Clips[0];
            Check.Equal(1_000_000L, edited.StartUs, "最多退到素材头，起点=2s-1s");
            Check.Equal(0L, edited.SourceInUs, "素材入点归零");
        });

        TestRunner.Add("edit: 出点不越过素材尾", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 10_000_000, 55_000_000);
            s.AddClip(v1.Id, clip);
            s.TrimEnd(clip.Id, 60_000_000);
            var edited = s.Document.Tracks.First(t => t.Id == "V1").Clips[0];
            Check.Equal(5_000_000L, edited.DurationUs, "素材总长 60s，入点 55s，只剩 5s");
        });

        TestRunner.Add("edit: 多选拖动一次撤销", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 1_000_000);
            var b = MakeClip(asset, 2_000_000, 1_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.SetSelection(new[] { new ClipRef(a.Id, v1.Id), new ClipRef(b.Id, v1.Id) });
            var moved = s.MoveClips(new[]
            {
                new EditSession.ClipMove(a.Id, v1.Id, 5_000_000),
                new EditSession.ClipMove(b.Id, v1.Id, 7_000_000)
            });
            Check.Equal(2, moved, "两段都移动");
            Check.True(s.Undo(), "一次撤销");
            var track = s.Document.Tracks.First(t => t.Id == "V1");
            Check.True(track.Clips.Any(c => c.StartUs == 0), "a 回到 0");
            Check.True(track.Clips.Any(c => c.StartUs == 2_000_000), "b 回到 2s");
        });
        TestRunner.Add("edit: 播放头分割选中剪辑", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 10_000_000);
            s.AddClip(v1.Id, clip);
            s.SelectOnly(new ClipRef(clip.Id, v1.Id));
            var count = s.SplitSelection(4_000_000);
            Check.Equal(1, count, "产生一段新剪辑");
            Check.Equal(2, v1.Clips.Count, "轨道两段");
            var right = v1.Clips.First(c => c.StartUs == 4_000_000);
            Check.Equal(6_000_000L, right.DurationUs, "右段时长");
            Check.Equal(4_000_000L, right.SourceInUs, "右段素材入点");
            Check.Equal(4_000_000L, v1.Clips.First(c => c.StartUs == 0).DurationUs, "左段时长");
        });

        TestRunner.Add("edit: 播放头在剪辑外不分割", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v1.Id, clip);
            Check.Equal(0, s.SplitSelection(5_000_000), "剪辑外返回 0");
            Check.Equal(1, v1.Clips.Count, "轨道不变");
        });

        TestRunner.Add("edit: 删除选中", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 1_000_000);
            s.AddClip(v1.Id, a);
            s.SelectOnly(new ClipRef(a.Id, v1.Id));
            Check.Equal(1, s.DeleteSelection(), "删除一条");
            Check.Equal(0, v1.Clips.Count, "轨道为空");
            Check.False(s.HasSelection, "选区清空");
        });

        TestRunner.Add("edit: 撤销与重做成对", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v1.Id, clip);
            s.MoveClip(clip.Id, v1.Id, 5_000_000);
            Check.Equal(5_000_000L, v1.Clips[0].StartUs, "移动后");
            Check.True(s.Undo(), "撤销移动");
            var afterUndo1 = s.Document.Tracks.First(t => t.Id == "V1");
            Check.Equal(0L, afterUndo1.Clips[0].StartUs, "回到移动前");
            Check.True(s.Undo(), "撤销添加");
            Check.Equal(0, s.Document.Tracks.First(t => t.Id == "V1").Clips.Count, "回到空轨道");
            Check.True(s.Redo(), "重做添加");
            Check.Equal(1, s.Document.Tracks.First(t => t.Id == "V1").Clips.Count, "剪辑回来");
            Check.True(s.Redo(), "重做移动");
            Check.Equal(5_000_000L, s.Document.Tracks.First(t => t.Id == "V1").Clips[0].StartUs, "回到移动后");
        });

        TestRunner.Add("edit: 撤销栈上限 200", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v1.Id, clip);
            for (var i = 0; i < 205; i++) s.MoveClip(clip.Id, v1.Id, i * 10_000L);
            var undone = 0;
            while (s.Undo()) undone++;
            Check.Equal(200, undone, "最多回退 200 步");
        });

        TestRunner.Add("edit: 脏标记与保存", () =>
        {
            var (s, asset, v1, _) = Setup();
            Check.False(s.IsDirty, "新会话不脏");
            s.AddClip(v1.Id, MakeClip(asset, 0, 1_000_000));
            Check.True(s.IsDirty, "编辑后脏");
            s.MarkSaved(@"C:\p.lcproj");
            Check.False(s.IsDirty, "保存后不脏");
            Check.Equal(@"C:\p.lcproj", s.FilePath, "记录路径");
        });

        TestRunner.Add("edit: 音频分离生成独立音频剪辑并可撤销", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 2_000_000, 3_000_000, sourceIn: 1_000_000);
            s.AddClip(v1.Id, clip);
            var audio = s.DetachAudio(clip.Id);
            Check.True(audio is not null, "返回新剪辑");
            var a1 = s.Document.Tracks.First(t => t.Id == "A1");
            Check.Equal(1, a1.Clips.Count, "落在 A1");
            Check.Equal(ClipKind.Audio, a1.Clips[0].Kind, "音频剪辑类型");
            Check.Equal(2_000_000L, a1.Clips[0].StartUs, "起点对齐视频");
            Check.Equal(3_000_000L, a1.Clips[0].DurationUs, "时长对齐视频");
            Check.Equal(1_000_000L, a1.Clips[0].SourceInUs, "源入点保留");
            Check.Equal(clip.Id, a1.Clips[0].DetachedFrom, "记录来源剪辑");
            Check.True(s.Document.Tracks.First(t => t.Id == "V1").Clips[0].AudioDetached, "视频声音已分离");
            Check.True(s.DetachAudio(clip.Id) is null, "不能重复分离");
            Check.True(s.Undo(), "撤销分离");
            Check.False(s.Document.Tracks.First(t => t.Id == "V1").Clips[0].AudioDetached, "撤销恢复视频声音");
            Check.Equal(0, s.Document.Tracks.First(t => t.Id == "A1").Clips.Count, "撤销移除音频剪辑");
        });

        TestRunner.Add("edit: 音量夹在 ±100、按 0.5 dB 步进，拖动只记一次撤销", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v1.Id, clip);
            s.SetVolume(clip.Id, -120);
            Check.Equal(-100.0, clip.VolumeDb, "下限夹到 -100");
            s.SetVolume(clip.Id, 120);
            Check.Equal(100.0, clip.VolumeDb, "上限夹到 +100");
            s.SetVolume(clip.Id, 3.3);
            Check.Equal(3.5, clip.VolumeDb, "按 0.5 dB 取整");
            s.SetVolume(clip.Id, -12.2);
            Check.Equal(-12.0, clip.VolumeDb, "负值按 0.5 dB 取整");
            s.SetVolume(clip.Id, 100);

            var before = s.CaptureState();
            for (var db = 10.0; db >= -12; db -= 0.5) s.SetVolumeLive(clip.Id, db);
            Check.Equal(-12.0, clip.VolumeDb, "实时拖动到 -12");
            s.RecordUndoSnapshot(before);
            Check.True(s.Undo(), "撤销一次");
            Check.Equal(100.0, s.Document.Tracks.First(t => t.Id == "V1").Clips[0].VolumeDb, "一次撤销回到拖动前");
            Check.Equal(1.5, ClipVolume.Step(1.0, 1), "左右键/滚轮一步 +0.5 dB");
            Check.Equal(0.5, ClipVolume.Step(1.0, -1), "一步 -0.5 dB");
            Check.Equal(100.0, ClipVolume.Step(100.0, 1), "步进后仍夹在 +100");
            Check.Equal(-100.0, ClipVolume.Step(-100.0, -1), "步进后仍夹在 -100");
        });
        TestRunner.Add("model: 归一化音量保留 ±100 与 0.5 dB 步进", () =>
        {
            var doc = ProjectDocument.CreateNew();
            var clip = new Clip { Id = "c1", AssetId = "a1", StartUs = 0, DurationUs = 1_000_000, VolumeDb = -100.3 };
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(clip);
            var clip2 = new Clip { Id = "c2", AssetId = "a1", StartUs = 2_000_000, DurationUs = 1_000_000, VolumeDb = 12.5 };
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(clip2);
            doc.Normalize();
            Check.Equal(-100.0, clip.VolumeDb, "越界夹回 -100");
            Check.Equal(12.5, clip2.VolumeDb, "0.5 dB 小数保留");
        });
        TestRunner.Add("剪贴板：复制粘贴生成新 id 并保持相对位置", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 1_000_000, 1_000_000);
            var b = MakeClip(asset, 3_000_000, 1_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.SetSelection(new[] { new ClipRef(a.Id, v1.Id), new ClipRef(b.Id, v1.Id) });
            Check.Equal(2, s.CopySelection(), "复制两条");
            Check.Equal(2, s.PasteAt(10_000_000), "粘贴两条");
            Check.Equal(4, v1.Clips.Count, "共四条");
            var pasted = s.SelectedClips().Select(p => p.Clip).ToList();
            Check.Equal(2, pasted.Count, "粘贴后被选中");
            Check.Equal(10_000_000L, pasted.Min(c => c.StartUs), "相对起点对齐播放头");
            Check.True(pasted.All(c => c.Id != a.Id && c.Id != b.Id), "粘贴的是新 id");
            Check.Equal(2_000_000L, pasted.Max(c => c.StartUs) - pasted.Min(c => c.StartUs), "两条相对间距保持");
        });

        TestRunner.Add("剪贴板：剪切删掉但可撤销，粘贴回播放头", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 1_000_000);
            s.AddClip(v1.Id, a);
            s.SetSelection(new[] { new ClipRef(a.Id, v1.Id) });
            Check.Equal(1, s.CutSelection(), "剪切一条");
            Check.Equal(0, v1.Clips.Count, "剪切后轨道为空");
            Check.True(s.HasClipboard, "剪贴板有内容");
            Check.True(s.Undo(), "可撤销");
            // 撤销会整体换掉文档快照，必须重新取轨道对象（旧引用已失效）。
            var restored = s.Document.Tracks.First(t => t.Id == "V1");
            Check.Equal(1, restored.Clips.Count, "撤销恢复一条");
            Check.Equal(a.Id, restored.Clips[0].Id, "同一剪辑复原");
            Check.Equal(1, s.PasteAt(5_000_000), "粘贴一条");
            var pastedTrack = s.Document.Tracks.First(t => t.Id == "V1");
            Check.Equal(2, pastedTrack.Clips.Count, "粘贴后两条");
            Check.Equal(5_000_000L, pastedTrack.Clips.Max(c => c.StartUs), "粘贴落在播放头");
        });

        TestRunner.Add("edit: 入点/出点按帧吸附、越界自动清对侧、可撤销", () =>
        {
            var (s, asset, v1, _) = Setup();
            s.AddClip(v1.Id, MakeClip(asset, 0, 2_000_000));
            s.SetInPoint(1_016_000);   // 30fps 一帧 33333us → 吸附到 999_990
            Check.Equal(999_990L, s.Document.Sequence.InPointUs, "入点按帧吸附");
            s.SetOutPoint(1_500_000);
            Check.Equal(1_499_985L, s.Document.Sequence.OutPointUs, "出点设置");
            s.SetInPoint(2_000_000);   // 入点 >= 出点 → 出点被清
            Check.Equal(1_999_980L, s.Document.Sequence.InPointUs, "入点更新");
            Check.True(s.Document.Sequence.OutPointUs is null, "越界时清掉出点");
            s.ClearInOut(clearIn: true, clearOut: false);
            Check.True(s.Document.Sequence.InPointUs is null, "只清入点");
            Check.True(s.Undo(), "可撤销");
            Check.Equal(1_999_980L, s.Document.Sequence.InPointUs, "撤销恢复入点");
            s.ClearInOut();
            Check.True(s.Document.Sequence.InPointUs is null && s.Document.Sequence.OutPointUs is null, "全部清除");
        });

        TestRunner.Add("edit: 入出点写入工程并可读回", () =>
        {
            var (s, asset, v1, _) = Setup();
            s.AddClip(v1.Id, MakeClip(asset, 0, 2_000_000));
            s.SetInPoint(0);
            s.SetOutPoint(1_000_000);
            var path = Path.Combine(TestPaths.TempRoot, "inout", "inout.lcproj");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ProjectStore.Save(s.Document, path);
            var loaded = ProjectStore.Load(path).Document;
            Check.Equal(0L, loaded!.Sequence.InPointUs, "入点读回");
            Check.Equal(999_990L, loaded.Sequence.OutPointUs, "出点读回");
        });

        TestRunner.Add("edit: 拖动中 60 次编辑只留一个撤销步", () =>
        {
            var (s, asset, v1, _) = Setup();
            var clip = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v1.Id, clip);
            for (var i = 0; i < 60; i++)
            {
                using var edit = s.BeginEdit("拖动", coalesceWithPrevious: i > 0);
                s.MoveClip(clip.Id, v1.Id, 1_000_000 + i * 10_000L);
                edit.Commit();
            }

            Check.Equal(1_590_000L, s.Document.Tracks.First(t => t.Id == "V1").Clips[0].StartUs, "最终位置");
            Check.True(s.Undo(), "一次撤销");
            var afterUndo = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(1, afterUndo.Count, "剪辑仍在");
            Check.Equal(0L, afterUndo[0].StartUs, "回到拖动前");
            Check.True(s.Undo(), "再撤销一次回添加前");
            Check.Equal(0, s.Document.Tracks.First(t => t.Id == "V1").Clips.Count, "撤销到空轨道");
        });

        TestRunner.Add("edit: 可嵌套事务只产生一个撤销步", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 2_000_000);
            var b = MakeClip(asset, 3_000_000, 2_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            using (var outer = s.BeginEdit("组合", coalesceWithPrevious: false))
            {
                using (var inner = s.BeginEdit("内层"))
                {
                    s.MoveClip(a.Id, v1.Id, 4_000_000);
                    inner.Commit();
                }

                s.MoveClip(b.Id, v1.Id, 6_000_000);
                outer.Commit();
            }

            var moved = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(4_000_000L, moved.First(c => c.Id == a.Id).StartUs, "a 已移动");
            Check.Equal(6_000_000L, moved.First(c => c.Id == b.Id).StartUs, "b 已移动");
            Check.True(s.Undo(), "一次撤销");
            var restored = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(0L, restored.First(c => c.Id == a.Id).StartUs, "a 回退");
            Check.Equal(3_000_000L, restored.First(c => c.Id == b.Id).StartUs, "b 回退");
        });

        TestRunner.Add("edit: 插入放置把下游后移并切开跨越剪辑", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 10_000_000);
            s.AddClip(v1.Id, a);
            var b = MakeClip(asset, 0, 4_000_000, sourceIn: 1_000_000);
            Check.Equal(1, s.InsertAt(v1.Id, b, 3_000_000), "插入一段");
            Check.Equal(3, v1.Clips.Count, "两段变成三段");
            var left = v1.Clips.First(c => c.Id == a.Id);
            Check.Equal(0L, left.StartUs, "A 左段仍在 0");
            Check.Equal(3_000_000L, left.DurationUs, "A 左段 3s");
            var inserted = v1.Clips.First(c => c.Id == b.Id);
            Check.Equal(3_000_000L, inserted.StartUs, "B 在 3s");
            var right = v1.Clips.First(c => c.Id != a.Id && c.Id != b.Id);
            Check.Equal(7_000_000L, right.StartUs, "右段移到 7s");
            Check.Equal(7_000_000L, right.DurationUs, "右段 7s");
            Check.Equal(3_000_000L, right.SourceInUs, "右段素材入点 = 原入点 + 3s");
            Check.Equal(14_000_000L, s.Document.SequenceEndUs, "序列长 14s");
            Check.True(s.Undo(), "一次撤销");
            var restored = s.Document.Tracks.First(t => t.Id == "V1");
            Check.Equal(1, restored.Clips.Count, "撤销回一段");
            Check.Equal(10_000_000L, restored.Clips[0].DurationUs, "原时长恢复");
        });

        TestRunner.Add("edit: 插入点在剪辑末尾时不切开", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000);
            s.AddClip(v1.Id, a);
            var b = MakeClip(asset, 0, 2_000_000);
            s.InsertAt(v1.Id, b, 5_000_000);
            var clips = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(2, clips.Count, "两条");
            Check.True(clips.Any(c => c.Id == a.Id && c.DurationUs == 5_000_000), "A 不变");
            Check.Equal(5_000_000L, clips.First(c => c.Id == b.Id).StartUs, "B 在 5s");
        });

        TestRunner.Add("edit: 视频剪辑不能插入音频轨", () =>
        {
            var (s, asset, _, _) = Setup();
            var a1 = s.Document.Tracks.First(t => t.Id == "A1");
            Check.Throws<InvalidOperationException>(
                () => s.InsertAt(a1.Id, MakeClip(asset, 0, 1_000_000), 0), "应拒绝");
        });

        TestRunner.Add("剪贴板：插入粘贴后移下游", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 1_000_000);
            var c = MakeClip(asset, 5_000_000, 1_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, c);
            s.SelectOnly(new ClipRef(a.Id, v1.Id));
            s.CopySelection();
            s.MoveClip(a.Id, v1.Id, 10_000_000);
            var count = s.PasteAt(5_000_000, insert: true);
            Check.Equal(1, count, "插入粘贴一条");
            var clips = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(3, clips.Count, "共三条");
            Check.True(clips.Any(x => x.Id != c.Id && x.Id != a.Id && x.StartUs == 5_000_000), "粘贴段在 5s");
            Check.Equal(6_000_000L, clips.First(x => x.Id == c.Id).StartUs, "原 5s 剪辑后移到 6s");
        });

        TestRunner.Add("edit: 波纹删除让同轨下游左移填满空隙", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000);
            var b = MakeClip(asset, 5_000_000, 3_000_000);
            var c = MakeClip(asset, 9_000_000, 3_000_000, sourceIn: 2_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.AddClip(v1.Id, c);
            s.ClearSelection();
            Check.Equal(0, s.RippleDeleteSelection(), "无选中返回 0");
            s.SelectOnly(new ClipRef(b.Id, v1.Id));
            Check.Equal(1, s.RippleDeleteSelection(), "删掉 B");
            var clips = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(2, clips.Count, "剩两条");
            var cc = clips.First(x => x.Id == c.Id);
            Check.Equal(6_000_000L, cc.StartUs, "C 从 9s 左移到 6s");
            Check.Equal(3_000_000L, cc.DurationUs, "C 时长不变");
            Check.Equal(2_000_000L, cc.SourceInUs, "C 素材入点不变");
            Check.Equal(5_000_000L, clips.First(x => x.Id == a.Id).End, "A 不动");
            Check.True(s.Undo(), "一次撤销");
            var restored = s.Document.Tracks.First(t => t.Id == "V1");
            Check.Equal(3, restored.Clips.Count, "撤销恢复三条");
        });

        TestRunner.Add("edit: 多选波纹删除从右往左处理", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 0, 5_000_000);
            var b = MakeClip(asset, 5_000_000, 3_000_000);
            var c = MakeClip(asset, 9_000_000, 3_000_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.AddClip(v1.Id, c);
            s.SetSelection(new[] { new ClipRef(a.Id, v1.Id), new ClipRef(b.Id, v1.Id) });
            Check.Equal(2, s.RippleDeleteSelection(), "删掉两条");
            var clips = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            Check.Equal(1, clips.Count, "剩 C");
            Check.Equal(1_000_000L, clips[0].StartUs, "C 左移 5+3=8s 到 1s");
            Check.Equal(3_000_000L, clips[0].DurationUs, "C 时长不变");
        });

        TestRunner.Add("edit: 波纹删除不动其他轨", () =>
        {
            var (s, asset, v1, v2) = Setup();
            var x = MakeClip(asset, 0, 2_000_000);
            var y = MakeClip(asset, 2_000_000, 2_000_000);
            var z = MakeClip(asset, 3_000_000, 1_000_000);
            s.AddClip(v1.Id, x);
            s.AddClip(v1.Id, y);
            s.AddClip(v2.Id, z);
            s.SelectOnly(new ClipRef(x.Id, v1.Id));
            s.RippleDeleteSelection();
            var top = s.Document.Tracks.First(t => t.Id == "V1").Clips;
            var other = s.Document.Tracks.First(t => t.Id == "V2").Clips;
            Check.Equal(0L, top.First(c => c.Id == y.Id).StartUs, "V1 下游左移");
            Check.Equal(3_000_000L, other.First(c => c.Id == z.Id).StartUs, "V2 不受影响");
        });

        TestRunner.Add("edit: 新增文字剪辑放到最上层视频轨", () =>
        {
            var doc = ProjectDocument.CreateNew("文字");
            var s = new EditSession(doc);
            var clip = s.AddText(2_000_000, "LiteCut 字幕");
            Check.Equal(ClipKind.Text, clip.Kind, "类型应为文字");
            Check.Equal("LiteCut 字幕", clip.Text!.Content, "默认内容");
            Check.Equal(2_000_000L, clip.StartUs, "起点");
            Check.Equal(5_000_000L, clip.DurationUs, "默认 5 秒");
            Check.Equal("LiteCut 字幕", clip.Name, "名称取第一行");
            var top = doc.Tracks.Where(t => t.Kind == TrackKind.Video).OrderByDescending(t => t.Index).First();
            Check.True(top.Clips.Any(c => c.Id == clip.Id), "应落在最上层视频轨");
            Check.True(clip.Transform is not null && clip.Transform.X == doc.Sequence.Width / 2.0, "默认居中");
        });

        TestRunner.Add("edit: 文字/变换修改可撤销并受范围约束", () =>
        {
            var doc = ProjectDocument.CreateNew("文字");
            var s = new EditSession(doc);
            var clip = s.AddText(0);
            Clip Cur() => s.Document.Tracks.SelectMany(t => t.Clips).First(c => c.Id == clip.Id);
            var t = clip.Transform!.Clone();
            t.X = 123;
            t.ScaleX = 250;
            t.Rotation = 30;
            s.SetTransform(clip.Id, t);
            Check.Equal(123.0, Cur().Transform!.X, "移动生效");
            s.Undo();
            Check.Equal(960.0, Cur().Transform!.X, "撤销回默认 X");
            s.Redo();
            Check.Equal(123.0, Cur().Transform!.X, "重做生效");
            var tx = Cur().Text!.Clone();
            tx.FontSize = 9999;
            tx.Color = "not-a-color";
            tx.Alignment = "bogus";
            s.SetText(clip.Id, tx);
            Check.Equal(600.0, Cur().Text!.FontSize, "字号上限 600");
            Check.Equal("#FFFFFFFF", Cur().Text!.Color, "非法颜色回退白");
            Check.Equal("center", Cur().Text!.Alignment, "非法对齐回 center");
            tx = Cur().Text!.Clone();
            tx.StrokeWidth = -3;
            tx.LineSpacing = 0.1;
            s.SetText(clip.Id, tx);
            Check.Equal(0.0, Cur().Text!.StrokeWidth, "描边下限 0");
            Check.Equal(0.5, Cur().Text!.LineSpacing, "行距下限 0.5");
        });

        TestRunner.Add("edit: 复制选中剪辑落在原剪辑之后", () =>
        {
            var (s, asset, v1, _) = Setup();
            var a = MakeClip(asset, 1_000_000, 2_000_000);
            s.AddClip(v1.Id, a);
            s.SelectOnly(new ClipRef(a.Id, v1.Id));
            Check.Equal(1, s.DuplicateSelection(), "复制 1 条");
            var clips = s.Document.Tracks.First(t => t.Id == "V1").Clips.OrderBy(c => c.StartUs).ToList();
            Check.Equal(2, clips.Count, "两条剪辑");
            Check.Equal(3_000_000L, clips[1].StartUs, "副本紧接原剪辑");
            Check.Equal(2_000_000L, clips[1].DurationUs, "时长一致");
            Check.NotEqual(a.Id, clips[1].Id, "新 id");
            s.Undo();
            Check.Equal(1, s.Document.Tracks.First(t => t.Id == "V1").Clips.Count, "撤销后只剩一条");
        });

        TestRunner.Add("edit: 视频轨与音频轨各自计数，各可到 8 条", () =>
        {
            var (s, _, _, _) = Setup();
            for (var i = 0; i < 6; i++) s.CreateTrack(TrackKind.Video);
            Check.Equal(8, s.Document.Tracks.Count(t => t.Kind == TrackKind.Video), "视频轨 8 条");
            Check.Equal(2, s.Document.Tracks.Count(t => t.Kind == TrackKind.Audio), "音频轨不受视频轨上限影响");
            var v = Check.Throws<InvalidOperationException>(() => s.CreateTrack(TrackKind.Video), "第 9 条视频轨被拒");
            Check.True(v.Message.Contains("视频轨"), "上限提示写明视频轨");
            for (var i = 0; i < 6; i++) s.CreateTrack(TrackKind.Audio);
            Check.Equal(8, s.Document.Tracks.Count(t => t.Kind == TrackKind.Audio), "音频轨也能到 8 条");
            Check.Equal(16, s.Document.Tracks.Count, "两类合计 16 条");
            var a = Check.Throws<InvalidOperationException>(() => s.CreateTrack(TrackKind.Audio), "第 9 条音频轨被拒");
            Check.True(a.Message.Contains("音频轨"), "上限提示写明音频轨");
        });

        TestRunner.Add("edit: 删除轨道后同类型编号连续，且可撤销", () =>
        {
            var (s, asset, _, _) = Setup();
            var v3 = s.CreateTrack(TrackKind.Video);          // 新增 V3 在最上
            var v4 = s.CreateTrack(TrackKind.Video);          // V4 在最上
            var c2 = MakeClip(asset, 0, 1_000_000);
            s.AddClip("V2", c2);
            var c3 = MakeClip(asset, 0, 2_000_000);
            s.AddClip(v3.Id, c3);
            var c4 = MakeClip(asset, 0, 3_000_000);
            s.AddClip(v4.Id, c4);
            s.SelectOnly(new ClipRef(c2.Id, "V2"));
            s.DeleteTrack("V3");
            var videos = s.Document.Tracks.Where(t => t.Kind == TrackKind.Video).OrderBy(t => t.Index).ToList();
            Check.Equal(3, videos.Count, "删一条视频轨后剩 3 条");
            Check.Equal("V1", videos[0].Id, "编号从 1 连续");
            Check.Equal("V2", videos[1].Id, "原 V2 仍是 V2");
            Check.Equal("V3", videos[2].Id, "原 V4 变成 V3");
            Check.Equal("V3", videos[2].Name, "名称同步");
            Check.Equal(1, videos[2].Clips.Count, "原 V4 上的剪辑保留");
            Check.Equal(c4.Id, videos[2].Clips[0].Id, "保留的是原 V4 的剪辑");
            Check.Equal(v4.Id, videos[2].Id, "新建 V4 的 Id 随编号变成 V3");
            Check.Equal(1, videos[1].Clips.Count, "V2 上的剪辑仍在");
            Check.Equal("V2", s.Selected[0].TrackId, "选中引用的轨道 Id 保持有效");
            Check.Equal(2, s.Document.Tracks.Count(t => t.Kind == TrackKind.Audio), "音频轨数不变（2）");
            s.Undo();
            Check.Equal("V4", s.Document.Tracks.First(t => t.Index == 4 && t.Kind == TrackKind.Video).Id, "撤销恢复编号");
            Check.Equal(c3.Id, s.Document.Tracks.First(t => t.Id == "V3").Clips[0].Id, "撤销恢复被删轨道的剪辑");
            s.Redo();
            Check.True(s.Document.Tracks.All(t => t.Id != "V4"), "重做再次删除");
        });

        TestRunner.Add("edit: 至少保留一条同类轨道；删除音频轨重编号 A1..An", () =>
        {
            var (s, _, _, _) = Setup();
            s.DeleteTrack("V2");
            var ex = Check.Throws<InvalidOperationException>(() => s.DeleteTrack("V1"), "最后一条视频轨不能删");
            Check.True(ex.Message.Contains("视频轨"), "提示写明视频轨");
            s.CreateTrack(TrackKind.Audio);
            s.CreateTrack(TrackKind.Audio);
            s.DeleteTrack("A1");
            var audios = s.Document.Tracks.Where(t => t.Kind == TrackKind.Audio).OrderBy(t => t.Index).ToList();
            Check.Equal(3, audios.Count, "3 条音频轨");
            Check.Equal("A1,A2,A3", string.Join(",", audios.Select(t => t.Id)), "音频轨重新编号 A1..A3");
            Check.Equal("A1,A2,A3", string.Join(",", audios.Select(t => t.Name)), "名称同步");
            Check.Equal(1, s.Document.Tracks.Count(t => t.Kind == TrackKind.Video), "视频轨仍 1 条");
        });

        TestRunner.Add("edit: 首个画面素材决定序列规格（21:9 / 25fps），之后不改", () =>
        {
            var doc = ProjectDocument.CreateNew();
            var s = new EditSession(doc);
            var wide = new Asset { Kind = AssetKind.Video, Name = "wide.mp4", Width = 2560, Height = 1080, FpsNum = 25000, FpsDen = 1000 };
            doc.Assets.Add(wide);
            Check.True(s.AdaptSequenceToAsset(wide), "首素材适配成功");
            Check.Equal(2560, doc.Sequence.Width, "宽匹配 2560");
            Check.Equal(1080, doc.Sequence.Height, "高匹配 1080");
            Check.Equal(25, doc.Sequence.FpsNum, "fps 约分到 25");
            Check.Equal(1, doc.Sequence.FpsDen, "fps 分母 1");
            var second = new Asset { Kind = AssetKind.Video, Name = "std.mp4", Width = 1920, Height = 1080, FpsNum = 30000, FpsDen = 1000 };
            doc.Assets.Add(second);
            Check.False(s.AdaptSequenceToAsset(second), "已有画面素材后不再适配");
            Check.Equal(2560, doc.Sequence.Width, "序列宽不变");
            Check.Equal(25, doc.Sequence.FpsNum, "序列 fps 不变");
        });

        TestRunner.Add("edit: 音频素材不改序列；有剪辑后序列规格锁定", () =>
        {
            var doc = ProjectDocument.CreateNew();
            var s = new EditSession(doc);
            var audio = new Asset { Kind = AssetKind.Audio, Name = "a.mp3" };
            doc.Assets.Add(audio);
            Check.False(s.AdaptSequenceToAsset(audio), "音频不触发");
            Check.Equal(1920, doc.Sequence.Width, "仍默认 1080p");
            var wide = new Asset { Kind = AssetKind.Video, Name = "wide.mp4", Width = 2560, Height = 1080, FpsNum = 24, FpsDen = 1 };
            doc.Assets.Add(wide);
            var v1 = doc.Tracks.First(t => t.Kind == TrackKind.Video && t.Index == 1);
            s.AddClip(v1.Id, new Clip { AssetId = wide.Id, Kind = ClipKind.Video, StartUs = 0, DurationUs = 2_000_000, SourceInUs = 0 });
            Check.False(s.AdaptSequenceToAsset(wide), "有剪辑后锁定");
            Check.Equal(1920, doc.Sequence.Width, "序列未改");
        });

        TestRunner.Add("edit: 编辑点导航（, 上一个 / . 下一个，跳过 0 与序列末尾）", () =>
        {
            var (s, asset, v1, v2) = Setup();
            var a = MakeClip(asset, 0, 3_000_000);
            var b = MakeClip(asset, 5_000_000, 3_000_000);
            var c = MakeClip(asset, 4_000_000, 1_500_000);
            s.AddClip(v1.Id, a);
            s.AddClip(v1.Id, b);
            s.AddClip(v2.Id, c);
            var points = EditPoints.All(s.Document);
            Check.Equal("0,3000000,4000000,5000000,5500000,8000000", string.Join(",", points), "编辑点升序去重");
            Check.Equal((long?)4_000_000, EditPoints.Previous(s.Document, 4_500_000), "上一编辑点");
            Check.Equal((long?)5_000_000, EditPoints.Next(s.Document, 4_500_000), "下一编辑点");
            Check.Equal((long?)null, EditPoints.Previous(s.Document, 0), "0 之前没有");
            Check.Equal((long?)null, EditPoints.Next(s.Document, 8_000_000), "末尾之后没有");
            Check.Equal((long?)0, EditPoints.Previous(s.Document, 100), "向前可回到 0");
            Check.Equal((long?)8_000_000, EditPoints.Next(s.Document, 7_500_000), "向后可到序列末尾");
        });
    }
}
