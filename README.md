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
chmod +x RamSlotView-v1.0-linux-x64   # release assets don't keep the exec bit
sudo ./RamSlotView-v1.0-linux-x64
```

It reads `/sys/firmware/dmi/tables/DMI`, which is root-only (same as `dmidecode`).
Options: `-v/--verbose` (bank locator + serial), `--no-color`, and you can pass a
raw SMBIOS dump file to analyze instead of live hardware:

```
sudo cp /sys/firmware/dmi/tables/DMI dmi.bin
./RamSlotView-v1.0-linux-x64 dmi.bin
```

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

## License

GPL-3.0 — see [LICENSE](LICENSE).