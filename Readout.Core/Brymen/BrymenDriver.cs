using Readout.Core.Connection;
using Readout.Core.Display;

namespace Readout.Core.Brymen;

/// <summary>
/// A Brymen BM78xBT over its own Bluetooth. Each display update is a Device Information packet
/// (the battery state) then four Device Reading packets, of which only the first carries a
/// reading. The connection verifies the password before any of this arrives
/// (<see cref="BrymenCommands.VerifyPassword"/>).
/// </summary>
public sealed class BrymenDriver : IMeterDriver
{
    private readonly BrymenFramer _framer = new();
    private bool _lowBattery;

    public MeterModel Model => MeterModel.BrymenBm78x;

    public IReadOnlyList<DriverReading> Receive(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        var packets = _framer.Push(data);
        if (packets.Count == 0)
            return [];

        var readings = new List<DriverReading>();
        foreach (var packet in packets)
        {
            switch (packet.Type)
            {
                case BrymenPacketType.DeviceInformation when packet.Length >= 13:
                    _lowBattery = packet[12] == 0x02;
                    break;
                // Display 1 only: the BM78x has one display, and Brymen's multi-display meters
                // would need the others shown somewhere first.
                case BrymenPacketType.DeviceReading when packet.Length == BrymenDecoder.ReadingLength && packet[7] == 0x01:
                    readings.Add(new DriverReading(BrymenDecoder.Decode(packet, now, _lowBattery)));
                    break;
            }
        }
        return readings;
    }

    public void Reset()
    {
        _framer.Reset();
        _lowBattery = false;
    }
}
