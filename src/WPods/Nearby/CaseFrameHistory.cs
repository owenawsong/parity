using System.Buffers.Binary;

namespace WPods.Nearby;

// A received advertisement gives us a new RSSI sample, even if it carries an
// old battery report. Pro 3 captures have a changing counter inside the
// encrypted block. Compare the full block without assuming any counter order.
// https://github.com/stuffz/airpods/blob/main/docs/ble-research.md#case-controlled-changes
internal sealed class CaseFrameHistory
{
    // Bound the per-pair cache. A late repeat of the previous frame must
    // not put a bud back into a slot that the latest frame reported empty.
    private readonly UInt128[] _recent = new UInt128[8];
    private int _count;
    private int _next;

    // Only called for a decoded, unambiguous match under the nearby lock.
    internal bool Accept(ReadOnlySpan<byte> field)
    {
        if (!Proximity.IsCaseBroadcast(field)) return false;
        UInt128 payload = BinaryPrimitives.ReadUInt128LittleEndian(field[3..]);
        if (_recent.AsSpan(0, _count).Contains(payload)) return false;
        _recent[_next] = payload;
        _next = (_next + 1) % _recent.Length;
        if (_count < _recent.Length) _count++;
        return true;
    }
}
