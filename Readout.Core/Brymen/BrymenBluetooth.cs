namespace Readout.Core.Brymen;

/// <summary>
/// The Brymen BM78xBT meters (BM787BT and its relatives) over their own Bluetooth LE, from
/// Brymen's "BM78xBT Wireless Data Communication Protocol" r2 (docs/BRYMEN.md). The radio is an
/// Infineon (Cypress) CYBLE-212006 module.
/// </summary>
public static class BrymenBluetooth
{
    public static readonly Guid ServiceUuid = Guid.Parse("0003CDD0-0000-1000-8000-00805F9B0131");

    /// <summary>Notifies the readings: 152 bytes each time the display updates, once the password is verified.</summary>
    public static readonly Guid DataCharacteristicUuid = Guid.Parse("0003CDD5-0000-1000-8000-00805F9B0131");

    /// <summary>Read and write: 32-byte command packets go here, and their responses come back here.</summary>
    public static readonly Guid CommandCharacteristicUuid = Guid.Parse("0003CDD4-0000-1000-8000-00805F9B0131");

    /// <summary>
    /// The ATT MTU Brymen says to set: a reading update (152 bytes) then fits in one notification.
    /// Android needs the request; iOS and Windows negotiate one themselves.
    /// </summary>
    public const int Mtu = 185;

    /// <summary>The company id in the advertisement's manufacturer data (0x0131, Cypress Semiconductor).</summary>
    public const ushort CompanyId = 0x0131;

    /// <summary>The model series id after "BM" in the manufacturer data: 0x0B for the BM78x series.</summary>
    public const byte Bm78xSeriesId = 0x0B;

    /// <summary>The connection password until someone changes it with Brymen's app.</summary>
    public const string DefaultPassword = "0000";

    /// <summary>
    /// Whether manufacturer data (without the company id) is a BM78xBT's: "BM", the series id, a
    /// status byte. The user can rename the meter, so this is the reliable way to know one.
    /// </summary>
    public static bool IsBm78xManufacturerData(ushort companyId, ReadOnlySpan<byte> data) =>
        companyId == CompanyId && data.Length >= 3 && data[0] == (byte)'B' && data[1] == (byte)'M' && data[2] == Bm78xSeriesId;

    /// <summary>
    /// The same check on a whole manufacturer-specific advertisement record, as Plugin.BLE gives
    /// it: the company id first, low byte first, then the data.
    /// </summary>
    public static bool IsBm78xManufacturerRecord(ReadOnlySpan<byte> record) =>
        record.Length >= 2 && IsBm78xManufacturerData((ushort)(record[0] | record[1] << 8), record[2..]);

    /// <summary>
    /// Whether an advertised name looks like a BM78xBT's, for a platform that doesn't pass on the
    /// manufacturer data. The default name is "BM78xBT" with the model number in it ("BM787BT").
    /// </summary>
    public static bool IsBm78xName(string? name) =>
        !string.IsNullOrEmpty(name) && name.StartsWith("BM78", StringComparison.OrdinalIgnoreCase);
}
