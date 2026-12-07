#if URP
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace BSFR
{
    // URP (1.45.1 and later): render graph passes queued on the headset's camera every frame, around the opaque and
    // transparent passes. URP renders both eyes at once into a 2-layer texture.
    internal sealed class UrpHook : IPipelineHook
    {
        private readonly EventPass _mask = new(RenderPassEvent.BeforeRenderingOpaques, RenderEvents.Mask, "BSFR mask");
        private readonly EventPass _fill = new(RenderPassEvent.AfterRenderingTransparents, RenderEvents.Fill, "BSFR fill");
        private readonly EventPass _frameStart = new(RenderPassEvent.BeforeRendering, RenderEvents.FrameStart, "BSFR frame start");
        private readonly EventPass _frameEnd = new(RenderPassEvent.AfterRendering, RenderEvents.FrameEnd, "BSFR frame end");
        private Camera? _camera;

        internal UrpHook()
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        public void Attach(Camera camera) => _camera = camera;

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            _camera = null;
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _camera || !camera.stereoEnabled)
            {
                return;
            }

            // The timing passes run even while foveation is off, to compare the camera's GPU time.
            ScriptableRenderer renderer = camera.GetUniversalAdditionalCameraData().scriptableRenderer;
            renderer.EnqueuePass(_frameStart);
            renderer.EnqueuePass(_frameEnd);
            if (RenderEvents.Active)
            {
                renderer.EnqueuePass(_mask);
                renderer.EnqueuePass(_fill);
            }
        }

        private sealed class EventPass : ScriptableRenderPass
        {
            private readonly int _eventId;
            private readonly string _name;

            internal EventPass(RenderPassEvent renderPassEvent, int eventId, string name)
            {
                this.renderPassEvent = renderPassEvent;
                _eventId = eventId;
                _name = name;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass(_name, out PassData data);
                data.color = resources.activeColorTexture;
                data.depth = resources.activeDepthTexture;
                data.eventId = _eventId;

                // URP renders into intermediate textures upside down on Direct3D, but not into the headset's image.
                VerticalOrientation orientation = Plugin.Config.Orientation;
                bool flipped = orientation == VerticalOrientation.Auto ? SystemInfo.graphicsUVStartsAtTop && !resources.isActiveTargetBackBuffer : orientation == VerticalOrientation.Flipped;
                data.flipped = flipped ? (IntPtr)1 : IntPtr.Zero;

                builder.UseTexture(data.color, AccessFlags.ReadWrite);
                builder.UseTexture(data.depth, AccessFlags.ReadWrite);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                {
                    // Both layers, so both eyes are drawn at once.
                    context.cmd.SetRenderTarget(
                        new RenderTargetIdentifier(pass.color, 0, CubemapFace.Unknown, -1),
                        new RenderTargetIdentifier(pass.depth, 0, CubemapFace.Unknown, -1));
                    context.cmd.IssuePluginEventAndData(RenderEvents.Function, pass.eventId, pass.flipped);
                });
            }

            private sealed class PassData
            {
                public TextureHandle color;
                public TextureHandle depth;
                public int eventId;
                public IntPtr flipped;
            }
        }
    }
}
#endif
