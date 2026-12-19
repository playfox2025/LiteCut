using LiteCut.Core.Model;

namespace LiteCut.Core.Editing;

/// <summary>
/// 时间轴编辑点导航（Alpha_v0.2.1，对照 PR 默认快捷键 `,` / `.`：上一个 / 下一个编辑点）。
/// 编辑点 = 0、序列末尾，以及每条轨道上每个剪辑的起点与终点（升序去重）。
/// </summary>
public static class EditPoints
{
    public static long[] All(ProjectDocument doc)
    {
        var set = new SortedSet<long> { 0 };
        foreach (var track in doc.Tracks)
        {
            foreach (var clip in track.Clips)
            {
                if (clip.StartUs >= 0) set.Add(clip.StartUs);
                if (clip.End > 0) set.Add(clip.End);
            }
        }
        if (doc.SequenceEndUs > 0) set.Add(doc.SequenceEndUs);
        return set.ToArray();
    }

    public static long? Previous(ProjectDocument doc, long fromUs)
    {
        long? best = null;
        foreach (var p in All(doc))
        {
            if (p < fromUs && (best is null || p > best)) best = p;
        }
        return best;
    }

    public static long? Next(ProjectDocument doc, long fromUs)
    {
        foreach (var p in All(doc))
        {
            if (p > fromUs) return p;
        }
        return null;
    }
}
