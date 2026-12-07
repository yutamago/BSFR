using System;

namespace BSFR.Native
{
    // GPU time of the headset camera's frame and of BSFR's passes, from Direct3D 11 timestamp queries. Results are read
    // a few frames later without waiting for the GPU. Render thread only, except the readouts.
    internal sealed unsafe class GpuTimer : IDisposable
    {
        internal const int FrameStart = 0;
        internal const int MaskStart = 1;
        internal const int MaskEnd = 2;
        internal const int FillStart = 3;
        internal const int FillEnd = 4;
        internal const int FrameEnd = 5;

        private const int Points = 6;
        private const int InFlight = 4;
        private const uint QueryTimestamp = 2;
        private const uint QueryTimestampDisjoint = 3;
        private const uint DoNotFlush = 1;
        private const float Smoothing = 0.05f;

        private readonly IntPtr[] _disjoint = new IntPtr[InFlight];
        private readonly IntPtr[] _stamps = new IntPtr[InFlight * Points];
        private readonly int[] _marked = new int[InFlight];
        private readonly bool[] _pending = new bool[InFlight];
        private int _slot;
        private bool _open;

        internal GpuTimer(IntPtr device)
        {
            for (int i = 0; i < InFlight; i++)
            {
                _disjoint[i] = CreateQuery(device, QueryTimestampDisjoint);
                for (int p = 0; p < Points; p++)
                {
                    _stamps[i * Points + p] = CreateQuery(device, QueryTimestamp);
                }
            }
        }

        // Smoothed milliseconds.
        internal float CameraMilliseconds { get; private set; }

        internal float MaskMilliseconds { get; private set; }

        internal float FillMilliseconds { get; private set; }

        internal void BeginFrame(IntPtr context)
        {
            if (_open)
            {
                EndFrame(context);
            }

            if (_pending[_slot])
            {
                Collect(context, _slot);
            }

            Begin(context, _disjoint[_slot]);
            _marked[_slot] = 0;
            _open = true;
            Mark(context, FrameStart);
        }

        internal void Mark(IntPtr context, int point)
        {
            if (!_open)
            {
                return;
            }

            End(context, _stamps[_slot * Points + point]);
            _marked[_slot] |= 1 << point;
        }

        internal void EndFrame(IntPtr context)
        {
            if (!_open)
            {
                return;
            }

            Mark(context, FrameEnd);
            End(context, _disjoint[_slot]);
            _pending[_slot] = true;
            _open = false;
            _slot = (_slot + 1) % InFlight;
        }

        public void Dispose()
        {
            for (int i = 0; i < _disjoint.Length; i++)
            {
                Com.Release(ref _disjoint[i]);
            }

            for (int i = 0; i < _stamps.Length; i++)
            {
                Com.Release(ref _stamps[i]);
            }
        }

        // Reads a finished frame's queries; one still running on the GPU is dropped.
        private void Collect(IntPtr context, int slot)
        {
            _pending[slot] = false;
            ulong* disjoint = stackalloc ulong[2];
            if (GetData(context, _disjoint[slot], disjoint, 16) != 0 || disjoint[1] != 0)
            {
                return;
            }

            ulong* ticks = stackalloc ulong[Points];
            int marked = _marked[slot];
            for (int p = 0; p < Points; p++)
            {
                if ((marked & (1 << p)) != 0 && GetData(context, _stamps[slot * Points + p], ticks + p, 8) != 0)
                {
                    return;
                }
            }

            double toMilliseconds = 1000.0 / disjoint[0];
            CameraMilliseconds = Smooth(CameraMilliseconds, ticks, FrameStart, FrameEnd, marked, toMilliseconds);
            MaskMilliseconds = Smooth(MaskMilliseconds, ticks, MaskStart, MaskEnd, marked, toMilliseconds);
            FillMilliseconds = Smooth(FillMilliseconds, ticks, FillStart, FillEnd, marked, toMilliseconds);
        }

        // Frames without a pass count as 0 ms for it.
        private static float Smooth(float previous, ulong* ticks, int start, int end, int marked, double toMilliseconds)
        {
            bool both = (marked & (1 << start)) != 0 && (marked & (1 << end)) != 0;
            float sample = both ? (float)((ticks[end] - ticks[start]) * toMilliseconds) : 0;
            return previous + (sample - previous) * Smoothing;
        }

        private static IntPtr CreateQuery(IntPtr device, uint type)
        {
            uint* desc = stackalloc uint[] { type, 0 };
            IntPtr query;
            D3D11.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)Com.Method(device, 24))(device, desc, &query), "CreateQuery");
            return query;
        }

        private static void Begin(IntPtr context, IntPtr query) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(context, 27))(context, query);

        private static void End(IntPtr context, IntPtr query) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Method(context, 28))(context, query);

        private static int GetData(IntPtr context, IntPtr query, void* data, uint size) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Com.Method(context, 29))(context, query, data, size, DoNotFlush);
    }
}
