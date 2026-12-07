using System;
using System.Runtime.InteropServices;

namespace BSFR.Native
{
    // The Direct3D 11 methods BSFR calls. Slots are the vtable order in d3d11.h.
    internal static unsafe class D3D11
    {
        internal const int MaxRenderTargets = 8;
        internal const int MaxViewports = 16;

        internal const uint RtvDimensionTexture2DArray = 5;
        internal const uint RtvDimensionTexture2DMSArray = 7;
        internal const uint SrvDimensionTexture2DArray = 5;
        internal const uint BindShaderResource = 0x8;
        internal const uint BindConstantBuffer = 0x4;
        internal const uint UsageDynamic = 2;
        internal const uint CpuAccessWrite = 0x10000;
        internal const uint MapWriteDiscard = 4;
        internal const int TopologyTriangleList = 4;

        // ID3D11DeviceChild / ID3D11View / ID3D11Texture2D
        internal static IntPtr GetDevice(IntPtr child)
        {
            IntPtr device;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Com.Method(child, 3))(child, &device);
            return device;
        }

        internal static IntPtr GetResource(IntPtr view)
        {
            IntPtr resource;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Com.Method(view, 7))(view, &resource);
            return resource;
        }

        internal static RenderTargetViewDesc GetDesc(IntPtr renderTargetView)
        {
            RenderTargetViewDesc desc;
            ((delegate* unmanaged[Stdcall]<IntPtr, RenderTargetViewDesc*, void>)Com.Method(renderTargetView, 8))(renderTargetView, &desc);
            return desc;
        }

        internal static Texture2DDesc GetTextureDesc(IntPtr texture)
        {
            Texture2DDesc desc;
            ((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, void>)Com.Method(texture, 10))(texture, &desc);
            return desc;
        }

        // ID3D11Device
        internal static IntPtr GetImmediateContext(IntPtr device)
        {
            IntPtr context;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Com.Method(device, 40))(device, &context);
            return context;
        }

        internal static IntPtr CreateBuffer(IntPtr device, BufferDesc desc)
        {
            IntPtr buffer;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, BufferDesc*, IntPtr, IntPtr*, int>)Com.Method(device, 3))(device, &desc, IntPtr.Zero, &buffer), "CreateBuffer");
            return buffer;
        }

        internal static IntPtr CreateTexture2D(IntPtr device, Texture2DDesc desc)
        {
            IntPtr texture;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)Com.Method(device, 5))(device, &desc, IntPtr.Zero, &texture), "CreateTexture2D");
            return texture;
        }

        internal static IntPtr CreateShaderResourceView(IntPtr device, IntPtr resource, ShaderResourceViewDesc desc)
        {
            IntPtr view;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ShaderResourceViewDesc*, IntPtr*, int>)Com.Method(device, 7))(device, resource, &desc, &view), "CreateShaderResourceView");
            return view;
        }

        internal static IntPtr CreateVertexShader(IntPtr device, byte[] bytecode) => CreateShader(device, 12, bytecode);

        internal static IntPtr CreatePixelShader(IntPtr device, byte[] bytecode) => CreateShader(device, 15, bytecode);

        internal static IntPtr CreateBlendState(IntPtr device, BlendDesc desc)
        {
            IntPtr state;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, BlendDesc*, IntPtr*, int>)Com.Method(device, 20))(device, &desc, &state), "CreateBlendState");
            return state;
        }

        internal static IntPtr CreateDepthStencilState(IntPtr device, DepthStencilDesc desc)
        {
            IntPtr state;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, DepthStencilDesc*, IntPtr*, int>)Com.Method(device, 21))(device, &desc, &state), "CreateDepthStencilState");
            return state;
        }

        internal static IntPtr CreateRasterizerState(IntPtr device, RasterizerDesc desc)
        {
            IntPtr state;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, RasterizerDesc*, IntPtr*, int>)Com.Method(device, 22))(device, &desc, &state), "CreateRasterizerState");
            return state;
        }

        // ID3D11DeviceContext
        internal static void UpdateConstantBuffer<T>(IntPtr context, IntPtr buffer, in T data)
            where T : unmanaged
        {
            MappedSubresource mapped;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MappedSubresource*, int>)Com.Method(context, 14))(context, buffer, 0, MapWriteDiscard, 0, &mapped), "Map");
            *(T*)mapped.data = data;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Method(context, 15))(context, buffer, 0);
        }

        internal static void CopyResource(IntPtr context, IntPtr destination, IntPtr source) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.Method(context, 47))(context, destination, source);

        internal static void ResolveSubresource(IntPtr context, IntPtr destination, uint destinationSubresource, IntPtr source, uint sourceSubresource, uint format) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, uint, uint, void>)Com.Method(context, 57))(context, destination, destinationSubresource, source, sourceSubresource, format);

        internal static void DrawInstanced(IntPtr context, uint vertexCount, uint instanceCount) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Com.Method(context, 21))(context, vertexCount, instanceCount, 0, 0);

        internal static void SetPrimitiveTopology(IntPtr context, int topology) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Com.Method(context, 24))(context, topology);

        internal static void SetInputLayout(IntPtr context, IntPtr layout) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(context, 17))(context, layout);

        // VSSetShader (11), PSSetShader (9), GSSetShader (23), HSSetShader (60), DSSetShader (64).
        internal static void SetShader(IntPtr context, int slot, IntPtr shader) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.Method(context, slot))(context, shader, null, 0);

        internal static void SetVertexShaderConstantBuffer(IntPtr context, IntPtr buffer) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 7))(context, 0, 1, &buffer);

        internal static void SetPixelShaderConstantBuffer(IntPtr context, IntPtr buffer) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 16))(context, 0, 1, &buffer);

        internal static void SetPixelShaderResource(IntPtr context, IntPtr view) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 8))(context, 0, 1, &view);

        internal static void SetRasterizerState(IntPtr context, IntPtr state) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(context, 43))(context, state);

        internal static void SetViewport(IntPtr context, Viewport viewport) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, Viewport*, void>)Com.Method(context, 44))(context, 1, &viewport);

        internal static void SetBlendState(IntPtr context, IntPtr state)
        {
            float* factor = stackalloc float[] { 1, 1, 1, 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Com.Method(context, 35))(context, state, factor, 0xffffffff);
        }

        internal static void SetDepthStencilState(IntPtr context, IntPtr state) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Method(context, 36))(context, state, 0);

        internal static void SetRenderTargets(IntPtr context, uint count, IntPtr* renderTargets, IntPtr depthStencil) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.Method(context, 33))(context, count, renderTargets, depthStencil);

        private static IntPtr CreateShader(IntPtr device, int slot, byte[] bytecode)
        {
            IntPtr shader;
            fixed (byte* code = bytecode)
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr, IntPtr, IntPtr*, int>)Com.Method(device, slot))(device, code, (IntPtr)bytecode.Length, IntPtr.Zero, &shader), "CreateShader");
            }

            return shader;
        }

        internal static void Check(int result, string what)
        {
            if (result < 0)
            {
                throw new InvalidOperationException($"{what} failed: 0x{result:x8}");
            }
        }

        internal struct Texture2DDesc
        {
            public uint width;
            public uint height;
            public uint mipLevels;
            public uint arraySize;
            public uint format;
            public uint sampleCount;
            public uint sampleQuality;
            public uint usage;
            public uint bindFlags;
            public uint cpuAccessFlags;
            public uint miscFlags;
        }

        // D3D11_RENDER_TARGET_VIEW_DESC, with the Texture2DArray / Texture2DMSArray members of its union.
        internal struct RenderTargetViewDesc
        {
            public uint format;
            public uint viewDimension;
            public uint union0;
            public uint union1;
            public uint union2;

            public uint FirstArraySlice => viewDimension == RtvDimensionTexture2DMSArray ? union0 : union1;

            public uint ArraySize => viewDimension == RtvDimensionTexture2DMSArray ? union1 : union2;
        }

        // D3D11_SHADER_RESOURCE_VIEW_DESC, with the Texture2DArray member of its union.
        internal struct ShaderResourceViewDesc
        {
            public uint format;
            public uint viewDimension;
            public uint mostDetailedMip;
            public uint mipLevels;
            public uint firstArraySlice;
            public uint arraySize;
        }

        internal struct BufferDesc
        {
            public uint byteWidth;
            public uint usage;
            public uint bindFlags;
            public uint cpuAccessFlags;
            public uint miscFlags;
            public uint structureByteStride;
        }

        internal struct RenderTargetBlendDesc
        {
            public int blendEnable;
            public int srcBlend;
            public int destBlend;
            public int blendOp;
            public int srcBlendAlpha;
            public int destBlendAlpha;
            public int blendOpAlpha;
            public byte renderTargetWriteMask;
        }

        internal struct BlendDesc
        {
            public int alphaToCoverageEnable;
            public int independentBlendEnable;
            public RenderTargetBlendDesc renderTarget0;
            public RenderTargetBlendDesc renderTarget1;
            public RenderTargetBlendDesc renderTarget2;
            public RenderTargetBlendDesc renderTarget3;
            public RenderTargetBlendDesc renderTarget4;
            public RenderTargetBlendDesc renderTarget5;
            public RenderTargetBlendDesc renderTarget6;
            public RenderTargetBlendDesc renderTarget7;
        }

        internal struct DepthStencilOpDesc
        {
            public int stencilFailOp;
            public int stencilDepthFailOp;
            public int stencilPassOp;
            public int stencilFunc;
        }

        internal struct DepthStencilDesc
        {
            public int depthEnable;
            public int depthWriteMask;
            public int depthFunc;
            public int stencilEnable;
            public byte stencilReadMask;
            public byte stencilWriteMask;
            public DepthStencilOpDesc frontFace;
            public DepthStencilOpDesc backFace;
        }

        internal struct RasterizerDesc
        {
            public int fillMode;
            public int cullMode;
            public int frontCounterClockwise;
            public int depthBias;
            public float depthBiasClamp;
            public float slopeScaledDepthBias;
            public int depthClipEnable;
            public int scissorEnable;
            public int multisampleEnable;
            public int antialiasedLineEnable;
        }

        internal struct Viewport
        {
            public float topLeftX;
            public float topLeftY;
            public float width;
            public float height;
            public float minDepth;
            public float maxDepth;
        }

        internal struct MappedSubresource
        {
            public IntPtr data;
            public uint rowPitch;
            public uint depthPitch;
        }
    }

    internal static unsafe class ShaderCompiler
    {
        // Compiles HLSL with Windows' d3dcompiler_47.dll, which every Windows 10 and 11 install has.
        internal static byte[] Compile(string source, string entryPoint, string target)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(source);
            fixed (byte* src = bytes)
            {
                int hr = D3DCompile(src, (IntPtr)bytes.Length, null, IntPtr.Zero, IntPtr.Zero, entryPoint, target, OptimizationLevel3, 0, out IntPtr code, out IntPtr errors);
                try
                {
                    if (hr < 0)
                    {
                        string? message = errors == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(BufferPointer(errors));
                        throw new InvalidOperationException($"Compiling {entryPoint} ({target}) failed: 0x{hr:x8} {message}");
                    }

                    var result = new byte[(long)BufferSize(code)];
                    Marshal.Copy(BufferPointer(code), result, 0, result.Length);
                    return result;
                }
                finally
                {
                    Com.Release(ref code);
                    Com.Release(ref errors);
                }
            }
        }

        private const uint OptimizationLevel3 = 1 << 15;

        private static IntPtr BufferPointer(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.Method(blob, 3))(blob);

        private static IntPtr BufferSize(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.Method(blob, 4))(blob);

        [DllImport("d3dcompiler_47.dll")]
        private static extern int D3DCompile(byte* source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string? name, IntPtr defines, IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entryPoint, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    }
}
