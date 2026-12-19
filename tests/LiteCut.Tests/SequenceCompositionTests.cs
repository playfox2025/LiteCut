using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.Tests;

public static class SequenceCompositionTests
{
    private static ProjectDocument Doc()
    {
        var doc = ProjectDocument.CreateNew("合成");
        var video = new Asset { Path = @"C:\m\v.mp4", Name = "v.mp4", Kind = AssetKind.Video, DurationUs = 60_000_000, HasVideo = true, HasAudio = true };
        var audio = new Asset { Path = @"C:\m\a.mp3", Name = "a.mp3", Kind = AssetKind.Audio, DurationUs = 30_000_000, HasVideo = false, HasAudio = true };
        var image = new Asset { Path = @"C:\m\p.png", Name = "p.png", Kind = AssetKind.Image, DurationUs = 5_000_000, HasVideo = true };
        doc.Assets.AddRange(new[] { video, audio, image });
        return doc;
    }

    private static Clip ClipOf(Asset asset, long start, long duration, long sourceIn = 0) => new()
    {
        AssetId = asset.Id,
        Kind = asset.Kind == AssetKind.Image ? ClipKind.Image : asset.Kind == AssetKind.Audio ? ClipKind.Audio : ClipKind.Video,
        Name = asset.Name,
        StartUs = start,
        DurationUs = duration,
        SourceInUs = sourceIn
    };

    public static void Register()
    {
        TestRunner.Add("compose: 取最高视频轨", () =>
        {
            var doc = Doc();
            var video = doc.Assets[0];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(video, 0, 10_000_000));
            doc.Tracks.First(t => t.Id == "V2").Clips.Add(ClipOf(video, 2_000_000, 4_000_000));

            Check.Equal("V1", SequenceComposition.VideoAt(doc, 1_000_000)!.Track.Id, "1s 时只有 V1");
            Check.Equal("V2", SequenceComposition.VideoAt(doc, 3_000_000)!.Track.Id, "3s 时 V2 更高，应盖住 V1");
            Check.True(SequenceComposition.VideoAt(doc, 20_000_000) is null, "没有剪辑的区间应为黑场");
        });

        TestRunner.Add("compose: 源位置按剪辑入点推导", () =>
        {
            var doc = Doc();
            var video = doc.Assets[0];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(video, 5_000_000, 10_000_000, sourceIn: 1_000_000));
            var source = SequenceComposition.VideoAt(doc, 7_000_000)!;
            Check.Equal(3_000_000L, SequenceComposition.SourcePosition(source, 7_000_000), "剪辑内 2s + 素材入点 1s");
        });

        TestRunner.Add("compose: 离线素材不参与合成", () =>
        {
            var doc = Doc();
            var video = doc.Assets[0];
            video.Status = AssetStatus.Offline;
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(video, 0, 10_000_000));
            Check.True(SequenceComposition.VideoAt(doc, 1_000_000) is null, "离线时按黑场处理");
        });

        TestRunner.Add("compose: 音频混音跳过静音与图片、保留其它", () =>
        {
            var doc = Doc();
            var video = doc.Assets[0];
            var audio = doc.Assets[1];
            var image = doc.Assets[2];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(video, 0, 10_000_000));
            var muted = ClipOf(video, 10_000_000, 5_000_000);
            muted.Muted = true;
            doc.Tracks.First(t => t.Id == "V2").Clips.Add(muted);
            doc.Tracks.First(t => t.Id == "A1").Clips.Add(ClipOf(audio, 1_000_000, 4_000_000));
            doc.Tracks.First(t => t.Id == "A2").Clips.Add(ClipOf(image, 0, 5_000_000));

            var plan = SequenceComposition.BuildAudioMix(doc, 0)!;
            Check.True(plan is not null, "有可混音剪辑时应返回计划");
            Check.Equal(12, plan!.InputArguments.Count, "2 个输入 × (-ss/-t/-i 共 6 个参数)");
            Check.True(plan.FilterComplex.Contains("amix=inputs=2"), "两路混音");
        });

        TestRunner.Add("compose: 无音轨时返回 null（静音）", () =>
        {
            var doc = Doc();
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(doc.Assets[2], 0, 5_000_000));
            Check.True(SequenceComposition.BuildAudioMix(doc, 0) is null, "纯图片序列不应产生音频进程");
        });

        TestRunner.Add("compose: 含空格路径在 -i 后必须带引号", () =>
        {
            var doc = Doc();
            var audio = doc.Assets[1];
            audio.Path = @"C:\my media\a clip.mp3";
            doc.Tracks.First(t => t.Id == "A1").Clips.Add(ClipOf(audio, 0, 5_000_000));

            var plan = SequenceComposition.BuildAudioMix(doc, 0)!;
            Check.True(plan is not null, "应有混音计划");
            Check.True(
                plan!.InputArguments.Any(a => a == "\"C:\\my media\\a clip.mp3\""),
                "-i 的路径必须包在双引号里，否则空格会把参数拆开");
        });

        TestRunner.Add("compose: 图片剪辑可被画面命中（I-71）", () =>
        {
            var doc = Doc();
            var image = doc.Assets[2];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(image, 0, 5_000_000));
            var source = SequenceComposition.VideoAt(doc, 1_000_000);
            Check.True(source is not null, "图片剪辑应被画面合成命中");
            Check.True(SequenceComposition.IsImage(source!), "IsImage 应为 true");
            Check.True(SequenceComposition.VideoAt(doc, 6_000_000) is null, "图片剪辑结束后应黑场");

            var audio = doc.Assets[1];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(audio, 10_000_000, 5_000_000));
            Check.True(SequenceComposition.VideoAt(doc, 11_000_000) is null, "音频剪辑不应被画面命中");
        });

        TestRunner.Add("compose: 文字层在最上、可见层按轨倒序返回", () =>
        {
            var doc = Doc();
            var video = doc.Assets[0];
            var image = doc.Assets[2];
            doc.Tracks.First(t => t.Id == "V1").Clips.Add(ClipOf(video, 0, 10_000_000));
            doc.Tracks.First(t => t.Id == "V2").Clips.Add(ClipOf(image, 0, 5_000_000));
            var v3 = Track.CreateVideo(3);
            v3.Clips.Add(new Clip
            {
                Id = "clp_t", Kind = ClipKind.Text, Name = "文字", StartUs = 0, DurationUs = 3_000_000,
                Text = new TextState(), Transform = TransformState.Center(1920, 1080),
            });
            doc.Tracks.Add(v3);

            var layers = SequenceComposition.VisualLayersAt(doc, 1_000_000);
            Check.Equal(3, layers.Count, "视频 + 图片 + 文字");
            Check.Equal(ClipKind.Text, layers[0].Clip.Kind, "文字层在最上");
            Check.True(layers[0].Asset is null, "文字层无素材");
            Check.Equal(ClipKind.Image, layers[1].Clip.Kind, "图片层居中");
            Check.Equal(ClipKind.Video, layers[2].Clip.Kind, "视频层在最下");
            Check.Equal(2, SequenceComposition.VisualLayersAt(doc, 4_000_000).Count, "文字 3s 后只剩视频和图片");
            Check.Equal(ClipKind.Image, SequenceComposition.MediaAt(doc, 4_000_000)!.Clip.Kind, "MediaAt 跳过文字取图片");
            Check.False(SequenceComposition.HasOfflineMediaAt(doc, 1_000_000), "在线媒体不应提示离线");

            video.Status = AssetStatus.Offline;
            Check.True(SequenceComposition.HasOfflineMediaAt(doc, 1_000_000), "离线的视频应触发离线提示");
            Check.False(SequenceComposition.VisualLayersAt(doc, 1_000_000).Any(l => l.Clip.Kind == ClipKind.Video && l.Asset is null && l.Clip.AssetId == video.Id), "离线视频不进入合成层");
        });
    }
}
