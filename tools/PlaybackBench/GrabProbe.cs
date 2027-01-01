using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LiteCut.App.Interop;
using LiteCut.App.Playback.Engine;

namespace PlaybackBench;

/// <summary>
/// 读回探针：区分「VideoProcessorBlt 异步未完成」与「VP 内部帧延迟」。
/// 场景：每帧 Blit 后立刻读回 r0；等 50ms 不重新 Blit 再读回 r0b（变→异步完成）；
/// 再 Blit 一次读回 r1；再 Blit 一次读回 r2。
/// </summary>
internal static class GrabProbe
{
    private const int W = 320, H = 180, TW = 16, TH = 9;

    public static void Run(GpuDevice gpu, string file, string ffmpeg, string decoder, int maxFrames, Dictionary<string, object?> r)
    {
        IVideoDecoder dec = decoder switch
        {
            "ffmpeg" => new FfmpegPipeVideoDecoder(gpu, file, ffmpeg),
            "mf-sw" => new MfVideoDecoder(gpu, file, software: true),
            _ => new MfVideoDecoder(gpu, file),
        };
        using (dec)
        using (var compositor = new GpuCompositor(gpu))
        {
            IntPtr rt = IntPtr.Zero, staging = IntPtr.Zero, s1 = IntPtr.Zero;
            try
            {
                var dd = Desc(W, H, 87, 0, 0x20 | 0x8, 0);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref dd, IntPtr.Zero, out rt), "CreateTexture2D(rt)");
                var sd = Desc(W, H, 87, 3, 0, 0x20000);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref sd, IntPtr.Zero, out staging), "CreateTexture2D(staging)");
                var s1d = Desc(1, 1, 87, 3, 0, 0x20000);
                PlaybackHr.Check(D3D11.CreateTexture2D(gpu.Device, ref s1d, IntPtr.Zero, out s1), "CreateTexture2D(staging1x1)");

                byte[] ReadRt()
                {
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

                byte[] BlitAndRead(VideoFrame f)
                {
                    if (!compositor.Blit(f, rt, W, H, s1)) throw new InvalidOperationException("blit: " + compositor.LastError);
                    return ReadRt();
                }

                static double Mad(byte[] a, byte[] b)
                {
                    double s = 0;
                    for (int i = 0; i < a.Length; i++) s += Math.Abs(a[i] - b[i]);
                    return s / a.Length;
                }

                var lines = new List<string>();
                byte[]? prevStable = null;
                int idx = 0;
                while (idx < maxFrames)
                {
                    var f = dec.ReadFrame();
                    if (f is null) break;
                    if (idx == 0) { f.Dispose(); idx++; continue; }
                    Thread.Sleep(20); // 测试：给解码器/驱动一点时间后再做第一次 blit
                    var r0 = BlitAndRead(f);
                    Thread.Sleep(50);
                    var r0b = ReadRt();
                    var r1 = BlitAndRead(f);
                    Thread.Sleep(50);
                    var r1b = ReadRt();
                    var r2 = BlitAndRead(f);
                    string fmt(byte[] x) => prevStable is null ? "-" : Mad(x, prevStable).ToString("0.00");
                    lines.Add($"frame {idx} sub={f.SubresourceIndex}: vsPrev r0={fmt(r0)} r0b={fmt(r0b)} r1={fmt(r1)} r1b={fmt(r1b)} r2={fmt(r2)} | r0~r0b={Mad(r0, r0b):0.00} r0~r1={Mad(r0, r1):0.00} r1~r1b={Mad(r1, r1b):0.00} r1~r2={Mad(r1, r2):0.00} r1b~r2={Mad(r1b, r2):0.00}");
                    prevStable = r2;
                    f.Dispose();
                    idx++;
                    if (idx >= 5) break;
                }
                r["probeLines"] = lines;
                foreach (var l in lines) Console.WriteLine(l);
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
