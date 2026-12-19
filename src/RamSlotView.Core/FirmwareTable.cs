// Platform-specific readers for the raw SMBIOS structure table.
// Windows: GetSystemFirmwareTable('RSMB'). Linux: /sys/firmware/dmi/tables/DMI.
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace RamSlotView.Core
{
    public static class FirmwareTable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[] buf, uint size);

        public static byte[] ReadSmbiosTables()
        {
            return OperatingSystem.IsWindows() ? ReadWin32() : ReadSysfs();
        }

        static byte[] ReadWin32()
        {
            const uint RSMB = 0x52534D42; // 'RSMB'
            uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
            if (size == 0) throw new Exception("Could not read the SMBIOS table (error " + Marshal.GetLastWin32Error() + ").");
            if (size < 8) throw new Exception("SMBIOS table unexpectedly small (" + size + " bytes).");
            var buf = new byte[size];
            uint written = GetSystemFirmwareTable(RSMB, 0, buf, size);
            if (written != size) throw new Exception("SMBIOS table changed size while reading; please try again.");
            // RawSMBIOSData: 4 version bytes, then DWORD Length; structures start at offset 8.
            int len = BitConverter.ToInt32(buf, 4);
            if (len <= 0 || 8 + len > buf.Length) throw new Exception("SMBIOS table header looks invalid (length " + len + ").");
            var tables = new byte[len];
            Array.Copy(buf, 8, tables, 0, len);
            return tables;
        }

        static byte[] ReadSysfs()
        {
            const string path = "/sys/firmware/dmi/tables/DMI";
            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch (UnauthorizedAccessException) { throw new Exception("Cannot read " + path + " - please re-run with sudo."); }
            catch (Exception ex) { throw new Exception("Cannot read the DMI/SMBIOS tables (" + ex.Message + "). Is this a physical x86 machine?"); }
            if (data.Length < 4) throw new Exception("DMI table looks empty.");
            return data;
        }
    }
}