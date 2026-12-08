using Readout.Core.Connection;
using Readout.Core.Protocol;

namespace Readout.Core.Simulation;

/// <summary>
/// A pretend meter that <see cref="SimulatedMeterConnection"/> plays: what it advertises and the
/// bytes it sends, split into notifications the way its real Bluetooth link delivers them, so the
/// meter's driver reads them on its real path.
/// </summary>
public interface IMeterSimulator
{
    /// <summary>How it shows up in a scan; its <see cref="DiscoveredMeter.Model"/> picks the driver.</summary>
    DiscoveredMeter Advertisement { get; }

    /// <summary>The notifications the meter sends <paramref name="elapsed"/> after it was switched on.</summary>
    IReadOnlyList<byte[]> NotificationsAt(TimeSpan elapsed);

    /// <summary>A key pressed from the app. Meters without remote keys ignore it.</summary>
    void Press(MeterKey key, bool longPress = false);
}
