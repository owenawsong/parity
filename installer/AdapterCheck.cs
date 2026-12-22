using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

// Read-only. Use active radio interfaces, never the historical list of paired devices.
// The service still makes the authoritative selection and repeats its check before binding.
internal sealed class AdapterCheck
{
    internal enum Result { NoRadio, NotUsb, Unavailable, Present, Caution, Multiple }
    internal readonly Result State;
    internal readonly string Detail;
    internal bool Missing { get { return State == Result.NoRadio || State == Result.NotUsb; } }

    private readonly string inventory;
    private AdapterCheck(Result state, string detail, string inventory = "")
    {
        State = state;
        Detail = detail;
        this.inventory = inventory;
    }

    // The displayed warning can stay the same when a second candidate changes.
    internal static bool SameCandidates(AdapterCheck before, AdapterCheck after)
    {
        if (before == null || after == null) return before == after;
        return before.State == after.State && before.inventory == after.inventory && before.Detail == after.Detail;
    }

    private static AdapterCheck Unavailable(string inventory = "")
    {
        return new AdapterCheck(Result.Unavailable,
            "Setup couldn’t verify your Bluetooth hardware. Choose Desktop app only or check again before adding controls.", inventory);
    }

    private static readonly Regex HardwareId = new Regex(
        @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&REV_([0-9A-F]{4}))?(&MI_[0-9A-F]{2})?\z");

    // Windows can list a generic ID before the revision-specific one. Only
    // refine a valid model with an ID for the same model and USB function.
    internal static string SelectHardwareId(string[] ids, string fallback)
    {
        if (ids == null || ids.Length == 0) return fallback;
        string first = (ids[0] ?? "").ToUpperInvariant();
        Match model = HardwareId.Match(first);
        if (!model.Success || model.Groups[3].Success) return first;
        string revision = null;
        for (int i = 1; i < ids.Length; i++)
        {
            Match candidate = HardwareId.Match((ids[i] ?? "").ToUpperInvariant());
            if (!candidate.Success || !candidate.Groups[3].Success ||
                candidate.Groups[1].Value != model.Groups[1].Value ||
                candidate.Groups[2].Value != model.Groups[2].Value ||
                candidate.Groups[4].Value != model.Groups[4].Value) continue;
            if (revision != null && revision != candidate.Value) return first;
            revision = candidate.Value;
        }
        return revision ?? first;
    }

    // Match only the hardware and revisions reported in docs/bluetooth-compatibility.md.
    // These reports concern related apps. They are not a Parity compatibility verdict.
    internal static AdapterCheck Describe(IEnumerable<string> hardware, bool otherBus, bool incomplete)
    {
        string caution = null, revisionCheck = null, reportedRevision = null;
        var candidates = new List<string>();
        foreach (string value in hardware)
        {
            string id = (value ?? "").ToUpperInvariant();
            Match match = HardwareId.Match(id);
            if (!match.Success) { incomplete = true; continue; }
            string key = match.Groups[1].Value + ":" + match.Groups[2].Value;
            string rev = match.Groups[3].Value;
            candidates.Add(key + (rev == "" ? "" : " rev " + rev));
            if (key == "0BDA:0852" || key == "13D3:3563" ||
                (key == "2357:0604" && rev == "0200") || (key == "0489:E0CD" && rev == "0100"))
                caution = candidates[candidates.Count - 1];
            else if (rev == "" && (key == "2357:0604" || key == "0489:E0CD"))
            {
                revisionCheck = key;
                reportedRevision = key == "2357:0604" ? "0200" : "0100";
            }
        }
        candidates.Sort(StringComparer.Ordinal);
        string inventory = String.Join(", ", candidates) + (incomplete ? "?" : "");
        if (caution != null)
            return new AdapterCheck(Result.Caution, "USB " + caution +
                " has reports of Bluetooth trouble with similar apps. We recommend Desktop app only.", inventory);
        if (revisionCheck != null)
            return new AdapterCheck(Result.Caution, "Setup could not identify the revision of USB " + revisionCheck +
                ". Revision " + reportedRevision + " has reports of Bluetooth trouble with similar apps. " +
                "Check the radio’s Hardware Ids in Device Manager. We recommend Desktop app only until you verify the revision.", inventory);
        if (incomplete) return Unavailable(inventory);
        if (candidates.Count > 1)
            return new AdapterCheck(Result.Multiple, "Active USB radios · " +
                (candidates.Count == 2 ? inventory : candidates.Count.ToString()) +
                ". Parity prefers the one paired with your AirPods. Compatibility is unconfirmed.", inventory);
        if (candidates.Count == 1)
            return new AdapterCheck(Result.Present, "USB Bluetooth · " + inventory + Environment.NewLine +
                "Eligible for controls. Compatibility is unconfirmed.", inventory);
        if (otherBus)
            return new AdapterCheck(Result.NotUsb, "This radio isn’t connected over USB. Full controls need a USB Bluetooth adapter.");
        return new AdapterCheck(Result.NoRadio, "No active Bluetooth radio found. Turn on Bluetooth or connect a USB adapter, then check again.");
    }

    internal static AdapterCheck Detect()
    {
        try
        {
            Guid radio = new Guid("0850302a-b344-4fda-9be9-90576b8d46f0");
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref radio, null, 0) != 0 || length > 65536)
                return Unavailable();
            var list = new char[Math.Max(2, (int)length)];
            if (CM_Get_Device_Interface_ListW(ref radio, null, list, (uint)list.Length, 0) != 0)
                return Unavailable();
            bool other = false, incomplete = false;
            var radios = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in new string(list).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var key = new PropertyKey { Id = new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), Property = 256 };
                uint type, bytes = 402;
                var buf = new byte[bytes];
                if (CM_Get_Device_Interface_PropertyW(path, ref key, out type, buf, ref bytes, 0) != 0 ||
                    type != 0x12 || bytes < 4 || bytes > buf.Length || bytes % 2 != 0)
                {
                    incomplete = true;
                    continue;
                }
                string instance = Encoding.Unicode.GetString(buf, 0, (int)bytes).TrimEnd('\0');
                if (!seen.Add(instance)) continue;
                if (!instance.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) { other = true; continue; }
                if (IsVirtual(instance)) continue;
                using (var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instance))
                {
                    string[] ids = device == null ? null : device.GetValue("HardwareID") as string[];
                    // Only a model and optional revision leave the probe. Instance suffixes can contain serials.
                    string[] parts = instance.Split('\\');
                    string fallback = parts.Length > 1 ? parts[0] + "\\" + parts[1] : "";
                    radios.Add(SelectHardwareId(ids, fallback));
                }
            }
            return Describe(radios, other, incomplete);
        }
        catch (Exception error)
        {
            if (error is IOException || error is SecurityException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is EntryPointNotFoundException || error is DllNotFoundException)
                return Unavailable();
            throw;
        }
    }

    private static bool IsVirtual(string instance)
    {
        uint node;
        if (CM_Locate_DevNodeW(out node, instance, 0) != 0) throw new IOException();
        for (int i = 0; i < 4; i++)
        {
            uint parent;
            if (CM_Get_Parent(out parent, node, 0) != 0) break;
            var id = new StringBuilder(201);
            if (CM_Get_Device_IDW(parent, id, (uint)id.Capacity, 0) != 0) throw new IOException();
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id))
                if (key != null && String.Equals(key.GetValue("Service") as string, "usbip2_ude", StringComparison.OrdinalIgnoreCase))
                    return true;
            node = parent;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Id; public uint Property; }
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid cls, string id, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid cls, string id, [Out] char[] list, uint size, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_PropertyW(string path, ref PropertyKey key, out uint type, [Out] byte[] data, ref uint bytes, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, uint size, uint flags);
}
