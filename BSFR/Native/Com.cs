using System;

namespace BSFR.Native
{
    // Calls into COM objects (Direct3D 11 interfaces) through their vtables, without interop assemblies.
    internal static unsafe class Com
    {
        internal static IntPtr Method(IntPtr instance, int slot)
        {
            return (*(IntPtr**)instance)[slot];
        }

        internal static void Release(ref IntPtr instance)
        {
            if (instance == IntPtr.Zero)
            {
                return;
            }

            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Method(instance, 2))(instance);
            instance = IntPtr.Zero;
        }
    }
}
