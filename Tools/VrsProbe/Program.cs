// Checks how NVIDIA's Direct3D 11 variable rate shading applies to a render target array drawn in one instanced pass,
// the way Unity renders both eyes with Single Pass Instanced stereo. Run it on Windows: VrsProbe.exe
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using BSFR.Native;

namespace BSFR.VrsProbe
{
    internal static unsafe class Program
    {
        private const int Size = 256;
        private const int Tiles = Size / NvApi.TileSize;
        private const uint FormatRgba8 = 28;
        private const uint FormatR8Uint = 62;

        // Shading rate image values: index 0 shades every pixel, 1 every 2x2 pixels, 2 every 4x4 pixels.
        private static readonly NvApi.ShadingRate[] Rates = { NvApi.ShadingRate.X1PerPixel, NvApi.ShadingRate.X1Per2x2, NvApi.ShadingRate.X1Per4x4 };
        private static readonly NvApi.ShadingRate[] CullRates = { NvApi.ShadingRate.X1PerPixel, NvApi.ShadingRate.Cull, NvApi.ShadingRate.Cull };
        private static NvApi.ShadingRate[] _rates = Rates;
        private static uint _sriBindFlags = 0x8;
        private static bool _simple;

        // Per layer, the rate index of each quadrant: top left, top right, bottom left, bottom right.
        private static readonly byte[][] Patterns = { new byte[] { 2, 0, 1, 0 }, new byte[] { 0, 2, 0, 1 } };

        private const string VertexShader = @"
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; uint layer : SV_RenderTargetArrayIndex; };
VOut main(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    VOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.uv = uv * 0.5;
    o.layer = instance;
    return o;
}";

        // Give every pixel a different color, so a group of pixels shaded once shows up as one color: one from the
        // pixel position, one from an interpolated value.
        private const string PixelShaderPosition = @"
float4 main(float4 pos : SV_Position) : SV_Target
{
    uint2 p = (uint2)pos.xy;
    uint h = p.x * 1973u + p.y * 9277u + 26699u;
    h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
    return float4((h & 255) / 255.0, ((h >> 8) & 255) / 255.0, ((h >> 16) & 255) / 255.0, 1);
}";

        private const string PixelShaderInterpolated = @"
float4 main(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target
{
    uint2 p = (uint2)(uv * 2560.0);
    uint h = p.x * 1973u + p.y * 9277u + 26699u;
    h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
    return float4((h & 255) / 255.0, ((h >> 8) & 255) / 255.0, ((h >> 16) & 255) / 255.0, 1);
}";

        private static int Main(string[] args)
        {
            try
            {
                if (Array.IndexOf(args, "--cull") >= 0)
                {
                    _rates = CullRates;
                }

                _simple = Array.IndexOf(args, "--simple") >= 0;
                if (Array.IndexOf(args, "--uav") >= 0)
                {
                    _sriBindFlags = 0x8 | 0x80;
                }

                Console.WriteLine($"Rates: {string.Join(", ", _rates)}; shading rate image bind flags 0x{_sriBindFlags:x}");
                return Run();
            }
            catch (Exception e)
            {
                Console.WriteLine("FAILED: " + e);
                return 2;
            }
        }

        private static int Run()
        {
            IntPtr adapter = FindNvidiaAdapter(out string adapterName);
            Console.WriteLine("Adapter: " + adapterName);

            int* levels = stackalloc int[] { 0xb100, 0xb000 };
            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels, 2, 7, out IntPtr device, out int level, out IntPtr context), "D3D11CreateDevice");
            Console.WriteLine($"Feature level: 0x{level:x}");

            uint rtIndexFromVs = 0;
            int optionsResult = ((delegate* unmanaged[Stdcall]<IntPtr, int, uint*, uint, int>)Com.Method(device, 33))(device, 15, &rtIndexFromVs, 4);
            Console.WriteLine($"Render target array index from the vertex shader: {(optionsResult == 0 && rtIndexFromVs != 0 ? "yes" : "no")}");

            int status = NvApi.Initialize();
            Console.WriteLine($"NvAPI_Initialize: {status}");
            if (status != NvApi.Ok)
            {
                return 1;
            }

            bool vrs = NvApi.SupportsVariableRateShading(device);
            Console.WriteLine($"Variable rate shading supported: {vrs}");
            if (!vrs)
            {
                return 1;
            }

            IntPtr vs = CreateShader(device, 12, Compile(_simple ? VertexShader.Replace("; uint layer : SV_RenderTargetArrayIndex", "").Replace("    o.layer = instance;\n", "") : VertexShader, "vs_5_0"));
            uint layerCount = _simple ? 1u : 2u;
            IntPtr psPosition = CreateShader(device, 15, Compile(PixelShaderPosition, "ps_5_0"));
            IntPtr psInterpolated = CreateShader(device, 15, Compile(PixelShaderInterpolated, "ps_5_0"));

            var targetDesc = new Texture2DDesc { width = Size, height = Size, mipLevels = 1, arraySize = layerCount, format = FormatRgba8, sampleCount = 1, bindFlags = 0x20 };
            IntPtr target = CreateTexture(device, targetDesc, null);
            var rtvDesc = _simple ? new RtvDesc { format = FormatRgba8, viewDimension = 4 } : new RtvDesc { format = FormatRgba8, viewDimension = 5, mipSlice = 0, firstArraySlice = 0, arraySize = 2 };
            IntPtr rtv;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, RtvDesc*, IntPtr*, int>)Com.Method(device, 9))(device, target, &rtvDesc, &rtv), "CreateRenderTargetView");

            var stagingDesc = targetDesc;
            stagingDesc.usage = 3;
            stagingDesc.bindFlags = 0;
            stagingDesc.cpuAccessFlags = 0x20000;
            IntPtr staging = CreateTexture(device, stagingDesc, null);

            IntPtr sri2D = CreateShadingRateImage(device, new[] { Patterns[0] });
            IntPtr sriArray = CreateShadingRateImage(device, Patterns);
            Check(NvApi.CreateShadingRateResourceView(device, sri2D, 1, out IntPtr view2D), "CreateShadingRateResourceView (2D)");
            Check(NvApi.CreateShadingRateResourceView(device, sriArray, 2, out IntPtr viewArray), "CreateShadingRateResourceView (array)");

            Console.WriteLine($"SetViewportsPixelShadingRates with 17 viewports (should fail): {NvApi.SetViewportsPixelShadingRatesUnchecked(context, 17)}");
            Console.WriteLine();
            Console.WriteLine("Expected per layer (quadrants TL TR BL BR): layer 0 = 4x4 1x1 2x2 1x1, layer 1 = 1x1 4x4 1x1 2x2");
            foreach (var (psName, ps) in new[] { ("color from SV_Position", psPosition), ("color from interpolated UV", psInterpolated) })
            foreach (var (name, view) in new[] { ("no VRS", IntPtr.Zero), ("2D shading rate image (layer 0's pattern)", view2D), ("2-layer shading rate image", viewArray) })
            {
                float* clear = stackalloc float[] { 0, 0, 0, 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Com.Method(context, 50))(context, rtv, clear);

                ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Com.Method(context, 24))(context, 4);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Com.Method(context, 11))(context, vs, IntPtr.Zero, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Com.Method(context, 9))(context, ps, IntPtr.Zero, 0);
                IntPtr rtvs = rtv;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.Method(context, 33))(context, 1, &rtvs, IntPtr.Zero);
                var viewport = new Viewport { width = Size, height = Size, maxDepth = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, Viewport*, void>)Com.Method(context, 44))(context, 1, &viewport);
                if (view != IntPtr.Zero)
                {
                    // After RSSetViewports, which may reset per-viewport shading rates.
                    Check(NvApi.SetViewportsPixelShadingRates(context, _rates), "SetViewportsPixelShadingRates");
                    Check(NvApi.SetShadingRateResourceView(context, view), "SetShadingRateResourceView");
                }

                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Com.Method(context, 21))(context, 3, layerCount, 0, 0);

                if (view != IntPtr.Zero)
                {
                    Check(NvApi.SetShadingRateResourceView(context, IntPtr.Zero), "SetShadingRateResourceView (reset)");
                    Check(NvApi.SetViewportsPixelShadingRates(context, null), "SetViewportsPixelShadingRates (off)");
                }

                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.Method(context, 47))(context, staging, target);
                Console.WriteLine($"{psName}, {name}:");
                for (uint layer = 0; layer < layerCount; layer++)
                {
                    Console.WriteLine($"  layer {layer}: {string.Join(" ", ReadQuadrantRates(context, staging, layer))}");
                }
            }

            return 0;
        }

        private static IntPtr CreateShadingRateImage(IntPtr device, byte[][] layers)
        {
            var desc = new Texture2DDesc { width = Tiles, height = Tiles, mipLevels = 1, arraySize = (uint)layers.Length, format = FormatR8Uint, sampleCount = 1, bindFlags = _sriBindFlags };
            var texels = new byte[layers.Length][];
            var handles = new List<GCHandle>();
            var data = new SubresourceData[layers.Length];
            for (int l = 0; l < layers.Length; l++)
            {
                texels[l] = new byte[Tiles * Tiles];
                for (int y = 0; y < Tiles; y++)
                {
                    for (int x = 0; x < Tiles; x++)
                    {
                        texels[l][y * Tiles + x] = layers[l][(y < Tiles / 2 ? 0 : 2) + (x < Tiles / 2 ? 0 : 1)];
                    }
                }

                GCHandle handle = GCHandle.Alloc(texels[l], GCHandleType.Pinned);
                handles.Add(handle);
                data[l] = new SubresourceData { sysMem = handle.AddrOfPinnedObject(), sysMemPitch = Tiles, sysMemSlicePitch = Tiles * Tiles };
            }

            try
            {
                fixed (SubresourceData* initial = data)
                {
                    return CreateTexture(device, desc, initial);
                }
            }
            finally
            {
                handles.ForEach(h => h.Free());
            }
        }

        private static List<string> ReadQuadrantRates(IntPtr context, IntPtr staging, uint layer)
        {
            MappedSubresource mapped;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MappedSubresource*, int>)Com.Method(context, 14))(context, staging, layer, 1, 0, &mapped), "Map");
            var pixels = new uint[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                uint* row = (uint*)((byte*)mapped.data + y * mapped.rowPitch);
                for (int x = 0; x < Size; x++)
                {
                    pixels[y * Size + x] = row[x];
                }
            }

            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Method(context, 15))(context, staging, layer);

            var rates = new List<string>();
            for (int q = 0; q < 4; q++)
            {
                int x0 = (q % 2) * Size / 2;
                int y0 = (q / 2) * Size / 2;
                int black = 0;
                for (int y = y0; y < y0 + Size / 2; y++)
                {
                    for (int x = x0; x < x0 + Size / 2; x++)
                    {
                        black += (pixels[y * Size + x] & 0xffffff) == 0 ? 1 : 0;
                    }
                }

                string rate = Uniform(pixels, x0, y0, 4) > 0.9 ? "4x4" : Uniform(pixels, x0, y0, 2) > 0.9 ? "2x2" : "1x1";
                rates.Add(black > Size * Size / 8 ? "cull" : rate);
            }

            return rates;
        }

        // The share of block x block groups in a quadrant whose pixels all have the same color.
        private static double Uniform(uint[] pixels, int x0, int y0, int block)
        {
            int uniform = 0;
            int total = 0;
            for (int by = y0; by < y0 + Size / 2; by += block)
            {
                for (int bx = x0; bx < x0 + Size / 2; bx += block)
                {
                    uint first = pixels[by * Size + bx];
                    bool same = true;
                    for (int y = by; y < by + block && same; y++)
                    {
                        for (int x = bx; x < bx + block && same; x++)
                        {
                            same = pixels[y * Size + x] == first;
                        }
                    }

                    total++;
                    uniform += same ? 1 : 0;
                }
            }

            return (double)uniform / total;
        }

        private static IntPtr FindNvidiaAdapter(out string name)
        {
            Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(ref factoryId, out IntPtr factory), "CreateDXGIFactory1");
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Method(factory, 12))(factory, i, &adapter) != 0)
                {
                    break;
                }

                AdapterDesc desc;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc*, int>)Com.Method(adapter, 8))(adapter, &desc), "GetDesc");
                if (desc.vendorId == 0x10de)
                {
                    name = new string(desc.description);
                    return adapter;
                }

                Com.Release(ref adapter);
            }

            throw new InvalidOperationException("No NVIDIA adapter found.");
        }

        private static byte[] Compile(string source, string target)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(source);
            fixed (byte* src = bytes)
            {
                int hr = D3DCompile(src, (IntPtr)bytes.Length, null, IntPtr.Zero, IntPtr.Zero, "main", target, 0, 0, out IntPtr code, out IntPtr errors);
                if (hr != 0)
                {
                    string message = errors == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(BlobPointer(errors));
                    throw new InvalidOperationException($"D3DCompile {target} failed: 0x{hr:x8} {message}");
                }

                var result = new byte[(long)BlobSize(code)];
                Marshal.Copy(BlobPointer(code), result, 0, result.Length);
                return result;
            }
        }

        private static IntPtr BlobPointer(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.Method(blob, 3))(blob);

        private static IntPtr BlobSize(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.Method(blob, 4))(blob);

        private static IntPtr CreateShader(IntPtr device, int slot, byte[] bytecode)
        {
            IntPtr shader;
            fixed (byte* code = bytecode)
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr, IntPtr, IntPtr*, int>)Com.Method(device, slot))(device, code, (IntPtr)bytecode.Length, IntPtr.Zero, &shader), "CreateShader");
            }

            return shader;
        }

        private static IntPtr CreateTexture(IntPtr device, Texture2DDesc desc, SubresourceData* initial)
        {
            IntPtr texture;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, SubresourceData*, IntPtr*, int>)Com.Method(device, 5))(device, &desc, initial, &texture), "CreateTexture2D");
            return texture;
        }

        private static void Check(int result, string what)
        {
            if (result != 0)
            {
                throw new InvalidOperationException($"{what} failed: 0x{result:x8}");
            }
        }

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("d3dcompiler_47.dll")]
        private static extern int D3DCompile(byte* source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string? name, IntPtr defines, IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

        private struct Texture2DDesc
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

        private struct RtvDesc
        {
            public uint format;
            public uint viewDimension;
            public uint mipSlice;
            public uint firstArraySlice;
            public uint arraySize;
        }

        private struct SubresourceData
        {
            public IntPtr sysMem;
            public uint sysMemPitch;
            public uint sysMemSlicePitch;
        }

        private struct MappedSubresource
        {
            public IntPtr data;
            public uint rowPitch;
            public uint depthPitch;
        }

        private struct Viewport
        {
            public float topLeftX;
            public float topLeftY;
            public float width;
            public float height;
            public float minDepth;
            public float maxDepth;
        }

        private struct AdapterDesc
        {
            public fixed char description[128];
            public uint vendorId;
            public uint deviceId;
            public uint subSysId;
            public uint revision;
            public UIntPtr dedicatedVideoMemory;
            public UIntPtr dedicatedSystemMemory;
            public UIntPtr sharedSystemMemory;
            public long adapterLuid;
        }
    }
}
