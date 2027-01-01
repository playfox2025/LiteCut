using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using LiteCut.App.Interop;
using LiteCut.App.Playback.Engine;

namespace PlaybackBench;

/// <summary>
/// 内容一致性检查（M3 排查「播放一卡一卡、像往回抽 0.3s」）：
/// 模拟 PlaybackSession 的队列节奏（最多同时持有 queueDepth 帧），
/// 在「刚解码完」和「轮到它上屏时」各把该帧经 GpuCompositor 合成到 320x180 读回，
/// 缩成 16x9 灰度签名比较。如果同一帧在队列里等了十几帧后内容变了，
/// 说明解码器的纹理数组切片被回收复用（IMFSample 早释放导致），上屏的就不是它自己的画面。
/// </summary>
internal static class ContentCheck
{
    private const int W = 320, H = 180, TW = 16, TH = 9;

    public static void Run(GpuDevice gpu, string file, string ffmpeg, string decoder, string dir, int maxFrames, int queueDepth, Dictionary<string, object?> r)
    {
        Directory.CreateDirectory(dir);
        IVideoDecoder dec = decoder switch
        {
            "ffmpeg" => new FfmpegPipeVideoDecoder(gpu, file, ffmpeg),
            "mf-sw" => new MfVideoDecoder(gpu, file, software: true),
            _ => new MfVideoDecoder(gpu, file),
        };
        using (dec)
        using (var compositor = new GpuCompositor(gpu))
        {
            r["decoderUsed"] = dec.Backend;
            r["queueDepth"] = queueDepth;
            IntPtr rt = IntPtr.Zero, staging = IntPtr.Zero, s1 = IntPtr.Zero;
            try
            {
                var dd = Desc(W, H, 87, 0, 0x20 | 0x8, 0);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref dd, IntPtr.Zero, out rt), "CreateTexture2D(rt)");
                var sd = Desc(W, H, 87, 3, 0, 0x20000);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref sd, IntPtr.Zero, out staging), "CreateTexture2D(staging)");
                var s1d = Desc(1, 1, 87, 3, 0, 0x20000);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref s1d, IntPtr.Zero, out s1), "CreateTexture2D(staging1x1)");

                byte[] Grab(VideoFrame f)
                {
                    if (!compositor.Blit(f, rt, W, H, s1)) throw new InvalidOperationException("blit: " + compositor.LastError);
                    D3D11.CopyResource(gpu.Context, staging, rt);
                    PlaybackHr.Check(D3D11.Map(gpu.Context, staging, 0, 1, 0, out var m), "Map(staging)");
                    try
                    {
                        var gray = new byte[TW * TH];
                        var row = new byte[W * 4];
                        for (int ty = 0; ty < TH; ty++)
                        for (int tx = 0; tx < TW; tx++)
                        {
                            int y0 = ty * H / TH, y1 = (ty + 1) * H / TH, x0 = tx * W / TW, x1 = (tx + 1) * W / TW;
                            long sum = 0; int cnt = 0;
                            for (int y = y0; y < y1; y++)
                            {
                                Marshal.Copy(IntPtr.Add(m.pData, (int)(y * m.RowPitch + x0 * 4)), row, 0, (x1 - x0) * 4);
                                for (int x = 0; x < x1 - x0; x++)
                                {
                                    int b = row[x * 4], g = row[x * 4 + 1], rr = row[x * 4 + 2];
                                    sum += (rr * 299 + g * 587 + b * 114) / 1000;
                                    cnt++;
                                }
                            }
                            gray[ty * TW + tx] = (byte)(sum / Math.Max(1, cnt));
                        }
                        return gray;
                    }
                    finally { D3D11.Unmap(gpu.Context, staging, 0); }
                }

                var q = new Queue<(VideoFrame frame, byte[] atDecode, int k, double ctrlMad)>();
                var csv = new List<string> { "presentIndex,decodeIndex,ptsUs,sub,arraySize,mad,maxDiff,ctrlMad" };
                int decoded = 0, presented = 0, mismatch = 0;
                double maxMad = 0, sumMad = 0, maxCtrl = 0, sumCtrl = 0;
                var sw = Stopwatch.StartNew();
                while (decoded < maxFrames)
                {
                    var f = dec.ReadFrame();
                    if (f is null) break;
                    var sig = Grab(f);
                    var sigCtrl = Grab(f);
                    double ctrlMad = 0;
                    for (int i = 0; i < sig.Length; i++) ctrlMad += Math.Abs(sig[i] - sigCtrl[i]);
                    ctrlMad /= sig.Length;
                    if (ctrlMad > maxCtrl) maxCtrl = ctrlMad;
                    sumCtrl += ctrlMad;
                    q.Enqueue((f, sig, decoded, ctrlMad));
                    decoded++;
                    while (q.Count > queueDepth)
                    {
                        var (old, sig0, k, cm) = q.Dequeue();
                        var sig1 = Grab(old);
                        double mad = 0; int mx = 0;
                        for (int i = 0; i < sig0.Length; i++) { int d = Math.Abs(sig0[i] - sig1[i]); mad += d; if (d > mx) mx = d; }
                        mad /= sig0.Length;
                        if (mad > 2.0) mismatch++;
                        if (mad > maxMad) maxMad = mad;
                        sumMad += mad;
                        csv.Add($"{presented},{k},{old.PtsUs},{old.SubresourceIndex},{old.ArraySize},{mad.ToString("0.00", CultureInfo.InvariantCulture)},{mx},{cm.ToString("0.00", CultureInfo.InvariantCulture)}");
                        presented++;
                        old.Dispose();
                    }
                }
                while (q.Count > 0)
                {
                    var (old, sig0, k, cm) = q.Dequeue();
                    var sig1 = Grab(old);
                    double mad = 0; int mx = 0;
                    for (int i = 0; i < sig0.Length; i++) { int d = Math.Abs(sig0[i] - sig1[i]); mad += d; if (d > mx) mx = d; }
                    mad /= sig0.Length;
                    if (mad > 2.0) mismatch++;
                    if (mad > maxMad) maxMad = mad;
                    sumMad += mad;
                    csv.Add($"{presented},{k},{old.PtsUs},{old.SubresourceIndex},{old.ArraySize},{mad.ToString("0.00", CultureInfo.InvariantCulture)},{mx},{cm.ToString("0.00", CultureInfo.InvariantCulture)}");
                    presented++;
                    old.Dispose();
                }
                r["contentDecoded"] = decoded;
                r["contentPresented"] = presented;
                r["contentMismatch"] = mismatch;
                r["contentMaxMad"] = Math.Round(maxMad, 2);
                r["contentMeanMad"] = presented > 0 ? Math.Round(sumMad / presented, 2) : 0;
                r["contentControlMaxMad"] = Math.Round(maxCtrl, 2);
                r["contentControlMeanMad"] = decoded > 0 ? Math.Round(sumCtrl / decoded, 2) : 0;
                r["contentMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 0);
                string csvPath = Path.Combine(dir, "content-" + r["label"] + ".csv");
                try { File.WriteAllLines(csvPath, csv); r["contentCsv"] = csvPath; } catch (Exception ex) { Console.Error.WriteLine("csv write failed: " + ex.Message); }
            }
            finally
            {
                Com.SafeRelease(ref s1); Com.SafeRelease(ref staging); Com.SafeRelease(ref rt);
            }
        }
    }

    private static D3D11_TEXTURE2D_DESC Desc(uint w, uint h, uint fmt, uint usage, uint bind, uint cpu)
        => new()
        {
            Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = fmt,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = usage, BindFlags = bind, CPUAccessFlags = cpu, MiscFlags = 0,
        };
}
