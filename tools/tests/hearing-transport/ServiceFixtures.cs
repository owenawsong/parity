namespace WPods.Service;

// Only the service's external boundaries are replaced. HciProxy builds and
// parses the real controller packets using the same code as the installed service.
internal sealed class Urb
{
    public bool Internal;
    public uint Seq;
    public byte[][]? Fragments;
    public Func<bool>? CanSend;
}

internal static class BluetoothRegistry
{
    public static (bool, byte) ReadServices(ulong address) => (address == 0x020000000001, 0);
    public static bool? HandsFreeEnabled(ulong radio, ulong address) => true;
}

internal static class Log
{
    public static void Info(string area, string text) { }
    public static void Warn(string area, string text) { }
}
