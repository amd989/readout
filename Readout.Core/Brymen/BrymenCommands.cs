namespace Readout.Core.Brymen;

/// <summary>Commands the app sends to a BM78xBT, by their 16-bit number.</summary>
public static class BrymenCommand
{
    public const ushort GetFirmwareVersion = 0x0004;
    public const ushort SetClock = 0x0010;
    public const ushort GetModelSeriesId = 0x0116;
    public const ushort VerifyPassword = 0x0151;
    /// <summary>What a response carries instead of the command's number when the command failed.</summary>
    public const ushort Failed = 0x8001;
}

/// <summary>A response packet from the command characteristic.</summary>
/// <param name="Command">The command it answers (from the error arguments when it failed).</param>
/// <param name="Ok">False when the meter answered 0x8001 (failed).</param>
/// <param name="ErrorCode">Brymen's error code when it failed: 0 checksum, 3 or 4 wrong password, 5 bad arguments…</param>
/// <param name="Address">The meter's Bluetooth address as the packet carries it (bytes 5 to 10, last byte first).</param>
public sealed record BrymenResponse(ushort Command, bool Ok, int ErrorCode, byte[] Address)
{
    public bool WrongPassword => !Ok && ErrorCode is 3 or 4;

    /// <summary>"checksum error", "invalid password"…, for the log.</summary>
    public string ErrorText => ErrorCode switch
    {
        0 => "checksum error",
        1 => "invalid channel id",
        2 => "out of setting range",
        3 or 4 => "invalid password",
        5 => "invalid arguments",
        6 => "insufficient permissions",
        _ => $"error {ErrorCode}",
    };
}

/// <summary>Builds and reads the 32-byte command and response packets.</summary>
public static class BrymenCommands
{
    public const int PacketLength = 32;
    private const int ArgumentCount = 14;

    /// <summary>
    /// A command packet. The meter's Bluetooth address goes in bytes 5 to 10, last byte first
    /// (as <see cref="AddressFromId"/> gives it); zeros when the platform doesn't tell the address.
    /// </summary>
    public static byte[] Build(ushort command, ReadOnlySpan<byte> arguments = default, ReadOnlySpan<byte> address = default)
    {
        if (arguments.Length > ArgumentCount)
            throw new ArgumentException($"A command takes at most {ArgumentCount} argument bytes.", nameof(arguments));

        var packet = new byte[PacketLength];
        packet[0] = 0xFF;
        packet[1] = 0x01;
        packet[2] = PacketLength;
        packet[3] = (byte)BrymenPacketType.Command;
        packet[4] = 0x01; // protocol version
        if (address.Length == 6)
            address.CopyTo(packet.AsSpan(5));
        packet[11] = (byte)command;        // Command0
        packet[12] = (byte)(command >> 8); // Command1
        packet[13] = 0x01;                 // password identification
        arguments.CopyTo(packet.AsSpan(14));
        packet[30] = 0xFF;
        packet[31] = 0x03;
        BrymenCrc.Write(packet);
        return packet;
    }

    /// <summary>Command 0x0151, which the meter needs before it sends readings.</summary>
    public static byte[] VerifyPassword(string password, ReadOnlySpan<byte> address = default) =>
        Build(BrymenCommand.VerifyPassword, PasswordBytes(password), address);

    /// <summary>
    /// The four password bytes: one per digit, by value ("1234" is 01 02 03 04, not ASCII), as
    /// brymenble sends them to a real meter.
    /// </summary>
    public static byte[] PasswordBytes(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length != 4 || !password.All(char.IsAsciiDigit))
            throw new ArgumentException("A Brymen connection password is four digits.", nameof(password));
        return [.. password.Select(c => (byte)(c - '0'))];
    }

    /// <summary>A response packet, or null when <paramref name="bytes"/> isn't one (a read can return anything).</summary>
    public static BrymenResponse? TryParseResponse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < PacketLength)
            return null;
        var packet = BrymenPacket.TryParse(bytes[..PacketLength]);
        if (packet is null || packet.Type != BrymenPacketType.Response)
            return null;

        var command = (ushort)(packet[11] | packet[12] << 8);
        var address = packet.Bytes[5..11].ToArray();
        if (command != BrymenCommand.Failed)
            return new BrymenResponse(command, Ok: true, ErrorCode: 0, address);

        // Failed: Arg[1:0] is the command, Arg[3:2] the error code.
        var failed = (ushort)(packet[14] | packet[15] << 8);
        var error = packet[16] | packet[17] << 8;
        return new BrymenResponse(failed, Ok: false, error, address);
    }

    /// <summary>
    /// A platform's device id as the address bytes of a command packet, last byte first (the
    /// meter sends its address that way too, in the info packet): "AA:BB:CC:DD:EE:FF" (Linux), or
    /// a GUID that ends in it (Android and Windows through Plugin.BLE), gives FF EE DD CC BB AA.
    /// Null when the id has no address in it, as on iOS and the Mac.
    /// </summary>
    public static byte[]? AddressFromId(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        string hex;
        if (id.Length == 17 && id.Split(':') is { Length: 6 } parts)
            hex = string.Concat(parts);
        else if (Guid.TryParse(id, out var guid) && guid.ToString("N")[..20].All(c => c == '0'))
            hex = guid.ToString("N")[20..];
        else
            return null;
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit))
            return null;
        var address = Convert.FromHexString(hex);
        Array.Reverse(address);
        return address;
    }
}
