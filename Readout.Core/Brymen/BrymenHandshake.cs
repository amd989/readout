namespace Readout.Core.Brymen;

/// <summary>The meter turned the connection password down.</summary>
public sealed class BrymenPasswordException(string message) : Exception(message);

/// <summary>
/// What a BM78xBT needs after connecting and before it sends readings: command 0x0151 with the
/// connection password on the command characteristic. The platform connections do the Bluetooth
/// part (<paramref name="write"/> and <paramref name="read"/> on
/// <see cref="BrymenBluetooth.CommandCharacteristicUuid"/>), then subscribe to the data.
/// </summary>
/// <remarks>
/// brymenble (github.com/milksplash/brymenble, tested on a meter) settles most of what Brymen's
/// document leaves open: the password goes as digit values, the address is the meter's Bluetooth
/// address last byte first, and the response is read back from the command characteristic after
/// the write. iOS and the Mac don't tell an app the address, so there the address comes from a
/// response still on the characteristic, else zeros; whether the meter checks it isn't known.
/// Everything is logged on <c>brymen:</c> lines.
/// </remarks>
public static class BrymenHandshake
{
    public static async Task VerifyPasswordAsync(
        Func<byte[], CancellationToken, Task> write,
        Func<CancellationToken, Task<byte[]?>> read,
        byte[]? platformAddress,
        string password,
        Action<string> log,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(log);

        var address = platformAddress;
        if (address is not null)
            log($"brymen: address {Convert.ToHexString(address)} from the device id");
        else
        {
            // No address from the platform: the characteristic may still hold an earlier response with it.
            var before = await TryReadAsync(read, log, ct).ConfigureAwait(false);
            address = before is not null ? BrymenCommands.TryParseResponse(before)?.Address : null;
            log(address is not null
                ? $"brymen: address {Convert.ToHexString(address)} from the command characteristic"
                : "brymen: no address known; sending zeros");
        }

        var command = BrymenCommands.VerifyPassword(password, address);
        log($"brymen: verify password: {Convert.ToHexString(command)}");
        await write(command, ct).ConfigureAwait(false);

        var bytes = await TryReadAsync(read, log, ct).ConfigureAwait(false);
        var response = bytes is null ? null : BrymenCommands.TryParseResponse(bytes);
        if (response is null)
        {
            log($"brymen: no response to read back ({(bytes is null ? "nothing" : Convert.ToHexString(bytes))}); going on");
            return;
        }
        if (response.Ok)
        {
            log("brymen: password accepted");
            return;
        }
        log($"brymen: password refused: {response.ErrorText} for command 0x{response.Command:X4}");
        if (response.WrongPassword)
            throw new BrymenPasswordException(
                $"The meter didn't accept the connection password {password}. If it was changed in Brymen's app, " +
                "reset it on the meter: hold Hz while turning the dial from OFF to capacitance, until it shows \"Org\".");
        throw new BrymenPasswordException($"The meter refused the connection ({response.ErrorText}).");
    }

    private static async Task<byte[]?> TryReadAsync(Func<CancellationToken, Task<byte[]?>> read, Action<string> log, CancellationToken ct)
    {
        try
        {
            return await read(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"brymen: command characteristic read failed: {ex.Message}");
            return null;
        }
    }
}
