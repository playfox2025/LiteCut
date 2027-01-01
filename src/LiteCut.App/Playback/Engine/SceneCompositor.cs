using System.Diagnostics;
using System.Windows;
using LiteCut.App.Interop;
using LiteCut.App.Preview;
using LiteCut.Core.Model;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M5 场景合成器（计划 §10）：把 PlaybackScene 里的全部可见图层（视频层/图片层/文字层，
/// 带变换与透明度）按从底到顶叠到同一张 BGRA8 输出纹理。
/// - 视频层：每层一个 GpuCompositor（D3D11 VideoProcessor 做 NV12→BGRA 与缩放）输出到该层的离屏纹理；
/// - 图片/文字层：UI 线程预渲染好的 BGRA 像素做成 SRV；
/// - 合成：自写 HLSL（VS 全屏四边形顶点，PS 纹理采样 × 不透明度），预乘 alpha 的 src-over 混合，
///   逐层 Draw 6 个顶点；最后把中心小块拷到 staging 并 Map(READ) 同步（同 GpuCompositor 的同步约定）。
/// 只在会话 tick 线程调用（由 D3DImagePresenter 的锁串行化），不持有自己的线程。
/// </summary>
public sealed class SceneCompositor : IDisposable
{
    private const string VsSource = """
        struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; float op : TEXCOORD1; };
        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; float op : TEXCOORD1; };
        VSOut VSMain(VSIn i) { VSOut o; o.pos = float4(i.pos, 0.0, 1.0); o.uv = i.uv; o.op = i.op; return o; }
        """;

    private const string PsSource = """
        Texture2D tex0 : register(t0);
        SamplerState smp0 : register(s0);
        struct PSIn { float4 pos : SV_Position; float2 uv : TEXCOORD0; float op : TEXCOORD1; };
        float4 PSMain(PSIn i) : SV_Target
        {
            float4 c = tex0.Sample(smp0, i.uv);
            // 纹理是预乘 alpha（Pbgra32 / 背景黑），不透明度直接乘整个颜色
            return c * i.op;
        }
        """;

    private readonly GpuDevice _gpu;
    private readonly Stopwatch _sw = new();
    private readonly Dictionary<string, ContentEntry> _content = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VideoEntry> _video = new(StringComparer.Ordinal);

    private sealed class ContentEntry
    {
        public IntPtr Tex, Srv;
        public int W, H;
        public double ContentW, ContentH;
        public bool IsText;
    }

    private sealed class VideoEntry
    {
        public GpuCompositor Compositor = null!;
        public IntPtr Tex, Srv;
        public int W, H;
    }

    private IntPtr _vs, _ps, _layout, _blend, _raster, _sampler, _vb, _outRtv, _outTex;
    private int _outW, _outH, _vbCapacity;
    private bool _pipelineBuilt, _disposed;

    public SceneCompositor(GpuDevice gpu)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
    }

    /// <summary>成功合成的场景帧数。</summary>
    public long BlittedFrames { get; private set; }
    /// <summary>成功画到输出上的图层数（累计）。</summary>
    public long LayersDrawn { get; private set; }
    public double LastSyncMs { get; private set; }
    public string LastError { get; private set; } = "";
    public double LastSignature { get; private set; }

    /// <summary>UI 线程：把文字/图片层内容做成静态纹理。可在 Attach 后、播放前调用。</summary>
    public void SetContent(IEnumerable<SceneContent> items)
    {
        foreach (var it in items)
        {
            if (_content.ContainsKey(it.ClipId)) continue;
            if (it.Width <= 0 || it.Height <= 0 || it.Bgra.Length == 0) continue;
            CreateContentTexture(it, out var tex, out var srv);
            _content[it.ClipId] = new ContentEntry
            {
                Tex = tex, Srv = srv, W = it.Width, H = it.Height,
                ContentW = it.ContentWidth, ContentH = it.ContentHeight, IsText = it.IsText,
            };
        }
    }

    private unsafe void CreateContentTexture(SceneContent it, out IntPtr tex, out IntPtr srv)
    {
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)it.Width,
            Height = (uint)it.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = 87, // B8G8R8A8_UNORM
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 0,
            BindFlags = 0x8 /*SHADER_RESOURCE*/,
            CPUAccessFlags = 0,
            MiscFlags = 0,
        };
        var init = new D3D11_SUBRESOURCE_DATA
        {
            SysMemPitch = (uint)(it.Width * 4),
            SysMemSlicePitch = (uint)(it.Width * it.Height * 4),
        };
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(it.Bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            init.pSysMem = handle.AddrOfPinnedObject();
            PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref desc, (IntPtr)(&init), out tex), "CreateTexture2D(content)");
        }
        finally
        {
            handle.Free();
        }
        PlaybackHr.Check(D3D11.CreateShaderResourceView(_gpu.Device, tex, IntPtr.Zero, out srv), "CreateShaderResourceView(content)");
    }

    private unsafe void EnsurePipeline()
    {
        if (_pipelineBuilt) return;
        IntPtr vsCode = IntPtr.Zero, psCode = IntPtr.Zero;
        try
        {
            Compile(VsSource, "VSMain", "vs_4_0", out vsCode);
            Compile(PsSource, "PSMain", "ps_4_0", out psCode);
            PlaybackHr.Check(D3D11Draw.CreateVertexShader(_gpu.Device, D3D11Draw.BlobPointer(vsCode), D3D11Draw.BlobSize(vsCode), out _vs), "CreateVertexShader");
            PlaybackHr.Check(D3D11Draw.CreatePixelShader(_gpu.Device, D3D11Draw.BlobPointer(psCode), D3D11Draw.BlobSize(psCode), out _ps), "CreatePixelShader");

            var nPos = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("POSITION");
            var nUv = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("TEXCOORD");
            try
            {
                var elems = stackalloc D3D11_INPUT_ELEMENT_DESC[3];
                elems[0] = new D3D11_INPUT_ELEMENT_DESC { SemanticName = nPos, SemanticIndex = 0, Format = 16 /*R32G32_FLOAT*/, InputSlot = 0, AlignedByteOffset = 0 };
                elems[1] = new D3D11_INPUT_ELEMENT_DESC { SemanticName = nUv, SemanticIndex = 0, Format = 16, InputSlot = 0, AlignedByteOffset = 8 };
                elems[2] = new D3D11_INPUT_ELEMENT_DESC { SemanticName = nUv, SemanticIndex = 1, Format = 41 /*R32_FLOAT*/, InputSlot = 0, AlignedByteOffset = 16 };
                PlaybackHr.Check(D3D11Draw.CreateInputLayout(_gpu.Device, elems, 3, D3D11Draw.BlobPointer(vsCode), D3D11Draw.BlobSize(vsCode), out _layout), "CreateInputLayout");
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(nPos);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(nUv);
            }

            var bd = default(D3D11_BLEND_DESC);
            bd.RT0.BlendEnable = 1;
            bd.RT0.SrcBlend = 2; // D3D11_BLEND_ONE（注意枚举从 1=ZERO 开始）
            bd.RT0.DestBlend = 6; // INV_SRC_ALPHA
            bd.RT0.BlendOp = 1; // ADD
            bd.RT0.SrcBlendAlpha = 2; // ONE
            bd.RT0.DestBlendAlpha = 6;
            bd.RT0.BlendOpAlpha = 1;
            bd.RT0.RenderTargetWriteMask = 0x0F;
            PlaybackHr.Check(D3D11Draw.CreateBlendState(_gpu.Device, ref bd, out _blend), "CreateBlendState");

            var rd = new D3D11_RASTERIZER_DESC { FillMode = 3 /*SOLID*/, CullMode = 1 /*NONE*/, DepthClipEnable = 1 };
            PlaybackHr.Check(D3D11Draw.CreateRasterizerState(_gpu.Device, ref rd, out _raster), "CreateRasterizerState");

            var sd = new D3D11_SAMPLER_DESC
            {
                Filter = 0x15, // D3D11_FILTER_MIN_MAG_MIP_LINEAR
                AddressU = 3, AddressV = 3, AddressW = 3, // CLAMP
                MaxAnisotropy = 1, ComparisonFunc = 0,
                MinLOD = 0, MaxLOD = float.MaxValue,
            };
            PlaybackHr.Check(D3D11Draw.CreateSamplerState(_gpu.Device, ref sd, out _sampler), "CreateSamplerState");
            _pipelineBuilt = true;
        }
        finally
        {
            Com.SafeRelease(ref vsCode);
            Com.SafeRelease(ref psCode);
        }
    }

    private unsafe void Compile(string source, string entry, string target, out IntPtr bytecode)
    {
        var ansi = System.Text.Encoding.ASCII.GetBytes(source);
        IntPtr code = IntPtr.Zero, err = IntPtr.Zero;
        fixed (byte* p = ansi)
        {
            int hr = D3D11Draw.D3DCompile((IntPtr)p, (UIntPtr)ansi.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, entry, target, 0, 0, out code, out err);
            string text = D3D11Draw.BlobText(err);
            Com.SafeRelease(ref err);
            if (hr < 0 || code == IntPtr.Zero)
            {
                Com.SafeRelease(ref code);
                throw new InvalidOperationException($"D3DCompile({entry}/{target}) 0x{hr:X8}: {text}");
            }
        }
        bytecode = code;
    }

    private unsafe void EnsureVertexBuffer(int layers)
    {
        if (_vb != IntPtr.Zero && _vbCapacity >= layers) return;
        Com.SafeRelease(ref _vb);
        _vbCapacity = Math.Max(layers, 64);
        var bd = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)(_vbCapacity * 6 * 20),
            Usage = 2, // DYNAMIC
            BindFlags = 1, // VERTEX_BUFFER
            CPUAccessFlags = 0x10000, // WRITE
            MiscFlags = 0,
            StructureByteStride = 0,
        };
        PlaybackHr.Check(D3D11Draw.CreateBuffer(_gpu.Device, ref bd, IntPtr.Zero, out _vb), "CreateBuffer(vertex)");
    }

    private void EnsureOutput(IntPtr dst, int w, int h)
    {
        if (_outRtv != IntPtr.Zero && _outTex == dst && _outW == w && _outH == h) return;
        Com.SafeRelease(ref _outRtv);
        PlaybackHr.Check(D3D11.CreateRenderTargetView(_gpu.Device, dst, IntPtr.Zero, out _outRtv), "CreateRenderTargetView(scene out)");
        _outTex = dst; _outW = w; _outH = h;
    }

    private VideoEntry EnsureVideoLayer(string clipId, int w, int h)
    {
        if (_video.TryGetValue(clipId, out var e) && e.W == w && e.H == h) return e;
        if (e != null)
        {
            e.Compositor.Dispose();
            Com.SafeRelease(ref e.Tex);
            Com.SafeRelease(ref e.Srv);
            _video.Remove(clipId);
        }
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = 87, // B8G8R8A8_UNORM
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 0, BindFlags = 0x20 | 0x8, CPUAccessFlags = 0, MiscFlags = 0,
        };
        PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref desc, IntPtr.Zero, out IntPtr tex), "CreateTexture2D(scene layer)");
        IntPtr srv = IntPtr.Zero;
        try
        {
            PlaybackHr.Check(D3D11.CreateShaderResourceView(_gpu.Device, tex, IntPtr.Zero, out srv), "CreateShaderResourceView(scene layer)");
            var comp = new GpuCompositor(_gpu);
            var entry = new VideoEntry { Compositor = comp, Tex = tex, Srv = srv, W = w, H = h };
            _video[clipId] = entry;
            return entry;
        }
        catch
        {
            Com.SafeRelease(ref srv);
            Com.SafeRelease(ref tex);
            throw;
        }
    }

    /// <summary>把整个场景合成到 dstTexture(dstW×dstH BGRA8)，同步并写签名。返回 false 时 LastError 有原因。</summary>
    public unsafe bool Render(PlaybackScene scene, IntPtr dstTexture, int dstW, int dstH, IntPtr staging1x1)
    {
        if (_disposed) return false;
        try
        {
            EnsurePipeline();
            EnsureOutput(dstTexture, dstW, dstH);
            int seqW = Math.Max(1, scene.SequenceWidth), seqH = Math.Max(1, scene.SequenceHeight);

            var srvs = new List<IntPtr>(scene.Layers.Count);
            var quads = new List<(Point[] C, float Op, int Rot)>(scene.Layers.Count);
            foreach (var layer in scene.Layers)
            {
                var clip = layer.Clip;
                Rect bounds;
                IntPtr srv;
                int rot = 0;
                if (clip.IsText || clip.IsImage)
                {
                    if (!_content.TryGetValue(clip.ClipId, out var ce)) continue;
                    srv = ce.Srv;
                    bounds = clip.IsText
                        ? new Rect(0, 0, ce.ContentW, ce.ContentH)
                        : LayerGeometry.Fit(seqW, seqH, ce.ContentW, ce.ContentH);
                }
                else
                {
                    var frame = layer.Frame;
                    if (frame == null) continue;
                    // M6：旋转由 UV 采样方向 + 长宽互换完成（MF 帧未旋转；ffmpeg pipe 帧已自动旋转，rot=0）。
                    rot = ((int)Math.Round(layer.RotationCwDegrees / 90.0)) & 3;
                    bool swap = rot == 1 || rot == 3;
                    int fw = frame.CodedWidth > 0 ? frame.CodedWidth : Math.Max(1, clip.Width);
                    int fh = frame.CodedHeight > 0 ? frame.CodedHeight : Math.Max(1, clip.Height);
                    int cw = swap ? fh : fw;
                    int ch = swap ? fw : fh;
                    bounds = LayerGeometry.Fit(seqW, seqH, cw, ch);
                    int bw = Math.Max(2, (int)Math.Round(bounds.Width * dstW / seqW));
                    int bh = Math.Max(2, (int)Math.Round(bounds.Height * dstH / seqH));
                    if ((bw & 1) != 0) bw++;
                    if ((bh & 1) != 0) bh++;
                    // 图层纹理按未旋转的解码帧方向存放：90/270 时长宽互换，Blit 才能等比缩放。
                    int lw = swap ? bh : bw;
                    int lh = swap ? bw : bh;
                    var ve = EnsureVideoLayer(clip.ClipId, lw, lh);
                    if (!ve.Compositor.Blit(frame, ve.Tex, lw, lh, staging1x1))
                    {
                        LastError = "layer blit: " + ve.Compositor.LastError;
                        continue;
                    }
                    srv = ve.Srv;
                }
                var t = clip.Transform ?? TransformState.Center(seqW, seqH);
                var m = LayerGeometry.LayerMatrix(bounds, t, seqW, seqH, dstW, dstH);
                var corners = LayerGeometry.Corners(m, bounds);
                float op = (float)Math.Clamp(t.Opacity * clip.Opacity, 0, 1);
                srvs.Add(srv);
                quads.Add((corners, op, rot));
            }

            int n = srvs.Count;
            if (n > 0) EnsureVertexBuffer(n);
            int drawn = 0;
            if (n > 0)
            {
                PlaybackHr.Check(D3D11.Map(_gpu.Context, _vb, 0, 4 /*WRITE_DISCARD*/, 0, out var mapped), "Map(vb)");
                try
                {
                    float* p = (float*)mapped.pData;
                    int[] tri = { 0, 1, 2, 0, 2, 3 };
                    float[] us = { 0, 1, 1, 0 };
                    float[] vs = { 0, 0, 1, 1 };
                    for (int li = 0; li < n; li++)
                    {
                        var (c, op, rot) = quads[li];
                        float* q = p + li * 30;
                        for (int k = 0; k < 6; k++)
                        {
                            int ci = tri[k];
                            float* v = q + k * 5;
                            v[0] = (float)(c[ci].X * 2.0 / dstW - 1.0);
                            v[1] = (float)(1.0 - c[ci].Y * 2.0 / dstH);
                            int ui = (ci - rot + 4) & 3;
                            v[2] = us[ui];
                            v[3] = vs[ui];
                            v[4] = op;
                        }
                    }
                    drawn = n;
                }
                finally
                {
                    D3D11.Unmap(_gpu.Context, _vb, 0);
                }
            }

            var ctx = _gpu.Context;
            IntPtr rtv = _outRtv;
            D3D11.OMSetRenderTargets(ctx, 1, &rtv);
            float* clear = stackalloc float[4];
            clear[0] = 0; clear[1] = 0; clear[2] = 0; clear[3] = 1;
            D3D11.ClearRenderTargetView(ctx, rtv, clear);

            if (drawn > 0)
            {
                var vp = new D3D11_VIEWPORT { TopLeftX = 0, TopLeftY = 0, Width = dstW, Height = dstH, MinDepth = 0, MaxDepth = 1 };
                D3D11Draw.RSSetViewports(ctx, 1, &vp);
                D3D11Draw.RSSetState(ctx, _raster);
                float* factor = stackalloc float[4];
                factor[0] = factor[1] = factor[2] = factor[3] = 0;
                D3D11Draw.OMSetBlendState(ctx, _blend, factor, 0xFFFFFFFF);
                D3D11Draw.IASetInputLayout(ctx, _layout);
                IntPtr vb = _vb;
                uint stride = 20, offset = 0;
                D3D11Draw.IASetVertexBuffers(ctx, 0, 1, &vb, &stride, &offset);
                D3D11Draw.IASetPrimitiveTopology(ctx, 4 /*TRIANGLELIST*/);
                D3D11Draw.VSSetShader(ctx, _vs);
                D3D11Draw.PSSetShader(ctx, _ps);
                IntPtr smp = _sampler;
                D3D11Draw.PSSetSamplers(ctx, 0, 1, &smp);
                // scene.Layers 是「越靠前越上层」（轨道 Index 降序），绘制要自底向上。
                for (int i = drawn - 1; i >= 0; i--)
                {
                    IntPtr s = srvs[i];
                    D3D11Draw.PSSetShaderResources(ctx, 0, 1, &s);
                    D3D11Draw.Draw(ctx, 6, (uint)(i * 6));
                }
                IntPtr nullSrv = IntPtr.Zero;
                D3D11Draw.PSSetShaderResources(ctx, 0, 1, &nullSrv);
            }
            int zero = 0;
            D3D11.OMSetRenderTargets(ctx, 0, (IntPtr*)&zero);

            // 同步 + 诊断签名（同 GpuCompositor）
            _sw.Restart();
            int pw = Math.Min(GpuCompositor.PatchW, dstW), ph = Math.Min(GpuCompositor.PatchH, dstH);
            int px = (dstW - pw) / 2, py = (dstH - ph) / 2;
            var box = new D3D11_BOX { Left = (uint)px, Top = (uint)py, Front = 0, Right = (uint)(px + pw), Bottom = (uint)(py + ph), Back = 1 };
            D3D11.CopySubresourceRegion(ctx, staging1x1, 0, 0, 0, 0, dstTexture, 0, ref box);
            PlaybackHr.Check(D3D11.Map(ctx, staging1x1, 0, 1 /*READ*/, 0, out var mp), "Map(sync)");
            double sum = 0;
            byte* bp = (byte*)mp.pData;
            for (int y = 0; y < ph; y++)
            {
                byte* row = bp + (long)y * mp.RowPitch;
                for (int x = 0; x < pw * 4; x += 4) sum += row[x] + row[x + 1] + row[x + 2];
            }
            D3D11.Unmap(ctx, staging1x1, 0);
            LastSyncMs = _sw.Elapsed.TotalMilliseconds;
            LastSignature = sum / (pw * ph * 3.0);
            BlittedFrames++;
            LayersDrawn += drawn;
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var v in _video.Values)
        {
            v.Compositor.Dispose();
            Com.SafeRelease(ref v.Tex);
            Com.SafeRelease(ref v.Srv);
        }
        _video.Clear();
        foreach (var c in _content.Values)
        {
            Com.SafeRelease(ref c.Tex);
            Com.SafeRelease(ref c.Srv);
        }
        _content.Clear();
        Com.SafeRelease(ref _outRtv);
        _outTex = IntPtr.Zero; _outW = _outH = 0;
        Com.SafeRelease(ref _vs);
        Com.SafeRelease(ref _ps);
        Com.SafeRelease(ref _layout);
        Com.SafeRelease(ref _blend);
        Com.SafeRelease(ref _raster);
        Com.SafeRelease(ref _sampler);
        Com.SafeRelease(ref _vb);
        _pipelineBuilt = false;
        _vbCapacity = 0;
    }
}
