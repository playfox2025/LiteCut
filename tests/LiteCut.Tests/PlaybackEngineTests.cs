using LiteCut.Core.Config;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Playback;

namespace LiteCut.Tests;

/// <summary>播放引擎 M1（纯逻辑层）：播放快照、时钟数学、帧队列策略、调度器。</summary>
public static class PlaybackEngineTests
{
    private static Asset VideoAsset(string id, bool hasAudio = false) => new()
    {
        Id = id,
        Path = @"C:\media\" + id + ".mp4",
        Kind = AssetKind.Video,
        Name = id,
        Width = 1280,
        Height = 720,
        FpsNum = 60,
        FpsDen = 1,
        HasVideo = true,
        HasAudio = hasAudio,
        VideoCodec = "h264",
        VideoPixFmt = "yuv420p",
        Status = AssetStatus.Online
    };

    public static void Register()
    {
        TestRunner.Add("playback-snapshot: 轨道层级、边界、静音、离线与来源", () =>
        {
            var doc = ProjectDocument.CreateNew("m1-snapshot");
            var video = VideoAsset("a1", hasAudio: true);
            video.Path = @"C:\media\clip.mp4";
            var img = new Asset
            {
                Id = "a2", Path = @"C:\media\pic.png", Kind = AssetKind.Image, Name = "pic",
                HasVideo = false, Width = 800, Height = 600, Status = AssetStatus.Online
            };
            doc.Assets.Add(video);
            doc.Assets.Add(img);
            var v2 = doc.FindTrack(TrackKind.Video, 2)!;
            var v1 = doc.FindTrack(TrackKind.Video, 1)!;

            var text = new Clip
            {
                Id = "t1", Kind = ClipKind.Text, StartUs = 1_000_000, DurationUs = 2_000_000,
                Text = new TextState { Content = "Hi" }
            };
            v2.Clips.Add(text);
            var c1 = new Clip
            {
                Id = "c1", Kind = ClipKind.Video, AssetId = "a1", Name = "clip",
                StartUs = 1_000_000, DurationUs = 2_000_000, SourceInUs = 500_000, Opacity = 0.8
            };
            v1.Clips.Add(c1);

            var snap = PlaybackSnapshot.Compile(doc);
            Check.Equal(1920, snap.SequenceWidth, "序列宽取自文档");
            Check.Equal(1080, snap.SequenceHeight, "序列高取自文档");
            Check.Equal(30, snap.FpsNum, "序列帧率分子");
            Check.Equal(1, snap.FpsDen, "序列帧率分母");
            Check.Equal(48000, snap.SampleRate, "采样率取自序列");
            Check.Equal(2, snap.Channels, "声道数取自序列");
            Check.Equal(0L, snap.FromUs, "默认从 0 开始");
            Check.True(snap.ToUs is null, "默认到序列末");
            Check.True(Math.Abs(snap.SequenceFrameDurationUs - 1_000_000.0 / 30) < 0.01, "序列一帧时长 = 33.33ms");
            Check.True(snap.AudioPlan is not null, "素材含音频 → 编译出混音计划");

            Check.Equal(2, snap.VideoTracks.Count, "快照只包含视频轨");
            Check.Equal(2, snap.VideoTracks[0].TrackIndex, "最高轨在最前（最上层）");
            Check.Equal(1, snap.VideoTracks[1].TrackIndex, "V1 在后");
            Check.Equal("V2", snap.VideoTracks[0].TrackId, "轨道 Id 保留");
            Check.Equal(2, snap.VideoTracks[0].Clips.Count + snap.VideoTracks[1].Clips.Count, "两个画面剪辑都编译进来");

            var clip = snap.VideoTracks[1].Clips[0];
            Check.Equal("c1", clip.ClipId, "剪辑 Id");
            Check.Equal(500_000L, clip.SourceInUs, "SourceIn");
            Check.Equal(1_000_000L, clip.StartUs, "StartUs");
            Check.Equal(3_000_000L, clip.EndUs, "EndUs = StartUs + DurationUs");
            Check.Equal(2_000_000L, clip.DurationUs, "DurationUs");
            Check.Equal(0.8, clip.Opacity, "Opacity 带入快照");
            Check.Equal(1280, clip.Width, "原画宽");
            Check.Equal(720, clip.Height, "原画高");
            Check.Equal(60, clip.FpsNum, "素材帧率分子");
            Check.Equal(1, clip.FpsDen, "素材帧率分母");
            Check.True(Math.Abs(clip.FrameDurationUs - 1_000_000.0 / 60) < 0.01, "素材一帧时长 = 16.67ms");
            Check.Equal(@"C:\media\clip.mp4", clip.AssetPath, "默认原画路径 = asset.Path");
            Check.False(clip.IsProxy, "默认原画非代理");
            Check.True(clip.IsOnline, "在线素材");
            Check.False(clip.IsImage, "视频素材不是图片");
            Check.False(clip.IsText, "视频剪辑不是文字");

            var textClip = snap.VideoTracks[0].Clips[0];
            Check.True(textClip.IsText, "文字剪辑标记为文字");
            Check.Equal("Hi", textClip.Text?.Content ?? "", "文字快照带内容");
            text.Text!.Content = "changed";
            Check.Equal("Hi", snap.VideoTracks[0].Clips[0].Text?.Content ?? "", "快照里的文字是独立副本");

            // [Start, End) 半开区间
            Check.Equal(0, snap.VisibleClipsAt(999_999).Count, "1s 前无画面");
            var atStart = snap.VisibleClipsAt(1_000_000);
            Check.Equal(2, atStart.Count, "1s 整：文字 + 视频同时可见");
            Check.Equal(ClipKind.Text, atStart[0].Kind, "上层是 V2 的文字");
            Check.Equal(ClipKind.Video, atStart[1].Kind, "下层是 V1 的视频");
            var atEnd = snap.VisibleClipsAt(2_999_999);
            Check.Equal(2, atEnd.Count, "结束前 1µs 仍可见");
            Check.Equal(0, snap.VisibleClipsAt(3_000_000).Count, "到 End 即不可见（半开区间）");

            // 剪辑 → 素材源位置与 SequenceComposition 同口径
            var fs = new FrameSource { Clip = c1, Track = v1, Asset = video };
            foreach (var timelineUs in new long[] { 900_000, 1_000_000, 1_500_000, 2_500_000, 3_000_000 })
            {
                Check.Equal(SequenceComposition.SourcePosition(fs, timelineUs),
                    PlaybackSnapshot.TimelineUsToSourceUs(clip, timelineUs),
                    $"timeline {timelineUs} → 源位置与 SequenceComposition.SourcePosition 相同");
            }
            Check.Equal(1_500_000L, PlaybackSnapshot.TimelineUsToSourceUs(clip, 2_000_000), "2s 处在剪辑内 1s → 500ms + 1s");

            // 静音轨不上屏
            v2.Muted = true;
            var muted = PlaybackSnapshot.Compile(doc);
            Check.True(muted.VideoTracks[0].Muted, "快照带静音标记");
            var onlyVideo = muted.VisibleClipsAt(1_500_000);
            Check.Equal(1, onlyVideo.Count, "静音轨不参与可见图层");
            Check.Equal("c1", onlyVideo[0].ClipId, "只剩 V1 的视频");
            v2.Muted = false;

            // 离线素材不上屏，但有离线提示
            video.Status = AssetStatus.Offline;
            var offline = PlaybackSnapshot.Compile(doc);
            Check.True(offline.HasOfflineAt(1_500_000), "1.5s 处有离线媒体");
            Check.False(offline.HasOfflineAt(500_000), "0.5s 处没有剪辑 → 无离线提示");
            var offlineVisible = offline.VisibleClipsAt(1_500_000);
            Check.Equal(1, offlineVisible.Count, "离线媒体被跳过，文字仍在");
            Check.Equal(ClipKind.Text, offlineVisible[0].Kind, "只剩文字图层");
            var offlineClip = offline.VideoTracks[1].Clips[0];
            Check.False(offlineClip.IsOnline, "离线素材标记为离线");
            Check.Equal(0, offline.VisibleClipsAt(2_999_999).Count - 1, "离线媒体整段都不上屏");
            video.Status = AssetStatus.Online;

            // 图片剪辑
            v1.Clips.Add(new Clip { Id = "c2", Kind = ClipKind.Image, AssetId = "a2", StartUs = 4_000_000, DurationUs = 1_000_000 });
            var withImage = PlaybackSnapshot.Compile(doc);
            var imgVisible = withImage.VisibleClipsAt(4_500_000);
            Check.Equal(1, imgVisible.Count, "4.5s 处只有图片图层");
            Check.True(imgVisible[0].IsImage, "图片剪辑标记为 IsImage");
            Check.Equal(800, imgVisible[0].Width, "图片宽");
            Check.Equal(600, imgVisible[0].Height, "图片高");
            Check.Equal(0, withImage.VisibleClipsAt(3_500_000).Count, "图片开始前的空隙无图层");

            // 预览来源：偏好设为原画（默认）→ 仍取 asset.Path
            var prefs = new Preferences();
            prefs.Normalize();
            Check.True(prefs.IsOriginalSource, "偏好默认是原画");
            var withPrefs = PlaybackSnapshot.Compile(doc, prefs, @"C:\media\proxies");
            Check.Equal(@"C:\media\clip.mp4", withPrefs.VideoTracks[1].Clips[0].AssetPath, "原画来源取 asset.Path");
            Check.False(withPrefs.VideoTracks[1].Clips[0].IsProxy, "原画来源不是代理");

            // 空工程：没有画面轨也能编译
            var emptyDoc = ProjectDocument.CreateNew("empty");
            var emptySnap = PlaybackSnapshot.Compile(emptyDoc);
            Check.Equal(0, emptySnap.VisibleClipsAt(0).Count, "空工程无可见图层");
            Check.True(emptySnap.AudioPlan is null, "空工程没有混音计划（静音 → QPC 时钟）");
        });

        TestRunner.Add("playback-snapshot: 音频混音计划与静音判定", () =>
        {
            var doc = ProjectDocument.CreateNew("m1-audio");
            var av = VideoAsset("av", hasAudio: true);
            doc.Assets.Add(av);
            var v1 = doc.FindTrack(TrackKind.Video, 1)!;
            v1.Clips.Add(new Clip
            {
                Id = "c", Kind = ClipKind.Video, AssetId = "av",
                StartUs = 0, DurationUs = 2_000_000, SourceInUs = 0, VolumeDb = -6
            });

            var snap = PlaybackSnapshot.Compile(doc);
            Check.True(snap.AudioPlan is not null, "含音频的在线素材 → 有混音计划");
            Check.Contains(snap.AudioPlan!.FilterComplex, "amix=inputs=1", "计划包含 amix");
            Check.Contains(snap.AudioPlan.FilterComplex, "alimiter", "计划包含限幅");
            Check.Equal(48000, snap.AudioPlan.SampleRate, "混音采样率 48k");
            Check.Equal(2, snap.AudioPlan.Channels, "混音双声道");
            Check.True(snap.AudioPlan.InputArguments.Contains("\"" + av.Path + "\""), "输入参数是带引号的素材路径");

            var from = PlaybackSnapshot.Compile(doc, null, null, fromUs: 1_000_000);
            Check.Equal(1_000_000L, from.FromUs, "FromUs 透传");
            Check.True(from.AudioPlan is not null, "1s 起播的窗口里仍有音频 → 有混音计划");

            var withTo = PlaybackSnapshot.Compile(doc, null, null, fromUs: 0, toUs: 1_000_000);
            Check.Equal(1_000_000L, withTo.ToUs ?? -1, "ToUs 透传");

            v1.Clips[0].Muted = true;
            var muted = PlaybackSnapshot.Compile(doc);
            Check.True(muted.AudioPlan is null, "剪辑静音 → 没有混音计划（QPC 时钟）");
            v1.Clips[0].Muted = false;

            // 裁剪到无音频的区间 → 静音
            var outside = PlaybackSnapshot.Compile(doc, null, null, fromUs: 5_000_000);
            Check.True(outside.AudioPlan is null, "起播点已在所有音频之后 → 静音");

            // 纯文字工程 → 静音
            var textDoc = ProjectDocument.CreateNew("text-only");
            textDoc.FindTrack(TrackKind.Video, 2)!.Clips.Add(new Clip
            {
                Id = "t", Kind = ClipKind.Text, StartUs = 0, DurationUs = 1_000_000, Text = new TextState { Content = "Hi" }
            });
            var textSnap = PlaybackSnapshot.Compile(textDoc);
            Check.True(textSnap.AudioPlan is null, "纯文字工程没有音频 → QPC 时钟");
            Check.Equal(1, textSnap.VisibleClipsAt(0).Count, "文字照常可见");
        });

        TestRunner.Add("playback-clock: QPC 锚点外推、暂停、继续与拖动", () =>
        {
            long now = 1_000_000_000;
            var clock = new QpcClock(() => now, 10_000_000);
            Check.False(clock.IsRunning, "初始停止");
            Check.Equal(0L, clock.PositionUs, "初始位置 0");

            clock.Start(250_000);
            Check.True(clock.IsRunning, "Start 后运行");
            Check.Equal(250_000L, clock.PositionUs, "刚启动就在锚点位置");
            now += 500_000; // 0.05s
            Check.Equal(300_000L, clock.PositionUs, "外推 50ms → +50_000µs");

            clock.Pause();
            Check.False(clock.IsRunning, "暂停后停止");
            Check.Equal(300_000L, clock.PositionUs, "暂停保留停住的位置");
            now += 2_000_000;
            Check.Equal(300_000L, clock.PositionUs, "暂停期间时钟不走");

            clock.Resume();
            Check.True(clock.IsRunning, "继续后运行");
            now += 100_000; // 10ms
            Check.Equal(310_000L, clock.PositionUs, "继续后从暂停位置起走");

            clock.Seek(1_000_000);
            Check.Equal(1_000_000L, clock.PositionUs, "运行中拖动立即生效");
            now += 40_000;
            Check.Equal(1_004_000L, clock.PositionUs, "运行中拖动后继续走");

            clock.Pause();
            clock.Seek(2_000_000);
            now += 500_000;
            Check.Equal(2_000_000L, clock.PositionUs, "暂停中拖动不走");

            Check.Equal(0L, QpcClockMath.ElapsedUs(100, 100, 1_000), "同刻度 → 0");
            Check.Equal(0L, QpcClockMath.ElapsedUs(100, 99, 1_000), "刻度倒退 → 0");
            Check.Equal(333_333L, QpcClockMath.ElapsedUs(0, 1, 3), "1/3 秒向下取整");
            Check.Equal(666_666L, QpcClockMath.ElapsedUs(0, 2, 3), "2/3 秒向下取整");
            Check.Equal(1_000_000L, QpcClockMath.ElapsedUs(0, 3, 3), "整秒精确定");
            Check.Equal(1_500_000L, QpcClockMath.ElapsedUs(1_000_000_000, 1_015_000_000, 10_000_000), "1.5 秒 = 1_500_000µs");
            Check.Throws<ArgumentOutOfRangeException>(() => QpcClockMath.ElapsedUs(0, 1, 0), "频率 0 抛异常");
        });

        TestRunner.Add("playback-clock: 音频帧/微秒换算与 QPC 外推封顶", () =>
        {
            Check.Equal(1_000_000L, AudioClockMath.FramesToUs(48_000, 48_000), "48k 采样 48000 帧 = 1s");
            Check.Equal(48_000L, AudioClockMath.UsToFrames(1_000_000, 48_000), "1s = 48000 帧 @48k");
            Check.Equal(44_100L, AudioClockMath.UsToFrames(1_000_000, 44_100), "1s = 44100 帧 @44.1k");
            Check.Equal(0L, AudioClockMath.FramesToUs(100, 0), "采样率 0 → 0");
            Check.Equal(0L, AudioClockMath.UsToFrames(100, 0), "采样率 0 → 0");
            Check.Equal(500_000L, AudioClockMath.FramesToUs(24_000, 48_000), "24000 帧 = 0.5s");
            Check.Equal(24_000L, AudioClockMath.UsToFrames(500_000, 48_000), "0.5s = 24000 帧");

            Check.Equal(520_000L,
                AudioClockMath.ExtrapolatedPositionUs(500_000, 10_000_000, 10_200_000, 10_000_000, stalled: false),
                "两次采样间用 QPC 外推 20ms");
            Check.Equal(500_000L,
                AudioClockMath.ExtrapolatedPositionUs(500_000, 10_000_000, 10_200_000, 10_000_000, stalled: true),
                "欠载不外推");
            Check.Equal(560_000L,
                AudioClockMath.ExtrapolatedPositionUs(500_000, 0, 1_000_000, 10_000_000, stalled: false, maxExtrapolationUs: 60_000),
                "外推封顶 60ms（100ms 只算 60ms）");
            Check.Equal(500_000L,
                AudioClockMath.ExtrapolatedPositionUs(500_000, 10_000_000, 9_000_000, 10_000_000, stalled: false),
                "刻度倒退不外推");
            Check.Equal(500_000L,
                AudioClockMath.ExtrapolatedPositionUs(500_000, 10_000_000, 10_000_000, 10_000_000, stalled: false),
                "刻度相同不外推");
        });

        TestRunner.Add("frame-queue-policy: 过期、迟到丢弃阈值与候选帧", () =>
        {
            var f0 = new FrameStamp(0, 16_667);
            Check.Equal(16_667L, f0.EndUs, "EndUs = pts + dur");
            Check.False(FrameQueuePolicy.IsExpired(f0, 16_666), "16.666ms 时还没过期");
            Check.True(FrameQueuePolicy.IsExpired(f0, 16_667), "pts + dur == now 算过期");
            Check.True(FrameQueuePolicy.IsExpired(f0, 1_000_000), "越晚越过期");

            Check.Equal(100_000L, FrameQueuePolicy.DefaultDropThresholdUs, "迟到丢弃阈值 = 100ms");
            Check.False(FrameQueuePolicy.IsLate(f0, 100_000, 100_000), "正好 100ms 不算迟到（要 > 100ms）");
            Check.True(FrameQueuePolicy.IsLate(f0, 100_001, 100_000), "超过 100ms 算迟到");
            Check.False(FrameQueuePolicy.IsLate(f0, 99_999, 100_000), "不到 100ms 不算迟到");

            // now = 250ms：0 与 166.667ms 已过期；只有 0 超过 100ms → dropped；333.333ms 在 now+半帧之后 → 无候选
            var q = new[]
            {
                new FrameStamp(0, 16_667), new FrameStamp(166_667, 16_667), new FrameStamp(333_333, 16_667)
            };
            var step = FrameQueuePolicy.Advance(q, 250_000, 8_333);
            Check.Equal(2, step.ExpiredCount, "前两帧过期");
            Check.Equal(1, step.DroppedCount, "只有 0 超过 100ms 计 dropped");
            Check.Equal(0, step.SupersededCount, "无候选时不计 superseded");
            Check.False(step.HasCandidate, "第三帧在 now+半帧之后 → 没有候选");
            Check.True(step.Late, "无候选 → 迟到");
            Check.Equal(-1, step.CandidateIndex, "无候选下标 -1");

            // 候选取“≤ now+半帧 中最大的 PTS”，更早的未过期帧被顶掉
            var q2 = new[]
            {
                new FrameStamp(0, 16_667), new FrameStamp(16_667, 16_667),
                new FrameStamp(33_334, 16_667), new FrameStamp(50_001, 16_667)
            };
            var step2 = FrameQueuePolicy.Advance(q2, 33_000, 8_333);
            Check.Equal(1, step2.ExpiredCount, "只有第 0 帧过期");
            Check.Equal(0, step2.DroppedCount, "过期不到 100ms 不算 dropped");
            Check.True(step2.HasCandidate, "有候选");
            Check.Equal(2, step2.CandidateIndex, "取 33.334ms 这一帧（≤ 41.333ms 中最大）");
            Check.Equal(33_334L, step2.CandidatePtsUs, "候选 PTS=33_334");
            Check.Equal(1, step2.SupersededCount, "16.667ms 未过期但被顶掉 → superseded 1");
            Check.False(step2.Late, "有候选不迟到");

            var step3 = FrameQueuePolicy.Advance(q2, 16_667, 8_333);
            Check.Equal(1, step3.ExpiredCount, "0 帧过期");
            Check.Equal(1, step3.CandidateIndex, "limit=25ms → 候选 16.667ms");
            Check.Equal(16_667L, step3.CandidatePtsUs, "候选 PTS=16_667");
            Check.Equal(0, step3.SupersededCount, "无被顶掉的帧");

            // 过期帧中超过 100ms 的都计 dropped，同时还有候选
            var q3 = new[]
            {
                new FrameStamp(0, 33_333), new FrameStamp(100_000, 33_333), new FrameStamp(300_000, 33_333)
            };
            var step4 = FrameQueuePolicy.Advance(q3, 300_000, 16_666);
            Check.Equal(2, step4.ExpiredCount, "前两帧过期");
            Check.Equal(2, step4.DroppedCount, "两帧 age 都 > 100ms（300ms 与 200ms）");
            Check.Equal(2, step4.CandidateIndex, "300ms 帧可作候选（≤ 316.666ms）");
            Check.Equal(300_000L, step4.CandidatePtsUs, "候选 PTS=300_000");
            Check.Equal(0, step4.SupersededCount, "候选前面没有未过期帧");
            Check.False(step4.Late, "有候选不迟到");

            var empty = FrameQueuePolicy.Advance(Array.Empty<FrameStamp>(), 0, 1_000);
            Check.True(empty.Late, "空队列 → 迟到");
            Check.False(empty.HasCandidate, "空队列无候选");
            Check.Equal(0, empty.ExpiredCount, "空队列无过期帧");

            var future = FrameQueuePolicy.Advance(new[] { new FrameStamp(1_000_000, 33_333) }, 0, 16_666);
            Check.True(future.Late, "只有未来帧 → 迟到");
            Check.Equal(0, future.ExpiredCount, "未来帧没有过期");
            Check.False(future.HasCandidate, "未来帧不能当候选");

            // 相同 PTS 取靠后的那一帧
            var dup = FrameQueuePolicy.Advance(
                new[] { new FrameStamp(0, 33_333), new FrameStamp(0, 33_333), new FrameStamp(33_333, 33_333) }, 0, 0);
            Check.Equal(1, dup.CandidateIndex, "同 PTS 取靠后的帧");
            Check.Equal(0L, dup.CandidatePtsUs, "候选 PTS=0");
            Check.Equal(1, dup.SupersededCount, "被顶掉的同 PTS 帧计 superseded");

            // 泛型重载：任意带时间戳的元素
            var items = new[] { ("a", new FrameStamp(1_000, 5_000)), ("b", new FrameStamp(2_000, 5_000)) };
            var generic = FrameQueuePolicy.Advance(items, x => x.Item2, 2_000, 0);
            Check.Equal(1, generic.CandidateIndex, "泛型重载能选到候选");
            Check.Equal(2_000L, generic.CandidatePtsUs, "泛型重载候选 PTS");
            Check.Equal("b", items[generic.CandidateIndex].Item1, "泛型候选对应的元素");
            Check.Equal(0, generic.ExpiredCount, "都未过期");
        });

        TestRunner.Add("frame-queue: 有界 FIFO、背压与清空", () =>
        {
            var queue = new FrameQueue<int>(3);
            Check.Equal(3, queue.Capacity, "容量 3");
            Check.Equal(0, queue.Count, "初始为空");
            Check.True(queue.IsEmpty, "IsEmpty");
            Check.False(queue.IsFull, "IsFull 为 false");
            Check.True(queue.TryEnqueue(1), "入队 1");
            Check.True(queue.TryEnqueue(2), "入队 2");
            Check.True(queue.TryEnqueue(3), "入队 3");
            Check.True(queue.IsFull, "满 3 帧");
            Check.False(queue.TryEnqueue(4), "满时背压：不入队、不覆盖旧帧");
            Check.Equal(3, queue.Count, "背压后计数不变");
            Check.Equal(1, queue.Peek(), "Peek 为最早入队的帧");
            Check.Equal("1,2,3", string.Join(",", queue.Snapshot()), "FIFO 顺序");

            Check.True(queue.TryDequeue(out var first), "出队成功");
            Check.Equal(1, first, "先入先出");
            Check.True(queue.TryEnqueue(4), "腾出位置后可再入队");
            Check.Equal("2,3,4", string.Join(",", queue.Snapshot()), "出队后再入队的顺序");

            queue.Clear();
            Check.True(queue.IsEmpty, "Clear 后为空");
            Check.Equal(0, queue.Count, "Clear 后计数 0");
            Check.False(queue.TryDequeue(out _), "空队列出队返回 false");
            Check.False(queue.TryPeek(out _), "空队列 Peek 返回 false");
            Check.Throws<ArgumentOutOfRangeException>(() => new FrameQueue<int>(0), "容量 0 抛异常");
            Check.Throws<ArgumentOutOfRangeException>(() => new FrameQueue<int>(-1), "负容量抛异常");
        });

        TestRunner.Add("playback-scheduler: 30/24/60fps 逐帧出帧，只在换帧时要求上屏", () =>
        {
            // 30fps：每帧 33.333ms，调度拍 16.667ms
            var s30 = new PlaybackScheduler();
            var stamps = Enumerable.Range(0, 32).Select(i => new FrameStamp(i * 33_333L, 33_333)).ToArray();
            var queue = new List<FrameStamp>(stamps);
            var shown = new List<long>();
            var changes = 0;
            for (long now = 0; now <= 400_000; now += 16_667)
            {
                var tick = s30.Tick(now, new[]
                {
                    new SchedulerLayerInput { LayerKey = "V1", Queue = queue.ToArray(), HalfFrameUs = 16_666 }
                });
                var r = tick.Layers[0];
                if (r.HasCandidate) shown.Add(r.CandidatePtsUs);
                if (r.ConsumeCount > 0) queue.RemoveRange(0, r.ConsumeCount);
                if (tick.AnyChange) changes++;
            }
            Check.True(shown.Count >= 10, "1s 内应出 10 帧以上（30fps）");
            for (var i = 0; i < shown.Count; i++)
            {
                Check.Equal(i * 33_333L, shown[i], $"30fps 第 {i} 个出帧 PTS 连续递增");
                if (i > 0) Check.Equal(33_333L, shown[i] - shown[i - 1], "30fps 相邻出帧间隔 = 33.333ms");
            }
            Check.Equal(shown.Count, changes, "每次出帧恰要求一次上屏，迟到拍不要求");
            Check.Equal(32 - shown.Count, queue.Count, "消费数量与已出帧数相符");

            // 24fps：每帧 41.667ms，调度拍 16.667ms
            var s24 = new PlaybackScheduler();
            var q24 = new List<FrameStamp>(Enumerable.Range(0, 24).Select(i => new FrameStamp(i * 41_667L, 41_667)));
            var shown24 = new List<long>();
            for (long now = 0; now <= 600_000; now += 16_667)
            {
                var tick = s24.Tick(now, new[]
                {
                    new SchedulerLayerInput { LayerKey = "V1", Queue = q24.ToArray(), HalfFrameUs = 20_833 }
                });
                var r = tick.Layers[0];
                if (r.HasCandidate) shown24.Add(r.CandidatePtsUs);
                if (r.ConsumeCount > 0) q24.RemoveRange(0, r.ConsumeCount);
            }
            Check.True(shown24.Count >= 10, "0.6s 内应出 10 帧以上（24fps）");
            for (var i = 0; i < shown24.Count; i++)
                Check.Equal(i * 41_667L, shown24[i], $"24fps 第 {i} 个出帧 PTS 按 41.667ms 递增");

            // 60fps：每帧 16.667ms，调度拍 16.667ms → 每一拍都换帧，不迟到
            var s60 = new PlaybackScheduler();
            var q60 = new List<FrameStamp>(Enumerable.Range(0, 30).Select(i => new FrameStamp(i * 16_667L, 16_667)));
            var shown60 = new List<long>();
            for (long now = 0; now <= 300_000; now += 16_667)
            {
                var tick = s60.Tick(now, new[]
                {
                    new SchedulerLayerInput { LayerKey = "V1", Queue = q60.ToArray(), HalfFrameUs = 8_333 }
                });
                var r = tick.Layers[0];
                Check.True(r.HasCandidate, $"60fps now={now} 应有候选");
                Check.True(r.FrameChanged, $"60fps now={now} 应换帧");
                Check.False(r.Late, $"60fps now={now} 不迟到");
                shown60.Add(r.CandidatePtsUs);
                if (r.ConsumeCount > 0) q60.RemoveRange(0, r.ConsumeCount);
            }
            for (var i = 0; i < shown60.Count; i++)
                Check.Equal(i * 16_667L, shown60[i], $"60fps 第 {i} 个出帧 PTS 按 16.667ms 递增");
        });

        TestRunner.Add("playback-scheduler: 迟到只按连续段计一次，Reset 清状态", () =>
        {
            var scheduler = new PlaybackScheduler();
            SchedulerTick Tick(long now, params FrameStamp[] q) => scheduler.Tick(now, new[]
            {
                new SchedulerLayerInput { LayerKey = "V1", Queue = q, HalfFrameUs = 8_333 }
            });

            var t1 = Tick(0);
            Check.True(t1.AnyLate, "空队列第一拍就迟到");
            Check.Equal(1L, t1.Layers[0].LateTotal, "连续迟到的第一拍计一次");
            Check.Equal(1L, t1.Layers[0].LateStreak, "streak=1");
            Check.False(t1.Layers[0].HasShownFrame, "还没有画面可保持");
            Check.False(t1.AnyChange, "迟到不要求重新合成");

            var t2 = Tick(10_000);
            Check.Equal(1L, t2.Layers[0].LateTotal, "同一段连续迟到不重复计");
            Check.Equal(2L, t2.Layers[0].LateStreak, "streak 累加");

            var t3 = Tick(20_000, new FrameStamp(16_000, 33_333));
            Check.False(t3.Layers[0].Late, "有帧了不迟到");
            Check.True(t3.Layers[0].HasCandidate, "有候选");
            Check.True(t3.Layers[0].FrameChanged, "首帧算换帧");
            Check.True(t3.AnyChange, "AnyChange 为 true");
            Check.False(t3.AnyLate, "AnyLate 为 false");
            Check.Equal(0L, t3.Layers[0].LateStreak, "出帧后 streak 清零");
            Check.Equal(1L, t3.Layers[0].LateTotal, "累计仍为 1");
            Check.True(t3.Layers[0].HasShownFrame, "已显示一帧");
            Check.Equal(16_000L, t3.Layers[0].ShownPtsUs, "已显示 PTS=16_000");

            var t4 = Tick(30_000, new FrameStamp(16_000, 33_333));
            Check.False(t4.AnyChange, "同一帧再次被选中不要求重新上屏");
            Check.False(t4.Layers[0].FrameChanged, "FrameChanged 为 false");
            Check.True(t4.Layers[0].HasCandidate, "仍有候选（同一帧）");
            Check.Equal(16_000L, t4.Layers[0].ShownPtsUs, "已显示 PTS 不变");

            var t5 = Tick(40_000);
            Check.Equal(2L, t5.Layers[0].LateTotal, "新的一段迟到再计一次");
            Check.True(t5.Layers[0].HasShownFrame, "迟到时保持上一次画面");
            Check.Equal(16_000L, t5.Layers[0].ShownPtsUs, "保持的仍是上一帧 PTS");
            Check.True(t5.AnyLate, "AnyLate 为 true");
            Check.False(t5.AnyChange, "迟到不要求重新合成");

            scheduler.Reset();
            var t6 = Tick(50_000, new FrameStamp(40_000, 33_333));
            Check.True(t6.Layers[0].FrameChanged, "Reset 后同一帧重新算换帧");
            Check.Equal(0L, t6.Layers[0].LateTotal, "Reset 清空累计");
            Check.False(t6.Layers[0].LateStreak > 0 && t6.AnyLate, "当前不迟到");
            Check.Equal(40_000L, t6.Layers[0].ShownPtsUs, "Reset 后显示新候选");
        });

        TestRunner.Add("playback-scheduler: 重复/乱序 PTS、多图层独立与预卷就绪", () =>
        {
            var scheduler = new PlaybackScheduler();

            // 首帧还没到（只有未来帧）→ 迟到；到点后取同 PTS 靠后的帧并连同被顶掉的重复帧一起消费
            var dupQueue = new[]
            {
                new FrameStamp(100_000, 33_333), new FrameStamp(100_000, 33_333), new FrameStamp(133_333, 33_333)
            };
            var before = scheduler.Tick(0, new[]
            {
                new SchedulerLayerInput { LayerKey = "V1", Queue = dupQueue, HalfFrameUs = 16_666 }
            });
            Check.True(before.AnyLate, "只有未来帧 → 迟到");
            Check.False(before.Layers[0].HasCandidate, "未来帧不是候选");
            Check.Equal(0L, before.Layers[0].ConsumeCount, "没有可消费的帧");

            var dup = scheduler.Tick(100_000, new[]
            {
                new SchedulerLayerInput { LayerKey = "V1", Queue = dupQueue, HalfFrameUs = 16_666 }
            });
            Check.True(dup.Layers[0].HasCandidate, "到点有候选");
            Check.Equal(1, dup.Layers[0].CandidateIndex, "相同 PTS 取靠后的那一帧");
            Check.Equal(2, dup.Layers[0].ConsumeCount, "连同被顶掉的重复帧一起消费");
            Check.Equal(1, dup.Layers[0].SupersededCount, "被顶掉的重复帧计 superseded");
            Check.Equal(100_000L, dup.Layers[0].CandidatePtsUs, "候选 PTS=100_000");

            // 乱序：较大的 PTS 排在中间，也按“≤ limit 中最大 PTS”选，且只消费到它为止
            var outOfOrder = new[]
            {
                new FrameStamp(50_000, 33_333), new FrameStamp(200_000, 33_333), new FrameStamp(100_000, 33_333)
            };
            var odd = scheduler.Tick(150_000, new[]
            {
                new SchedulerLayerInput { LayerKey = "V2", Queue = outOfOrder, HalfFrameUs = 16_666 }
            });
            Check.Equal(1, odd.Layers[0].ExpiredCount, "队首 50ms 帧已过期");
            Check.Equal(0, odd.Layers[0].DroppedCount, "50ms 帧 age 正好 100ms，不算 dropped");
            Check.Equal(2, odd.Layers[0].CandidateIndex, "limit=166.666ms → 选 100ms 帧（下标 2）");
            Check.Equal(100_000L, odd.Layers[0].CandidatePtsUs, "乱序队列里候选是 100_000");
            Check.Equal(1, odd.Layers[0].SupersededCount, "过期帧与候选之间的未过期帧计 superseded");
            Check.Equal(3, odd.Layers[0].ConsumeCount, "消费到候选帧为止（含被顶掉的）");
            Check.False(odd.Layers[0].Late, "有候选不迟到");

            // 多图层：状态互相独立，AnyChange/AnyLate 取汇总
            var s2 = new PlaybackScheduler();
            var first = s2.Tick(0, new[]
            {
                new SchedulerLayerInput { LayerKey = "V2", Queue = new[] { new FrameStamp(0, 33_333) }, HalfFrameUs = 16_666 },
                new SchedulerLayerInput { LayerKey = "V1", Queue = Array.Empty<FrameStamp>(), HalfFrameUs = 16_666 }
            });
            Check.Equal(2, first.Layers.Count, "两个图层各出一个结果");
            Check.Equal("V2", first.Layers[0].LayerKey, "结果顺序与输入一致（V2 在前）");
            Check.True(first.AnyChange, "V2 出帧 → AnyChange");
            Check.True(first.AnyLate, "V1 空队列迟到 → AnyLate");
            Check.True(first.Layers[0].HasCandidate, "V2 有候选");
            Check.False(first.Layers[1].HasCandidate, "V1 无候选");
            Check.Equal(0L, first.Layers[0].LateTotal, "V2 不迟到");
            Check.Equal(1L, first.Layers[1].LateTotal, "V1 迟到累计 1");

            var second = s2.Tick(10_000, new[]
            {
                new SchedulerLayerInput { LayerKey = "V2", Queue = new[] { new FrameStamp(0, 33_333) }, HalfFrameUs = 16_666 },
                new SchedulerLayerInput { LayerKey = "V1", Queue = new[] { new FrameStamp(10_000, 33_333) }, HalfFrameUs = 16_666 }
            });
            Check.True(second.AnyChange, "V1 首次出帧 → AnyChange");
            Check.False(second.AnyLate, "V1 不再迟到 → AnyLate 为 false");
            Check.False(second.Layers[0].FrameChanged, "V2 仍是同一帧 → 不算换帧");
            Check.True(second.Layers[1].FrameChanged, "V1 换帧");
            Check.Equal(0L, second.Layers[1].LateStreak, "V1 出帧后 streak 清零");
            Check.Equal(1L, second.Layers[1].LateTotal, "V1 累计迟到保持 1");

            // 预卷就绪：每层都达到目标帧数才算就绪
            Check.True(PlaybackScheduler.IsPrebuffered(new[] { 12, 12 }, 12), "每层都够 12 帧 → 就绪");
            Check.False(PlaybackScheduler.IsPrebuffered(new[] { 12, 11 }, 12), "任一层不够 → 未就绪");
            Check.True(PlaybackScheduler.IsPrebuffered(Array.Empty<int>(), 12), "没有图层视为就绪");
            Check.False(PlaybackScheduler.IsPrebuffered(new[] { 0 }, 12), "空队列层未就绪");
            Check.True(PlaybackScheduler.IsPrebuffered(new[] { 0 }, 0), "目标帧数为 0 → 视为就绪");
            var readyLayers = new[]
            {
                new SchedulerLayerInput
                {
                    LayerKey = "A",
                    Queue = Enumerable.Repeat(new FrameStamp(0, 33_333), 12).ToArray(),
                    HalfFrameUs = 16_666
                }
            };
            Check.True(PlaybackScheduler.IsPrebuffered(readyLayers, 12), "图层队列 12 帧 → 就绪");
            Check.False(PlaybackScheduler.IsPrebuffered(readyLayers, 13), "图层队列 12 帧达不到目标 13 → 未就绪");
        });
    }
}
