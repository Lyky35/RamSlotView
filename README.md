# RamSlotView

Shows motherboard RAM slots in physical order, colored by state.

1.0 Version has been written by ssateneth on Discord with help of Claude.

It reads the raw SMBIOS table (Type 17, Memory Device) directly from firmware —
no admin rights or drivers needed on Windows.

## Downloads

Grab the latest release binaries:

| File | Platform | Notes |
|---|---|---|
| `RamSlotView-vX.X-win-x64.exe` | Windows 10/11 x64 | GUI, self-contained, no .NET install needed |
| `RamSlotView-vX.X-linux-x64` | Linux x64 | console version, run with `sudo` |

## What it shows

- Slots drawn left-to-right as they sit on the board, CPU socket in the middle
- 🟩 **working** — memory in use by the OS
- 🟥 **faulty** — stick detected by the BIOS but its memory is *not* allocated
  (bad seat, dead stick, or disabled in BIOS), or BIOS reports an unknown size
- ⬜ **empty** — no module reported
- **Bank locator** (e.g. `P0 CHANNEL A`) under each slot, in the details table
  and in the copied report — it maps the slot to the board's channel/bank naming
- Details table: size, configured speed, manufacturer, part number, serial
- **Click a slot to mark that a stick is installed there** — catches sticks the
  BIOS hides completely (marked slots show as faulty until the BIOS uses them)
- **Edit slot layout** if the automatic physical ordering is wrong for your board
- **Copy report** — plain-text summary for forums/Discord support requests

Settings (layout + marked slots) are stored per user in
`%LOCALAPPDATA%\RamSlotView\RamSlotView.ini`. An old `RamSlotView.ini` next to
the exe is picked up once and migrated.

## Linux (console version)

Same SMBIOS detection, text output with ANSI colors:

```
chmod +x RamSlotView-v1.1-linux-x64   # release assets don't keep the exec bit
sudo ./RamSlotView-v1.1-linux-x64
```

It reads `/sys/firmware/dmi/tables/DMI`, which is root-only (same as `dmidecode`).

**With `sudo` it also scans the I2C buses for each stick's SPD EEPROM** and prints
chip-level detail the BIOS doesn't always report: DDR generation, module type
(UDIMM/RDIMM/SO-DIMM…), computed size, **ranks**, **chip organization** (e.g.
8× x8), JEDEC manufacturer, and manufacture date. Sticks are matched to slots
by part number; unmatched ones get a best-effort `bank N?` guess. Decoding
follows `decode-dimms` (i2c-tools) byte-for-byte. Options:

```
-v, --verbose     serial number + SPD part numbers, banks/rows/columns, revision
    --no-spd      skip the SPD EEPROM scan
    --spd-file F  decode a raw SPD dump file instead of scanning live buses
    --no-color    disable ANSI colors
```

You can also pass a raw SMBIOS dump file to analyze instead of live hardware:

```
sudo cp /sys/firmware/dmi/tables/DMI dmi.bin
./RamSlotView-v1.1-linux-x64 dmi.bin
```

Notes on the SPD scan: it needs root (or access to `/dev/i2c-*` / the SPD
sysfs files) and the `eeprom`/`at24`/`ee1004` kernel modules (auto-loaded on
most distros); DDR5 SPD5 hubs are **not** decoded (neither is `decode-dimms`);
VMs usually have no accessible SPD chips.

The Windows GUI itself does not run on Linux (WinForms + Win32 firmware API);
the CLI shares the exact same SMBIOS parser via `RamSlotView.Core`.

## Building

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
dotnet build RamSlotView.sln          # everything (Windows project compiles anywhere)
dotnet run --project src/RamSlotView.Cli   # run the CLI from source
```

Publish single-file binaries like CI does:

```
# Windows GUI
dotnet publish src/RamSlotView.Windows -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
# Linux CLI
dotnet publish src/RamSlotView.Cli -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Pushing a `v*` tag builds both and publishes a GitHub release automatically.

## Project layout

```
src/RamSlotView.Core      SMBIOS Type 17 parser + platform table readers (shared)
src/RamSlotView.Windows   WinForms GUI (Windows only)
src/RamSlotView.Cli       console report (Linux & Windows)
```

## Limitations

- SMBIOS is filled in by the BIOS and can be incomplete or wrong; the "faulty"
  detection is a heuristic (identity strings present but size not allocated).
- Physical slot ordering is guessed from DeviceLocator/BankLocator names —
  use *Edit slot layout* on boards with unusual naming.
- Virtual machines usually expose no (or fake) memory-device data.
- The Linux SPD scan covers DDR3/DDR4/DDR4E; DDR5 SPD5 hubs are not decoded
  (upstream `decode-dimms` doesn't decode them either). Slot matching from SPD
  to SMBIOS is by part number, so a stick with no SMBIOS entry only gets the
  generic `bank N?` guess.

## License

GPL-3.0 — see [LICENSE](LICENSE).