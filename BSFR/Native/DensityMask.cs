using System;

namespace BSFR.Native
{
    // Gaze-centered density masking in Direct3D 11, for any GPU: Mask runs before the scene and makes the GPU skip
    // shading most 2x2 pixel blocks away from the gaze; Fill runs after it and fills those blocks from their neighbors.
    // Both draw into whatever render targets are bound, once per eye of a 2-layer target (Single Pass Instanced stereo).
    internal sealed unsafe class DensityMask : IDisposable
    {
        private readonly object _lock = new();
        private IntPtr _device;
        private IntPtr _vertexShader;
        private IntPtr _maskShader;
        private IntPtr _fillShader;
        private IntPtr _overlayShader;
        private IntPtr _constants;
        private IntPtr _maskDepth;
        private IntPtr _noDepth;
        private IntPtr _skippedDepth;
        private IntPtr _noColor;
        private IntPtr _allColor;
        private IntPtr _alphaBlend;
        private IntPtr _rasterizer;
        private IntPtr _copy;
        private IntPtr _copyView;
        private D3D11.Texture2DDesc _copyDesc;
        private Frame _frame;
        private Status _status;
        private bool _masked;

        internal enum Overlay
        {
            Off,

            // Tints each region, draws their edges and the gaze point, over the filled image.
            Regions,

            // Paints skipped pixels magenta instead of filling them.
            Skipped,
        }

        internal enum Problem
        {
            None,
            NoColorTarget,
            NotTwoLayers,
            NoDepthTarget,
        }

        // What the last Mask found bound, for showing in the game.
        internal struct Status
        {
            public uint width;
            public uint height;
            public uint samples;
            public Problem problem;
        }

        // Gaze points, ellipse radii and the rectangle to keep, in normalized device coordinates (-1 to 1, y up), per eye.
        internal struct Frame
        {
            public float leftX;
            public float leftY;
            public float rightX;
            public float rightY;
            public float innerRadiusX;
            public float innerRadiusY;
            public float outerRadiusX;
            public float outerRadiusY;
            public bool quarterOutside;
            public Overlay overlay;
            public bool reversedZ;
            public bool keep;
            public float leftKeepMinX;
            public float leftKeepMinY;
            public float leftKeepMaxX;
            public float leftKeepMaxY;
            public float rightKeepMinX;
            public float rightKeepMinY;
            public float rightKeepMaxX;
            public float rightKeepMaxY;
        }

        internal Status LastStatus
        {
            get
            {
                lock (_lock)
                {
                    return _status;
                }
            }
        }

        internal DensityMask(IntPtr device)
        {
            _device = device;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Com.Method(device, 1))(device);

            _vertexShader = D3D11.CreateVertexShader(device, ShaderCompiler.Compile(Shaders.Source, "FullscreenVS", "vs_5_0"));
            _maskShader = D3D11.CreatePixelShader(device, ShaderCompiler.Compile(Shaders.Source, "MaskPS", "ps_5_0"));
            _fillShader = D3D11.CreatePixelShader(device, ShaderCompiler.Compile(Shaders.Source, "FillPS", "ps_5_0"));
            _overlayShader = D3D11.CreatePixelShader(device, ShaderCompiler.Compile(Shaders.Source, "OverlayPS", "ps_5_0"));
            _constants = D3D11.CreateBuffer(device, new D3D11.BufferDesc { byteWidth = (uint)sizeof(Constants), usage = D3D11.UsageDynamic, bindFlags = D3D11.BindConstantBuffer, cpuAccessFlags = D3D11.CpuAccessWrite });

            const int always = 8, keep = 1, depthWriteAll = 1;
            var stencilOp = new D3D11.DepthStencilOpDesc { stencilFailOp = keep, stencilDepthFailOp = keep, stencilPassOp = keep, stencilFunc = always };
            _maskDepth = D3D11.CreateDepthStencilState(device, new D3D11.DepthStencilDesc { depthEnable = 1, depthWriteMask = depthWriteAll, depthFunc = always, frontFace = stencilOp, backFace = stencilOp });
            _noDepth = D3D11.CreateDepthStencilState(device, new D3D11.DepthStencilDesc { depthFunc = always, frontFace = stencilOp, backFace = stencilOp });
            const int equal = 3;
            _skippedDepth = D3D11.CreateDepthStencilState(device, new D3D11.DepthStencilDesc { depthEnable = 1, depthFunc = equal, frontFace = stencilOp, backFace = stencilOp });

            const int blendOne = 2, blendZero = 1, blendAdd = 1;
            var noBlend = new D3D11.RenderTargetBlendDesc { srcBlend = blendOne, destBlend = blendZero, blendOp = blendAdd, srcBlendAlpha = blendOne, destBlendAlpha = blendZero, blendOpAlpha = blendAdd };
            _noColor = D3D11.CreateBlendState(device, new D3D11.BlendDesc { renderTarget0 = noBlend });
            noBlend.renderTargetWriteMask = 0xf;
            _allColor = D3D11.CreateBlendState(device, new D3D11.BlendDesc { renderTarget0 = noBlend });
            const int srcAlpha = 5, inverseSrcAlpha = 6;
            var alpha = new D3D11.RenderTargetBlendDesc { blendEnable = 1, srcBlend = srcAlpha, destBlend = inverseSrcAlpha, blendOp = blendAdd, srcBlendAlpha = blendZero, destBlendAlpha = blendOne, blendOpAlpha = blendAdd, renderTargetWriteMask = 0xf };
            _alphaBlend = D3D11.CreateBlendState(device, new D3D11.BlendDesc { renderTarget0 = alpha });

            const int fillSolid = 3, cullNone = 1;
            _rasterizer = D3D11.CreateRasterizerState(device, new D3D11.RasterizerDesc { fillMode = fillSolid, cullMode = cullNone, depthClipEnable = 1 });
        }

        // Called on the main thread; Mask and Fill on the render thread pick up the latest frame.
        internal void SetFrame(in Frame frame)
        {
            lock (_lock)
            {
                _frame = frame;
            }
        }

        // Returns false, without drawing, when the bound targets aren't a 2-layer color and depth target. Flipped: the
        // target holds the image upside down, as Unity renders into intermediate textures on Direct3D.
        internal bool Mask(IntPtr context, bool flipped)
        {
            _masked = false;
            var state = new StateBlock();
            state.Save(context);
            try
            {
                Problem problem = GetEyeTargets(state, out D3D11.RenderTargetViewDesc _, out D3D11.Texture2DDesc desc, out IntPtr color);
                Com.Release(ref color);
                if (problem == Problem.None && state.DepthStencilView == IntPtr.Zero)
                {
                    problem = Problem.NoDepthTarget;
                }

                lock (_lock)
                {
                    _status = new Status { width = desc.width, height = desc.height, samples = desc.sampleCount, problem = problem };
                }

                if (problem != Problem.None)
                {
                    return false;
                }

                Draw(context, desc, flipped, _maskShader, _maskDepth, _noColor, IntPtr.Zero);
                _masked = true;
                return true;
            }
            finally
            {
                state.Restore(context);
            }
        }

        // Fills what the last Mask skipped; does nothing if it didn't draw.
        internal bool Fill(IntPtr context, bool flipped)
        {
            if (!_masked)
            {
                return false;
            }

            _masked = false;
            var state = new StateBlock();
            state.Save(context);
            try
            {
                if (GetEyeTargets(state, out D3D11.RenderTargetViewDesc rtv, out D3D11.Texture2DDesc desc, out IntPtr color) != Problem.None)
                {
                    Com.Release(ref color);
                    return false;
                }

                try
                {
                    CopyColor(context, color, rtv, desc);
                }
                finally
                {
                    Com.Release(ref color);
                }

                // Skipped pixels hold the mask's depth, which nothing else in front of the camera can have.
                Frame frame = Draw(context, desc, flipped, _fillShader, state.DepthStencilView != IntPtr.Zero ? _skippedDepth : _noDepth, _allColor, _copyView);
                if (frame.overlay == Overlay.Regions)
                {
                    Draw(context, desc, flipped, _overlayShader, _noDepth, _alphaBlend, IntPtr.Zero);
                }

                return true;
            }
            finally
            {
                state.Restore(context);
            }
        }

        public void Dispose()
        {
            Com.Release(ref _copyView);
            Com.Release(ref _copy);
            Com.Release(ref _vertexShader);
            Com.Release(ref _maskShader);
            Com.Release(ref _fillShader);
            Com.Release(ref _overlayShader);
            Com.Release(ref _constants);
            Com.Release(ref _maskDepth);
            Com.Release(ref _noDepth);
            Com.Release(ref _skippedDepth);
            Com.Release(ref _noColor);
            Com.Release(ref _allColor);
            Com.Release(ref _alphaBlend);
            Com.Release(ref _rasterizer);
            Com.Release(ref _device);
        }

        // The color target, with a reference held, and its description.
        private static Problem GetEyeTargets(in StateBlock state, out D3D11.RenderTargetViewDesc rtv, out D3D11.Texture2DDesc desc, out IntPtr color)
        {
            rtv = default;
            desc = default;
            color = IntPtr.Zero;
            IntPtr view = state.RenderTarget(0);
            if (view == IntPtr.Zero)
            {
                return Problem.NoColorTarget;
            }

            rtv = D3D11.GetDesc(view);
            color = D3D11.GetResource(view);
            desc = D3D11.GetTextureDesc(color);
            bool array = rtv.viewDimension == D3D11.RtvDimensionTexture2DArray || rtv.viewDimension == D3D11.RtvDimensionTexture2DMSArray;
            return array && rtv.FirstArraySlice == 0 && rtv.ArraySize == 2 ? Problem.None : Problem.NotTwoLayers;
        }

        // Copies the color target into a single-sampled texture the fill shader can read: resolved if multisampled.
        private void CopyColor(IntPtr context, IntPtr color, in D3D11.RenderTargetViewDesc rtv, in D3D11.Texture2DDesc desc)
        {
            var copyDesc = new D3D11.Texture2DDesc
            {
                width = desc.width,
                height = desc.height,
                mipLevels = 1,
                arraySize = desc.arraySize,
                format = desc.sampleCount > 1 ? rtv.format : desc.format,
                sampleCount = 1,
                bindFlags = D3D11.BindShaderResource,
            };

            if (_copy == IntPtr.Zero || !SameTexture(copyDesc, _copyDesc))
            {
                Com.Release(ref _copyView);
                Com.Release(ref _copy);
                _copy = D3D11.CreateTexture2D(_device, copyDesc);
                _copyView = D3D11.CreateShaderResourceView(_device, _copy, new D3D11.ShaderResourceViewDesc { format = rtv.format, viewDimension = D3D11.SrvDimensionTexture2DArray, mipLevels = 1, arraySize = desc.arraySize });
                _copyDesc = copyDesc;
            }

            if (desc.sampleCount > 1)
            {
                for (uint layer = 0; layer < desc.arraySize; layer++)
                {
                    D3D11.ResolveSubresource(context, _copy, layer, color, layer * desc.mipLevels, rtv.format);
                }
            }
            else if (desc.mipLevels == 1)
            {
                D3D11.CopyResource(context, _copy, color);
            }
            else
            {
                for (uint layer = 0; layer < desc.arraySize; layer++)
                {
                    CopySubresource(context, _copy, layer, color, layer * desc.mipLevels);
                }
            }
        }

        private Frame Draw(IntPtr context, in D3D11.Texture2DDesc desc, bool flipped, IntPtr pixelShader, IntPtr depthState, IntPtr blendState, IntPtr source)
        {
            Frame frame;
            lock (_lock)
            {
                frame = _frame;
            }

            float halfWidth = desc.width * 0.5f;
            float halfHeight = desc.height * 0.5f;
            var constants = new Constants
            {
                leftX = (frame.leftX + 1) * halfWidth,
                leftY = (flipped ? 1 + frame.leftY : 1 - frame.leftY) * halfHeight,
                rightX = (frame.rightX + 1) * halfWidth,
                rightY = (flipped ? 1 + frame.rightY : 1 - frame.rightY) * halfHeight,
                inverseInnerX = 1 / Math.Max(frame.innerRadiusX * halfWidth, 1),
                inverseInnerY = 1 / Math.Max(frame.innerRadiusY * halfHeight, 1),
                inverseOuterX = 1 / Math.Max(frame.outerRadiusX * halfWidth, 1),
                inverseOuterY = 1 / Math.Max(frame.outerRadiusY * halfHeight, 1),
                maskDepth = frame.reversedZ ? 1 : 0,
                quarterOutside = frame.quarterOutside ? 1 : 0,
                showSkipped = frame.overlay == Overlay.Skipped ? 1 : 0,
            };

            if (frame.keep)
            {
                ToPixels(frame.leftKeepMinX, frame.leftKeepMinY, frame.leftKeepMaxX, frame.leftKeepMaxY, halfWidth, halfHeight, flipped, out constants.leftKeep);
                ToPixels(frame.rightKeepMinX, frame.rightKeepMinY, frame.rightKeepMaxX, frame.rightKeepMaxY, halfWidth, halfHeight, flipped, out constants.rightKeep);
            }

            // Moving 3 pixels changes the ellipse distance by at most 3 / (smallest radius).
            const float reach = 3;
            float innerStep = reach * Math.Max(constants.inverseInnerX, constants.inverseInnerY);
            float outerStep = reach * Math.Max(constants.inverseOuterX, constants.inverseOuterY);
            constants.safeOutsideInner = Square(1 + innerStep);
            constants.safeInsideOuter = Square(Math.Max(1 - outerStep, 0));
            constants.safeOutsideOuter = Square(1 + outerStep);
            D3D11.UpdateConstantBuffer(context, _constants, constants);

            D3D11.SetInputLayout(context, IntPtr.Zero);
            D3D11.SetPrimitiveTopology(context, D3D11.TopologyTriangleList);
            D3D11.SetShader(context, 11, _vertexShader);
            D3D11.SetShader(context, 60, IntPtr.Zero);
            D3D11.SetShader(context, 64, IntPtr.Zero);
            D3D11.SetShader(context, 23, IntPtr.Zero);
            D3D11.SetShader(context, 9, pixelShader);
            D3D11.SetVertexShaderConstantBuffer(context, _constants);
            D3D11.SetPixelShaderConstantBuffer(context, _constants);
            D3D11.SetPixelShaderResource(context, source);
            D3D11.SetRasterizerState(context, _rasterizer);
            D3D11.SetViewport(context, new D3D11.Viewport { width = desc.width, height = desc.height, maxDepth = 1 });
            D3D11.SetBlendState(context, blendState);
            D3D11.SetDepthStencilState(context, depthState);
            D3D11.DrawInstanced(context, 3, 2);
            return frame;
        }

        // A rectangle in normalized device coordinates to left, top, right and bottom pixels.
        private static void ToPixels(float minX, float minY, float maxX, float maxY, float halfWidth, float halfHeight, bool flipped, out Rect rect)
        {
            rect.left = (minX + 1) * halfWidth;
            rect.right = (maxX + 1) * halfWidth;
            rect.top = (flipped ? 1 + minY : 1 - maxY) * halfHeight;
            rect.bottom = (flipped ? 1 + maxY : 1 - minY) * halfHeight;
        }

        private static float Square(float value) => value * value;

        // Compares without ValueType.Equals, which boxes: the game turns garbage collection off during songs.
        private static bool SameTexture(in D3D11.Texture2DDesc a, in D3D11.Texture2DDesc b) =>
            a.width == b.width && a.height == b.height && a.arraySize == b.arraySize && a.format == b.format && a.sampleCount == b.sampleCount;

        private static void CopySubresource(IntPtr context, IntPtr destination, uint destinationSubresource, IntPtr source, uint sourceSubresource) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, IntPtr, void>)Com.Method(context, 46))(context, destination, destinationSubresource, 0, 0, 0, source, sourceSubresource, IntPtr.Zero);

        // The Foveation constant buffer in Shaders.Source.
#pragma warning disable CS0649 // Padding to the constant buffer's 16-byte rows.
        private struct Constants
        {
            public float leftX;
            public float leftY;
            public float pad0;
            public float pad1;
            public float rightX;
            public float rightY;
            public float pad2;
            public float pad3;
            public float inverseInnerX;
            public float inverseInnerY;
            public float inverseOuterX;
            public float inverseOuterY;
            public float maskDepth;
            public float quarterOutside;
            public float showSkipped;
            public float pad4;
            public float safeOutsideInner;
            public float safeInsideOuter;
            public float safeOutsideOuter;
            public float pad5;
            public Rect leftKeep;
            public Rect rightKeep;
        }

        private struct Rect
        {
            public float left;
            public float top;
            public float right;
            public float bottom;
        }
#pragma warning restore CS0649
    }
}
