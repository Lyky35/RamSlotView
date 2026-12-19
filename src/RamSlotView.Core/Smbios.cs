// SMBIOS Type 17 (Memory Device) parsing, shared by the Windows GUI and the CLI.
// Platform-neutral: something else hands us the raw packed structure table
// (see FirmwareTable), we turn it into Dimm records.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RamSlotView.Core
{
    public enum SlotState { Working, Faulty, Empty }

    public class Dimm
    {
        public string Locator = "", Bank = "", Manufacturer = "", Serial = "", Part = "";
        public long SizeMB;          // 0 = not installed / not allocated, -1 = unknown
        public int Speed, ConfSpeed;
        public string Key = "";      // normalized slot name, e.g. "A1"
        public bool HasIdentity;     // manufacturer/part/serial look real

        // Shared state heuristic: a stick the BIOS sees but does not allocate
        // (or reports an unknown size for) is faulty/hidden, not empty.
        public static SlotState StateOf(Dimm d)
        {
            if (d == null) return SlotState.Empty;
            if (d.SizeMB > 0) return SlotState.Working;
            if (d.HasIdentity || d.SizeMB < 0) return SlotState.Faulty;
            return SlotState.Empty;
        }
    }

    public static class Smbios
    {
        public static string BoardMaker = "", BoardProduct = "";

        // Test hook: when set, Parse this buffer instead of reading live firmware.
        public static byte[] Fake;

        public static List<Dimm> Read()
        {
            if (Fake != null) return Parse(Fake);
            return Parse(FirmwareTable.ReadSmbiosTables());
        }

        // buf = packed SMBIOS structures, i.e. the DMI sysfs file on Linux or the
        // SMBIOSTableData part of RawSMBIOSData on Windows (no headers).
        public static List<Dimm> Parse(byte[] buf)
        {
            var list = new List<Dimm>();
            int p = 0, end = buf.Length;

            while (p + 4 <= end)
            {
                byte type = buf[p], flen = buf[p + 1];
                if (flen < 4) break;
                if (type == 127) break; // End-of-Table
                // collect strings
                var strings = new List<string>();
                int s = p + flen;
                while (s < end)
                {
                    int z = s; while (z < end && buf[z] != 0) z++;
                    if (z == s) { s++; break; }
                    strings.Add(System.Text.Encoding.ASCII.GetString(buf, s, z - s).Trim());
                    s = z + 1;
                    if (s < end && buf[s] == 0) { s++; break; }
                }
                if (strings.Count == 0 && s < end && buf[s] == 0) s++;
                Func<int, string> str = off =>
                {
                    if (off >= flen) return "";
                    int i = buf[p + off];
                    return (i >= 1 && i <= strings.Count) ? strings[i - 1] : "";
                };
                Func<int, int> w = off => off + 1 < flen ? BitConverter.ToUInt16(buf, p + off) : 0;

                if (type == 2)
                {
                    BoardMaker = str(0x04); BoardProduct = str(0x05);
                }
                else if (type == 17 && flen >= 0x15)
                {
                    var d = new Dimm();
                    d.Locator = str(0x10); d.Bank = str(0x11);
                    int sz = w(0x0C);
                    if (sz == 0) d.SizeMB = 0;
                    else if (sz == 0xFFFF) d.SizeMB = -1;
                    else if (sz == 0x7FFF && flen >= 0x20) d.SizeMB = BitConverter.ToUInt32(buf, p + 0x1C) & 0x7FFFFFFF;
                    else d.SizeMB = (sz & 0x8000) != 0 ? (sz & 0x7FFF) / 1024 : sz;
                    d.Speed = w(0x15);
                    d.Manufacturer = str(0x17); d.Serial = str(0x18); d.Part = str(0x1A);
                    if (flen >= 0x22) d.ConfSpeed = w(0x20);
                    d.HasIdentity = Real(d.Manufacturer) || Real(d.Part) || Real(d.Serial);
                    list.Add(d);
                }
                p = s;
            }
            AssignKeys(list);
            return list;
        }

        static readonly string[] Junk = {
            "", "NOT SPECIFIED", "UNKNOWN", "NO DIMM", "EMPTY", "NONE", "UNDEFINED", "N/A", "NA",
            "[EMPTY]", "NOT AVAILABLE", "MODULE MANUFACTURER", "SERNUM", "PARTNUM", "SERIAL NUM",
            "PART NUM", "MANUFACTURER", "TO BE FILLED BY O.E.M.", "DEFAULT STRING" };

        static bool Real(string v)
        {
            if (v == null) return false;
            string u = v.Trim().ToUpperInvariant();
            if (Junk.Contains(u)) return false;
            if (Regex.IsMatch(u, @"^(MANUFACTURER|SERNUM|PARTNUM|ASSETTAG)\s*\d*$")) return false;
            if (Regex.IsMatch(u, @"^[0F\s]+$")) return false;   // 0000 / FFFF
            return true;
        }

        static void AssignKeys(List<Dimm> list)
        {
            // Pattern 1: "...DIMM_A1", "DIMM A1", "DIMM-B2"
            // Pattern 2: bank "P0 CHANNEL A" + locator "DIMM 0", or "ChannelA-DIMM0" (zero-based)
            var p2 = new List<Tuple<Dimm, char, int>>();
            foreach (var d in list)
            {
                string loc = d.Locator.ToUpperInvariant(), bank = d.Bank.ToUpperInvariant();
                var m = Regex.Match(loc, @"DIMM[\s_\-]*([A-H])[\s_\-]*([0-9])");
                if (m.Success) { d.Key = m.Groups[1].Value + m.Groups[2].Value; continue; }
                var both = bank + " " + loc;
                var mc = Regex.Match(both, @"CHANNEL[\s_\-]*([A-H])\b");
                var md = Regex.Match(loc, @"DIMM[\s_\-]*([0-9])");
                if (mc.Success && md.Success) { p2.Add(Tuple.Create(d, mc.Groups[1].Value[0], int.Parse(md.Groups[1].Value))); continue; }
                m = Regex.Match(loc, @"([A-H])([0-9])\s*$");
                if (m.Success) { d.Key = m.Groups[1].Value + m.Groups[2].Value; continue; }
                d.Key = loc.Trim();
            }
            bool zeroBased = p2.Any(t => t.Item3 == 0);
            foreach (var t in p2) t.Item1.Key = t.Item2.ToString() + (zeroBased ? t.Item3 + 1 : t.Item3);
        }
    }
}