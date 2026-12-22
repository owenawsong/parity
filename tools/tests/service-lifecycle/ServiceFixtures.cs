namespace WPods.Service;

internal static class BluetoothRegistry
{
    public static (bool, byte) ReadServices(ulong address) => (false, 0);
    public static bool? HandsFreeEnabled(ulong radio, ulong address) => null;
}

internal static class Log
{
    public static void Info(string area, string text) { }
    public static void Warn(string area, string text) { }
    public static void Error(string area, string text, Exception error) { }
}
