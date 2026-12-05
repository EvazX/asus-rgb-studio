using System.Runtime.InteropServices;

/// <summary>
/// Machine-independent lookup of hidapi.dll, the Aura HID device path and the shared intensity file.
/// Linked into csharp-ambient and csharp-audio.
/// </summary>
internal static class AsusHid
{
    public const ushort AsusVendorId = 0x0B05;
    public const ushort AuraProductId = 0x1866;
    public const string AuraCollection = "col05";

    public static string DefaultStateFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsusKeyboardFx", "rgb_intensity.txt");

    /// <summary>First existing hidapi.dll: ASUS_HIDAPI_DLL, next to the exe, install root, then OpenRGB.</summary>
    public static string DefaultHidApiDll()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("ASUS_HIDAPI_DLL"),
            Path.Combine(baseDir, "hidapi.dll"),
            Path.Combine(DefaultInstallRoot(), "hidapi.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB", "hidapi.dll"),
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        // Keep the historical location so the load error stays explicit.
        return candidates[^1]!;
    }

    /// <summary>ASUS_HID_PATH if set, otherwise the enumerated Aura light-bar collection.</summary>
    public static string ResolveDevicePath(IntPtr hidapiModule)
    {
        var overridePath = Environment.GetEnvironmentVariable("ASUS_HID_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }

        var devices = Enumerate(hidapiModule);
        foreach (var (productId, path) in devices)
        {
            if (productId == AuraProductId && path.Contains(AuraCollection, StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }
        }

        var listing = devices.Count == 0
            ? "  (none)"
            : string.Join(Environment.NewLine, devices.Select(d => $"  PID 0x{d.ProductId:X4}  {d.Path}"));
        throw new InvalidOperationException(
            "ASUS Aura light-bar HID device not found (VID 0B05, PID 1866, Col05)." + Environment.NewLine +
            "ASUS HID devices seen:" + Environment.NewLine + listing + Environment.NewLine +
            "Set ASUS_HID_PATH to the right path if your model differs.");
    }

    private static List<(ushort ProductId, string Path)> Enumerate(IntPtr module)
    {
        var enumerate = Marshal.GetDelegateForFunctionPointer<HidEnumerateDelegate>(NativeLibrary.GetExport(module, "hid_enumerate"));
        var free = Marshal.GetDelegateForFunctionPointer<HidFreeEnumerationDelegate>(NativeLibrary.GetExport(module, "hid_free_enumeration"));

        var result = new List<(ushort, string)>();
        var head = enumerate(AsusVendorId, 0);
        try
        {
            for (var node = head; node != IntPtr.Zero;)
            {
                var info = Marshal.PtrToStructure<HidDeviceInfo>(node);
                var path = Marshal.PtrToStringAnsi(info.Path);
                if (!string.IsNullOrEmpty(path))
                {
                    result.Add((info.ProductId, path));
                }

                node = info.Next;
            }
        }
        finally
        {
            if (head != IntPtr.Zero)
            {
                free(head);
            }
        }

        return result;
    }

    private static string DefaultInstallRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsusKeyboardFx");

    // Layout of struct hid_device_info (hidapi >= 0.10; later versions only append fields after `next`).
    [StructLayout(LayoutKind.Sequential)]
    private struct HidDeviceInfo
    {
        public IntPtr Path;
        public ushort VendorId;
        public ushort ProductId;
        public IntPtr SerialNumber;
        public ushort ReleaseNumber;
        public IntPtr ManufacturerString;
        public IntPtr ProductString;
        public ushort UsagePage;
        public ushort Usage;
        public int InterfaceNumber;
        public IntPtr Next;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr HidEnumerateDelegate(ushort vendorId, ushort productId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void HidFreeEnumerationDelegate(IntPtr devices);
}
