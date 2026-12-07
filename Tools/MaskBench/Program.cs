// Runs BSFR's density mask on every GPU in the machine, outside the game: renders a test scene into a 2-layer target
// (both eyes, as Single Pass Instanced stereo does) with and without the mask, then reports pixel shader invocations,
// GPU time, the image difference, whether Mask and Fill restore the pipeline state, and saves PNGs.
// Run it on Windows: MaskBench.exe [--size 2048] [--msaa 4] [--out <folder>]
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BSFR.Native;

namespace BSFR.MaskBench
{
    internal static unsafe class Program
    {
        private const uint FormatRgba8 = 28;
        private const uint FormatD32 = 40;
        private const int Frames = 30;

        private static uint _size = 2048;
        private static uint _msaa = 1;
        private static string _out = ".";

        private const string SceneSource = @"
struct Vertex { float4 position : SV_Position; uint eye : SV_RenderTargetArrayIndex; };
Vertex SceneVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Vertex v;
    float2 uv = float2((id << 1) & 2, id & 2);
    v.position = float4(uv * float2(2, -2) + float2(-1, 1), 0.5, 1);
    v.eye = instance;
    return v;
}

// An expensive procedural image: smooth color, plus 8-pixel checks to show how edges survive the fill.
float4 ScenePS(Vertex v) : SV_Target
{
    float2 uv = v.position.xy / SIZE + v.eye * 0.05;
    float2 p = uv * 6;
    float3 c = 0;
    [loop]
    for (int i = 0; i < 64; i++)
    {
        p = float2(sin(p.y * 1.31 + i * 0.1), cos(p.x * 1.73 - i * 0.1)) + uv * 3;
        c += abs(float3(p, p.x * p.y)) * 0.015;
    }

    float checks = ((uint(v.position.x) >> 3) + (uint(v.position.y) >> 3)) & 1;
    return float4(frac(c) * 0.8 + checks * 0.2, 1);
}";

        private static int Main(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--size": _size = uint.Parse(args[++i]); break;
                    case "--msaa": _msaa = uint.Parse(args[++i]); break;
                    case "--out": _out = args[++i]; break;
                }
            }

            Directory.CreateDirectory(_out);
            int failures = 0;
            foreach (var (adapter, name, vendor) in Adapters())
            {
                Console.WriteLine($"=== {name} ({_size}x{_size} per eye, {_msaa}x MSAA)");
                try
                {
                    failures += Run(adapter, vendor);
                }
                catch (Exception e)
                {
                    Console.WriteLine("FAILED: " + e.Message);
                    failures++;
                }

                Console.WriteLine();
            }

            return failures == 0 ? 0 : 1;
        }

        private static int Run(IntPtr adapter, string vendor)
        {
            int* levels = stackalloc int[] { 0xb100, 0xb000 };
            D3D11.Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels, 2, 7, out IntPtr device, out _, out IntPtr context), "D3D11CreateDevice");
            Console.WriteLine("  device created");

            var colorDesc = new D3D11.Texture2DDesc { width = _size, height = _size, mipLevels = 1, arraySize = 2, format = FormatRgba8, sampleCount = _msaa, bindFlags = 0x20 };
            IntPtr color = D3D11.CreateTexture2D(device, colorDesc);
            IntPtr rtv = CreateRenderTargetView(device, color);
            var depthDesc = colorDesc;
            depthDesc.format = FormatD32;
            depthDesc.bindFlags = 0x40;
            IntPtr depth = D3D11.CreateTexture2D(device, depthDesc);
            IntPtr dsv = CreateDepthStencilView(device, depth);
            var singleDesc = colorDesc;
            singleDesc.sampleCount = 1;
            singleDesc.bindFlags = 0;
            IntPtr resolved = D3D11.CreateTexture2D(device, singleDesc);
            singleDesc.usage = 3;
            singleDesc.cpuAccessFlags = 0x20000;
            IntPtr staging = D3D11.CreateTexture2D(device, singleDesc);

            string source = SceneSource.Replace("SIZE", _size + ".0");
            IntPtr sceneVS = D3D11.CreateVertexShader(device, ShaderCompiler.Compile(source, "SceneVS", "vs_5_0"));
            IntPtr scenePS = D3D11.CreatePixelShader(device, ShaderCompiler.Compile(source, "ScenePS", "ps_5_0"));
            var stencilOp = new D3D11.DepthStencilOpDesc { stencilFailOp = 1, stencilDepthFailOp = 1, stencilPassOp = 1, stencilFunc = 8 };
            IntPtr sceneDepth = D3D11.CreateDepthStencilState(device, new D3D11.DepthStencilDesc { depthEnable = 1, depthWriteMask = 1, depthFunc = 7, frontFace = stencilOp, backFace = stencilOp });

            Console.WriteLine("  scene shaders compiled");
            var mask = new DensityMask(device);
            Console.WriteLine("  density mask created");
            var frame = new DensityMask.Frame
            {
                leftX = 0.1f, leftY = 0.05f, rightX = -0.1f, rightY = 0.05f,
                innerRadiusX = 0.3f, innerRadiusY = 0.3f, outerRadiusX = 0.6f, outerRadiusY = 0.6f,
                quarterOutside = true, reversedZ = true,
            };
            mask.SetFrame(frame);

            var timer = new GpuTimer(device, context);
            int failures = 0;

            // Every mode renders the same scene; "masked" skips blocks and fills them, "show skipped" paints them magenta.
            var results = new Dictionary<string, (double scene, double mask, double fill, ulong ps, uint[][] image)>();
            foreach (string mode in new[] { "reference", "masked", "show skipped", "regions", "kept rectangle" })
            {
                frame.overlay = mode == "show skipped" || mode == "kept rectangle" ? DensityMask.Overlay.Skipped : mode == "regions" ? DensityMask.Overlay.Regions : DensityMask.Overlay.Off;
                frame.keep = mode == "kept rectangle";
                frame.leftKeepMinX = frame.rightKeepMinX = 0.5f;
                frame.leftKeepMaxX = frame.rightKeepMaxX = 0.9f;
                frame.leftKeepMinY = frame.rightKeepMinY = -0.4f;
                frame.leftKeepMaxY = frame.rightKeepMaxY = 0.2f;
                mask.SetFrame(frame);
                var times = new List<(double scene, double mask, double fill, ulong ps)>();
                for (int f = 0; f < Frames + 5; f++)
                {
                    Clear(context, rtv, dsv);
                    IntPtr rtvs = rtv;
                    D3D11.SetRenderTargets(context, 1, &rtvs, dsv);
                    D3D11.SetViewport(context, new D3D11.Viewport { width = _size, height = _size, maxDepth = 1 });

                    timer.Begin();
                    if (mode != "reference" && !mask.Mask(context, false))
                    {
                        throw new InvalidOperationException("Mask didn't draw.");
                    }

                    timer.Mark();
                    DrawScene(context, sceneVS, scenePS, sceneDepth, timer);
                    timer.Mark();
                    if (mode != "reference" && !mask.Fill(context, false))
                    {
                        throw new InvalidOperationException("Fill didn't draw.");
                    }

                    var (gpu, ps) = timer.End();
                    if (f >= 5)
                    {
                        times.Add((gpu[1], gpu[0], gpu[2], ps));
                    }
                }

                Console.WriteLine($"  {mode}: rendered");
                uint[][] image = Read(context, color, resolved, staging);
                results[mode] = (Median(times.Select(t => t.scene)), Median(times.Select(t => t.mask)), Median(times.Select(t => t.fill)), times[0].ps, image);
                Save(image[0], Path.Combine(_out, $"{vendor}-{mode.Replace(' ', '-')}.png"));
                SaveCrop(image[0], (int)(_size * 0.55), (int)(_size * 0.45), 384, 192, Path.Combine(_out, $"{vendor}-{mode.Replace(' ', '-')}-crop.png"));
            }

            var reference = results["reference"];
            var masked = results["masked"];
            Console.WriteLine($"Pixel shader invocations: {reference.ps:N0} -> {masked.ps:N0} ({100.0 * masked.ps / reference.ps:F1}%)");
            Console.WriteLine($"Scene GPU time: {reference.scene:F3} ms -> {masked.scene:F3} ms, plus mask {masked.mask:F3} ms and fill {masked.fill:F3} ms");
            Console.WriteLine($"Frame total: {reference.scene:F3} ms -> {masked.scene + masked.mask + masked.fill:F3} ms");
            Console.WriteLine($"Fill with a flat color instead of reading neighbors: {results["show skipped"].fill:F3} ms");

            // What the fill's copy of the color target costs on its own.
            var copyTarget = D3D11.CreateTexture2D(device, new D3D11.Texture2DDesc { width = _size, height = _size, mipLevels = 1, arraySize = 2, format = FormatRgba8, sampleCount = 1, bindFlags = D3D11.BindShaderResource });
            var copies = new List<double>();
            for (int f = 0; f < Frames; f++)
            {
                timer.Begin();
                timer.Mark();
                if (_msaa > 1)
                {
                    D3D11.ResolveSubresource(context, copyTarget, 0, color, 0, FormatRgba8);
                    D3D11.ResolveSubresource(context, copyTarget, 1, color, 1, FormatRgba8);
                }
                else
                {
                    D3D11.CopyResource(context, copyTarget, color);
                }

                timer.Mark();
                timer.BeginStatistics();
                timer.EndStatistics();
                copies.Add(timer.End().milliseconds[1]);
            }

            Console.WriteLine($"Of the fill: {(_msaa > 1 ? "resolve" : "copy")} {Median(copies):F3} ms, so the fill draw itself is {masked.fill - Median(copies):F3} ms");
            failures += CompareImages(reference.image, masked.image, results["show skipped"].image, frame);
            failures += CheckKept(results["kept rectangle"].image, frame);
            failures += CheckStateRestored(device, context, mask, rtv, dsv);
            mask.Dispose();
            return failures;
        }

        private static void DrawScene(IntPtr context, IntPtr vs, IntPtr ps, IntPtr depthState, GpuTimer timer)
        {
            D3D11.SetInputLayout(context, IntPtr.Zero);
            D3D11.SetPrimitiveTopology(context, D3D11.TopologyTriangleList);
            D3D11.SetShader(context, 11, vs);
            D3D11.SetShader(context, 9, ps);
            D3D11.SetRasterizerState(context, IntPtr.Zero);
            D3D11.SetBlendState(context, IntPtr.Zero);
            D3D11.SetDepthStencilState(context, depthState);
            timer.BeginStatistics();
            D3D11.DrawInstanced(context, 3, 2);
            timer.EndStatistics();
        }

        // Pixels inside the inner ellipse must match the reference exactly; outside, the fill approximates it.
        private static int CompareImages(uint[][] reference, uint[][] masked, uint[][] debug, DensityMask.Frame frame)
        {
            int failures = 0;
            for (int eye = 0; eye < 2; eye++)
            {
                float cx = ((eye == 0 ? frame.leftX : frame.rightX) + 1) * _size / 2;
                float cy = (1 - (eye == 0 ? frame.leftY : frame.rightY)) * _size / 2;
                long innerDiff = 0, skipped = 0, total = 0;
                double outerError = 0;
                long outerPixels = 0;
                for (int y = 0; y < _size; y++)
                {
                    for (int x = 0; x < _size; x++)
                    {
                        int i = (int)(y * _size + x);
                        float dx = (x + 0.5f - cx) / (frame.innerRadiusX * _size / 2), dy = (y + 0.5f - cy) / (frame.innerRadiusY * _size / 2);
                        bool inner = dx * dx + dy * dy < 1;
                        bool isSkipped = (debug[eye][i] & 0xffffff) == 0xff00ff;
                        total++;
                        skipped += isSkipped ? 1 : 0;
                        if (inner)
                        {
                            innerDiff += reference[eye][i] != masked[eye][i] ? 1 : 0;
                            failures += isSkipped ? 1 : 0;
                        }
                        else
                        {
                            outerError += ChannelError(reference[eye][i], masked[eye][i]);
                            outerPixels++;
                        }
                    }
                }

                double mse = outerError / (outerPixels * 3);
                Console.WriteLine($"Eye {eye}: {100.0 * skipped / total:F1}% of pixels skipped; inside the gaze ellipse {innerDiff} pixels differ; outside it PSNR {10 * Math.Log10(255.0 * 255.0 / Math.Max(mse, 1e-9)):F1} dB");
                if (innerDiff != 0)
                {
                    Console.WriteLine("  FAIL: the mask changed pixels inside the gaze ellipse");
                    failures++;
                }
            }

            if (failures == 0)
            {
                Console.WriteLine("Images: ok");
            }

            return failures;
        }

        // No pixel inside the kept rectangle may be skipped; outside it, the pattern is unchanged.
        private static int CheckKept(uint[][] image, DensityMask.Frame frame)
        {
            int inside = 0, skippedInside = 0, skippedOutside = 0;
            for (int eye = 0; eye < 2; eye++)
            {
                for (int y = 0; y < _size; y++)
                {
                    for (int x = 0; x < _size; x++)
                    {
                        float nx = (x + 0.5f) * 2 / _size - 1, ny = 1 - (y + 0.5f) * 2 / _size;
                        bool kept = nx >= frame.leftKeepMinX && nx < frame.leftKeepMaxX && ny >= frame.leftKeepMinY && ny < frame.leftKeepMaxY;
                        bool skipped = (image[eye][y * _size + x] & 0xffffff) == 0xff00ff;
                        inside += kept ? 1 : 0;
                        skippedInside += kept && skipped ? 1 : 0;
                        skippedOutside += !kept && skipped ? 1 : 0;
                    }
                }
            }

            bool ok = skippedInside == 0 && inside > 0 && skippedOutside > 0;
            Console.WriteLine(ok ? $"Kept rectangle: ok ({inside} pixels never skipped)" : $"Kept rectangle: FAIL, {skippedInside} of {inside} pixels skipped inside it");
            return ok ? 0 : 1;
        }

        private static double ChannelError(uint a, uint b)
        {
            double e = 0;
            for (int s = 0; s < 24; s += 8)
            {
                double d = (int)((a >> s) & 0xff) - (int)((b >> s) & 0xff);
                e += d * d;
            }

            return e;
        }

        // Binds made-up state, runs Mask and Fill, and checks every piece of it is still bound afterwards.
        private static int CheckStateRestored(IntPtr device, IntPtr context, DensityMask mask, IntPtr rtv, IntPtr dsv)
        {
            IntPtr rtvs = rtv;
            D3D11.SetRenderTargets(context, 1, &rtvs, dsv);
            var viewport = new D3D11.Viewport { topLeftX = 3, topLeftY = 5, width = 77, height = 99, minDepth = 0.25f, maxDepth = 0.75f };
            D3D11.SetViewport(context, viewport);
            IntPtr rasterizer = D3D11.CreateRasterizerState(device, new D3D11.RasterizerDesc { fillMode = 2, cullMode = 3, scissorEnable = 1, depthClipEnable = 1 });
            D3D11.SetRasterizerState(context, rasterizer);
            D3D11.SetPrimitiveTopology(context, 5);

            var before = new StateBlock();
            before.Save(context);
            mask.Mask(context, false);
            mask.Fill(context, false);
            var after = new StateBlock();
            after.Save(context);
            bool same = before.Equals(after);
            before.Restore(context);
            after.Restore(context);
            Console.WriteLine(same ? "State restored: ok" : "State restored: FAIL, the bound state differs after Mask and Fill");
            return same ? 0 : 1;
        }

        private static void Clear(IntPtr context, IntPtr rtv, IntPtr dsv)
        {
            float* black = stackalloc float[] { 0, 0, 0, 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Com.Method(context, 50))(context, rtv, black);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, float, byte, void>)Com.Method(context, 53))(context, dsv, 1, 0f, 0);
        }

        private static uint[][] Read(IntPtr context, IntPtr color, IntPtr resolved, IntPtr staging)
        {
            if (_msaa > 1)
            {
                for (uint layer = 0; layer < 2; layer++)
                {
                    D3D11.ResolveSubresource(context, resolved, layer, color, layer, FormatRgba8);
                }

                D3D11.CopyResource(context, staging, resolved);
            }
            else
            {
                D3D11.CopyResource(context, staging, color);
            }

            var layers = new uint[2][];
            for (uint layer = 0; layer < 2; layer++)
            {
                D3D11.MappedSubresource mapped;
                D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11.MappedSubresource*, int>)Com.Method(context, 14))(context, staging, layer, 1, 0, &mapped), "Map");
                layers[layer] = new uint[_size * _size];
                for (int y = 0; y < _size; y++)
                {
                    Marshal.Copy((IntPtr)((byte*)mapped.data + y * mapped.rowPitch), (int[])(object)layers[layer], (int)(y * _size), (int)_size);
                }

                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Method(context, 15))(context, staging, layer);
            }

            return layers;
        }

        private static void Save(uint[] pixels, string path)
        {
            using var bitmap = new Bitmap((int)_size, (int)_size, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, (int)_size, (int)_size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var bgra = new int[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                uint p = pixels[i];
                bgra[i] = unchecked((int)(0xff000000 | ((p & 0xff) << 16) | (p & 0xff00) | ((p >> 16) & 0xff)));
            }

            Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);
            bitmap.UnlockBits(data);
            bitmap.Save(path, ImageFormat.Png);
        }

        // A region crossing the inner and outer ellipse edges, at 2x zoom.
        private static void SaveCrop(uint[] pixels, int x0, int y0, int width, int height, string path)
        {
            using var bitmap = new Bitmap(width * 2, height * 2, PixelFormat.Format32bppArgb);
            for (int y = 0; y < height * 2; y++)
            {
                for (int x = 0; x < width * 2; x++)
                {
                    uint p = pixels[(y0 + y / 2) * _size + x0 + x / 2];
                    bitmap.SetPixel(x, y, Color.FromArgb(255, (int)(p & 0xff), (int)((p >> 8) & 0xff), (int)((p >> 16) & 0xff)));
                }
            }

            bitmap.Save(path, ImageFormat.Png);
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }

        private static IntPtr CreateRenderTargetView(IntPtr device, IntPtr texture)
        {
            var desc = _msaa > 1
                ? new D3D11.RenderTargetViewDesc { format = FormatRgba8, viewDimension = D3D11.RtvDimensionTexture2DMSArray, union0 = 0, union1 = 2 }
                : new D3D11.RenderTargetViewDesc { format = FormatRgba8, viewDimension = D3D11.RtvDimensionTexture2DArray, union0 = 0, union1 = 0, union2 = 2 };
            IntPtr view;
            D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11.RenderTargetViewDesc*, IntPtr*, int>)Com.Method(device, 9))(device, texture, &desc, &view), "CreateRenderTargetView");
            return view;
        }

        private static IntPtr CreateDepthStencilView(IntPtr device, IntPtr texture)
        {
            // D3D11_DEPTH_STENCIL_VIEW_DESC: format, dimension (4 = 2D array, 6 = 2D MS array), flags, then the union.
            uint* desc = stackalloc uint[] { FormatD32, _msaa > 1 ? 6u : 4u, 0, _msaa > 1 ? 0u : 0u, _msaa > 1 ? 2u : 0u, _msaa > 1 ? 0u : 2u };
            IntPtr view;
            D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, IntPtr*, int>)Com.Method(device, 10))(device, texture, desc, &view), "CreateDepthStencilView");
            return view;
        }

        private static IEnumerable<(IntPtr adapter, string name, string vendor)> Adapters()
        {
            Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            D3D11.Check(CreateDXGIFactory1(ref factoryId, out IntPtr factory), "CreateDXGIFactory1");
            var adapters = new List<(IntPtr, string, string)>();
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Method(factory, 12))(factory, i, &adapter) != 0)
                {
                    break;
                }

                AdapterDesc desc;
                D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc*, int>)Com.Method(adapter, 8))(adapter, &desc), "GetDesc");
                string vendor = desc.vendorId switch { 0x10de => "nvidia", 0x1002 => "amd", 0x8086 => "intel", _ => "other" };
                if (desc.vendorId == 0x1414)
                {
                    Com.Release(ref adapter);
                    continue;
                }

                adapters.Add((adapter, new string(desc.description), vendor));
            }

            return adapters;
        }

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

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

        // GPU timestamps between Begin, each Mark and End, and pixel shader invocations of the scene draw.
        private sealed class GpuTimer
        {
            private readonly IntPtr _context;
            private readonly IntPtr _disjoint;
            private readonly IntPtr[] _stamps = new IntPtr[4];
            private readonly IntPtr _statistics;
            private int _next;

            internal GpuTimer(IntPtr device, IntPtr context)
            {
                _context = context;
                _disjoint = CreateQuery(device, 3);
                for (int i = 0; i < _stamps.Length; i++)
                {
                    _stamps[i] = CreateQuery(device, 2);
                }

                _statistics = CreateQuery(device, 4);
            }

            internal void Begin()
            {
                Begin(_disjoint);
                _next = 0;
                Mark();
            }

            internal void Mark() => End(_stamps[_next++]);

            internal void BeginStatistics() => Begin(_statistics);

            internal void EndStatistics() => End(_statistics);

            internal (double[] milliseconds, ulong pixelShaderInvocations) End()
            {
                Mark();
                End(_disjoint);
                ulong* disjoint = stackalloc ulong[2];
                Wait(_disjoint, disjoint, 16, "disjoint");

                var ticks = new ulong[_stamps.Length];
                for (int i = 0; i < _stamps.Length; i++)
                {
                    ulong t;
                    Wait(_stamps[i], &t, 8, "timestamp " + i);

                    ticks[i] = t;
                }

                ulong* statistics = stackalloc ulong[11];
                Wait(_statistics, statistics, 88, "statistics");

                var ms = new double[_stamps.Length - 1];
                for (int i = 0; i < ms.Length; i++)
                {
                    ms[i] = (ticks[i + 1] - ticks[i]) * 1000.0 / disjoint[0];
                }

                return (ms, statistics[7]);
            }

            private void Wait(IntPtr query, void* data, uint size, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int result;
                while ((result = GetData(query, data, size)) == 1)
                {
                    if (clock.ElapsedMilliseconds > 5000)
                    {
                        throw new TimeoutException($"GPU query {what} not ready after 5 s");
                    }

                    System.Threading.Thread.Sleep(0);
                }

                D3D11.Check(result, "GetData " + what);
            }

            private static IntPtr CreateQuery(IntPtr device, uint type)
            {
                uint* desc = stackalloc uint[] { type, 0 };
                IntPtr query;
                D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)Com.Method(device, 24))(device, desc, &query), "CreateQuery");
                return query;
            }

            private void Begin(IntPtr query) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(_context, 27))(_context, query);

            private void End(IntPtr query) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(_context, 28))(_context, query);

            private int GetData(IntPtr query, void* data, uint size) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Com.Method(_context, 29))(_context, query, data, size, 0);
        }
    }
}
