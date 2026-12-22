namespace WPods.Core;

// Simulate the CM/Win32 boundary only. BluetoothLink runs its normal notification
// registration and dispatches through the actual unmanaged HCI callback.
internal static unsafe class Native
{
    internal static readonly Guid RadioInterface = Guid.NewGuid(), HciEvent = Guid.NewGuid();
    internal const string AapServicePrefix = "AAP";
    internal const int CmNotifyActionDeviceCustomEvent = 1, CmNotifyActionInterfaceArrival = 2,
        CmNotifyActionDeviceInstanceEnumerated = 3, CmNotifyActionDeviceInstanceStarted = 4,
        CmNotifyActionDeviceInstanceRemoved = 5, CmNotifyActionDeviceRemoveComplete = 6;
    internal const int EventGuidOffset = 0, EventDataSizeOffset = 16, EventDataOffset = 20,
        SymbolicLinkOffset = 16, InstanceIdOffset = 0;
    private static delegate* unmanaged[Stdcall]<nint, nint, int, byte*, uint, uint> _notify;
    private static nint _context;
    internal static int Attempts, Reads, OpenHandles;
    internal static bool Register = true;
    internal static readonly Dictionary<ulong, bool?> Devices = [];
    internal static Action? DuringRead { get; set; }

    internal struct BluetoothDeviceInfo
    {
        internal int Connected;
        internal fixed char Name[248];
    }

    internal static List<string> GetInterfaces(Guid _) => ["radio"];
    internal static IEnumerable<string> GetPresentDeviceIds(string prefix) =>
        Devices.Keys.Select(address => $"{prefix}&{address:X12}_C00000000");
    internal static nint RegisterInterfaceNotification(Guid id, nint context,
        delegate* unmanaged[Stdcall]<nint, nint, int, byte*, uint, uint> callback) => 1;
    internal static nint RegisterDeviceInstanceNotification(nint context,
        delegate* unmanaged[Stdcall]<nint, nint, int, byte*, uint, uint> callback) => 2;
    internal static nint RegisterHandleNotification(string path, nint context,
        delegate* unmanaged[Stdcall]<nint, nint, int, byte*, uint, uint> callback)
    {
        Attempts++;
        if (!Register) return 0;
        _notify = callback;
        _context = context;
        return 3;
    }

    internal static void Report(ulong address, bool connected)
    {
        byte* packet = stackalloc byte[EventDataOffset + 10];
        *(Guid*)packet = HciEvent;
        *(uint*)(packet + EventDataSizeOffset) = 10;
        *(ulong*)(packet + EventDataOffset) = address;
        packet[EventDataOffset + 8] = 1;
        packet[EventDataOffset + 9] = connected ? (byte)1 : (byte)0;
        _notify(3, _context, CmNotifyActionDeviceCustomEvent, packet, EventDataOffset + 10);
    }

    internal static void ReportInstance(ulong address, int action)
    {
        string instanceId = $"{AapServicePrefix}&{address:X12}_C00000000";
        fixed (char* id = instanceId)
            _notify(2, _context, action, (byte*)id, (uint)(instanceId.Length + 1) * sizeof(char));
    }

    internal static bool TryFindPairedDevice(ulong address, out nint radio, out BluetoothDeviceInfo info)
    {
        Reads++;
        info = default;
        radio = 0;
        if (Devices[address] is not bool connected) return false;
        info.Connected = connected ? 1 : 0;
        fixed (char* name = info.Name)
            "Test buds".AsSpan().CopyTo(new Span<char>(name, 248));
        radio = 4;
        OpenHandles++;
        DuringRead?.Invoke();
        return true;
    }
    internal static void CloseHandle(nint handle) => OpenHandles--;
    internal static void CM_Unregister_Notification(nint notify) { }
}

internal static class Log
{
    internal static void Info(string area, string message) { }
    internal static void Warn(string area, string message) { }
    internal static void Error(string area, string message, Exception error) => throw error;
}
