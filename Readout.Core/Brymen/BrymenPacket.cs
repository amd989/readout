namespace Readout.Core.Brymen;

/// <summary>What a Brymen packet is, from its type byte (index 3).</summary>
public enum BrymenPacketType : byte
{
    Command = 0x01,
    Response = 0x02,
    /// <summary>Starts each reading update: battery, MAC address, how many reading packets follow.</summary>
    DeviceInformation = 0x04,
    /// <summary>One display's reading. A BM78xBT sends one with data and three of zeros.</summary>
    DeviceReading = 0x05,
}

/// <summary>
/// One framed and checked BM78xBT packet: <c>FF 01</c> or <c>FF 02</c>, its length, its type,
/// the payload, a CRC-16 over bytes 2 to length−5, and <c>FF 03</c>.
/// </summary>
public sealed class BrymenPacket
{
    private readonly byte[] _bytes;

    private BrymenPacket(byte[] bytes) => _bytes = bytes;

    public ReadOnlySpan<byte> Bytes => _bytes;
    public int Length => _bytes.Length;
    public BrymenPacketType Type => (BrymenPacketType)_bytes[3];
    public byte this[int index] => _bytes[index];

    /// <summary>The packet if <paramref name="bytes"/> is exactly one, with a good checksum; null otherwise.</summary>
    public static BrymenPacket? TryParse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || bytes[0] != 0xFF || bytes[1] is not (0x01 or 0x02) || bytes[2] != bytes.Length)
            return null;
        if (bytes[^2] != 0xFF || bytes[^1] != 0x03)
            return null;
        return BrymenCrc.IsValid(bytes) ? new BrymenPacket(bytes.ToArray()) : null;
    }
}

/// <summary>
/// The checksum Brymen uses: CRC-16 with the reversed 0x8005 polynomial (0xA001), starting at
/// 0xFFFF, which is CRC-16/MODBUS. It covers bytes 2 to length−5 and sits in the two bytes after
/// them.
/// </summary>
public static class BrymenCrc
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
        }
        return (ushort)crc;
    }

    /// <summary>The checksum for a whole packet (its bytes 2 to length−5).</summary>
    public static ushort ForPacket(ReadOnlySpan<byte> packet) => Compute(packet[2..^4]);

    /// <summary>
    /// Writes the checksum into a whole packet. Low byte first, as MODBUS sends it: Brymen's
    /// document names the bytes Checksum0 and Checksum1 without saying.
    /// </summary>
    public static void Write(Span<byte> packet)
    {
        var crc = ForPacket(packet);
        packet[^4] = (byte)crc;
        packet[^3] = (byte)(crc >> 8);
    }

    /// <summary>
    /// Whether a whole packet's checksum matches. Either byte order is taken until a real meter
    /// shows which one it uses.
    /// </summary>
    public static bool IsValid(ReadOnlySpan<byte> packet)
    {
        var crc = ForPacket(packet);
        var low = packet[^4];
        var high = packet[^3];
        return (low == (byte)crc && high == (byte)(crc >> 8)) ||
               (high == (byte)crc && low == (byte)(crc >> 8));
    }
}
