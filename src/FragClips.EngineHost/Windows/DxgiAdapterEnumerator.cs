using System.Runtime.InteropServices;
using FragClips.Core.Encoding;

namespace FragClips.EngineHost.Windows;

internal static unsafe class DxgiAdapterEnumerator
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const uint SoftwareFlag = 2;

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, out nint factory);

    // Native ABI: IUnknown(3), IDXGIObject(4), IDXGIFactory(5), EnumAdapters1.
    // Adapter ABI: IUnknown(3), IDXGIObject(4), IDXGIAdapter(3), GetDesc1.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1(nint self, uint index, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(nint self, out AdapterDescription description);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * nint.Size));

    public static IReadOnlyList<GraphicsAdapter> Enumerate()
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in iid, out var factory));
        try
        {
            var enumerate = Method<EnumAdapters1>(factory, 12);
            var results = new List<GraphicsAdapter>();
            for (uint index = 0; ; index++)
            {
                var hr = enumerate(factory, index, out var adapter);
                if (hr == DxgiErrorNotFound) break;
                Marshal.ThrowExceptionForHR(hr);
                try
                {
                    Marshal.ThrowExceptionForHR(Method<GetDesc1>(adapter, 10)(adapter, out var description));
                    var name = new string(description.Description);
                    var luid = ((ulong)(uint)description.LuidHigh << 32) | description.LuidLow;
                    results.Add(new GraphicsAdapter(
                        (int)index, name, description.VendorId, description.DeviceId,
                        (ulong)description.DedicatedVideoMemory, (description.Flags & SoftwareFlag) != 0, luid));
                }
                finally { Marshal.Release(adapter); }
            }
            return results;
        }
        finally { Marshal.Release(factory); }
    }
}
