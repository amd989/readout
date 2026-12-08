namespace Readout.Core.Brymen;

/// <summary>
/// Finds BM78xBT packets in the bytes as they arrive. With the 185-byte MTU a whole update (152
/// bytes) comes in one notification, but a smaller MTU splits it, so packets are put back
/// together here. The three all-zero reading packets in each update are skipped like any other
/// bytes that don't start a packet.
/// </summary>
public sealed class BrymenFramer
{
    // Longer than any packet: past this, the buffer holds no packet start worth waiting for.
    private const int MaxBuffered = 512;

    private readonly List<byte> _buffer = [];

    public IReadOnlyList<BrymenPacket> Push(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            _buffer.Add(b);

        var packets = new List<BrymenPacket>();
        var start = 0;
        while (start < _buffer.Count)
        {
            if (!LooksLikeStart(start))
            {
                start++;
                continue;
            }
            if (start + 3 > _buffer.Count)
                break;
            var length = _buffer[start + 2];
            if (length is not (0x18 or 0x20))
            {
                start++;
                continue;
            }
            if (start + length > _buffer.Count)
                break;

            var candidate = _buffer.GetRange(start, length).ToArray();
            if (BrymenPacket.TryParse(candidate) is { } packet)
            {
                packets.Add(packet);
                start += length;
            }
            else
            {
                start++;
            }
        }

        _buffer.RemoveRange(0, start);
        if (_buffer.Count > MaxBuffered)
            _buffer.RemoveRange(0, _buffer.Count - MaxBuffered);
        return packets;
    }

    public void Reset() => _buffer.Clear();

    // FF then 01 or 02; a lone FF at the end may still become one.
    private bool LooksLikeStart(int i) =>
        _buffer[i] == 0xFF && (i + 1 >= _buffer.Count || _buffer[i + 1] is 0x01 or 0x02);
}
