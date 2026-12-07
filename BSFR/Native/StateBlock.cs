using System;

namespace BSFR.Native
{
    // The pipeline state BSFR's passes change, saved before they run and restored after: Unity caches what it has bound,
    // so it has to find exactly that again. Slots are the vtable order in d3d11.h.
    internal unsafe struct StateBlock
    {
        private const int Shaders = 5;

        // VS, HS, DS, GS, PS: get and set slots.
        private static readonly int[] GetShaderSlots = { 76, 98, 102, 82, 74 };
        private static readonly int[] SetShaderSlots = { 11, 60, 64, 23, 9 };

        private fixed long _shaders[Shaders];
        private IntPtr _vsConstantBuffer;
        private IntPtr _psConstantBuffer;
        private IntPtr _psShaderResource;
        private IntPtr _inputLayout;
        private int _topology;
        private IntPtr _rasterizerState;
        private uint _viewportCount;
        private fixed float _viewports[D3D11.MaxViewports * 6];
        private uint _scissorCount;
        private fixed int _scissors[D3D11.MaxViewports * 4];
        private fixed long _renderTargets[D3D11.MaxRenderTargets];
        private IntPtr _depthStencilView;
        private IntPtr _blendState;
        private fixed float _blendFactor[4];
        private uint _sampleMask;
        private IntPtr _depthStencilState;
        private uint _stencilRef;

        internal IntPtr RenderTarget(int index) => (IntPtr)_renderTargets[index];

        internal IntPtr DepthStencilView => _depthStencilView;

        internal void Save(IntPtr context)
        {
            for (int i = 0; i < Shaders; i++)
            {
                IntPtr shader;
                uint instances = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr*, uint*, void>)Com.Method(context, GetShaderSlots[i]))(context, &shader, null, &instances);
                _shaders[i] = (long)shader;
            }

            fixed (IntPtr* vsCb = &_vsConstantBuffer, psCb = &_psConstantBuffer, srv = &_psShaderResource, layout = &_inputLayout, rs = &_rasterizerState, dsv = &_depthStencilView, blend = &_blendState, depth = &_depthStencilState)
            fixed (int* topology = &_topology)
            fixed (uint* viewportCount = &_viewportCount, scissorCount = &_scissorCount, sampleMask = &_sampleMask, stencilRef = &_stencilRef)
            fixed (float* viewports = _viewports, blendFactor = _blendFactor)
            fixed (int* scissors = _scissors)
            fixed (long* renderTargets = _renderTargets)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 72))(context, 0, 1, vsCb);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 77))(context, 0, 1, psCb);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 73))(context, 0, 1, srv);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Com.Method(context, 78))(context, layout);
                ((delegate* unmanaged[Stdcall]<IntPtr, int*, void>)Com.Method(context, 83))(context, topology);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Com.Method(context, 94))(context, rs);
                *viewportCount = D3D11.MaxViewports;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, float*, void>)Com.Method(context, 95))(context, viewportCount, viewports);
                *scissorCount = D3D11.MaxViewports;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int*, void>)Com.Method(context, 96))(context, scissorCount, scissors);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr*, void>)Com.Method(context, 89))(context, D3D11.MaxRenderTargets, (IntPtr*)renderTargets, dsv);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, float*, uint*, void>)Com.Method(context, 91))(context, blend, blendFactor, sampleMask);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, void>)Com.Method(context, 92))(context, depth, stencilRef);
            }
        }

        // Puts everything back and drops the references Save took.
        internal void Restore(IntPtr context)
        {
            for (int i = 0; i < Shaders; i++)
            {
                IntPtr shader = (IntPtr)_shaders[i];
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.Method(context, SetShaderSlots[i]))(context, shader, null, 0);
                Com.Release(ref shader);
                _shaders[i] = 0;
            }

            fixed (IntPtr* vsCb = &_vsConstantBuffer, psCb = &_psConstantBuffer, srv = &_psShaderResource)
            fixed (float* viewports = _viewports, blendFactor = _blendFactor)
            fixed (int* scissors = _scissors)
            fixed (long* renderTargets = _renderTargets)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 7))(context, 0, 1, vsCb);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 16))(context, 0, 1, psCb);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.Method(context, 8))(context, 0, 1, srv);
                D3D11.SetInputLayout(context, _inputLayout);
                D3D11.SetPrimitiveTopology(context, _topology);
                D3D11.SetRasterizerState(context, _rasterizerState);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, float*, void>)Com.Method(context, 44))(context, _viewportCount, viewports);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int*, void>)Com.Method(context, 45))(context, _scissorCount, scissors);
                D3D11.SetRenderTargets(context, D3D11.MaxRenderTargets, (IntPtr*)renderTargets, _depthStencilView);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Com.Method(context, 35))(context, _blendState, blendFactor, _sampleMask);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Method(context, 36))(context, _depthStencilState, _stencilRef);

                for (int i = 0; i < D3D11.MaxRenderTargets; i++)
                {
                    IntPtr renderTarget = (IntPtr)renderTargets[i];
                    Com.Release(ref renderTarget);
                    renderTargets[i] = 0;
                }
            }

            Com.Release(ref _vsConstantBuffer);
            Com.Release(ref _psConstantBuffer);
            Com.Release(ref _psShaderResource);
            Com.Release(ref _inputLayout);
            Com.Release(ref _rasterizerState);
            Com.Release(ref _depthStencilView);
            Com.Release(ref _blendState);
            Com.Release(ref _depthStencilState);
        }
    }
}
