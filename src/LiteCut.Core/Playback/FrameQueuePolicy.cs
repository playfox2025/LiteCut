namespace LiteCut.Core.Playback;

/// <summary>解码队列里一帧的时间信息（session 时间，微秒）。</summary>
public readonly record struct FrameStamp(long PtsUs, long DurationUs)
{
    public long EndUs => PtsUs + DurationUs;
}

/// <summary>一次调度步（纯数据）：过期/丢弃/被跳过的帧数、候选帧、是否迟到。</summary>
public readonly record struct FrameQueueStep(
    int ExpiredCount,
    int DroppedCount,
    int SupersededCount,
    int CandidateIndex,
    long CandidatePtsUs,
    bool HasCandidate,
    bool Late);

/// <summary>
/// 播放引擎的帧队列规则（纯逻辑，不碰线程/解码器）：
/// 过期 = pts + duration ≤ now；迟到丢弃 = now − pts &gt; 100ms；候选 = 剩余的、pts ≤ now + 半帧 的帧里 PTS 最大的一帧。
/// </summary>
public static class FrameQueuePolicy
{
    /// <summary>now − pts 超过这么多微秒才算 dropped 并丢弃。</summary>
    public const long DefaultDropThresholdUs = 100_000;

    public static bool IsExpired(FrameStamp frame, long nowUs) => frame.PtsUs + frame.DurationUs <= nowUs;

    public static bool IsLate(FrameStamp frame, long nowUs, long dropThresholdUs = DefaultDropThresholdUs) =>
        nowUs - frame.PtsUs > dropThresholdUs;

    public static FrameQueueStep Advance(IReadOnlyList<FrameStamp> queue, long nowUs, long halfFrameUs,
        long dropThresholdUs = DefaultDropThresholdUs) =>
        Advance<FrameStamp>(queue, static s => s, nowUs, halfFrameUs, dropThresholdUs);

    /// <summary>
    /// queue 按到达顺序排列（正常为 PTS 升序）。从队首连续丢掉已过期的帧（其中 now − pts &gt; threshold 的计入 DroppedCount）；
    /// 在剩余帧里选 PTS 最大且 ≤ now + halfFrame 的一帧（同 PTS 取靠后的）。
    /// 候选帧之前、但还没过期的帧计入 SupersededCount（被更新的帧顶掉，不记 dropped）。
    /// 没有候选帧时 HasCandidate=false、Late=true。
    /// </summary>
    public static FrameQueueStep Advance<T>(IReadOnlyList<T> queue, Func<T, FrameStamp> stampOf, long nowUs, long halfFrameUs,
        long dropThresholdUs = DefaultDropThresholdUs)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(stampOf);

        var expired = 0;
        var dropped = 0;
        for (; expired < queue.Count; expired++)
        {
            var frame = stampOf(queue[expired]);
            if (!IsExpired(frame, nowUs)) break;
            if (IsLate(frame, nowUs, dropThresholdUs)) dropped++;
        }

        var limit = nowUs + Math.Max(0, halfFrameUs);
        var candidate = -1;
        var bestPts = long.MinValue;
        for (var i = expired; i < queue.Count; i++)
        {
            var frame = stampOf(queue[i]);
            if (frame.PtsUs <= limit && frame.PtsUs >= bestPts)
            {
                bestPts = frame.PtsUs;
                candidate = i;
            }
        }

        if (candidate < 0)
            return new FrameQueueStep(expired, dropped, 0, -1, 0, false, true);

        return new FrameQueueStep(expired, dropped, candidate - expired, candidate, bestPts, true, false);
    }
}

/// <summary>有界 FIFO 帧队列（纯逻辑，不保证线程安全；引擎用它的 SPSC 包装版）。满时背压，不入队。</summary>
public sealed class FrameQueue<T>
{
    private readonly Queue<T> _items;

    public FrameQueue(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须大于 0");
        _items = new Queue<T>(capacity);
        Capacity = capacity;
    }

    public int Capacity { get; }
    public int Count => _items.Count;
    public bool IsFull => _items.Count >= Capacity;
    public bool IsEmpty => _items.Count == 0;

    /// <summary>入队；队满返回 false（调用方背压，不要覆盖旧帧）。</summary>
    public bool TryEnqueue(T item)
    {
        if (_items.Count >= Capacity) return false;
        _items.Enqueue(item);
        return true;
    }

    public T Peek() => _items.Peek();

    public bool TryPeek(out T item)
    {
        if (_items.Count > 0)
        {
            item = _items.Peek();
            return true;
        }
        item = default!;
        return false;
    }

    public bool TryDequeue(out T item)
    {
        if (_items.Count > 0)
        {
            item = _items.Dequeue();
            return true;
        }
        item = default!;
        return false;
    }

    public void Clear() => _items.Clear();

    public T[] Snapshot() => _items.ToArray();
}
