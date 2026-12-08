using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Fs9721;

namespace Readout.Core.Brymen;

/// <summary>
/// A Brymen BM25x (the EEVblog BM2257) through a Bluetooth bridge reading its IR port, which
/// forwards the meter's bytes as they come.
/// </summary>
public sealed class Bm25xDriver : IMeterDriver
{
    // Byte 0 (0x02) is numbered 0, the rest 1 to 14.
    private readonly NumberedFramer _framer = new(Bm25xFrame.Length, first: 0);

    public MeterModel Model => MeterModel.BrymenBm25x;

    public IReadOnlyList<DriverReading> Receive(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        var frames = _framer.Push(data);
        if (frames.Count == 0)
            return [];

        var readings = new List<DriverReading>(frames.Count);
        foreach (var bytes in frames)
        {
            if (Bm25xFrame.TryParse(bytes, out var frame))
                readings.Add(new DriverReading(Bm25xDecoder.Decode(frame, now)));
        }
        return readings;
    }

    public void Reset() => _framer.Reset();
}
