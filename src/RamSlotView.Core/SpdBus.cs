// Linux: find DIMM SPD EEPROMs on the I2C buses and hand back raw bytes for
// Spd.Decode. Enumeration follows decode-dimms (i2c-tools):
//   1) sysfs devices bound to the eeprom / at24 / ee1004 kernel drivers
//   2) best-effort raw probe of /dev/i2c-N at addresses 0x50-0x57 (needs root)
// Raw reads are validated with the SPD CRC (decode-dimms check_crc) so random
// I2C gadgets at those addresses are not mistaken for memory. DDR5 SPD5 hubs
// are not probed in detail (decode-dimms 4.4 doesn't decode them either).
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace RamSlotView.Core
{
    public class SpdDevice
    {
        public string Adapter = "";     // "i2c-0"
        public int Address;             // 0x50..0x57
        public string Via = "";         // kernel driver name, or "raw"
        public bool CrcBad;             // included despite a failed CRC check
        public byte[] Raw;
        public SpdInfo Info;            // null when the bytes don't decode
        public string SlotKey = "";     // set by the CLI when a part number matches SMBIOS
    }

    public static class SpdBus
    {
        const int I2C_SLAVE = 0x0703;

        [DllImport("libc.so.6")]
        static extern int ioctl(int fd, UIntPtr request, ulong arg);

        public static List<SpdDevice> Scan()
        {
            var result = new List<SpdDevice>();
            if (!OperatingSystem.IsLinux()) return result;

            foreach (int adapter in Adapters())
            {
                bool canRaw = CanOpenRaw(adapter);
                for (int addr = 0x50; addr <= 0x57; addr++)
                {
                    // 1) a kernel driver already bound to this address
                    string dir = "/sys/bus/i2c/devices/" + adapter + "-" + addr.ToString("X4");
                    bool sysfsHit = false;
                    try
                    {
                        if (Directory.Exists(dir))
                        {
                            string name = "";
                            try { name = File.ReadAllText(Path.Combine(dir, "name")).Trim(); } catch { }
                            if (name == "eeprom" || name == "spd" || name == "ee1004")
                            {
                                byte[] data = File.ReadAllBytes(Path.Combine(dir, "eeprom"));
                                result.Add(new SpdDevice
                                {
                                    Adapter = "i2c-" + adapter,
                                    Address = addr,
                                    Via = name,
                                    Raw = data,
                                    Info = Spd.Decode(data),
                                    CrcBad = !Spd.CrcOk(data),
                                });
                                sysfsHit = true;
                            }
                        }
                    }
                    catch { /* unreadable sysfs entry - fall through to the raw probe */ }

                    // 2) raw probe (only when no driver is bound to this address)
                    if (!sysfsHit && canRaw)
                    {
                        var dev = RawRead(adapter, addr);
                        if (dev != null) result.Add(dev);
                    }
                }
            }
            return result;
        }

        // decode-dimms guesses the slot as "bank = address - 0x50 + 1"; 0 = no guess.
        public static int GuessedBank(int address)
        {
            int b = address - 0x50 + 1;
            return b >= 1 && b <= 8 ? b : 0;
        }

        static IEnumerable<int> Adapters()
        {
            var set = new SortedSet<int>();
            try
            {
                foreach (var d in Directory.GetFileSystemEntries("/sys/class/i2c-dev"))
                    if (AdapterNumber(d, out int n)) set.Add(n);
            }
            catch { }
            try
            {
                foreach (var d in Directory.GetFiles("/dev", "i2c-*"))
                    if (AdapterNumber(d, out int n)) set.Add(n);
            }
            catch { }
            return set;
        }

        static bool AdapterNumber(string path, out int n)
        {
            n = 0;
            string name = Path.GetFileName(path);
            return name != null && name.StartsWith("i2c-") && int.TryParse(name.Substring(4), out n);
        }

        static bool CanOpenRaw(int adapter)
        {
            try
            {
                using (new FileStream("/dev/i2c-" + adapter, FileMode.Open, FileAccess.ReadWrite)) { }
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch { return false; }
        }

        static SpdDevice RawRead(int adapter, int addr)
        {
            string path = "/dev/i2c-" + adapter;
            // SPD comes in 128/256/512 byte flavours; try the big sizes first.
            foreach (int size in new[] { 512, 256, 128 })
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
                    {
                        int fd = (int)fs.SafeFileHandle.DangerousGetHandle();
                        if (ioctl(fd, new UIntPtr(I2C_SLAVE), (ulong)addr) != 0) return null;
                        var buf = new byte[size];
                        int n = fs.Read(buf, 0, size);
                        if (n != size) continue;               // device answered short - try smaller
                        if (!Spd.CrcOk(buf)) return null;      // not a valid SPD - don't guess
                        return new SpdDevice
                        {
                            Adapter = "i2c-" + adapter,
                            Address = addr,
                            Via = "raw",
                            Raw = buf,
                            Info = Spd.Decode(buf),
                        };
                    }
                }
                catch (UnauthorizedAccessException) { return null; }
                catch { /* no answer at this size/address - try the next one */ }
            }
            return null;
        }
    }
}