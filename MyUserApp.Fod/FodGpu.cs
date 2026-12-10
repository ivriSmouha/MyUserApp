using System.Globalization;
using System.Runtime.InteropServices;

namespace MyUserApp.Fod
{
    /// <summary>A graphics adapter as DXGI lists it. <see cref="Index"/> is the DirectML device id.</summary>
    internal sealed record FodGpuAdapter(int Index, string Name, long DedicatedVideoMemory, bool IsSoftware, uint VendorId)
    {
        public override string ToString() =>
            $"{Name} (adapter {Index}, {DedicatedVideoMemory / (1024 * 1024)} MB)";
    }

    /// <summary>
    /// Lists the graphics adapters (DXGI, the list DirectML's device id indexes: ONNX Runtime opens adapter
    /// <c>EnumAdapters1(device_id)</c>) and picks the one the settings ask for.
    /// </summary>
    internal static class FodGpu
    {
        /// <summary>All adapters in DXGI order, software ones (Microsoft Basic Render Driver) included.</summary>
        public static List<FodGpuAdapter> ListAdapters()
        {
            var res = new List<FodGpuAdapter>();
            if (!OperatingSystem.IsWindows()) return res;
            var iid = typeof(IDXGIFactory1).GUID;
            Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out var factory));
            try
            {
                for (uint i = 0; ; i++)
                {
                    int hr = factory.EnumAdapters1(i, out var adapter);
                    if (hr == DXGI_ERROR_NOT_FOUND) break;
                    Marshal.ThrowExceptionForHR(hr);
                    try
                    {
                        Marshal.ThrowExceptionForHR(adapter.GetDesc1(out var d));
                        res.Add(new FodGpuAdapter((int)i, d.Description.TrimEnd('\0').Trim(), (long)d.DedicatedVideoMemory,
                                                  (d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0, d.VendorId));
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
            return res;
        }

        /// <summary>
        /// The adapter to run DirectML on. <paramref name="setting"/> (fod_deploy.json "gpu_adapter"):
        /// empty or "auto" = the hardware adapter with the most dedicated video memory; a number = that DXGI
        /// adapter index; any other text = the first hardware adapter whose name contains it (e.g. "A5000").
        /// A setting that matches nothing falls back to the automatic choice, with a note.
        /// </summary>
        /// <exception cref="InvalidOperationException">No hardware adapter at all.</exception>
        public static FodGpuAdapter Pick(IReadOnlyList<FodGpuAdapter> adapters, string? setting, out string? note)
        {
            note = null;
            var hw = adapters.Where(a => !a.IsSoftware).ToList();
            if (hw.Count == 0)
                throw new InvalidOperationException("No hardware graphics adapter (DirectX 12 GPU) found.");
            var best = hw.OrderByDescending(a => a.DedicatedVideoMemory).ThenBy(a => a.Index).First();
            string s = (setting ?? "").Trim();
            if (s.Length == 0 || s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return best;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
            {
                var a = hw.FirstOrDefault(x => x.Index == idx);
                if (a != null) return a;
                note = $"GPU adapter {idx} (gpu_adapter setting) is not a hardware adapter here; using {best}.";
                return best;
            }
            var byName = hw.FirstOrDefault(x => x.Name.Contains(s, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
            note = $"No GPU adapter named like \"{s}\" (gpu_adapter setting); using {best}.";
            return best;
        }

        const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
        const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }

        // vtable order matters; the placeholder methods are never called
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();   // IDXGIObject
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter(); // IDXGIFactory
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();   // IDXGIObject
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();                                 // IDXGIAdapter
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }
    }
}
