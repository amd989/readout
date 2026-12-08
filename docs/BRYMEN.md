# Brymen meters

## BM78xBT (BM787BT and relatives): done, untested on a meter

The BM78xBT meters have Bluetooth LE built in (an Infineon/Cypress CYBLE-212006 module), so
Readout connects to them directly, with no bridge. The driver (`Readout.Core/Brymen`) follows
Brymen's "BM78xBT Wireless Data Communication Protocol" r2, which Brymen hands out, and settles
what the document leaves open from [brymenble](https://github.com/milksplash/brymenble) (MIT),
a Python SDK whose author runs it against a real meter. Readout itself hasn't been tried on one
yet: the tests use packets built from the document.

### Finding the meter

The advertised name is "BM78xBT" by default, but Brymen's app can change it, so the reliable
sign is the manufacturer data: company id `0x0131` (Cypress), then `42 4D 0B 00` ("BM", series id
`0x0B` for the BM78x, status). `BrymenBluetooth.IsBm78xManufacturerData` checks it; a name starting
with "BM78" is the fallback for a platform that doesn't pass the data on.

### GATT

| | UUID | |
|---|---|---|
| Service | `0003CDD0-0000-1000-8000-00805F9B0131` | |
| Data | `0003CDD5-…` | notify; the readings |
| Command | `0003CDD4-…` | read and write; 32-byte command and response packets |

Brymen asks for an ATT MTU of 185, so a whole update (152 bytes) fits in one notification.
Android gets the request; iOS, Windows and BlueZ negotiate their own, at least that large.
`BrymenFramer` puts split packets back together anyway.

### Connecting

1. Connect, request the MTU.
2. Write command `0x0151` (verify password) to the command characteristic, with the connection
   password, `0000` unless someone changed it. Without this the meter sends nothing.
3. Subscribe to the data characteristic. The meter then sends one update per display refresh.

`BrymenHandshake` does step 2 for both connections (`BleMeterConnection`, `BlueZMeterConnection`).
A refused password fails the connect with how to reset it on the meter: hold **Hz** while turning
the dial from OFF to capacitance, until it shows "Org" (password back to `0000`, name back to the
default).

### Packets

Every packet is `FF 01` or `FF 02`, its length, its type, the payload, a checksum over bytes 2 to
length−5, then `FF 03`. The checksum is CRC-16 with the reversed 0x8005 polynomial starting at
0xFFFF, which is CRC-16/MODBUS.

- **Command and response** (32 bytes, `FF 01`, type `01` or `02`): protocol version, the meter's
  Bluetooth address last byte first (bytes 5–10; `6C:5C:B1:CE:9F:AA` is `AA 9F CE B1 5C 6C`, the
  same way the info packet carries it), the command (bytes 11–12, low byte first), `01`, 14 argument bytes. A
  failed command comes back as `0x8001` with the command and an error code in its arguments (3
  or 4: wrong password).
- **Update** (152 bytes): a Device Information packet (24 bytes, `FF 01`, type `04`: battery,
  `02` is low) then four Device Reading packets (32 bytes each, `FF 02`, type `05`), of which only
  the first has data and the other three are zeros.
- **Device Reading**: the meter's clock (bytes 8–13), status flags (14–16: CREST, REL, HOLD,
  AUTO, auto-hold, text reading; sign, OL, RECORD, MAX, MIN, AVG), function and sub-function
  (18, 20), the reading as a 24-bit signed number, low byte first (21–23), the decimal point
  (24), the SI prefix as a signed power of ten (25), the unit (26) and the digit count (27).
  With the text flag the number says what the LCD shows instead ("Auto", "InEr", dashes,
  "EF-H", "EF-L").

`BrymenDecoder` maps the functions to Readout's modes, which follow the 121GW's: AC+DC goes with
the AC mode and the AC+DC symbol, and functions without a 121GW mode (conductance, the 4–20 mA
loop, EF, "Auto" voltage) get `MeterMode.Unknown` with their own name.

The packets carry no bar graph, but the bar on Brymen's glass follows the count: a scale of 0 to
6 across the whole range (60000 counts on five digits), one segment lit at zero and one more for
each tenth. `BrymenDecoder.Bar` works it out from the reading (61 segments, filled on overload,
off for text readings), and the Brymen glass draws it under the digits. On the meter the bar
updates faster than the digits; here it moves with each reading. Whether the meter shows it in
every function (temperature, say) is a guess until someone checks.

### What brymenble settled

Brymen's document leaves some things open. brymenble's code, run against a real meter, answers
them, and Readout does the same:

- **Checksum byte order**: low byte first. Readout also accepts the other order on receive.
- **Password bytes**: one per digit, by value: `0000` is `00 00 00 00`, not ASCII. A password is
  four digits.
- **The address in a command**: the meter's Bluetooth address, last byte first, from the
  platform's device id (the address on Linux, and the end of Plugin.BLE's id on Android and
  Windows).
- **Where responses arrive**: written with response, then read back from the command
  characteristic. A failure is `0x8001`, so a wrong password fails the connect.

And a few things about how the meter behaves:

- It takes one connection at a time and only advertises while nothing is connected to it, so a
  meter connected to Brymen's app doesn't show up in the scan.
- While the dial turns it stops sending for a moment with the link still up. Readout keeps the
  last reading and waits; nothing treats that silence as a lost meter.
- It has no clock battery, so its clock (command `0x0010`) resets with every power-off. brymenble
  sets it on connect, and the meter refuses some dates. Readout timestamps readings itself and
  doesn't set it.

### Still open

- **iOS and the Mac** don't give an app the meter's address. The handshake reads the command
  characteristic first in case it still holds a response with it, else sends zeros. Whether the
  meter checks the address isn't known; brymenble doesn't run on the Mac for the same reason.
- If the response can't be read back, the handshake logs it and subscribes anyway; the readings
  then show whether the password went through.

Look for `brymen:` lines in the log.

## BM2257: not started

The BM2257 (EEVblog's shop meter after the BM235) has no Bluetooth, only the BM25x series' IR
port. sigrok reads the BM257s through it (hold HOLD while turning the meter on to start the
output), and Brymen publishes that protocol as
`BM250-BM250s-6000-count-digital-multimeters-r1.pdf`. It would go through the ESP32 bridge with
a phototransistor on the IR port, like the plan for the ES51922 meters in
[SERIAL-METERS.md](SERIAL-METERS.md). It needs Brymen's document and a capture from a BM2257:
nobody has confirmed it sends exactly the BM257s format.
