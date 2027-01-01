using System.Runtime.InteropServices;

namespace LiteCut.App.Interop;

// M5：SceneCompositor 用的 D3D11 绘图管线互操作（shader / input layout / vertex buffer / blend / rasterizer / sampler）。
// vtable 槽位与 d3d11.h 顺序一致；已用到的（Map 14 / Unmap 15 / OMSetRenderTargets 33 / Draw 13 /
// OMSetBlendState 35 / RSSetState 43 / RSSetViewports 44 / CreateInputLayout 11 / CreateVertexShader 12 /
// CreatePixelShader 15 / CreateBlendState 20 / CreateRasterizerState 22 / CreateSamplerState 23）与
// BinaryBacktrace 的 ID3D11Device / ID3D11DeviceContext 表对照过。

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_SUBRESOURCE_DATA
{
    public IntPtr pSysMem;
    public uint SysMemPitch;
    public uint SysMemSlicePitch;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_INPUT_ELEMENT_DESC
{
    public IntPtr SemanticName;
    public uint SemanticIndex;
    public uint Format;
    public uint InputSlot;
    public uint AlignedByteOffset;
    public uint InputSlotClass;
    public uint InstanceDataStepRate;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_BUFFER_DESC
{
    public uint ByteWidth;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
    public uint StructureByteStride;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_RENDER_TARGET_BLEND_DESC
{
    public int BlendEnable;
    public uint SrcBlend;
    public uint DestBlend;
    public uint BlendOp;
    public uint SrcBlendAlpha;
    public uint DestBlendAlpha;
    public uint BlendOpAlpha;
    public byte RenderTargetWriteMask;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11_BLEND_DESC
{
    public int AlphaToCoverageEnable;
    public int IndependentBlendEnable;
    public D3D11_RENDER_TARGET_BLEND_DESC RT0;
    public fixed byte Rest[7 * 32];
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_RASTERIZER_DESC
{
    public uint FillMode;
    public uint CullMode;
    public int FrontCounterClockwise;
    public int DepthBias;
    public float DepthBiasClamp;
    public float SlopeScaledDepthBias;
    public int DepthClipEnable;
    public int ScissorEnable;
    public int MultisampleEnable;
    public int AntialiasedLineEnable;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_SAMPLER_DESC
{
    public uint Filter;
    public uint AddressU;
    public uint AddressV;
    public uint AddressW;
    public float MipLODBias;
    public uint MaxAnisotropy;
    public uint ComparisonFunc;
    public float BorderColor0;
    public float BorderColor1;
    public float BorderColor2;
    public float BorderColor3;
    public float MinLOD;
    public float MaxLOD;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIEWPORT
{
    public float TopLeftX;
    public float TopLeftY;
    public float Width;
    public float Height;
    public float MinDepth;
    public float MaxDepth;
}

internal static unsafe class D3D11Draw
{
    // ---- ID3D11Device ----
    public static int CreateBuffer(IntPtr device, ref D3D11_BUFFER_DESC desc, IntPtr initData, out IntPtr buffer)
    {
        IntPtr r;
        fixed (D3D11_BUFFER_DESC* d = &desc)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_BUFFER_DESC*, IntPtr, IntPtr*, int>)Com.Vtbl(device)[3])(device, d, initData, &r);
            buffer = r; return hr;
        }
    }

    public static int CreateInputLayout(IntPtr device, D3D11_INPUT_ELEMENT_DESC* elements, uint count, IntPtr shaderBytecode, UIntPtr bytecodeLength, out IntPtr layout)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_INPUT_ELEMENT_DESC*, uint, IntPtr, UIntPtr, IntPtr*, int>)Com.Vtbl(device)[11])(device, elements, count, shaderBytecode, bytecodeLength, &r);
        layout = r; return hr;
    }

    public static int CreateVertexShader(IntPtr device, IntPtr bytecode, UIntPtr length, out IntPtr shader)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(device)[12])(device, bytecode, length, IntPtr.Zero, &r);
        shader = r; return hr;
    }

    public static int CreatePixelShader(IntPtr device, IntPtr bytecode, UIntPtr length, out IntPtr shader)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(device)[15])(device, bytecode, length, IntPtr.Zero, &r);
        shader = r; return hr;
    }

    public static int CreateBlendState(IntPtr device, ref D3D11_BLEND_DESC desc, out IntPtr state)
    {
        IntPtr r;
        fixed (D3D11_BLEND_DESC* d = &desc)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_BLEND_DESC*, IntPtr*, int>)Com.Vtbl(device)[20])(device, d, &r);
            state = r; return hr;
        }
    }

    public static int CreateRasterizerState(IntPtr device, ref D3D11_RASTERIZER_DESC desc, out IntPtr state)
    {
        IntPtr r;
        fixed (D3D11_RASTERIZER_DESC* d = &desc)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_RASTERIZER_DESC*, IntPtr*, int>)Com.Vtbl(device)[22])(device, d, &r);
            state = r; return hr;
        }
    }

    public static int CreateSamplerState(IntPtr device, ref D3D11_SAMPLER_DESC desc, out IntPtr state)
    {
        IntPtr r;
        fixed (D3D11_SAMPLER_DESC* d = &desc)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_SAMPLER_DESC*, IntPtr*, int>)Com.Vtbl(device)[23])(device, d, &r);
            state = r; return hr;
        }
    }

    // ---- ID3D11DeviceContext ----
    public static void PSSetShaderResources(IntPtr ctx, uint startSlot, uint numViews, IntPtr* srvs)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Com.Vtbl(ctx)[8])(ctx, startSlot, numViews, srvs);

    public static void PSSetShader(IntPtr ctx, IntPtr shader)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, int>)Com.Vtbl(ctx)[9])(ctx, shader, IntPtr.Zero, 0);

    public static void PSSetSamplers(IntPtr ctx, uint startSlot, uint numSamplers, IntPtr* samplers)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Com.Vtbl(ctx)[10])(ctx, startSlot, numSamplers, samplers);

    public static void VSSetShader(IntPtr ctx, IntPtr shader)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, int>)Com.Vtbl(ctx)[11])(ctx, shader, IntPtr.Zero, 0);

    public static void Draw(IntPtr ctx, uint vertexCount, uint startVertex)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Com.Vtbl(ctx)[13])(ctx, vertexCount, startVertex);

    public static void IASetInputLayout(IntPtr ctx, IntPtr layout)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Vtbl(ctx)[17])(ctx, layout);

    public static void IASetVertexBuffers(IntPtr ctx, uint startSlot, uint numBuffers, IntPtr* buffers, uint* strides, uint* offsets)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, uint*, int>)Com.Vtbl(ctx)[18])(ctx, startSlot, numBuffers, buffers, strides, offsets);

    public static void IASetPrimitiveTopology(IntPtr ctx, uint topology)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Vtbl(ctx)[24])(ctx, topology);

    public static void OMSetBlendState(IntPtr ctx, IntPtr blend, float* factor, uint mask)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, int>)Com.Vtbl(ctx)[35])(ctx, blend, factor, mask);

    public static void RSSetState(IntPtr ctx, IntPtr state)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Vtbl(ctx)[43])(ctx, state);

    public static void RSSetViewports(IntPtr ctx, uint count, D3D11_VIEWPORT* viewports)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, int>)Com.Vtbl(ctx)[44])(ctx, count, viewports);

    // ---- d3dcompiler ----
    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true, CharSet = CharSet.Ansi)]
    public static extern int D3DCompile(IntPtr pSrcData, UIntPtr srcDataSize, IntPtr pSourceName, IntPtr pDefines, IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint, [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint flags1, uint flags2, out IntPtr ppCode, out IntPtr ppErrorMsgs);

    // ID3DBlob vtable: 0 QI, 1 AddRef, 2 Release, 3 GetBufferPointer, 4 GetBufferSize
    public static IntPtr BlobPointer(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.Vtbl(blob)[3])(blob);
    public static UIntPtr BlobSize(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Com.Vtbl(blob)[4])(blob);

    public static string BlobText(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return "";
        var p = BlobPointer(blob);
        if (p == IntPtr.Zero) return "";
        return Marshal.PtrToStringAnsi(p) ?? "";
    }
}
