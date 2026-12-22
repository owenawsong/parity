namespace WPods.Ui;

internal enum ConnectionIntent { Connect, Disconnect, Cancel, Wait, AlreadyConnected, AlreadyDisconnected }

internal static class ConnectionShortcut
{
    // An existing connection or attempt owns the shortcut. When idle use the last pair if still paired.
    public static ulong Target(ulong attached, ulong last, IEnumerable<ulong> pending, IEnumerable<ulong> paired)
    {
        if (attached != 0) return attached;
        ulong RecentOrFirst(IEnumerable<ulong> candidates)
        {
            ulong first = 0;
            foreach (ulong address in candidates)
            {
                if (address == 0) continue;
                if (address == last) return address;
                if (first == 0) first = address;
            }
            return first;
        }
        ulong inFlight = RecentOrFirst(pending);
        return inFlight != 0 ? inFlight : RecentOrFirst(paired);
    }

    public static ConnectionIntent Resolve(IReadOnlyList<string> group, bool attached, bool pending)
    {
        bool connect = group.Count == 2 ? !attached : group[0] == "connection.on";
        if (attached) return connect ? ConnectionIntent.AlreadyConnected : ConnectionIntent.Disconnect;
        if (pending) return connect ? ConnectionIntent.Wait : ConnectionIntent.Cancel;
        return connect ? ConnectionIntent.Connect : ConnectionIntent.AlreadyDisconnected;
    }

    // A media transfer must never choose between two unfamiliar pairs by enumeration order.
    public static ulong MediaTarget(ulong attached, ulong last, IEnumerable<ulong> paired)
    {
        if (attached != 0) return attached;
        var known = paired.Where(id => id != 0).Distinct().ToArray();
        return known.Contains(last) ? last : known.Length == 1 ? known[0] : 0;
    }

    public static bool CanMovePlayback(ulong requested, ulong attached, bool callOrCapture, bool cancelled) =>
        requested != 0 && (attached == 0 || attached == requested) && !callOrCapture && !cancelled;

    public static string MenuName(string name)
    {
        // Windows processes tabs, line breaks and & as menu control characters.
        var clean = string.Concat(name.EnumerateRunes()
            .Where(r => !System.Text.Rune.IsControl(r) && r.Value is not (>= 0x202a and <= 0x202e or >= 0x2066 and <= 0x2069))
            .Take(40)).Trim();
        return clean.Replace("&", "&&", StringComparison.Ordinal);
    }
}
