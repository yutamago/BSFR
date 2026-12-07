using System;
using System.Runtime.InteropServices;

namespace BSFR.Native
{
    // NVIDIA's Direct3D 11 variable rate shading, through nvapi64.dll. Function IDs and structs are from NVIDIA's
    // nvapi_interface.h and nvapi.h (MIT, https://github.com/NVIDIA/nvapi).
    internal static unsafe class NvApi
    {
        internal const int Ok = 0;
        internal const int MaxViewports = 16;
        internal const int TileSize = 16;

        private const uint InitializeId = 0x0150e828;
        private const uint GetGraphicsCapabilitiesId = 0x52b1499a;
        private const uint SetViewportsPixelShadingRatesId = 0x34f7938f;
        private const uint CreateShadingRateResourceViewId = 0x99ca2dff;
        private const uint SetShadingRateResourceViewId = 0x1b0c2f83;

        private const uint DxgiFormatR8Uint = 62;
        private const uint SrrvDimensionTexture2D = 4;
        private const uint SrrvDimensionTexture2DArray = 5;

        private static delegate* unmanaged[Cdecl]<int> _initialize;
        private static delegate* unmanaged[Cdecl]<IntPtr, uint, GraphicsCapsV1*, int> _getGraphicsCapabilities;
        private static delegate* unmanaged[Cdecl]<IntPtr, ViewportsShadingRateDesc*, int> _setViewportsPixelShadingRates;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, ShadingRateResourceViewDesc*, IntPtr*, int> _createShadingRateResourceView;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> _setShadingRateResourceView;

        internal enum ShadingRate
        {
            Cull = 0,
            X16PerPixel = 1,
            X8PerPixel = 2,
            X4PerPixel = 3,
            X2PerPixel = 4,
            X1PerPixel = 5,
            X1Per2x1 = 6,
            X1Per1x2 = 7,
            X1Per2x2 = 8,
            X1Per4x2 = 9,
            X1Per2x4 = 10,
            X1Per4x4 = 11,
        }

        internal static bool IsLoaded => _initialize != null;

        // Loads nvapi64.dll and initializes NVAPI. Fails on machines without an NVIDIA driver.
        internal static int Initialize()
        {
            IntPtr initialize = QueryInterface(InitializeId);
            if (initialize == IntPtr.Zero)
            {
                return -1;
            }

            _initialize = (delegate* unmanaged[Cdecl]<int>)initialize;
            _getGraphicsCapabilities = (delegate* unmanaged[Cdecl]<IntPtr, uint, GraphicsCapsV1*, int>)QueryInterface(GetGraphicsCapabilitiesId);
            _setViewportsPixelShadingRates = (delegate* unmanaged[Cdecl]<IntPtr, ViewportsShadingRateDesc*, int>)QueryInterface(SetViewportsPixelShadingRatesId);
            _createShadingRateResourceView = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, ShadingRateResourceViewDesc*, IntPtr*, int>)QueryInterface(CreateShadingRateResourceViewId);
            _setShadingRateResourceView = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)QueryInterface(SetShadingRateResourceViewId);
            if (_getGraphicsCapabilities == null || _setViewportsPixelShadingRates == null || _createShadingRateResourceView == null || _setShadingRateResourceView == null)
            {
                _initialize = null;
                return -2;
            }

            return _initialize();
        }

        internal static bool SupportsVariableRateShading(IntPtr device)
        {
            GraphicsCapsV1 caps = default;
            return _getGraphicsCapabilities(device, Version<GraphicsCapsV1>(1), &caps) == Ok && (caps.bits & 0b10) != 0;
        }

        // Creates the view NVAPI reads shading rates from: an R8_UINT texture (or texture array) with one texel per 16x16 tile.
        internal static int CreateShadingRateResourceView(IntPtr device, IntPtr texture, int arraySize, out IntPtr view)
        {
            var desc = new ShadingRateResourceViewDesc
            {
                version = Version<ShadingRateResourceViewDesc>(1),
                format = DxgiFormatR8Uint,
                viewDimension = arraySize > 1 ? SrrvDimensionTexture2DArray : SrrvDimensionTexture2D,
                mipSlice = 0,
                firstArraySlice = 0,
                arraySize = (uint)(arraySize > 1 ? arraySize : 0),
            };
            IntPtr result;
            int status = _createShadingRateResourceView(device, texture, &desc, &result);
            view = status == Ok ? result : IntPtr.Zero;
            return status;
        }

        internal static int SetShadingRateResourceView(IntPtr context, IntPtr view)
        {
            return _setShadingRateResourceView(context, view);
        }

        // Turns variable rate shading on for every viewport, with texel value i of the shading rate image meaning rates[i];
        // a null table turns it off.
        internal static int SetViewportsPixelShadingRates(IntPtr context, ShadingRate[]? rates)
        {
            ViewportShadingRateDesc* viewports = stackalloc ViewportShadingRateDesc[MaxViewports];
            for (int v = 0; v < MaxViewports; v++)
            {
                viewports[v].enable = 1;
                for (int i = 0; i < 16; i++)
                {
                    viewports[v].table[i] = (int)(rates != null && i < rates.Length ? rates[i] : ShadingRate.X1PerPixel);
                }
            }

            var desc = new ViewportsShadingRateDesc
            {
                version = Version<ViewportsShadingRateDesc>(1),
                numViewports = rates == null ? 0u : MaxViewports,
                viewports = viewports,
            };
            return _setViewportsPixelShadingRates(context, &desc);
        }

        // For probing: passes a viewport count without validating it.
        internal static int SetViewportsPixelShadingRatesUnchecked(IntPtr context, uint numViewports)
        {
            ViewportShadingRateDesc* viewports = stackalloc ViewportShadingRateDesc[32];
            var desc = new ViewportsShadingRateDesc { version = Version<ViewportsShadingRateDesc>(1), numViewports = numViewports, viewports = viewports };
            return _setViewportsPixelShadingRates(context, &desc);
        }

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr QueryInterface(uint id);

        private static uint Version<T>(uint version)
            where T : unmanaged
        {
            return (uint)sizeof(T) | (version << 16);
        }

        // NV_D3D1x_GRAPHICS_CAPS_V1
        private struct GraphicsCapsV1
        {
            public uint bits;
            public fixed uint reserved[7];
        }

        // NV_D3D11_VIEWPORT_SHADING_RATE_DESC_V1: a C++ bool, then 16 enum values.
        private struct ViewportShadingRateDesc
        {
            public byte enable;
            public fixed int table[16];
        }

        // NV_D3D11_VIEWPORTS_SHADING_RATE_DESC_V1
        private struct ViewportsShadingRateDesc
        {
            public uint version;
            public uint numViewports;
            public ViewportShadingRateDesc* viewports;
        }

        // NV_D3D11_SHADING_RATE_RESOURCE_VIEW_DESC_V1, with the Texture2DArray member of its union.
        private struct ShadingRateResourceViewDesc
        {
            public uint version;
            public uint format;
            public uint viewDimension;
            public uint mipSlice;
            public uint firstArraySlice;
            public uint arraySize;
        }
    }
}
