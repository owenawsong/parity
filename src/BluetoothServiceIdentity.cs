namespace WPods;

// Pipe and registry identities must match in the desktop client and its Bluetooth service.
internal static class BluetoothServiceIdentity
{
#if PARITY_BLUETOOTH
    public static readonly bool IsParity = true;
    public const string Product = "Parity";
    public const string ServiceName = "ParityBluetoothService";
    public const string PipePrefix = "Parity.Bluetooth";
    public const string StateKey = @"SOFTWARE\Parity\Bluetooth";
    public const string MicSerialPrefix = "PARITY";
#else
    public static readonly bool IsParity = false;
    public const string Product = "WPods";
    public const string ServiceName = "WPodsService";
    public const string PipePrefix = "WPods";
    public const string StateKey = @"SOFTWARE\WPods\Service";
    public const string MicSerialPrefix = "WPODS";
#endif
    public const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;

    // A USB instance path can include a serial or a machine-specific suffix. The
    // only part a support report needs is the public vendor/product number.
    public static string? RadioModel(string? instance)
    {
        if (instance == null || !instance.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)
            || instance.Length < 21 || !instance.AsSpan(12, 5).Equals("&PID_", StringComparison.OrdinalIgnoreCase)
            || (instance.Length > 21 && instance[21] is not ('&' or '\\'))) return null;
        var vid = instance.AsSpan(8, 4);
        var pid = instance.AsSpan(17, 4);
        if (vid.ContainsAnyExcept("0123456789abcdefABCDEF") || pid.ContainsAnyExcept("0123456789abcdefABCDEF")) return null;
        return $"{vid}:{pid}".ToUpperInvariant();
    }
}
