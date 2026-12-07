using System;
using System.Runtime.InteropServices;
using System.Threading;
using BSFR.Native;
using UnityEngine;

namespace BSFR
{
    // Runs the density mask on Unity's render thread, where command buffers issue plugin events: Unity calls the
    // function pointer below with the event's id and data (1 when the target is flipped vertically). The headset
    // camera's frame is timed even while foveation is off, to compare.
    internal static class RenderEvents
    {
        internal const int Mask = 1;
        internal const int Fill = 2;
        internal const int FrameStart = 3;
        internal const int FrameEnd = 4;

        private static readonly Callback s_callback = OnEvent;
        private static DensityMask? s_mask;
        private static GpuTimer? s_timer;
        private static IntPtr s_context;
        private static volatile bool s_active;
        private static volatile bool s_failed;
        private static Exception? s_error;
        private static int s_undrawnMasks;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Callback(int eventId, IntPtr data);

        internal static IntPtr Function { get; } = Marshal.GetFunctionPointerForDelegate(s_callback);

        // Whether events draw; off in menus, when disabled, or after an error.
        internal static bool Active
        {
            get => s_active;
            set => s_active = value && !s_failed;
        }

        internal static bool Failed => s_failed;

        internal static DensityMask.Status Status => s_mask?.LastStatus ?? default;

        internal static GpuTimer? Timer => s_timer;

        // Creates the shaders and states on Unity's Direct3D 11 device. Main thread.
        internal static bool Initialize()
        {
            var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            try
            {
                probe.Apply(false, true);
                IntPtr texture = probe.GetNativeTexturePtr();
                IntPtr device = D3D11.GetDevice(texture);
                try
                {
                    s_mask = new DensityMask(device);
                    s_timer = new GpuTimer(device);
                    s_context = D3D11.GetImmediateContext(device);
                }
                finally
                {
                    Com.Release(ref device);
                }

                return true;
            }
            catch (Exception e)
            {
                Log.Error($"Couldn't set up the density mask: {e.Message}");
                Plugin.Log.Error(e);
                return false;
            }
            finally
            {
                UnityEngine.Object.Destroy(probe);
            }
        }

        internal static void SetFrame(in DensityMask.Frame frame) => s_mask?.SetFrame(frame);

        // Reports, on the main thread, what the render thread ran into since the last call.
        internal static void ReportProblems()
        {
            Exception? error = Interlocked.Exchange(ref s_error, null);
            if (error != null)
            {
                Log.Error($"Rendering failed, off until the game restarts: {error.Message}");
                Plugin.Log.Error(error);
            }

            int undrawn = Interlocked.Exchange(ref s_undrawnMasks, 0);
            if (undrawn > 0)
            {
                Log.Warn($"{undrawn} frames not foveated: {Describe(Status.problem)}");
            }
        }

        internal static string Describe(DensityMask.Problem problem) => problem switch
        {
            DensityMask.Problem.NoColorTarget => "no color target bound",
            DensityMask.Problem.NotTwoLayers => "not a 2-layer eye texture (Single Pass Instanced)",
            DensityMask.Problem.NoDepthTarget => "no depth target bound",
            _ => "ok",
        };

        private static void OnEvent(int eventId, IntPtr data)
        {
            // Nothing may escape into Unity's native render thread.
            try
            {
                GpuTimer? timer = s_timer;
                switch (eventId)
                {
                    case FrameStart:
                        timer?.BeginFrame(s_context);
                        return;
                    case FrameEnd:
                        timer?.EndFrame(s_context);
                        return;
                }

                DensityMask? mask = s_mask;
                if (!s_active || mask == null)
                {
                    return;
                }

                bool flipped = data != IntPtr.Zero;
                if (eventId == Mask)
                {
                    timer?.Mark(s_context, GpuTimer.MaskStart);
                    bool drawn = mask.Mask(s_context, flipped);
                    timer?.Mark(s_context, GpuTimer.MaskEnd);
                    if (!drawn)
                    {
                        Interlocked.Increment(ref s_undrawnMasks);
                    }
                }
                else if (eventId == Fill)
                {
                    timer?.Mark(s_context, GpuTimer.FillStart);
                    mask.Fill(s_context, flipped);
                    timer?.Mark(s_context, GpuTimer.FillEnd);
                }
            }
            catch (Exception e)
            {
                s_failed = true;
                s_active = false;
                s_error = e;
            }
        }
    }
}
