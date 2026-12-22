namespace WPods.Service;

// Dependencies of the production USB/IP wire codec. This test never constructs UsbIpServer or opens WinUSB.
internal readonly record struct IsoResult(byte[] Data, int[] Offsets, int[] Actual, int[] Status);

internal static class Log
{
    public static void Info(string area, string message) => throw new InvalidOperationException("Unexpected USB/IP server call");
    public static void Warn(string area, string message) => throw new InvalidOperationException("Unexpected USB/IP server call");
}
