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

## BM2257 (BM25x series): done through the bridge, untested on a meter

The BM2257 (EEVblog's shop meter after the BM235) has no Bluetooth, only the BM25x series' IR
port ("PC-Comm" on its face), which only sends. It goes through the Readout bridge: an ESP32
with a phototransistor facing the port, flashed with a `bm25x-*` build
(`firmware/readout-bridge/README.md`). The bridge advertises as "Readout BM25X XXXX" and the
app picks `Bm25xDriver` from the name.

From Brymen's "6000-count Digital Multimeter Communication Protocol"
(`BM250-BM250s-6000-count-digital-multimeters-r1.pdf`, one page):

- 9600 baud, 8N1. The output starts when HOLD is held while the dial turns the meter on.
- Each frame is 15 bytes: `02`, then 14 bytes numbered 1 to 14 in the high nibble, each with
  four LCD segments in the low nibble (bit 3 to bit 0):

| Byte | bit 3 | bit 2 | bit 1 | bit 0 |
|---|---|---|---|---|
| 1 | AUTO | DC | AC | Δ |
| 2 | beep | battery | LoZ | the bar's minus sign |
| 3 | 1a | 1f | 1e | minus |
| 4 | 1b | 1g | 1c | 1d |
| 5, 7, 9 | a, f, e of digits 2–4 | | | the point before that digit |
| 6, 8, 10 | b, g, c, d of digits 2–4 | | | |
| 11 | H (hold) | dBm | M | k |
| 12 | C (crest) | Ω | Hz | n |
| 13 | MAX | F | µ | m |
| 14 | MIN | V | A | the bar's scale |

- Brymen's example: `02 1A 20 3C 47 50 6A 78 8F 9F A7 B0 C0 D0 E5` is "AC 513.6V" (a test
  decodes it).

`Bm25xDecoder` reads the digits back from their segments and the mode from the symbols: V with
neither AC nor DC is the diode test, Ω with the beeper continuity, LoZ and dBm get their own
names. A temperature shows its unit as a C or F in the last digit. The frame has the bar's
minus sign and scale but not its segments, so the bar is worked out from the count as on the
BM78xBT (6000 counts across 0 to 6, one segment per 100), drawn while the scale is lit. TME
lists the BM2257's bar as 60 segments; Readout draws the BM787BT's 61 (one at zero).

sigrok reads the BM257s with the same format (its `brymen-bm25x` parser, through Brymen's
BU-86X cable), which agrees with the document.

Still open, until someone tries a BM2257:

- Whether the BM2257 sends exactly the BM257s format (EEVblog's variant adds no symbols that
  would need new bits, as far as its glass shows).
- Which way up the IR signal arrives at the phototransistor: the bridge has a build for each.
- How often it sends frames.
