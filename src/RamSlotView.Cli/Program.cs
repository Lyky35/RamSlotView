// RamSlotView CLI - console RAM slot report, same SMBIOS Type 17 detection as the
// Windows GUI. On Linux it reads /sys/firmware/dmi/tables/DMI (needs root, like
// dmidecode); on Windows it uses GetSystemFirmwareTable (no admin needed).
// You can also pass a raw SMBIOS structure dump file to analyze instead of live data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RamSlotView.Core;

namespace RamSlotView.Cli
{
    static class Program
    {
        static bool useColor;
        const int StateCol = 2; // column index of STATE in the table

        static int Main(string[] args)
        {
            bool noColor = false, verbose = false;
            string file = null;
            foreach (var a in args)
            {
                if (a == "--no-color") noColor = true;
                else if (a == "--verbose" || a == "-v") verbose = true;
                else if (a == "--help" || a == "-h") { Usage(); return 0; }
                else if (!a.StartsWith("-") && file == null) file = a;
                else { Console.Error.WriteLine("Unknown option: " + a); Usage(); return 2; }
            }
            useColor = !noColor && !Console.IsOutputRedirected;

            try
            {
                List<Dimm> dimms = file != null ? Smbios.Parse(File.ReadAllBytes(file)) : Smbios.Read();
                Print(dimms, verbose);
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
                "RamSlotView 1.0 - RAM slot report from SMBIOS (Type 17 Memory Device)\n" +
                "\n" +
                "Usage: RamSlotView [options] [smbios-dump-file]\n" +
                "\n" +
                "Reads live SMBIOS data and prints every memory slot's state:\n" +
                "  Linux:   /sys/firmware/dmi/tables/DMI  (run with sudo)\n" +
                "  Windows: firmware table API           (no admin rights needed)\n" +
                "\n" +
                "Options:\n" +
                "  -v, --verbose   also show bank locator and serial number\n" +
                "      --no-color  disable ANSI colors\n" +
                "  -h, --help      show this help\n" +
                "\n" +
                "If a file is given, it is parsed as a raw SMBIOS structure dump instead of\n" +
                "live hardware (e.g. a copy of /sys/firmware/dmi/tables/DMI).");
        }

        static void Print(List<Dimm> dimms, bool verbose)
        {
            Console.WriteLine("RamSlotView 1.0 - RAM slot report");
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

            var headers = new List<string> { "SLOT", "DEVICE LOCATOR", "STATE", "SIZE", "SPEED" };
            if (verbose) headers.Add("BANK LOCATOR");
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
                };
                if (verbose) r.Add(d.Bank == "" ? "-" : d.Bank);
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