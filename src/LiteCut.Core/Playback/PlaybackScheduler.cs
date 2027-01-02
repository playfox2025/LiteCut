namespace LiteCut.Core.Playback;

/// <summary>调度器输入：一个图层（视频轨）当前的帧时间戳队列（按到达顺序，正常为 PTS 升序）。</summary>
public sealed class SchedulerLayerInput
{
    public required string LayerKey { get; init; }
    public required IReadOnlyList<FrameStamp> Queue { get; init; }
    /// <summary>半个展示帧时长（session µs）：候选帧允许比 now 早半个帧以内。</summary>
    public long HalfFrameUs { get; init; }
}

/// <summary>一次调度步对单个图层给出的结果。</summary>
public sealed class LayerTickResult
{
    public required string LayerKey { get; init; }
    public int ExpiredCount { get; init; }
    public int DroppedCount { get; init; }
    public int SupersededCount { get; init; }
    /// <summary>候选帧在输入队列里的下标；无候选为 -1。</summary>
    public int CandidateIndex { get; init; }
    public bool HasCandidate { get; init; }
    public long CandidatePtsUs { get; init; }
    /// <summary>本次应从队首消费的帧数（候选帧下标 + 1；无候选时为过期帧数）。</summary>
    public int ConsumeCount { get; init; }
    /// <summary>无候选（队列空或只有未来帧）：保持上一次画面，计迟到。</summary>
    public bool Late { get; init; }
    /// <summary>本步是否换了一帧（首帧或 PTS 变化）→ 需要重新合成/上屏。</summary>
    public bool FrameChanged { get; init; }
    public long LateStreak { get; init; }
    public long LateTotal { get; init; }
    public long DroppedTotal { get; init; }
    public bool HasShownFrame { get; init; }
    public long ShownPtsUs { get; init; }
}

/// <summary>一次 Tick 的汇总。</summary>
public sealed class SchedulerTick
{
    public required IReadOnlyList<LayerTickResult> Layers { get; init; }
    /// <summary>任一图层取到了新帧 → 合成器应重新合成并上屏。</summary>
    public bool AnyChange { get; init; }
    public bool AnyLate { get; init; }
}

/// <summary>
/// 播放调度器（纯逻辑）：每个图层有自己已显示的 PTS 与 late 计数。
/// 迟到只计“连续一段”：连续迟到的第一步 LateTotal+1，恢复出帧后清零 streak。
/// 只在候选帧变化时要求重新上屏（FrameChanged）——同一帧被多次 Tick 选中不会重复合成。
/// </summary>
public sealed class PlaybackScheduler
{
    private sealed class LayerState
    {
        public bool HasFrame;
        public long ShownPtsUs;
        public long LateStreak;
        public long LateTotal;
        public long DroppedTotal;
    }

    private readonly Dictionary<string, LayerState> _states = new(StringComparer.Ordinal);

    public SchedulerTick Tick(long nowUs, IReadOnlyList<SchedulerLayerInput> layers,
        long dropThresholdUs = FrameQueuePolicy.DefaultDropThresholdUs)
    {
        ArgumentNullException.ThrowIfNull(layers);
        var results = new List<LayerTickResult>(layers.Count);
        var anyChange = false;
        var anyLate = false;

        foreach (var layer in layers)
        {
            var step = FrameQueuePolicy.Advance(layer.Queue, nowUs, layer.HalfFrameUs, dropThresholdUs);
            if (!_states.TryGetValue(layer.LayerKey, out var state))
            {
                state = new LayerState();
                _states[layer.LayerKey] = state;
            }

            state.DroppedTotal += step.DroppedCount;
            var frameChanged = false;
            if (step.Late)
            {
                if (state.LateStreak == 0) state.LateTotal++;
                state.LateStreak++;
                anyLate = true;
            }
            else
            {
                state.LateStreak = 0;
                if (!state.HasFrame || state.ShownPtsUs != step.CandidatePtsUs)
                {
                    frameChanged = true;
                    anyChange = true;
                }
                state.HasFrame = true;
                state.ShownPtsUs = step.CandidatePtsUs;
            }

            results.Add(new LayerTickResult
            {
                LayerKey = layer.LayerKey,
                ExpiredCount = step.ExpiredCount,
                DroppedCount = step.DroppedCount,
                SupersededCount = step.SupersededCount,
                CandidateIndex = step.CandidateIndex,
                HasCandidate = step.HasCandidate,
                CandidatePtsUs = step.CandidatePtsUs,
                ConsumeCount = step.HasCandidate ? step.CandidateIndex + 1 : step.ExpiredCount,
                Late = step.Late,
                FrameChanged = frameChanged,
                LateStreak = state.LateStreak,
                LateTotal = state.LateTotal,
                DroppedTotal = state.DroppedTotal,
                HasShownFrame = state.HasFrame,
                ShownPtsUs = state.ShownPtsUs
            });
        }

        return new SchedulerTick { Layers = results, AnyChange = anyChange, AnyLate = anyLate };
    }

    /// <summary>清空调度状态（拖动/重播/换素材时调用）：下次出帧会重新算 FrameChanged。</summary>
    public void Reset() => _states.Clear();

    /// <summary>只清一个图层的调度状态：边界处该轨换了一段剪辑（或新增/移除）时调用，其他图层保持连续。</summary>
    public void ResetLayer(string layerKey) => _states.Remove(layerKey);

    /// <summary>预卷就绪判断：所有图层队列里的帧数都达到目标值（没有图层视为就绪）。</summary>
    public static bool IsPrebuffered(IReadOnlyList<int> queuedCounts, int targetFrames)
    {
        if (targetFrames <= 0) return true;
        foreach (var count in queuedCounts)
        {
            if (count < targetFrames) return false;
        }
        return true;
    }

    public static bool IsPrebuffered(IReadOnlyList<SchedulerLayerInput> layers, int targetFrames) =>
        IsPrebuffered(layers.Select(l => l.Queue.Count).ToArray(), targetFrames);
}
