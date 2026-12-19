using System.Linq;
using System.Text.Json;
using LiteCut.Core.Model;

namespace LiteCut.Core.Editing;

/// <summary>
/// 撤销栈：保存每次编辑操作的“操作前快照”（只含轨道与时间轴，不含素材表），
/// 容量 200，超出丢弃最旧的一项（SPEC §5.4）。
/// </summary>
public sealed class UndoStack
{
    public const int Capacity = 200;

    private readonly LinkedList<string> _undo = new();
    private readonly LinkedList<string> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Push(string snapshot)
    {
        _undo.AddLast(snapshot);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
    }

    public string? Undo(string currentSnapshot)
    {
        if (_undo.Last is null) return null;
        var value = _undo.Last.Value;
        _undo.RemoveLast();
        _redo.AddLast(currentSnapshot);
        while (_redo.Count > Capacity) _redo.RemoveFirst();
        return value;
    }

    public string? Redo(string currentSnapshot)
    {
        if (_redo.Last is null) return null;
        var value = _redo.Last.Value;
        _redo.RemoveLast();
        _undo.AddLast(currentSnapshot);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        return value;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>清空重做栈（合并撤销步时，新编辑依然使旧重做失效）。</summary>
    public void ClearRedo() => _redo.Clear();
}

public sealed record ClipRef(string ClipId, string TrackId);

/// <summary>
/// 编辑会话：工程文档 + 选中集 + 撤销栈 + 脏标记。
/// UI 只通过这里改工程，改完统一 <see cref="Changed"/> 刷新。
/// </summary>
public sealed class EditSession
{
    private static readonly JsonSerializerOptions SnapshotOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly UndoStack _undo = new();
    private bool _mutating;
    private int _editDepth;
    private string? _rootLabel;
    private bool _rootCoalesce;
    private string? _rootBefore;
    private string? _lastUndoLabel;

    public EditSession(ProjectDocument document, string? filePath = null)
    {
        Document = document;
        FilePath = filePath;
    }

    public ProjectDocument Document { get; }
    public string? FilePath { get; set; }
    public bool IsDirty { get; private set; }

    public event EventHandler? Changed;
    public event EventHandler? SelectionChanged;
    public event EventHandler? UndoStateChanged;

    public IReadOnlyList<ClipRef> Selected => _selected;
    private readonly List<ClipRef> _selected = new();
    public bool HasSelection => _selected.Count > 0;

    public bool CanUndo => _undo.CanUndo;
    public bool CanRedo => _undo.CanRedo;

    // ---------------- 选中 ----------------

    public void SelectOnly(ClipRef clip)
    {
        _selected.Clear();
        _selected.Add(clip);
        SyncTargetsToSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddToSelection(ClipRef clip)
    {
        if (!_selected.Contains(clip)) _selected.Add(clip);
        SyncTargetsToSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleSelection(ClipRef clip)
    {
        if (!_selected.Remove(clip)) _selected.Add(clip);
        SyncTargetsToSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSelection(IEnumerable<ClipRef> clips)
    {
        _selected.Clear();
        _selected.AddRange(clips.Distinct());
        SyncTargetsToSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 点选剪辑时，把该剪辑所属类型的目标轨切到它所在的轨道（界面上蓝色目标条跟随选择）。
    /// 只改目标轨，不单独产生撤销步；随后对这个剪辑做插入粘贴 / Q / W / E 时自然作用于它所在的轨道。
    /// 选择清空或撤销恢复时不清目标（保持上一个有效目标）。
    /// </summary>
    private void SyncTargetsToSelection()
    {
        if (_selected.Count == 0) return;
        var last = _selected[^1];
        var track = Document.Tracks.FirstOrDefault(t => t.Id == last.TrackId)
                    ?? Document.Tracks.FirstOrDefault(t => t.Clips.Any(c => c.Id == last.ClipId));
        if (track is null) return;
        if (track.Kind == TrackKind.Video) Document.Timeline.TargetVideo = track.Index;
        else Document.Timeline.TargetAudio = track.Index;
    }

    public void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll()
    {
        _selected.Clear();
        foreach (var track in Document.Tracks)
        foreach (var clip in track.Clips)
            _selected.Add(new ClipRef(clip.Id, track.Id));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public Clip? FindClip(string clipId, out Track? track)
    {
        foreach (var t in Document.Tracks)
        {
            var clip = t.Clips.FirstOrDefault(c => c.Id == clipId);
            if (clip is not null)
            {
                track = t;
                return clip;
            }
        }

        track = null;
        return null;
    }

    public IEnumerable<(Track Track, Clip Clip)> SelectedClips()
    {
        foreach (var reference in _selected.ToList())
        {
            var clip = FindClip(reference.ClipId, out var track);
            if (clip is not null && track is not null) yield return (track, clip);
        }
    }

    // ---------------- 编辑操作 ----------------

    public void AddClip(string trackId, Clip clip)
    {
        var track = Document.Tracks.FirstOrDefault(t => t.Id == trackId)
                    ?? throw new InvalidOperationException($"轨道不存在：{trackId}");
        using var edit = BeginEdit("添加剪辑");
        track.Clips.Add(clip);
        Sort(track);
        ResolveOverlaps(track, clip.Id);
        edit.Commit();
        SelectOnly(new ClipRef(clip.Id, track.Id));
    }

    /// <summary>在现有轨道之外新建一条轨道（拖到空白处时用）。视频轨插到视频组顶部，音频轨追加在末尾。</summary>
    public Track CreateTrack(TrackKind kind)
    {
        // 视频轨与音频轨各自独立计数（用户要求：轨数单独计算），每类最多 8 条。
        if (Document.Tracks.Count(t => t.Kind == kind) >= MaxTracksPerKind)
            throw new InvalidOperationException(kind == TrackKind.Video ? "视频轨已达上限（8 条）" : "音频轨已达上限（8 条）");
        var next = Document.Tracks.Where(t => t.Kind == kind).Select(t => t.Index).DefaultIfEmpty(0).Max() + 1;
        var track = kind == TrackKind.Video ? Track.CreateVideo(next) : Track.CreateAudio(next);
        using var edit = BeginEdit("新增轨道");
        if (kind == TrackKind.Video)
        {
            var firstVideo = Document.Tracks.FindIndex(t => t.Kind == TrackKind.Video);
            Document.Tracks.Insert(firstVideo < 0 ? 0 : firstVideo, track);
        }
        else
        {
            Document.Tracks.Add(track);
        }

        edit.Commit();
        return track;
    }

    public const int MaxTracksPerKind = 8;

    /// <summary>删除一条轨道（连同其上的剪辑，可撤销）；同类型轨道按原编号顺序重新编号为 1..n，至少保留一条。</summary>
    public void DeleteTrack(string trackId)
    {
        var track = Document.Tracks.FirstOrDefault(t => t.Id == trackId)
                    ?? throw new InvalidOperationException("轨道不存在");
        var sameCount = Document.Tracks.Count(t => t.Kind == track.Kind);
        if (sameCount <= 1)
            throw new InvalidOperationException(track.Kind == TrackKind.Video ? "至少保留一条视频轨" : "至少保留一条音频轨");
        using var edit = BeginEdit("删除轨道");
        Document.Tracks.Remove(track);
        _selected.RemoveAll(r => r.TrackId == trackId || track.Clips.Any(c => c.Id == r.ClipId));
        RenumberTracks(track.Kind);
        edit.Commit();
    }

    /// <summary>同类型轨道按旧 Index 升序（同号按原位置）重排为 1..n；同步 Id/Name 与选中引用。</summary>
    private void RenumberTracks(TrackKind kind)
    {
        var prefix = kind == TrackKind.Video ? "V" : "A";
        var same = Document.Tracks
            .Select((track, position) => (track, position))
            .Where(x => x.track.Kind == kind)
            .OrderBy(x => x.track.Index)
            .ThenBy(x => x.position)
            .ToList();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < same.Count; i++)
        {
            var track = same[i].track;
            var oldId = track.Id;
            var newIndex = i + 1;
            track.Index = newIndex;
            track.Id = prefix + newIndex;
            track.Name = prefix + newIndex;
            map[oldId] = track.Id;
        }

        for (var i = 0; i < _selected.Count; i++)
        {
            if (map.TryGetValue(_selected[i].TrackId, out var newId) && newId != _selected[i].TrackId)
                _selected[i] = new ClipRef(_selected[i].ClipId, newId);
        }

        // 轨道目标（A7）跟着重编号走：目标轨没了就回退到编号最大的一条同类轨。
        var count = same.Count;
        if (kind == TrackKind.Video)
        {
            if (Document.Timeline.TargetVideo > count || Document.Timeline.TargetVideo < 1)
                Document.Timeline.TargetVideo = count;
        }
        else
        {
            if (Document.Timeline.TargetAudio > count || Document.Timeline.TargetAudio < 1)
                Document.Timeline.TargetAudio = count;
        }
    }

    public void MoveClip(string clipId, string targetTrackId, long newStartUs)
    {
        var clip = FindClip(clipId, out var sourceTrack) ?? throw new InvalidOperationException("剪辑不存在");
        var targetTrack = Document.Tracks.FirstOrDefault(t => t.Id == targetTrackId) ?? throw new InvalidOperationException("目标轨道不存在");
        if (sourceTrack!.Kind != targetTrack.Kind)
            throw new InvalidOperationException("视频剪辑只能放到视频轨，音频剪辑只能放到音频轨");

        newStartUs = Math.Max(0, newStartUs);
        using var edit = BeginEdit("移动剪辑");
        if (!ReferenceEquals(sourceTrack, targetTrack))
        {
            sourceTrack.Clips.Remove(clip);
            targetTrack.Clips.Add(clip);
        }

        clip.StartUs = newStartUs;
        Sort(targetTrack);
        ResolveOverlaps(targetTrack, clip.Id);
        edit.Commit();
        SelectOnly(new ClipRef(clip.Id, targetTrack.Id));
    }

    public void TrimStart(string clipId, long newStartUs)
    {
        var clip = FindClip(clipId, out var track) ?? throw new InvalidOperationException("剪辑不存在");
        var frame = Document.FrameRate.FrameDurationUs;
        using var edit = BeginEdit("裁剪入点");
        var minStart = clip.Kind is ClipKind.Image or ClipKind.Text ? 0 : Math.Max(0, clip.StartUs - clip.SourceInUs);
        var maxStart = Math.Max(minStart, clip.End - frame);
        newStartUs = Math.Clamp(newStartUs, minStart, maxStart);
        var delta = newStartUs - clip.StartUs;
        if (delta != 0)
        {
            clip.StartUs = newStartUs;
            clip.DurationUs -= delta;
        if (clip.Kind is ClipKind.Video or ClipKind.Audio) clip.SourceInUs += delta;
        }

        Sort(track!);
        ResolveOverlaps(track!, clip.Id);
        edit.Commit();
    }

    public void TrimEnd(string clipId, long newEndUs)
    {
        var clip = FindClip(clipId, out var track) ?? throw new InvalidOperationException("剪辑不存在");
        var frame = Document.FrameRate.FrameDurationUs;
        using var edit = BeginEdit("裁剪出点");
        var minEnd = clip.StartUs + frame;
        var maxEnd = long.MaxValue;
        if (clip.Kind is ClipKind.Video or ClipKind.Audio)
        {
            var asset = Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
            if (asset is { DurationUs: > 0 }) maxEnd = clip.StartUs + Math.Max(frame, asset.DurationUs - clip.SourceInUs);
        }

        newEndUs = Math.Clamp(newEndUs, minEnd, Math.Max(minEnd, maxEnd));
        clip.DurationUs = newEndUs - clip.StartUs;
        Sort(track!);
        ResolveOverlaps(track!, clip.Id);
        edit.Commit();
    }

    public sealed record ClipMove(string ClipId, string TargetTrackId, long NewStartUs);

    /// <summary>多选拖动：先整体校验，再一次性提交（SPEC §3.4 规则 3）。</summary>
    public int MoveClips(IReadOnlyList<ClipMove> moves)
    {
        if (moves.Count == 0) return 0;
        var resolved = new List<(Clip Clip, Track Source, Track Target, long Start)>();
        foreach (var move in moves)
        {
            var clip = FindClip(move.ClipId, out var source) ?? throw new InvalidOperationException("剪辑不存在");
            var target = Document.Tracks.FirstOrDefault(t => t.Id == move.TargetTrackId) ?? throw new InvalidOperationException("目标轨道不存在");
            if (source!.Kind != target.Kind)
                throw new InvalidOperationException("视频剪辑只能放到视频轨，音频剪辑只能放到音频轨");
            resolved.Add((clip, source, target, Math.Max(0, move.NewStartUs)));
        }

        using var edit = BeginEdit("移动剪辑");
        foreach (var (clip, source, target, start) in resolved)
        {
            if (!ReferenceEquals(source, target))
            {
                source.Clips.Remove(clip);
                target.Clips.Add(clip);
            }

            clip.StartUs = start;
        }

        foreach (var track in resolved.Select(r => r.Target).Distinct())
        {
            Sort(track);
            foreach (var clip in resolved.Where(r => ReferenceEquals(r.Target, track)).Select(r => r.Clip))
                ResolveOverlaps(track, clip.Id);
        }

        edit.Commit();
        SetSelection(resolved.Select(r => new ClipRef(r.Clip.Id, r.Target.Id)));
        return resolved.Count;
    }
    /// <summary>在播放头处分割所有选中剪辑；没有选中则返回 0。</summary>
    public int SplitSelection(long playheadUs)
    {
        var targets = SelectedClips()
            .Where(pair => playheadUs > pair.Clip.StartUs && playheadUs < pair.Clip.End)
            .ToList();
        if (targets.Count == 0) return 0;

        using var edit = BeginEdit("分割");
        var newIds = new List<ClipRef>();
        foreach (var (track, clip) in targets)
        {
            var right = new Clip
            {
                AssetId = clip.AssetId,
                Kind = clip.Kind,
                StartUs = playheadUs,
                DurationUs = clip.End - playheadUs,
                SourceInUs = clip.Kind is ClipKind.Image or ClipKind.Text ? clip.SourceInUs : clip.SourceInUs + (playheadUs - clip.StartUs),
                Name = clip.Name,
                VolumeDb = clip.VolumeDb,
                Muted = clip.Muted,
                Opacity = clip.Opacity,
                Transform = clip.Transform?.Clone(),
                Text = clip.Text?.Clone(),
                Speed = clip.Speed
            };
            clip.DurationUs = playheadUs - clip.StartUs;
            track.Clips.Add(right);
            newIds.Add(new ClipRef(right.Id, track.Id));
        }

        SortAll();
        foreach (var reference in newIds) ResolveOverlaps(Document.Tracks.First(t => t.Id == reference.TrackId), reference.ClipId);
        edit.Commit();
        SetSelection(newIds);
        return newIds.Count;
    }

    public int DeleteSelection()
    {
        var targets = SelectedClips().ToList();
        if (targets.Count == 0) return 0;
        using var edit = BeginEdit("删除");
        foreach (var (track, clip) in targets) track.Clips.Remove(clip);
        edit.Commit();
        ClearSelection();
        return targets.Count;
    }

    /// <summary>
    /// 波纹删除（A2）：删除选中剪辑并把同轨下游内容整体左移，不留空隙。
    /// 多选时同一轨道从右往左处理；全部改动在单个撤销步内（PR-MODEL §3.3）。
    /// </summary>
    public int RippleDeleteSelection()
    {
        var targets = SelectedClips().ToList();
        if (targets.Count == 0) return 0;

        using var edit = BeginEdit("波纹删除");
        foreach (var group in targets.GroupBy(pair => pair.Track))
        {
            var track = group.Key;
            foreach (var (_, clip) in group.OrderByDescending(pair => pair.Clip.StartUs))
            {
                if (!track.Clips.Remove(clip)) continue;
                var end = clip.End;
                var duration = clip.DurationUs;
                foreach (var downstream in track.Clips)
                {
                    if (downstream.StartUs >= end) downstream.StartUs -= duration;
                }
            }
        }

        SortAll();
        edit.Commit();
        ClearSelection();
        return targets.Count;
    }

    /// <summary>
    /// 插入放置（A1）：在 atUs 处切开跨越插入点的剪辑，把 atUs 及之后的剪辑整体右移
    /// incoming.DurationUs，再把 incoming 放到 atUs（PR-MODEL §3.2）。
    /// </summary>
    public int InsertAt(string trackId, Clip incoming, long atUs)
    {
        var track = Document.Tracks.FirstOrDefault(t => t.Id == trackId)
                    ?? throw new InvalidOperationException($"轨道不存在：{trackId}");
        ValidateClipForTrack(track, incoming.Kind);
        if (incoming.DurationUs <= 0) throw new InvalidOperationException("剪辑时长必须大于 0");

        using var edit = BeginEdit("插入");
        InsertAtCore(track, incoming, atUs);
        edit.Commit();
        SelectOnly(new ClipRef(incoming.Id, track.Id));
        return 1;
    }

    private static void ValidateClipForTrack(Track track, ClipKind kind)
    {
        var expected = kind == ClipKind.Audio ? TrackKind.Audio : TrackKind.Video;
        if (track.Kind != expected)
            throw new InvalidOperationException("音频剪辑只能放到音频轨，视频剪辑只能放到视频轨");
    }

    /// <summary>InsertAt 的核心：不含事务与选中，供 InsertAt 与粘贴插入共用。</summary>
    private void InsertAtCore(Track track, Clip incoming, long atUs)
    {
        atUs = Math.Max(0, atUs);
        var duration = incoming.DurationUs;

        // 1) 在 atUs 处切开跨越的剪辑，右段保持素材入点连续
        foreach (var clip in track.Clips.Where(c => c.StartUs < atUs && c.End > atUs).ToList())
        {
            var right = Clone(clip);
            right.StartUs = atUs;
            right.DurationUs = clip.End - atUs;
            if (clip.Kind is ClipKind.Video or ClipKind.Audio) right.SourceInUs = clip.SourceInUs + (atUs - clip.StartUs);
            clip.DurationUs = atUs - clip.StartUs;
            track.Clips.Add(right);
        }

        // 2) 插入点及之后的剪辑（含刚切出的右段）整体右移
        foreach (var clip in track.Clips.Where(c => c.StartUs >= atUs).ToList())
            clip.StartUs += duration;

        // 3) 放入新剪辑
        incoming.StartUs = atUs;
        track.Clips.Add(incoming);
        Sort(track);
    }
    // ---------- 剪贴板（SPEC §2 编辑菜单 / §3.2 快捷键） ----------

    public sealed record ClipPayload(Clip Clip, string TrackId);

    private readonly List<ClipPayload> _clipboard = new();

    public bool HasClipboard => _clipboard.Count > 0;

    /// <summary>复制选中剪辑（保留轨道与相对位置）。</summary>
    public int CopySelection()
    {
        _clipboard.Clear();
        foreach (var (track, clip) in SelectedClips())
            _clipboard.Add(new ClipPayload(Clone(clip), track.Id));
        return _clipboard.Count;
    }

    /// <summary>剪切：复制后删除，只产生一条撤销记录。</summary>
    public int CutSelection()
    {
        var targets = SelectedClips().ToList();
        if (targets.Count == 0) return 0;
        _clipboard.Clear();
        foreach (var (track, clip) in targets)
            _clipboard.Add(new ClipPayload(Clone(clip), track.Id));
        DeleteSelection();
        return targets.Count;
    }

    /// <summary>
    /// 粘贴到播放头：优先原轨道，其次同类型首条轨道。
    /// insert=false 按覆盖处理；insert=true 为插入粘贴（Ctrl+Shift+V，PR-MODEL §3.2），
    /// 整体后移插入点之后的剪辑。
    /// </summary>
    public int PasteAt(long playheadUs, bool insert = false)
    {
        if (_clipboard.Count == 0) return 0;
        var minStart = _clipboard.Min(p => p.Clip.StartUs);
        var pasted = new List<ClipRef>();
        using var edit = BeginEdit(insert ? "粘贴插入" : "粘贴");
        var ordered = insert
            ? _clipboard.OrderBy(p => p.Clip.StartUs)
                .ThenBy(p => p.Clip.Kind == ClipKind.Audio ? 1 : 0).ToList()
            : _clipboard;
        foreach (var payload in ordered)
        {
            var wantKind = payload.Clip.Kind == ClipKind.Audio ? TrackKind.Audio : TrackKind.Video;
            // A7：插入粘贴落目标轨；普通粘贴仍按原轨道、其次同类型首条轨道。
            var track = insert
                ? TargetTrack(wantKind)
                : Document.Tracks.FirstOrDefault(t => t.Id == payload.TrackId)
                  ?? Document.Tracks.FirstOrDefault(t => t.Kind == wantKind);
            if (track is null) continue;
            var clip = Clone(payload.Clip);
            var start = Math.Max(0, playheadUs + (payload.Clip.StartUs - minStart));
            if (insert)
            {
                ValidateClipForTrack(track, clip.Kind);
                InsertAtCore(track, clip, start);
            }
            else
            {
                clip.StartUs = start;
                track.Clips.Add(clip);
                ResolveOverlaps(track, clip.Id);
            }

            pasted.Add(new ClipRef(clip.Id, track.Id));
        }

        if (pasted.Count == 0) return 0;
        SortAll();
        edit.Commit();
        SetSelection(pasted);
        return pasted.Count;
    }

    private static Clip Clone(Clip clip) => new()
    {
        AssetId = clip.AssetId,
        Kind = clip.Kind,
        StartUs = clip.StartUs,
        DurationUs = clip.DurationUs,
        SourceInUs = clip.SourceInUs,
        Name = clip.Name,
        VolumeDb = clip.VolumeDb,
        Muted = clip.Muted,
        Opacity = clip.Opacity,
        Speed = clip.Speed,
        DetachedFrom = clip.DetachedFrom,
        OriginClipId = clip.OriginClipId,
        AudioDetached = clip.AudioDetached,
        Transform = clip.Transform?.Clone(),
        Text = clip.Text?.Clone()
    };

    // ---------------- v0.2.0：变换 / 文字 / 复制 ----------------

    /// <summary>实时调整变换（拖动预览手柄时用）：不入撤销栈，由松手时统一记录。</summary>
    public void SetTransformLive(string clipId, TransformState transform)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        clip.Transform = transform.Clone();
        clip.Transform.Clamp();
        IsDirty = true;
        MarkChanged(dirty: true);
    }

    public void SetTransform(string clipId, TransformState transform)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        using var edit = BeginEdit("调整变换");
        clip.Transform = transform.Clone();
        clip.Transform.Clamp();
        edit.Commit();
    }

    public void SetTextLive(string clipId, TextState text)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        clip.Text = text.Clone();
        clip.Text.Clamp();
        clip.Name = FirstTextLine(clip.Text.Content, clip.Text.FontSize.ToString("0"));
        IsDirty = true;
        MarkChanged(dirty: true);
    }

    public void SetText(string clipId, TextState text)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        using var edit = BeginEdit("编辑文字");
        clip.Text = text.Clone();
        clip.Text.Clamp();
        clip.Name = FirstTextLine(clip.Text.Content, clip.Text.FontSize.ToString("0"));
        edit.Commit();
    }

    /// <summary>新建文字图层：放到最上面的视频轨，开始于给定时间，默认 5 秒。</summary>
    public Clip AddText(long startUs, string? content = null)
    {
        var track = Document.Tracks.Where(t => t.Kind == TrackKind.Video).OrderByDescending(t => t.Index).FirstOrDefault();
        if (track is null) track = CreateTrack(TrackKind.Video);
        var text = new TextState();
        if (!string.IsNullOrWhiteSpace(content)) text.Content = content;
        var clip = new Clip
        {
            Kind = ClipKind.Text,
            Name = FirstTextLine(text.Content, text.FontSize.ToString("0")),
            StartUs = Math.Max(0, startUs),
            DurationUs = 5_000_000,
            Text = text,
            Transform = TransformState.Center(Document.Sequence.Width, Document.Sequence.Height)
        };
        AddClip(track.Id, clip);
        return clip;
    }

    /// <summary>复制选中剪辑：副本紧跟各自原剪辑之后（同轨），一次撤销；返回副本数。</summary>
    public int DuplicateSelection()
    {
        var targets = SelectedClips().ToList();
        if (targets.Count == 0) return 0;
        using var edit = BeginEdit("复制剪辑");
        var copies = new List<ClipRef>();
        foreach (var (track, clip) in targets)
        {
            var copy = Clone(clip);
            copy.Id = Ids.New("clp");
            copy.StartUs = clip.End;
            copy.Name = clip.Name;
            track.Clips.Add(copy);
            copies.Add(new ClipRef(copy.Id, track.Id));
        }

        SortAll();
        foreach (var reference in copies)
            ResolveOverlaps(Document.Tracks.First(t => t.Id == reference.TrackId), reference.ClipId);
        edit.Commit();
        SetSelection(copies);
        return copies.Count;
    }

    private static string FirstTextLine(string? content, string fallback)
    {
        var line = (content ?? "").Split('\n').Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0);
        if (string.IsNullOrEmpty(line)) return "文字";
        return line.Length <= 24 ? line : line[..24];
    }

    public void SetMuted(string clipId, bool muted)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        using var edit = BeginEdit(muted ? "静音" : "取消静音");
        clip.Muted = muted;
        edit.Commit();
    }

    public void SetOpacity(string clipId, double opacity)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        using var edit = BeginEdit("调整不透明度");
        clip.Opacity = Math.Clamp(opacity, 0, 1);
        edit.Commit();
    }

    /// <summary>拖动音量滑块时的实时修改：不入撤销栈，由松手时统一记一次。</summary>
    public void SetVolumeLive(string clipId, double db)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        clip.VolumeDb = ClipVolume.Clamp(db);
        IsDirty = true;
        MarkChanged(dirty: true);
    }

    public void SetVolume(string clipId, double db)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        using var edit = BeginEdit("调整音量");
        clip.VolumeDb = ClipVolume.Clamp(db);
        edit.Commit();
    }

    /// <summary>序列入点（SPEC：剪辑 → 设置入点，快捷键 I）。吸附到帧并限制在序列范围内。</summary>
    public void SetInPoint(long us)
    {
        var seq = Document.Sequence;
        var value = SnapToFrame(us);
        if (seq.InPointUs == value) return;
        using var edit = BeginEdit("设置入点");
        if (seq.OutPointUs is { } outUs && outUs <= value) seq.OutPointUs = null;
        seq.InPointUs = value;
        edit.Commit();
    }

    /// <summary>序列出点（SPEC：剪辑 → 设置出点，快捷键 O）。</summary>
    public void SetOutPoint(long us)
    {
        var seq = Document.Sequence;
        var value = SnapToFrame(us);
        if (seq.OutPointUs == value) return;
        using var edit = BeginEdit("设置出点");
        if (seq.InPointUs is { } inUs && inUs >= value) seq.InPointUs = null;
        seq.OutPointUs = value;
        edit.Commit();
    }

    /// <summary>清除入点/出点（SPEC：Ctrl+Shift+I / O / X）。一次撤销恢复。</summary>
    public void ClearInOut(bool clearIn = true, bool clearOut = true)
    {
        var seq = Document.Sequence;
        var nextIn = clearIn ? null : seq.InPointUs;
        var nextOut = clearOut ? null : seq.OutPointUs;
        if (nextIn == seq.InPointUs && nextOut == seq.OutPointUs) return;
        using var edit = BeginEdit("清除入出点");
        seq.InPointUs = nextIn;
        seq.OutPointUs = nextOut;
        edit.Commit();
    }

    private long SnapToFrame(long us)
    {
        var frame = Document.FrameRate.FrameDurationUs;
        var snapped = Math.Max(0, us - us % frame);
        var end = Document.SequenceEndUs;
        return end > 0 ? Math.Min(snapped, end) : snapped;
    }

    /// <summary>供 UI 在拖动开始前抓一份快照，松手时补记一条撤销记录。</summary>
    public string CaptureState() => TakeSnapshot();

    public void RecordUndoSnapshot(string beforeJson)
    {
        _undo.Push(beforeJson);
        _lastUndoLabel = null;
        IsDirty = true;
        RaiseUndoState();
    }

    /// <summary>
    /// 音频分离：视频剪辑保留画面、声音改为独立音频剪辑，落到同序号音轨（V1→A1）。
    /// 一次撤销同时恢复两边（SPEC M5 / T4-④）。
    /// </summary>
    public Clip? DetachAudio(string clipId)
    {
        var clip = FindClip(clipId, out var sourceTrack) ?? throw new InvalidOperationException("剪辑不存在");
        if (clip.Kind != ClipKind.Video) return null;
        if (clip.AudioDetached) return null;
        var asset = Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        if (asset?.HasAudio != true) return null;

        var target = Document.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio && t.Index == sourceTrack!.Index)
                     ?? Document.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio);
        if (target is null) return null;

        using var edit = BeginEdit("音频分离");
        clip.AudioDetached = true;
        clip.Muted = true; // 分离后原视频静音（属性面板显示静音）
        var audio = new Clip
        {
            AssetId = clip.AssetId,
            Kind = ClipKind.Audio,
            StartUs = clip.StartUs,
            DurationUs = clip.DurationUs,
            SourceInUs = clip.SourceInUs,
            Name = clip.Name,
            VolumeDb = clip.VolumeDb,
            Speed = clip.Speed,
            DetachedFrom = clip.Id,
            OriginClipId = clip.OriginClipId
        };
        target.Clips.Add(audio);
        Sort(target);
        ResolveOverlaps(target, audio.Id);
        edit.Commit();
        SelectOnly(new ClipRef(audio.Id, target.Id));
        return audio;
    }

    // ======== v0.9.0：PR 编辑模型 A 级（A7 目标轨 / A9 空隙 / A6 逐帧 / A5 QWE / A3 Roll / A4 Slip·Slide / A10 Speed） ========

    private const long Unlimited = long.MaxValue / 4;

    private static double SafeSpeed(Clip clip) => clip.Speed > 0.01 ? clip.Speed : 1;

    /// <summary>A10 通用的最大出点：媒体按「剩余素材 ÷ Speed」换算，图片/文字不受素材限制。</summary>
    private long MaxClipEndUs(Clip clip)
    {
        if (clip.Kind is ClipKind.Image or ClipKind.Text) return Unlimited;
        var asset = Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        if (asset is null || asset.DurationUs <= 0) return Unlimited;
        var remaining = Math.Max(0, asset.DurationUs - clip.SourceInUs);
        return clip.StartUs + (long)Math.Floor(remaining / SafeSpeed(clip));
    }

    // ---------- A7 轨道目标 ----------

    /// <summary>当前目标轨（编号 = Timeline.TargetVideo/TargetAudio）；目标号不存在时回退到编号最小的同类轨。</summary>
    public Track? TargetTrack(TrackKind kind)
    {
        var index = kind == TrackKind.Video ? Document.Timeline.TargetVideo : Document.Timeline.TargetAudio;
        return Document.Tracks.FirstOrDefault(t => t.Kind == kind && t.Index == index)
               ?? Document.Tracks.Where(t => t.Kind == kind).OrderBy(t => t.Index).FirstOrDefault();
    }

    /// <summary>点轨道头目标灯：把某条轨设为该类型的目标轨（可撤销，一个撤销步）。返回是否发生变化。</summary>
    public bool SetTarget(TrackKind kind, int index)
    {
        var track = Document.Tracks.FirstOrDefault(t => t.Kind == kind && t.Index == index);
        if (track is null) return false;
        var current = kind == TrackKind.Video ? Document.Timeline.TargetVideo : Document.Timeline.TargetAudio;
        if (current == index) return false;
        using var edit = BeginEdit("切换目标轨");
        if (kind == TrackKind.Video) Document.Timeline.TargetVideo = index;
        else Document.Timeline.TargetAudio = index;
        edit.Commit();
        return true;
    }

    /// <summary>两类目标轨（视频 + 音频，去重），Q/W/E 作用范围。</summary>
    private List<Track> TargetTracks()
    {
        var list = new List<Track>();
        foreach (var kind in new[] { TrackKind.Video, TrackKind.Audio })
        {
            var track = TargetTrack(kind);
            if (track is not null && !list.Contains(track)) list.Add(track);
        }

        return list;
    }

    // ---------- A9 空隙 ----------

    /// <summary>序列空隙（A9）：[0, SequenceEnd) 内所有轨道都没有剪辑的区间，按起点升序。</summary>
    public List<(long StartUs, long EndUs)> Gaps()
    {
        var intervals = Document.Tracks
            .SelectMany(t => t.Clips)
            .Where(c => c.DurationUs > 0)
            .Select(c => (Start: c.StartUs, End: c.End))
            .OrderBy(x => x.Start)
            .ToList();
        var gaps = new List<(long StartUs, long EndUs)>();
        long cursor = 0;
        foreach (var (start, end) in intervals)
        {
            if (start > cursor) gaps.Add((cursor, start));
            if (end > cursor) cursor = end;
        }

        return gaps;
    }

    /// <summary>播放头右侧最近空隙的起点；播放头已在空隙内时取下一段空隙；没有返回 null。</summary>
    public long? FindNextGap(long fromUs)
    {
        foreach (var (start, _) in Gaps())
            if (start > fromUs) return start;
        return null;
    }

    /// <summary>播放头左侧最近空隙的起点（要求该空隙在播放头之前结束）；没有返回 null。</summary>
    public long? FindPrevGap(long fromUs)
    {
        var gaps = Gaps();
        for (var i = gaps.Count - 1; i >= 0; i--)
        {
            if (gaps[i].StartUs < fromUs && gaps[i].EndUs <= fromUs) return gaps[i].StartUs;
        }

        return null;
    }

    // ---------- A6 逐帧修剪（带波纹） ----------

    /// <summary>
    /// 波纹修剪出点（A6）：deltaUs &gt; 0 延长、&lt; 0 缩短；同轨原出点及之后的剪辑整体平移同样的量。
    /// 素材上限按「剩余素材 ÷ Speed」计算；返回是否有变化。
    /// </summary>
    public bool RippleTrimEnd(string clipId, long deltaUs)
    {
        var clip = FindClip(clipId, out var track) ?? throw new InvalidOperationException("剪辑不存在");
        var frame = Document.FrameRate.FrameDurationUs;
        var oldEnd = clip.End;
        var minEnd = clip.StartUs + frame;
        var maxEnd = Math.Max(minEnd, MaxClipEndUs(clip));
        var newEnd = Math.Clamp(oldEnd + deltaUs, minEnd, maxEnd);
        var realDelta = newEnd - oldEnd;
        if (realDelta == 0) return false;
        using var edit = BeginEdit("逐帧修剪出点");
        clip.DurationUs = newEnd - clip.StartUs;
        foreach (var other in track!.Clips.Where(c => c != clip && c.StartUs >= oldEnd)) other.StartUs += realDelta;
        Sort(track);
        edit.Commit();
        return true;
    }

    /// <summary>
    /// 波纹修剪入点（A6）：剪辑锚在时间线原位（StartUs 不变），入点随 deltaUs 移动
    /// （&gt; 0 向右收、&lt; 0 向左放），时长 = 旧时长 − deltaUs，同轨下游整体左/右移 deltaUs。
    /// 返回是否有变化。
    /// </summary>
    public bool RippleTrimStart(string clipId, long deltaUs)
    {
        var clip = FindClip(clipId, out var track) ?? throw new InvalidOperationException("剪辑不存在");
        var frame = Document.FrameRate.FrameDurationUs;
        var oldDuration = clip.DurationUs;
        var maxDelta = oldDuration - frame;
        var minDelta = -maxDelta;
        if (clip.Kind is ClipKind.Video or ClipKind.Audio)
        {
            var back = (long)Math.Floor(clip.SourceInUs / SafeSpeed(clip));
            minDelta = Math.Max(minDelta, -back);
        }

        var realDelta = Math.Clamp(deltaUs, minDelta, maxDelta);
        if (realDelta == 0) return false;
        var oldEnd = clip.End;
        using var edit = BeginEdit("逐帧修剪入点");
        if (clip.Kind is ClipKind.Video or ClipKind.Audio)
            clip.SourceInUs = Math.Max(0, clip.SourceInUs + (long)Math.Round(realDelta * SafeSpeed(clip)));
        clip.DurationUs = oldDuration - realDelta;
        foreach (var other in track!.Clips.Where(c => c != clip && c.StartUs >= oldEnd)) other.StartUs -= realDelta;
        Sort(track);
        edit.Commit();
        return true;
    }

    // ---------- A5 Q / W / E ----------

    /// <summary>
    /// Q 波纹修剪「上一编辑点」到播放头：
    /// 播放头落在剪辑内部 → 把该剪辑的入点波纹裁到播放头（Start 锚定、源入点前移、下游左移）；
    /// 播放头在空隙里 → 把左侧最近剪辑的出点延长/缩短到播放头，下游同量平移。
    /// 作用于视频目标轨与音频目标轨。返回是否有变化。
    /// </summary>
    public bool RippleTrimPrevEditToPlayhead()
    {
        var playhead = Document.Timeline.PlayheadUs;
        var frame = Document.FrameRate.FrameDurationUs;
        var plans = new List<(Track Track, Clip Clip, bool TrimIn, long Value)>();
        foreach (var track in TargetTracks())
        {
            if (track.Clips.Count == 0) continue;
            var clip = track.Clips.LastOrDefault(c => c.StartUs < playhead);
            if (clip is null) continue;
            if (playhead < clip.End)
            {
                // 播放头在剪辑内部：裁头
                var delta = playhead - clip.StartUs;
                if (delta < frame || delta >= clip.DurationUs) continue;
                plans.Add((track, clip, true, delta));
            }
            else
            {
                // 播放头在此剪辑之后的空隙/后面：修它的出点
                var newEnd = Math.Min(playhead, Math.Max(clip.StartUs + frame, MaxClipEndUs(clip)));
                if (newEnd == clip.End || newEnd - clip.StartUs < frame) continue;
                plans.Add((track, clip, false, newEnd));
            }
        }

        if (plans.Count == 0) return false;
        using var edit = BeginEdit("波纹修剪上一编辑点");
        foreach (var (track, clip, trimIn, value) in plans)
        {
            var oldEnd = clip.End;
            if (trimIn)
            {
                clip.DurationUs -= value;
                if (clip.Kind is ClipKind.Video or ClipKind.Audio)
                    clip.SourceInUs += (long)Math.Round(value * SafeSpeed(clip));
                foreach (var other in track.Clips.Where(c => c != clip && c.StartUs >= oldEnd)) other.StartUs -= value;
            }
            else
            {
                var delta = value - oldEnd;
                clip.DurationUs = value - clip.StartUs;
                foreach (var other in track.Clips.Where(c => c != clip && c.StartUs >= oldEnd)) other.StartUs += delta;
            }

            Sort(track);
        }

        edit.Commit();
        return true;
    }

    /// <summary>
    /// W 波纹修剪「下一编辑点」到播放头：
    /// 播放头落在剪辑内部 → 把该剪辑的出点波纹裁到播放头（下游左移）；
    /// 播放头在空隙里 → 把右侧下一剪辑的起点（与前一条不重叠、不越过素材头）移到播放头，后续同移。
    /// 返回是否有变化。
    /// </summary>
    public bool RippleTrimNextEditToPlayhead()
    {
        var playhead = Document.Timeline.PlayheadUs;
        var frame = Document.FrameRate.FrameDurationUs;
        var plans = new List<(Track Track, Clip Clip, bool CutOut, long Value)>();
        foreach (var track in TargetTracks())
        {
            if (track.Clips.Count == 0) continue;
            var inside = track.Clips.LastOrDefault(c => c.StartUs < playhead);
            if (inside is not null && playhead < inside.End)
            {
                // 播放头在剪辑内部：裁尾
                if (playhead - inside.StartUs < frame) continue;
                plans.Add((track, inside, true, playhead));
                continue;
            }

            var next = track.Clips.FirstOrDefault(c => c.StartUs > playhead);
            if (next is null) continue;
            var prevEnd = track.Clips.Where(c => c != next && c.End <= next.StartUs).Select(c => c.End).DefaultIfEmpty(0).Max();
            var newStart = Math.Max(playhead, prevEnd);
            if (next.Kind is ClipKind.Video or ClipKind.Audio)
                newStart = Math.Max(newStart, next.StartUs - (long)Math.Floor(next.SourceInUs / SafeSpeed(next)));
            if (newStart >= next.StartUs) continue;
            plans.Add((track, next, false, newStart));
        }

        if (plans.Count == 0) return false;
        using var edit = BeginEdit("波纹修剪下一编辑点");
        foreach (var (track, clip, cutOut, value) in plans)
        {
            if (cutOut)
            {
                var oldEnd = clip.End;
                var delta = value - oldEnd;
                if (delta == 0) continue;
                clip.DurationUs = value - clip.StartUs;
                foreach (var other in track.Clips.Where(c => c != clip && c.StartUs >= oldEnd)) other.StartUs += delta;
            }
            else
            {
                var delta = value - clip.StartUs;
                if (delta == 0) continue;
                if (clip.Kind is ClipKind.Video or ClipKind.Audio)
                    clip.SourceInUs = Math.Max(0, clip.SourceInUs + (long)Math.Round(delta * SafeSpeed(clip)));
                foreach (var other in track.Clips.Where(c => c.StartUs >= clip.StartUs)) other.StartUs += delta;
            }

            Sort(track);
        }

        edit.Commit();
        return true;
    }

    /// <summary>E：把选中剪辑朝播放头方向延长/缩短（跨越其它剪辑时按覆盖处理，不做波纹）。返回变动的剪辑数。</summary>
    public int ExtendSelectedToPlayhead()
    {
        var playhead = Document.Timeline.PlayheadUs;
        var targets = SelectedClips().ToList();
        if (targets.Count == 0) return 0;
        var frame = Document.FrameRate.FrameDurationUs;
        var plans = new List<(Track Track, Clip Clip, long NewStart, long NewDuration, long NewSourceIn)>();
        foreach (var (track, clip) in targets)
        {
            if (playhead > clip.StartUs)
            {
                var maxEnd = MaxClipEndUs(clip);
                var newEnd = Math.Min(playhead, maxEnd);
                if (newEnd - clip.StartUs < frame) newEnd = Math.Min(maxEnd, clip.StartUs + frame);
                if (newEnd <= clip.StartUs) continue;
                if (newEnd == clip.End) continue;
                plans.Add((track, clip, clip.StartUs, newEnd - clip.StartUs, clip.SourceInUs));
            }
            else if (playhead < clip.StartUs)
            {
                var back = clip.StartUs - playhead;
                var sourceIn = clip.SourceInUs;
                if (clip.Kind is ClipKind.Video or ClipKind.Audio)
                {
                    var maxBack = (long)Math.Floor(clip.SourceInUs / SafeSpeed(clip));
                    back = Math.Min(back, maxBack);
                    sourceIn = clip.SourceInUs - (long)Math.Round(back * SafeSpeed(clip));
                }

                if (back <= 0) continue;
                var newStart = clip.StartUs - back;
                plans.Add((track, clip, newStart, clip.End - newStart, Math.Max(0, sourceIn)));
            }
        }

        if (plans.Count == 0) return 0;
        using var edit = BeginEdit("扩展到播放头");
        foreach (var (track, clip, newStart, newDuration, newSourceIn) in plans)
        {
            clip.StartUs = newStart;
            clip.DurationUs = newDuration;
            clip.SourceInUs = newSourceIn;
            ResolveOverlaps(track, clip.Id);
        }

        SortAll();
        edit.Commit();
        return plans.Count;
    }

    // ---------- A3 滚动修剪 / A4 滑移 · 滑动 ----------

    /// <summary>
    /// 滚动修剪（A3）：交界 A.End == B.Start == editPointUs 两侧一起动，总时长不变：
    /// A 出点 +delta、B 入点 +delta（B.SourceIn += delta、B.Duration -= delta）。
    /// 夹取：A 不超素材尾且 ≥1 帧，B 不越过素材头、不 < 1 帧。返回是否有变化。
    /// </summary>
    public bool RollAt(string trackId, long editPointUs, long deltaUs)
    {
        var track = Document.Tracks.FirstOrDefault(t => t.Id == trackId);
        if (track is null) return false;
        var a = track.Clips.FirstOrDefault(c => c.End == editPointUs);
        var b = track.Clips.FirstOrDefault(c => c.StartUs == editPointUs);
        if (a is null || b is null || ReferenceEquals(a, b)) return false;
        var frame = Document.FrameRate.FrameDurationUs;
        long minDelta = frame - a.DurationUs;
        long maxDelta = b.DurationUs - frame;
        var maxEndA = MaxClipEndUs(a);
        if (maxEndA < Unlimited) maxDelta = Math.Min(maxDelta, maxEndA - a.End);
        if (b.Kind is ClipKind.Video or ClipKind.Audio)
            minDelta = Math.Max(minDelta, -(long)Math.Floor(b.SourceInUs / SafeSpeed(b)));
        deltaUs = Math.Clamp(deltaUs, minDelta, maxDelta);
        if (deltaUs == 0) return false;

        using var edit = BeginEdit("滚动修剪");
        a.DurationUs += deltaUs;
        b.StartUs += deltaUs;
        if (b.Kind is ClipKind.Video or ClipKind.Audio)
            b.SourceInUs = Math.Max(0, b.SourceInUs + (long)Math.Round(deltaUs * SafeSpeed(b)));
        b.DurationUs -= deltaUs;
        Sort(track);
        edit.Commit();
        return true;
    }

    /// <summary>滑移（A4 Slip）：只改素材入点 SourceIn += deltaUs；剪辑位置与时长不变。夹取 [0, asset.Duration - 本剪辑素材跨度]。</summary>
    public bool Slip(string clipId, long deltaUs)
    {
        var clip = FindClip(clipId, out _) ?? throw new InvalidOperationException("剪辑不存在");
        if (clip.Kind is not (ClipKind.Video or ClipKind.Audio)) return false;
        var asset = Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        if (asset is null || asset.DurationUs <= 0) return false;
        var span = clip.SourceSpanUs;
        var maxIn = Math.Max(0, asset.DurationUs - span);
        var target = Math.Clamp(clip.SourceInUs + deltaUs, 0, maxIn);
        if (target == clip.SourceInUs) return false;
        using var edit = BeginEdit("滑移");
        clip.SourceInUs = target;
        edit.Commit();
        return true;
    }

    /// <summary>
    /// 滑动（A4 Slide）：剪辑在时间线上移动 deltaUs（素材入点不变），
    /// 左邻出点 / 右邻入点跟着伸缩；要求左右邻都紧贴着该剪辑（无空隙）。返回是否有变化。
    /// </summary>
    public bool Slide(string clipId, long deltaUs)
    {
        var clip = FindClip(clipId, out var track) ?? throw new InvalidOperationException("剪辑不存在");
        var left = track!.Clips.FirstOrDefault(c => c != clip && c.End == clip.StartUs);
        var right = track.Clips.FirstOrDefault(c => c != clip && c.StartUs == clip.End);
        if (left is null || right is null) return false;
        var frame = Document.FrameRate.FrameDurationUs;
        long minDelta = frame - left.DurationUs; // 左邻至少留 1 帧
        long maxDelta = right.DurationUs - frame; // 右邻至少留 1 帧
        var maxEndLeft = MaxClipEndUs(left);
        if (maxEndLeft < Unlimited) maxDelta = Math.Min(maxDelta, maxEndLeft - left.End);
        if (right.Kind is ClipKind.Video or ClipKind.Audio)
            minDelta = Math.Max(minDelta, -(long)Math.Floor(right.SourceInUs / SafeSpeed(right)));
        deltaUs = Math.Clamp(deltaUs, minDelta, maxDelta);
        if (deltaUs == 0) return false;

        using var edit = BeginEdit("滑动");
        clip.StartUs += deltaUs;
        left.DurationUs = clip.StartUs - left.StartUs;
        right.StartUs = clip.End;
        if (right.Kind is ClipKind.Video or ClipKind.Audio)
            right.SourceInUs = Math.Max(0, right.SourceInUs + (long)Math.Round(deltaUs * SafeSpeed(right)));
        right.DurationUs -= deltaUs;
        Sort(track);
        edit.Commit();
        return true;
    }

    // ---------------- 撤销 / 重做 / 保存 ----------------

    public bool Undo()
    {
        var snapshot = _undo.Undo(TakeSnapshot());
        if (snapshot is null) return false;
        _lastUndoLabel = null;
        ApplySnapshot(snapshot);
        ClearSelection();
        MarkChanged(dirty: true);
        RaiseUndoState();
        return true;
    }

    public bool Redo()
    {
        var snapshot = _undo.Redo(TakeSnapshot());
        if (snapshot is null) return false;
        _lastUndoLabel = null;
        ApplySnapshot(snapshot);
        ClearSelection();
        MarkChanged(dirty: true);
        RaiseUndoState();
        return true;
    }

    public void MarkSaved(string? path = null)
    {
        if (path is not null) FilePath = path;
        IsDirty = false;
        MarkChanged(dirty: false);
    }

    public void MarkSavedWithoutEvent(string? path = null)
    {
        if (path is not null) FilePath = path;
        IsDirty = false;
    }

    /// <summary>
    /// 开始一次编辑事务（A8）。可嵌套：只有最外层提交时才写撤销栈与发事件。
    /// coalesceWithPrevious=true 且标签与上一次提交相同、中间没有撤销/重做/其他编辑时，
    /// 复用上一次的快照（拖动过程中的连续微调只保留第一个快照，PR-MODEL §7）。
    /// </summary>
    public EditScope BeginEdit(string label, bool coalesceWithPrevious = false)
    {
        var root = _editDepth == 0;
        if (root)
        {
            _rootLabel = label;
            _rootCoalesce = coalesceWithPrevious;
            _rootBefore = TakeSnapshot();
        }

        _editDepth++;
        return new EditScope(this, root);
    }

    private void EndEdit(bool root, bool committed)
    {
        if (!root)
        {
            _editDepth = Math.Max(0, _editDepth - 1);
            return;
        }

        var label = _rootLabel ?? string.Empty;
        var coalesce = _rootCoalesce;
        var before = _rootBefore;
        _rootLabel = null;
        _rootCoalesce = false;
        _rootBefore = null;
        _editDepth = 0;

        if (!committed)
        {
            // 异常或未提交：回滚到事务前，撤销栈不记录，保证文档一致
            if (before is not null) ApplySnapshot(before);
            MarkChanged(dirty: false);
            RaiseUndoState();
            return;
        }

        if (coalesce && _lastUndoLabel == label && _undo.CanUndo)
        {
            // 合并：保留首个快照，但新编辑仍要清空重做栈
            _undo.ClearRedo();
        }
        else
        {
            _undo.Push(before ?? TakeSnapshot());
            _lastUndoLabel = label;
        }

        IsDirty = true;
        MarkChanged(dirty: true);
        RaiseUndoState();
    }

    public sealed class EditScope : IDisposable
    {
        private readonly EditSession _session;
        private readonly bool _root;
        private bool _done;

        public EditScope(EditSession session, bool root)
        {
            _session = session;
            _root = root;
        }

        public void Commit()
        {
            if (_done) return;
            _done = true;
            _session.EndEdit(_root, committed: true);
        }

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            _session.EndEdit(_root, committed: false);
        }
    }

    private string TakeSnapshot()
    {
        var payload = new SnapshotPayload
        {
            Tracks = Document.Tracks,
            Timeline = Document.Timeline,
            Sequence = Document.Sequence
        };
        return JsonSerializer.Serialize(payload, SnapshotOptions);
    }

    private void ApplySnapshot(string json)
    {
        var payload = JsonSerializer.Deserialize<SnapshotPayload>(json, SnapshotOptions)
                      ?? throw new InvalidOperationException("撤销快照损坏");
        Document.Tracks = payload.Tracks ?? new List<Track>();
        Document.Timeline = payload.Timeline ?? new TimelineState();
        if (payload.Sequence is not null) Document.Sequence = payload.Sequence;
        foreach (var track in Document.Tracks) track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
    }

    private sealed class SnapshotPayload
    {
        public List<Track>? Tracks { get; set; }
        public TimelineState? Timeline { get; set; }
        public SequenceSettings? Sequence { get; set; }
    }

    // ---------------- 内部 ----------------

    private void MarkChanged(bool dirty)
    {
        if (dirty) IsDirty = true;
        if (_mutating) return;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseUndoState() => UndoStateChanged?.Invoke(this, EventArgs.Empty);

    private void SortAll()
    {
        foreach (var track in Document.Tracks) Sort(track);
    }

    private static void Sort(Track track) => track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));

    /// <summary>同轨重叠：保留 movedClipId，其余剪辑被覆盖部分裁掉；完全被覆盖则删除（SPEC §5.2）。</summary>
    private void ResolveOverlaps(Track track, string movedClipId)
    {
        var moved = track.Clips.FirstOrDefault(c => c.Id == movedClipId);
        if (moved is null) return;
        foreach (var other in track.Clips.Where(c => c.Id != movedClipId).ToList())
        {
            if (other.End <= moved.StartUs || other.StartUs >= moved.End) continue;
            if (other.StartUs >= moved.StartUs && other.End <= moved.End)
            {
                track.Clips.Remove(other);
                _selected.RemoveAll(r => r.ClipId == other.Id);
                continue;
            }

            if (other.StartUs < moved.StartUs)
            {
                other.DurationUs = moved.StartUs - other.StartUs;
            }
            else
            {
                var delta = moved.End - other.StartUs;
                other.StartUs = moved.End;
                other.DurationUs -= delta;
        if (other.Kind is ClipKind.Video or ClipKind.Audio) other.SourceInUs += delta;
                if (other.DurationUs < 1) track.Clips.Remove(other);
            }
        }

        Sort(track);
    }

    public void RaiseChanged()
    {
        _mutating = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 非 16:9 素材适配（v0.2.1）：项目还没有任何剪辑、素材箱里也还没有画面素材时，
    /// 把序列规格（宽高 + 帧率）匹配到这个首个画面素材 —— 与 PR「从素材新建序列」一致；
    /// 一旦有剪辑或已有其它画面素材就不再改动（SPEC D02：有剪辑后序列规格锁定）。
    /// 之后导入的不同画幅素材仍按等比适配、居中留黑。
    /// </summary>
    public bool AdaptSequenceToAsset(Asset? asset)
    {
        if (asset is null || asset.Kind is not (AssetKind.Video or AssetKind.Image)) return false;
        if (asset.Width is not > 0 || asset.Height is not > 0) return false;
        if (Document.Tracks.Any(t => t.Clips.Count > 0)) return false;
        if (Document.Assets.Any(a => !ReferenceEquals(a, asset) && a.Kind is AssetKind.Video or AssetKind.Image
                                      && a.Width is > 0 && a.Height is > 0)) return false;

        var seq = Document.Sequence;
        var changed = false;
        var w = asset.Width!.Value;
        var h = asset.Height!.Value;
        if (seq.Width != w || seq.Height != h)
        {
            seq.Width = w;
            seq.Height = h;
            changed = true;
        }

        var rawFpsNum = asset.FpsNum ?? 0;
        var rawFpsDen = asset.FpsDen ?? 0;
        if (rawFpsNum > 0 && rawFpsDen > 0)
        {
            var g = Gcd(rawFpsNum, rawFpsDen);
            var fn = rawFpsNum / g;
            var fd = rawFpsDen / g;
            if (fn / (double)fd is >= 1 and <= 240 && (seq.FpsNum != fn || seq.FpsDen != fd))
            {
                seq.FpsNum = fn;
                seq.FpsDen = fd;
                changed = true;
            }
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return Math.Abs(a);
    }
}
