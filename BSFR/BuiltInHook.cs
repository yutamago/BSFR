#if !URP
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace BSFR
{
    // Unity's built-in pipeline (1.44.1 and earlier): command buffers on the headset's camera, around the forward
    // opaque and transparent passes. The camera renders both eyes at once into a 2-layer texture.
    internal sealed class BuiltInHook : IPipelineHook
    {
        private readonly CommandBuffer _mask = new() { name = "BSFR mask" };
        private readonly CommandBuffer _fill = new() { name = "BSFR fill" };
        private readonly CommandBuffer _frameStart = new() { name = "BSFR frame start" };
        private readonly CommandBuffer _frameEnd = new() { name = "BSFR frame end" };
        private Camera? _camera;

        internal BuiltInHook()
        {
            // The camera draws into an intermediate texture, which Unity renders upside down on Direct3D.
            VerticalOrientation orientation = Plugin.Config.Orientation;
            IntPtr flipped = orientation == VerticalOrientation.NotFlipped ? IntPtr.Zero : (IntPtr)1;
            _mask.IssuePluginEventAndData(RenderEvents.Function, RenderEvents.Mask, flipped);
            _fill.IssuePluginEventAndData(RenderEvents.Function, RenderEvents.Fill, flipped);
            _frameStart.IssuePluginEventAndData(RenderEvents.Function, RenderEvents.FrameStart, IntPtr.Zero);
            _frameEnd.IssuePluginEventAndData(RenderEvents.Function, RenderEvents.FrameEnd, IntPtr.Zero);
            Camera.onPreRender += OnPreRender;
            Camera.onPostRender += OnPostRender;
        }

        public void Attach(Camera camera)
        {
            if (_camera == camera)
            {
                return;
            }

            Detach();
            camera.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, _mask);
            camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _fill);
            _camera = camera;
        }

        public void Dispose()
        {
            Camera.onPreRender -= OnPreRender;
            Camera.onPostRender -= OnPostRender;
            Detach();
            _mask.Release();
            _fill.Release();
            _frameStart.Release();
            _frameEnd.Release();
        }

        // The camera's whole frame, for its GPU time.
        private void OnPreRender(Camera camera)
        {
            if (camera == _camera)
            {
                Graphics.ExecuteCommandBuffer(_frameStart);
            }
        }

        private void OnPostRender(Camera camera)
        {
            if (camera == _camera)
            {
                Graphics.ExecuteCommandBuffer(_frameEnd);
            }
        }

        private void Detach()
        {
            if (_camera != null)
            {
                _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque, _mask);
                _camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _fill);
            }

            _camera = null;
        }
    }
}
#endif
