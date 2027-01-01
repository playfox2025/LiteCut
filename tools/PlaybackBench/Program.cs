using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiteCut.App.Playback.Engine;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Playback;

namespace PlaybackBench;

internal static class Program
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [STAThread]
    private static int Main(string[] args)
    {
        string? file = null, mode = "decode", decoder = "auto", outPath = null, label = null, ffmpeg = null, tracePath = null, contentDir = null;
        bool forceFfmpeg = false;
        int frames = 200;
        double seconds = 20;
        int seekCount = 100;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--file": file = args[++i]; break;
                case "--mode": mode = args[++i]; break;
                case "--decoder": decoder = args[++i]; break;
                case "--frames": frames = int.Parse(args[++i]); break;
                case "--seconds": seconds = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--seeks": seekCount = int.Parse(args[++i]); break;
                case "--out": outPath = args[++i]; break;
                case "--trace": tracePath = args[++i]; break;
                case "--content-dir": contentDir = args[++i]; break;
                case "--label": label = args[++i]; break;
                case "--ffmpeg": ffmpeg = args[++i]; break;
                case "--force-ffmpeg": forceFfmpeg = true; break;
            }
        }
        if (file is null)
        {
            Console.Error.WriteLine("usage: --file <path> [--mode decode|session|seek|audio] [--decoder auto|mf-hw|mf-sw|ffmpeg] [--frames N] [--seconds S] [--seeks N] [--out jsonl] [--label name] [--ffmpeg path] [--force-ffmpeg]");
            return 2;
        }
        ffmpeg ??= Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
        if (!File.Exists(ffmpeg))
        {
            string alt = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "ffmpeg", "ffmpeg.exe"));
            if (File.Exists(alt)) ffmpeg = alt;
        }
        if (forceFfmpeg) decoder = "ffmpeg";

        var result = new Dictionary<string, object?>
        {
            ["label"] = label ?? Path.GetFileNameWithoutExtension(file),
            ["file"] = Path.GetFileName(file),
            ["mode"] = mode,
            ["decoderRequested"] = decoder,
            ["seconds"] = seconds,
            ["frames"] = frames,
            ["startedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["machine"] = Environment.MachineName,
        };

        try
        {
            var probe = new MediaProbe(ffmpeg).Probe(file);
            result["ok"] = probe.Ok;
            result["codec"] = probe.VideoCodec;
            result["pixFmt"] = probe.VideoPixFmt;
            result["probe"] = $"{probe.Width}x{probe.Height}@{probe.Fps:0.###} dur={probe.DurationUs / 1_000_000.0:0.00}s";
            var (fn, fd) = FpsFraction(probe.Fps);

            using var gpu = GpuDevice.Create();
            if (forceFfmpeg)
            {
                // 仅 bench 用：把设备标成“无硬解”，让 PlaybackSession 走 FFmpeg 管道兜底路径
                typeof(GpuDevice).GetProperty("HasHardwareDecoder")!.SetValue(gpu, false);
                result["forceFfmpeg"] = true;
            }
            result["gpu"] = gpu.AdapterName;
            result["hwDecoder"] = gpu.HasHardwareDecoder;

            if (mode == "grabprobe") GrabProbe.Run(gpu, file, ffmpeg, decoder, frames, result);
            else if (mode == "content") ContentCheck.Run(gpu, file, ffmpeg, decoder, contentDir ?? Path.Combine(".", "content"), frames, 12, result);
            else if (mode == "decode") RunDecode(gpu, file, ffmpeg, decoder, frames, result, probe.Fps);
            else if (mode == "seek") RunSeek(gpu, file, ffmpeg, probe, fn, fd, seconds, decoder, seekCount, result);
            else if (mode == "audio") RunAudio(gpu, file, ffmpeg, probe, fn, fd, seconds, decoder, result, tracePath);
            else RunSession(gpu, file, ffmpeg, probe, fn, fd, seconds, decoder, result, tracePath);
        }
        catch (Exception ex)
        {
            result["error"] = ex.ToString();
            result["success"] = false;
        }

        if (result.GetValueOrDefault("error") is null) result["success"] = true;
        string json = JsonSerializer.Serialize(result);
        Console.WriteLine(json);
        if (outPath is not null)
        {
            try { File.AppendAllText(outPath, json + "\n"); } catch (Exception ex) { Console.Error.WriteLine("out write failed: " + ex.Message); }
        }
        return result.GetValueOrDefault("success") is true ? 0 : 1;
    }

    private static (int num, int den) FpsFraction(double fps)
    {
        if (fps <= 0.5 || fps > 240) return (30, 1);
        long n = (long)Math.Round(fps * 1000.0), d = 1000;
        long a = n, b = d;
        while (b != 0) { long t = a % b; a = b; b = t; }
        return ((int)(n / a), (int)(d / a));
    }

    private static string? OverrideOf(string decoder) => decoder switch
    {
        "mf-hw" or "mf-sw" or "ffmpeg" => decoder,
        _ => null,
    };

    private static void Percentiles(double[] values, Dictionary<string, object?> r, string prefix, int digits = 2)
    {
        if (values.Length == 0) return;
        var sorted = values.OrderBy(x => x).ToArray();
        double V(double q) => sorted[(int)Math.Min(sorted.Length - 1, Math.Round((sorted.Length - 1) * q))];
        r[prefix + "P50Ms"] = Math.Round(sorted[sorted.Length / 2], digits);
        r[prefix + "P95Ms"] = Math.Round(V(0.95), digits);
        r[prefix + "P99Ms"] = Math.Round(V(0.99), digits);
        r[prefix + "MaxMs"] = Math.Round(sorted[^1], digits);
        r[prefix + "MinMs"] = Math.Round(sorted[0], digits);
    }

    private static void RunDecode(GpuDevice gpu, string file, string ffmpeg, string decoder, int frames, Dictionary<string, object?> r, double sourceFps)
    {
        var sw = Stopwatch.StartNew();
        IVideoDecoder dec;
        if (decoder == "ffmpeg") dec = new FfmpegPipeVideoDecoder(gpu, file, ffmpeg);
        else if (decoder == "mf-sw") dec = new MfVideoDecoder(gpu, file, software: true);
        else dec = new MfVideoDecoder(gpu, file);
        r["decoderUsed"] = dec.Backend;
        r["isHardware"] = dec.IsHardware;
        r["coded"] = dec.CodedWidth + "x" + dec.CodedHeight;
        r["fps"] = dec.FpsNum + "/" + dec.FpsDen;
        double firstMs = -1;
        var lat = new List<double>(frames + 1);
        var held = new Queue<VideoFrame>();
        int got = 0;
        while (got < frames)
        {
            var t0 = Stopwatch.GetTimestamp();
            var f = dec.ReadFrame();
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (f is null) break;
            if (got == 0) firstMs = sw.Elapsed.TotalMilliseconds;
            lat.Add(ms);
            held.Enqueue(f);
            // 最多保留 4 帧，让解码器的纹理池能复用内存
            if (held.Count > 4) held.Dequeue().Dispose();
            got++;
        }
        double total = sw.Elapsed.TotalMilliseconds;
        while (held.Count > 0) held.Dequeue().Dispose();
        bool eosEarly = got < frames;
        dec.Dispose();
        r["decodedFrames"] = got;
        r["eosEarly"] = eosEarly;
        r["elapsedMs"] = Math.Round(total, 1);
        r["decodeFps"] = got > 0 ? Math.Round(got * 1000.0 / total, 1) : 0;
        r["realtimeX"] = Math.Round(got * 1000.0 / total / (sourceFps > 0.5 ? sourceFps : 30.0), 2);
        r["firstFrameMs"] = Math.Round(firstMs, 1);
        if (lat.Count > 0) Percentiles(lat.ToArray(), r, "perFrame", 2);
    }

    /// <summary>把单素材文档 → 快照 的组装（session/seek 共用）。</summary>
    private static PlaybackSnapshot BuildSnapshot(string file, MediaInfo probe, int fn, int fd, double seconds, Dictionary<string, object?> r, out ProjectDocument doc)
    {
        doc = ProjectDocument.CreateNew(Path.GetFileName(file));
        doc.Sequence.Width = probe.Width;
        doc.Sequence.Height = probe.Height;
        doc.Sequence.FpsNum = fn;
        doc.Sequence.FpsDen = fd;
        var asset = new Asset
        {
            Id = "ast_bench",
            Path = file,
            Kind = AssetKind.Video,
            Name = Path.GetFileName(file),
            DurationUs = probe.DurationUs,
            Width = probe.Width,
            Height = probe.Height,
            FpsNum = fn,
            FpsDen = fd,
            HasVideo = true,
            HasAudio = probe.HasAudio,
            SizeBytes = new FileInfo(file).Length,
        };
        doc.Assets.Add(asset);
        var track = doc.Tracks.First(t => t.Id == "V1");
        track.Clips.Add(new Clip
        {
            Id = "clp_bench",
            AssetId = asset.Id,
            Kind = ClipKind.Video,
            StartUs = 0,
            DurationUs = probe.DurationUs,
            SourceInUs = 0,
            Name = asset.Name,
        });
        long toUs = (long)(seconds * 1_000_000);
        var snap = PlaybackSnapshot.Compile(doc, prefs: null, proxiesDir: null, fromUs: 0, toUs: toUs);
        r["snapshotTracks"] = snap.VideoTracks.Count;
        r["snapshotClips"] = snap.VideoTracks.Sum(t => t.Clips.Count);
        r["sequence"] = $"{snap.SequenceWidth}x{snap.SequenceHeight}@{snap.FpsNum}/{snap.FpsDen}";
        return snap;
    }

    private static void RunSession(GpuDevice gpu, string file, string ffmpeg, MediaInfo probe, int fn, int fd, double seconds, string decoder, Dictionary<string, object?> r, string? tracePath = null)
    {
        var snap = BuildSnapshot(file, probe, fn, fd, seconds, r, out _);
        var sw = Stopwatch.StartNew();
        using var session = new PlaybackSession(gpu, snap, ffmpeg, queueDepth: 12, prebufferFrames: 8) { DecoderOverride = OverrideOf(decoder) };
        var trace = tracePath is null ? null : new List<string>(capacity: 4096);
        if (trace is not null)
        {
            trace.Add("wallMs,clockUs,srcPtsUs,sessionPtsUs,sub,arraySize,texture,durUs");
            session.FramePresented += (clip, frame) =>
            {
                double wall = sw.Elapsed.TotalMilliseconds;
                lock (trace) trace.Add($"{wall.ToString("0.00", CultureInfo.InvariantCulture)},{session.ClockPositionUs},{frame.PtsUs},{frame.SessionPtsUs},{frame.SubresourceIndex},{frame.ArraySize},{frame.Texture.ToInt64()},{frame.DurationUs}");
            };
        }
        session.Play();
        double lastPrint = 0;
        while (sw.Elapsed.TotalSeconds < seconds + 60)
        {
            if (session.State == EngineSessionState.Ended) break;
            if (session.LastError != null && session.DecodedFrames == 0 && sw.Elapsed.TotalSeconds > 4) break;
            Thread.Sleep(2);
            if (sw.Elapsed.TotalSeconds - lastPrint >= 0.5)
            {
                lastPrint = sw.Elapsed.TotalSeconds;
                Console.Error.WriteLine($"[{lastPrint:0.0}s] state={session.State} clock={session.ClockPositionUs / 1_000_000.0:0.00}s decoded={session.DecodedFrames} presented={session.PresentedFrames} q={session.PendingQueueFrames} lag={(session.PresentLagMs.Length > 0 ? session.PresentLagMs[^1] : 0):0.0}ms backend={session.BackendSummary} stalls={session.StallCount}");
            }
        }
        double wallTotal = sw.Elapsed.TotalMilliseconds;
        Thread.Sleep(60);
        r["decoderUsed"] = session.BackendSummary;
        r["coded"] = session.CodedWidth + "x" + session.CodedHeight;
        r["state"] = session.State.ToString();
        r["error"] = session.LastError;
        r["firstFrameMs"] = session.FirstFrameMs.HasValue ? Math.Round(session.FirstFrameMs.Value, 1) : null;
        r["bufferReadyMs"] = session.BufferReadyMs.HasValue ? Math.Round(session.BufferReadyMs.Value, 1) : null;
        r["decoded"] = session.DecodedFrames;
        r["presented"] = session.PresentedFrames;
        r["droppedPolicy"] = session.DroppedPolicy;
        r["superseded"] = session.Superseded;
        r["lateTotal"] = session.LateTotal;
        r["gapCount"] = session.GapCount;
        r["stallCount"] = session.StallCount;
        r["stallTotalMs"] = Math.Round(session.StallTotalMs, 1);
        r["maxGapMs"] = Math.Round(session.MaxGapMs, 1);
        r["wallMs"] = Math.Round(wallTotal, 1);
        r["clockAtEndUs"] = session.ClockPositionUs;
        double[] lags = session.PresentLagMs;
        if (lags.Length > 0)
        {
            var sorted = lags.OrderBy(x => x).ToArray();
            r["lagP50Ms"] = Math.Round(sorted[sorted.Length / 2], 1);
            r["lagP95Ms"] = Math.Round(sorted[(int)Math.Min(sorted.Length - 1, sorted.Length * 0.95)], 1);
            r["lagMaxMs"] = Math.Round(sorted[^1], 1);
            r["lagMinMs"] = Math.Round(sorted[0], 1);
            r["lagAfter3sMaxAbsMs"] = Math.Round(lags.Skip(90).Select(x => Math.Abs(x)).DefaultIfEmpty(0).Max(), 1);
            // 每秒均值，看 lag 是否随时间漂移
            var perSec = new List<double>();
            for (int s = 0; s < lags.Length; s += 30)
                perSec.Add(Math.Round(lags.Skip(s).Take(30).Average(), 1));
            r["lagPerSecMs"] = perSec;
        }
        double[] dl = session.DecodeLatencyMs;
        if (dl.Length > 0) Percentiles(dl, r, "decode", 2);
        if (trace is not null)
        {
            lock (trace)
            {
                try { File.WriteAllLines(tracePath!, trace); } catch (Exception ex) { Console.Error.WriteLine("trace write failed: " + ex.Message); }
                // 统计分析：PTS 回退次数、相对帧时长的大间隔
                int regress = 0;
                double prevPts = double.MinValue;
                var subs = new Dictionary<uint, int>();
                var arrays = new HashSet<uint>();
                for (int i = 1; i < trace.Count; i++)
                {
                    var parts = trace[i].Split(',');
                    double pts = double.Parse(parts[3], CultureInfo.InvariantCulture);
                    if (pts < prevPts) regress++;
                    prevPts = pts;
                    uint sub = uint.Parse(parts[4]), arr = uint.Parse(parts[5]);
                    subs[sub] = subs.GetValueOrDefault(sub) + 1;
                    arrays.Add(arr);
                }
                r["traceLines"] = trace.Count - 1;
                r["tracePtsRegressions"] = regress;
                r["traceArraySizes"] = string.Join("/", arrays.OrderBy(x => x));
                r["traceDistinctSubresources"] = subs.Count;
            }
        }
    }

    /// <summary>100 次 seek 压力：每轮等一帧上屏，记录延迟；前后对比进程句柄与内存，看有没有泄漏。</summary>
    private static void RunSeek(GpuDevice gpu, string file, string ffmpeg, MediaInfo probe, int fn, int fd, double seconds, string decoder, int count, Dictionary<string, object?> r)
    {
        var snap = BuildSnapshot(file, probe, fn, fd, seconds, r, out _);
        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        long h0 = proc.HandleCount, m0 = proc.PrivateMemorySize64;
        uint gdi0 = GetGuiResources(proc.Handle, 0), user0 = GetGuiResources(proc.Handle, 1);

        using var session = new PlaybackSession(gpu, snap, ffmpeg, queueDepth: 12, prebufferFrames: 8) { DecoderOverride = OverrideOf(decoder) };
        session.Play();
        var swWait = Stopwatch.StartNew();
        while (session.State != EngineSessionState.Playing && swWait.Elapsed.TotalSeconds < 8) Thread.Sleep(5);
        r["decoderUsed"] = session.BackendSummary;
        r["coded"] = session.CodedWidth + "x" + session.CodedHeight;
        r["bufferReadyMs"] = session.BufferReadyMs.HasValue ? Math.Round(session.BufferReadyMs.Value, 1) : null;
        r["firstFrameMs"] = session.FirstFrameMs.HasValue ? Math.Round(session.FirstFrameMs.Value, 1) : null;
        r["reachedPlaying"] = session.State == EngineSessionState.Playing;
        if (session.State != EngineSessionState.Playing)
        {
            r["error"] = "session did not reach Playing: " + session.State + " / " + session.LastError;
            return;
        }
        Thread.Sleep(300);

        var rnd = new Random(1234567);
        double maxTargetSec = Math.Max(0.2, seconds - 1.0);
        var latencies = new List<double>(count);
        var previewLatencies = new List<double>(count);
        var samples = new List<string> { $"0|{h0}|{m0 / 1048576.0:0.0}" };
        var checkpointSet = new HashSet<int> { 1, 2, 5, 10, 20, 40, 60, 80, 100, 150, 200 };
        var diagSamples = new List<string>();
        var swAll = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            double targetSec = rnd.NextDouble() * maxTargetSec;
            long targetUs = (long)(targetSec * 1_000_000);
            int before = session.SeekLatencyMs.Length;
            int beforePreview = session.SeekPreviewMs.Length;
            long t0 = Stopwatch.GetTimestamp();
            session.Seek(targetUs);
            double waited = 0;
            double timeoutMs = 3000;
            while (session.SeekLatencyMs.Length <= before && waited < timeoutMs)
            {
                Thread.Sleep(1);
                waited = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            if (session.SeekLatencyMs.Length > before) latencies.Add(session.SeekLatencyMs[^1]);
            else latencies.Add(double.NaN);
            if (session.SeekPreviewMs.Length > beforePreview) previewLatencies.Add(session.SeekPreviewMs[^1]);
            else previewLatencies.Add(double.NaN);
            if (i < 12)
                diagSamples.Add($"{targetSec:0.000}s|{session.LastSeekDiagnostics}|lat={(session.SeekLatencyMs.Length > before ? session.SeekLatencyMs[^1].ToString("0.0") : "timeout")}|pre={(session.SeekPreviewMs.Length > beforePreview ? session.SeekPreviewMs[^1].ToString("0.0") : "none")}");
            Thread.Sleep(25);
            if (checkpointSet.Contains(i + 1))
            {
                proc.Refresh();
                samples.Add($"{i + 1}|{proc.HandleCount}|{proc.PrivateMemorySize64 / 1048576.0:0.0}");
            }
        }
        double wallMs = swAll.Elapsed.TotalMilliseconds;
        Thread.Sleep(200);
        proc.Refresh();
        long h1 = proc.HandleCount, m1 = proc.PrivateMemorySize64;
        uint gdi1 = GetGuiResources(proc.Handle, 0), user1 = GetGuiResources(proc.Handle, 1);

        var good = latencies.Where(x => !double.IsNaN(x)).ToArray();
        r["seekRequested"] = count;
        r["seekCompleted"] = good.Length;
        r["seekTimeouts"] = latencies.Count(x => double.IsNaN(x));
        r["seekWallMs"] = Math.Round(wallMs, 0);
        if (good.Length > 0) Percentiles(good, r, "seek", 1);
        var goodPreview = previewLatencies.Where(x => !double.IsNaN(x)).ToArray();
        r["seekPreviewRecorded"] = goodPreview.Length;
        if (goodPreview.Length > 0) Percentiles(goodPreview, r, "seekPreview", 1);
        r["handlesBefore"] = h0;
        r["handlesAfter"] = h1;
        r["handleDelta"] = h1 - h0;
        r["privateMbBefore"] = Math.Round(m0 / 1048576.0, 1);
        r["privateMbAfter"] = Math.Round(m1 / 1048576.0, 1);
        r["privateMbDelta"] = Math.Round((m1 - m0) / 1048576.0, 1);
        r["gdiBefore"] = gdi0;
        r["gdiAfter"] = gdi1;
        r["gdiDelta"] = (int)gdi1 - (int)gdi0;
        r["userBefore"] = user0;
        r["userAfter"] = user1;
        r["userDelta"] = (int)user1 - (int)user0;
        r["resourceSamples"] = samples;   // "序号|句柄|私有MB"
        r["seekDiagnostics"] = diagSamples;
        r["state"] = session.State.ToString();
        r["error"] = session.LastError;
        r["presented"] = session.PresentedFrames;
        r["decoded"] = session.DecodedFrames;
        r["droppedPolicy"] = session.DroppedPolicy;
        r["superseded"] = session.Superseded;
        Console.Error.WriteLine($"[seek] done {good.Length}/{count}, p50={r.GetValueOrDefault("seekP50Ms")} p95={r.GetValueOrDefault("seekP95Ms")} max={r.GetValueOrDefault("seekMaxMs")} previewP50={r.GetValueOrDefault("seekPreviewP50Ms")} previewP95={r.GetValueOrDefault("seekPreviewP95Ms")} handles {h0}->{h1} mem {r["privateMbBefore"]}->{r["privateMbAfter"]}MB");
    }

    /// <summary>M4：WASAPI 音频主时钟验证 —— 走带推进、暂停冻结、恢复不跳、seek 重定位、欠载与峰值。</summary>
    private static void RunAudio(GpuDevice gpu, string file, string ffmpeg, MediaInfo probe, int fn, int fd, double seconds, string decoder, Dictionary<string, object?> r, string? tracePath = null)
    {
        var snap = BuildSnapshot(file, probe, fn, fd, seconds, r, out var doc);
        long endUs = (long)(seconds * 1_000_000);
        r["hasAudio"] = probe.HasAudio;
        if (!SequenceComposition.HasAudioContent(doc, 0, endUs))
        {
            r["error"] = "asset has no audio content";
            return;
        }
        string? wasapiDebugPath = Environment.GetEnvironmentVariable("LITECUT_TRACE_WASAPI");
        if (!string.IsNullOrEmpty(wasapiDebugPath)) WasapiAudioClock.DebugOn = true;

        // 起一段（重新）会话：混音窗口 [fromUs, endUs)、WASAPI 时钟、PlaybackSession。
        // App 的 seek 走 Play(us)：整段重建（音频管道按新起点重新混音/预缓冲），bench 照此口径。
        (AudioPipe? pipe, WasapiAudioClock? clock, PlaybackSession? session, string? err) StartFrom(long fromUs, PlaybackSnapshot s)
        {
            AudioPipe? p = null; WasapiAudioClock? c = null; PlaybackSession? ses = null;
            try
            {
                var plan = SequenceComposition.BuildAudioMix(doc, fromUs, endUs, padSilence: true);
                if (plan is null) p = AudioPipe.CreateSilence();
                else
                {
                    p = AudioPipe.Start(ffmpeg, plan, out var perr);
                    if (p is null) return (null, null, null, "audio pipe start failed: " + perr);
                }
                c = WasapiAudioClock.TryCreate(p, out var werr);
                if (c is null) { p.Dispose(); return (null, null, null, "wasapi: " + werr); }
                ses = new PlaybackSession(gpu, s, ffmpeg, queueDepth: 12, prebufferFrames: 8, c) { DecoderOverride = OverrideOf(decoder) };
                return (p, c, ses, null);
            }
            catch (Exception ex)
            {
                try { ses?.Dispose(); } catch { }
                try { c?.Dispose(); } catch { }
                try { p?.Dispose(); } catch { }
                return (null, null, null, ex.Message);
            }
        }

        var first = StartFrom(0, snap);
        if (first.session is null || first.clock is null || first.pipe is null) { r["error"] = first.err ?? "audio start failed"; return; }
        var pipe = first.pipe;
        var clock = first.clock;
        var session = first.session;
        r["clockKind"] = clock.Kind;
        r["audioSampleRate"] = clock.SampleRate;
        r["audioClockFrequency"] = clock.ClockFrequency;
        r["audioBufferFrames"] = clock.BufferFrames;

        var sw = Stopwatch.StartNew();
        var trace = tracePath is null ? null : new List<string> { "wallMs,clockUs,state,presented,underrunFrames,writtenMs,peak" };
        session.Play();
        double pauseAt = 2500, seekAt = 5000;
        bool didPause = false, didResume = false, didSeek = false, seekObserved = false;
        long frozenAtPause = 0, frozenBeforeResume = 0, afterResumeClock = 0, afterSeekClock = 0;
        long seekTargetUs = 1_000_000;
        long phaseFromUs = 0;      // 当前这段会话在序列时间轴上的起点
        long underrunTotal = 0, realFramesTotal = 0;
        long presentedTotal = 0, decodedTotal = 0;
        double pauseWall = 0, lastSampleMs = -1, seekWall = 0, seekAppliedMs = 0;
        while (sw.Elapsed.TotalSeconds < seconds + 10)
        {
            Thread.Sleep(5);
            double w = sw.Elapsed.TotalMilliseconds;
            if (session.State == EngineSessionState.Ended) break;
            if (session.LastError != null && session.DecodedFrames == 0 && sw.Elapsed.TotalSeconds > 4) break;
            if (trace is not null && w - lastSampleMs >= 40)
            {
                lastSampleMs = w;
                lock (trace) trace.Add($"{w.ToString("0.0", CultureInfo.InvariantCulture)},{phaseFromUs + session.ClockPositionUs},{session.State},{session.PresentedFrames},{underrunTotal + clock.UnderrunFrames},{(pipe.WrittenBytes * 1000.0 / AudioPipe.BytesPerSecond).ToString("0.0", CultureInfo.InvariantCulture)},{pipe.Peak.ToString("0.000", CultureInfo.InvariantCulture)}");
            }
            if (!didPause && w >= pauseAt)
            {
                didPause = true;
                frozenAtPause = session.ClockPositionUs;
                session.Pause();
                pauseWall = sw.Elapsed.TotalMilliseconds;
            }
            if (didPause && !didResume && sw.Elapsed.TotalMilliseconds - pauseWall >= 500)
            {
                didResume = true;
                frozenBeforeResume = session.ClockPositionUs;
                session.Play();
                afterResumeClock = session.ClockPositionUs;
            }
            if (didResume && !didSeek && w >= seekAt)
            {
                didSeek = true;
                seekWall = sw.Elapsed.TotalMilliseconds;
                // seek = App 的 Play(us) 口径：旧会话/时钟/管道释放，按新起点重建（重新混音、重新预缓冲）。
                underrunTotal += clock.UnderrunFrames;
                realFramesTotal += clock.RealFrames;
                presentedTotal += session.PresentedFrames;
                decodedTotal += session.DecodedFrames;
                try { session.Dispose(); } catch { }
                try { clock.Dispose(); } catch { }
                try { pipe.Dispose(); } catch { }
                phaseFromUs = seekTargetUs;
                var next = StartFrom(seekTargetUs, PlaybackSnapshot.Compile(doc, prefs: null, proxiesDir: null, fromUs: seekTargetUs, toUs: endUs));
                if (next.session is null || next.clock is null || next.pipe is null) { r["error"] = "seek rebuild failed: " + (next.err ?? "?"); break; }
                pipe = next.pipe;
                clock = next.clock;
                session = next.session;
                session.Play();
            }
            if (didSeek && !seekObserved && session.State == EngineSessionState.Playing && sw.Elapsed.TotalMilliseconds - seekWall > 8)
            {
                seekObserved = true;
                seekAppliedMs = sw.Elapsed.TotalMilliseconds - seekWall;
                afterSeekClock = phaseFromUs + session.ClockPositionUs;
            }
        }
        double wallTotal = sw.Elapsed.TotalMilliseconds;
        Thread.Sleep(80);
        r["state"] = session.State.ToString();
        r["error"] = session.LastError;
        r["decoderUsed"] = session.BackendSummary;
        r["presented"] = presentedTotal + session.PresentedFrames;
        r["decoded"] = decodedTotal + session.DecodedFrames;
        r["stallCount"] = session.StallCount;
        r["maxGapMs"] = Math.Round(session.MaxGapMs, 1);
        r["wallMs"] = Math.Round(wallTotal, 1);
        r["clockAtEndUs"] = phaseFromUs + session.ClockPositionUs;
        r["underrunFrames"] = underrunTotal + clock.UnderrunFrames;
        r["realFrames"] = realFramesTotal + clock.RealFrames;
        r["sessionCount"] = didSeek ? 2 : 1;
        r["peak"] = Math.Round(pipe.Peak, 4);
        r["writtenMs"] = Math.Round(pipe.WrittenBytes * 1000.0 / AudioPipe.BytesPerSecond, 1);
        var pipeError = pipe.LastError;
        r["pipeError"] = pipeError.Length > 400 ? pipeError[..400] : pipeError;
        r["frozenAtPauseUs"] = frozenAtPause;
        r["frozenBeforeResumeUs"] = frozenBeforeResume;
        r["pauseHoldDriftUs"] = frozenBeforeResume - frozenAtPause;
        r["afterResumeClockUs"] = afterResumeClock;
        r["resumeJumpUs"] = afterResumeClock - frozenBeforeResume;
        r["afterSeekClockUs"] = afterSeekClock;
        r["seekTargetUs"] = didSeek ? seekTargetUs : (long?)null;
        r["seekErrorUs"] = seekObserved ? afterSeekClock - seekTargetUs : (long?)null;
        r["seekAppliedMs"] = seekObserved ? Math.Round(seekAppliedMs, 0) : (double?)null;
        r["didPause"] = didPause; r["didResume"] = didResume; r["didSeek"] = didSeek; r["seekObserved"] = seekObserved;
        double[] lags = session.PresentLagMs;
        if (lags.Length > 0) Percentiles(lags.Select(Math.Abs).ToArray(), r, "lagAbs", 1);
        if (trace is not null)
        {
            lock (trace)
            {
                try { File.WriteAllLines(tracePath!, trace); } catch (Exception ex) { Console.Error.WriteLine("trace write failed: " + ex.Message); }
                r["traceLines"] = trace.Count - 1;
            }
        }
        Console.Error.WriteLine($"[audio] state={session.State} presented={r["presented"]} clockEnd={r["clockAtEndUs"]} wall={wallTotal:0} underrun={r["underrunFrames"]} peak={pipe.Peak:0.000} pauseDrift={r["pauseHoldDriftUs"]} resumeJump={r["resumeJumpUs"]} seekErr={r["seekErrorUs"]} seekAppliedMs={r["seekAppliedMs"]}");
        if (!string.IsNullOrEmpty(wasapiDebugPath))
        {
            WasapiAudioClock.DebugOn = false;
            try
            {
                var lines = WasapiAudioClock.DebugLog.ToArray();
                File.WriteAllLines(wasapiDebugPath!, new[] { "nowTicks,sampledTicks,frames,sampleUs,extrap,resumeBase,resumeBaseline,pos,cap,running,freq" }.Concat(lines));
                r["wasapiDebugLines"] = lines.Length;
            }
            catch (Exception ex) { Console.Error.WriteLine("wasapi debug write failed: " + ex.Message); }
        }
        try { session.Dispose(); } catch { }
        clock.Dispose();
        pipe.Dispose();
    }
}
