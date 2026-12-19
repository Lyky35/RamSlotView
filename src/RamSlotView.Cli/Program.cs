// RamSlotView CLI - console RAM slot report, same SMBIOS Type 17 detection as the
// Windows GUI. On Linux it reads /sys/firmware/dmi/tables/DMI (needs root, like
// dmidecode); on Windows it uses GetSystemFirmwareTable (no admin needed).
// With sudo it also scans the I2C buses for each stick's SPD EEPROM and prints
// chip-level detail (generation, module type, ranks, chip organization, ...).
// You can also pass a raw SMBIOS structure dump file to analyze instead of live data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using RamSlotView.Core;

namespace RamSlotView.Cli
{
    static class Program
    {
        static bool useColor;
        const int StateCol = 2; // column index of STATE in the table

        static string Ver => typeof(Program).Assembly.GetName().Version?.ToString(2) ?? "1.1";

        static int Main(string[] args)
        {
            bool noColor = false, verbose = false, noSpd = false;
            string file = null, spdFile = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--no-color") noColor = true;
                else if (a == "--verbose" || a == "-v") verbose = true;
                else if (a == "--no-spd") noSpd = true;
                else if (a == "--help" || a == "-h") { Usage(); return 0; }
                else if (a == "--spd-file" && i + 1 < args.Length) spdFile = args[++i];
                else if (!a.StartsWith("-") && file == null) file = a;
                else { Console.Error.WriteLine("Unknown option: " + a); Usage(); return 2; }
            }
            useColor = !noColor && !Console.IsOutputRedirected;

            try
            {
                List<Dimm> dimms = file != null ? Smbios.Parse(File.ReadAllBytes(file)) : Smbios.Read();
                Print(dimms, verbose);
                if (!noSpd) PrintSpd(dimms, spdFile, verbose);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("RamSlotView: " + ex.Message);
                return 1;
            }
        }

        static void Usage()
        {
            Console.WriteLine(
                "RamSlotView " + Ver + " - RAM slot report from SMBIOS (Type 17 Memory Device)\n" +
                "\n" +
                "Usage: RamSlotView [options] [smbios-dump-file]\n" +
                "\n" +
                "Reads live SMBIOS data and prints every memory slot's state:\n" +
                "  Linux:   /sys/firmware/dmi/tables/DMI  (run with sudo)\n" +
                "  Windows: firmware table API           (no admin rights needed)\n" +
                "\n" +
                "With sudo it also scans the I2C buses for each stick's SPD EEPROM and\n" +
                "prints chip-level detail (DDR generation, module type, ranks, chip\n" +
                "organization, manufacturer, manufacture date). Sticks are matched to\n" +
                "slots by part number. DDR5 SPD5 hubs are not decoded (same as\n" +
                "decode-dimms). Use --no-spd to skip this.\n" +
                "\n" +
                "Options:\n" +
                "  -v, --verbose     serial number, SPD part numbers, banks/rows/columns\n" +
                "      --no-spd      skip the SPD EEPROM scan\n" +
                "      --spd-file F  decode a raw SPD dump file instead of live buses\n" +
                "      --no-color    disable ANSI colors\n" +
                "  -h, --help        show this help\n" +
                "\n" +
                "If a file is given, it is parsed as a raw SMBIOS structure dump instead of\n" +
                "live hardware (e.g. a copy of /sys/firmware/dmi/tables/DMI).");
        }

        static void Print(List<Dimm> dimms, bool verbose)
        {
            Console.WriteLine("RamSlotView " + Ver + " - RAM slot report");
            string board = (Smbios.BoardMaker + " " + Smbios.BoardProduct).Trim();
            Console.WriteLine("Board: " + (board == "" ? "(unknown)" : board));
            Console.WriteLine();

            if (dimms.Count == 0)
            {
                Console.WriteLine("No SMBIOS Type 17 (Memory Device) structures found.");
                Console.WriteLine("The firmware did not report any memory slots.");
                return;
            }

            // Same ordering as the GUI fallback layout: by normalized key (A1, A2, B1...),
            // slots without a key last, in table order.
            var ordered = dimms.Select((d, i) => Tuple.Create(d, i))
                .OrderBy(t => t.Item1.Key == "" ? 1 : 0)
                .ThenBy(t => t.Item1.Key, StringComparer.Ordinal)
                .ThenBy(t => t.Item2)
                .Select(t => t.Item1)
                .ToList();

            var headers = new List<string> { "SLOT", "DEVICE LOCATOR", "STATE", "SIZE", "SPEED", "BANK LOCATOR" };
            headers.AddRange(new[] { "MANUFACTURER", "PART NUMBER" });
            if (verbose) headers.Add("SERIAL");

            var rows = ordered.Select(d =>
            {
                int spd = d.ConfSpeed > 0 ? d.ConfSpeed : d.Speed;
                var r = new List<string>
                {
                    d.Key == "" ? "-" : d.Key,
                    d.Locator == "" ? "-" : d.Locator,
                    StateText(d),
                    d.SizeMB < 0 ? "?" : d.SizeMB + " MB",
                    spd > 0 ? spd + " MT/s" : "-",
                    d.Bank == "" ? "-" : d.Bank,
                };
                r.Add(d.Manufacturer == "" ? "-" : d.Manufacturer);
                r.Add(d.Part == "" ? "-" : d.Part);
                if (verbose) r.Add(d.Serial == "" ? "-" : d.Serial);
                return r.ToArray();
            }).ToList();

            var widths = new int[headers.Count];
            for (int c = 0; c < headers.Count; c++)
            {
                widths[c] = headers[c].Length;
                foreach (var r in rows) widths[c] = Math.Max(widths[c], r[c].Length);
            }

            Console.WriteLine(FormatRow(headers.ToArray(), widths));
            Console.WriteLine(new string('-', widths.Sum() + 2 * (widths.Length - 1)));
            foreach (var r in rows)
            {
                var cells = (string[])r.Clone();
                if (useColor) cells[StateCol] = Colorize(r[StateCol], Pad(r[StateCol], widths[StateCol]));
                Console.WriteLine(FormatRow(cells, widths));
            }

            Console.WriteLine();
            int nW = dimms.Count(d => Dimm.StateOf(d) == SlotState.Working);
            int nF = dimms.Count(d => Dimm.StateOf(d) == SlotState.Faulty);
            long work = dimms.Where(d => Dimm.StateOf(d) == SlotState.Working).Sum(d => d.SizeMB);
            Console.WriteLine(string.Format("Working: {0}   Faulty: {1}   Empty/not reported: {2}   Usable RAM: {3} GB",
                nW, nF, dimms.Count - nW - nF, work / 1024.0));
            if (nF > 0)
                Console.WriteLine("FAULTY = stick detected by SMBIOS but its memory is not allocated (or size unknown) - check seating/BIOS.");
        }
        static string StateText(Dimm d)
        {
            var st = Dimm.StateOf(d);
            return st == SlotState.Working ? "working" : st == SlotState.Faulty ? "FAULTY" : "empty";
        }

        static void PrintSpd(List<Dimm> dimms, string spdFile, bool verbose)
        {
            List<SpdDevice> devs;
            if (spdFile != null)
            {
                try { devs = ReadSpdDump(spdFile); }
                catch (Exception ex) { Console.Error.WriteLine("RamSlotView: cannot read " + spdFile + ": " + ex.Message); return; }
            }
            else
            {
                try { devs = SpdBus.Scan(); }
                catch (Exception ex) { Console.Error.WriteLine("RamSlotView: SPD scan failed: " + ex.Message); return; }
            }

            Console.WriteLine();
            Console.WriteLine(spdFile != null
                ? "SPD chip-level data (from " + spdFile + "):"
                : "SPD chip-level data (I2C EEPROM scan):");

            if (devs.Count == 0)
            {
                if (OperatingSystem.IsWindows())
                    Console.WriteLine("  SPD scanning is Linux-only (on Windows, chip-level data needs a kernel driver - see CPU-Z).");
                else if (GetEuid() != 0)
                    Console.WriteLine("  No DIMM EEPROMs found - re-run with sudo to scan the I2C buses.");
                else
                    Console.WriteLine("  No DIMM EEPROMs found on the I2C buses (no SPD driver bound, or a VM without SPD passthrough).");
                return;
            }

            MatchSlots(dimms, devs);

            var headers = new List<string> { "SLOT", "I2C", "GENERATION", "MODULE", "SIZE", "RANKS", "CHIPS/RANK", "MANUFACTURER", "MFG DATE" };
            if (verbose) headers.AddRange(new[] { "PART NUMBER", "BANKS x ROWS x COLS", "DEVICE WIDTH", "REV", "READ VIA" });

            var rows = devs.Select(d =>
            {
                var i = d.Info;
                int guess = SpdBus.GuessedBank(d.Address);
                var r = new List<string>
                {
                    d.SlotKey != "" ? d.SlotKey : d.Via != "dump" && guess > 0 ? "bank " + guess + "?" : "-",
                    d.Adapter + "@0x" + d.Address.ToString("X2"),
                    i == null ? "?" : i.Generation,
                    i == null ? "(undecoded)" : i.ModuleType,
                    i == null || i.CapacityMB < 0 ? "?" : i.CapacityMB + " MB",
                    i == null || i.Ranks == 0 ? "?" : i.Ranks + "",
                    i == null || i.ChipsPerRank == 0 ? "-" : i.ChipsPerRank + "x " + i.DeviceWidth,
                    i == null || i.Manufacturer == "" ? "-" : i.Manufacturer,
                    i == null || i.MfgDate == "" ? "-" : i.MfgDate,
                };
                if (verbose)
                {
                    r.Add(i == null || i.PartNumber == "" ? "-" : i.PartNumber);
                    r.Add(i == null || i.Banks == 0 ? "-" : i.Banks + " x " + i.Rows + " x " + i.Columns);
                    r.Add(i == null || i.DeviceWidth == "" ? "-" : i.DeviceWidth);
                    r.Add(i == null || i.Revision == "" ? "-" : i.Revision);
                    r.Add(d.Via + (d.CrcBad ? " (CRC bad)" : ""));
                }
                return r.ToArray();
            }).ToList();

            var widths = new int[headers.Count];
            for (int c = 0; c < headers.Count; c++)
            {
                widths[c] = headers[c].Length;
                foreach (var r in rows) widths[c] = Math.Max(widths[c], r[c].Length);
            }

            Console.WriteLine(FormatRow(headers.ToArray(), widths));
            Console.WriteLine(new string('-', widths.Sum() + 2 * (widths.Length - 1)));
            foreach (var r in rows) Console.WriteLine(FormatRow(r, widths));

            if (devs.Any(d => d.CrcBad))
                Console.WriteLine("Note: some devices failed the SPD CRC check - treat their data as unreliable.");
        }

        // Match SPD part numbers to SMBIOS Type 17 entries so each EEPROM scan
        // result can be shown under its real slot name.
        static void MatchSlots(List<Dimm> dimms, List<SpdDevice> devs)
        {
            var consumed = new HashSet<Dimm>();
            foreach (var d in devs)
            {
                string np = d.Info == null ? "" : Norm(d.Info.PartNumber);
                if (np == "") continue;
                var m = dimms.FirstOrDefault(x => !consumed.Contains(x) && x.Part != "" && Norm(x.Part) == np)
                     ?? dimms.FirstOrDefault(x => x.Part != "" && Norm(x.Part) == np);
                if (m != null) { consumed.Add(m); d.SlotKey = m.Key != "" ? m.Key : m.Locator; }
            }
        }

        static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
            return sb.ToString();
        }

        // Raw SPD dump file: chunked like decode-dimms -X dumps (512 = DDR4,
        // 256 = DDR3, 128 = geometry only). Chunks that neither decode nor have
        // a valid CRC are skipped (padding between DIMMs).
        static List<SpdDevice> ReadSpdDump(string path)
        {
            byte[] all = File.ReadAllBytes(path);
            int chunk = all.Length >= 384 ? 512 : all.Length >= 150 ? 256 : 128;
            var devs = new List<SpdDevice>();
            for (int off = 0; off < all.Length; off += chunk)
            {
                int len = Math.Min(chunk, all.Length - off);
                var buf = new byte[len];
                Array.Copy(all, off, buf, 0, len);
                var dev = new SpdDevice { Adapter = "(file)", Address = 0x50 + devs.Count, Via = "dump", Raw = buf, Info = Spd.Decode(buf), CrcBad = !Spd.CrcOk(buf) };
                if (dev.Info != null || !dev.CrcBad) devs.Add(dev);
            }
            return devs;
        }

        [DllImport("libc.so.6")]
        static extern uint geteuid();

        static uint GetEuid()
        {
            if (!OperatingSystem.IsLinux()) return 0;
            try { return geteuid(); } catch { return 0; }
        }

        static string Colorize(string state, string padded)
        {
            string code = state == "working" ? "32" : state == "FAULTY" ? "31" : "90";
            return "\x1b[" + code + "m" + padded + "\x1b[0m";
        }

        static string FormatRow(string[] cells, int[] widths)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0) sb.Append("  ");
                sb.Append(Pad(cells[i], widths[i]));
            }
            return sb.ToString().TrimEnd();
        }

        static string Pad(string s, int width) => s.Length >= width ? s : s + new string(' ', width - s.Length);
    }
}
