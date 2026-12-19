// SPD (Serial Presence Detect) EEPROM decoder for DIMM modules.
// Byte layouts and formulas replicate decode-dimms (i2c-tools 4.4) by Jean Delvare
// and the JEDEC SPD specifications:
//   DDR4/DDR4E (type 12/14): geometry in bytes 4-13, manufacturer data in 320-349
//   DDR3     (type 11):      geometry in bytes 4-8,  manufacturer data in 117-149
//   DDR5     (type 18):      SPD5 hub - detailed decoding is not supported (same as decode-dimms)
using System.Text;

namespace RamSlotView.Core
{
    public class SpdInfo
    {
        public string Generation = "";
        public string ModuleType = "";
        public long CapacityMB = -1;    // computed from SPD geometry, -1 = unknown
        public int Ranks;
        public string DeviceWidth = ""; // e.g. "x8"
        public int ChipsPerRank;
        public int Banks, Rows, Columns;
        public string Manufacturer = ""; // JEDEC ID -> name (decode-dimms style)
        public string MfgDate = "";      // e.g. "2021-W32"
        public string PartNumber = "";
        public string Revision = "";     // e.g. "1.0"
    }

    public static class Spd
    {
        static readonly string[] Ddr4ModuleTypes = {
            "Extended type", "RDIMM", "UDIMM", "SO-DIMM", "LRDIMM", "Mini-RDIMM", "Mini-UDIMM",
            "Reserved (0x07)", "72b-SO-RDIMM", "72b-SO-UDIMM", "Reserved (0x0A)", "Reserved (0x0B)",
            "16b-SO-DIMM", "32b-SO-DIMM", "Reserved (0x0E)", "No base memory" };

        static readonly string[] Ddr3ModuleTypes = {
            "Undefined", "RDIMM", "UDIMM", "SO-DIMM", "Micro-DIMM", "Mini-RDIMM", "Mini-UDIMM",
            "Mini-CDIMM", "72b-SO-UDIMM", "72b-SO-RDIMM", "72b-SO-CDIMM", "LRDIMM",
            "16b-SO-DIMM", "32b-SO-DIMM" };

        // Returns null when the bytes don't look like a decodable SDRAM SPD.
        public static SpdInfo Decode(byte[] b)
        {
            if (b == null || b.Length < 8) return null;
            if (b[0] < 4) return null; // Rambus heuristic (same as decode-dimms)
            int type = b[2];
            if (type == 18) // DDR5 SDRAM: SPD5 hub, no detailed decoding available
                return new SpdInfo { Generation = "DDR5", ModuleType = "(SPD5 hub - detailed decode not supported)" };
            if (type == 12 || type == 14) return DecodeDdr4(b, type == 14);
            if (type == 11) return DecodeDdr3(b);
            return null;
        }

        static SpdInfo DecodeDdr4(byte[] b, bool ddr4e)
        {
            var info = new SpdInfo { Generation = ddr4e ? "DDR4E" : "DDR4" };
            if (b[1] != 0xFF) info.Revision = (b[1] >> 4) + "." + (b[1] & 0xF);
            info.ModuleType = Ddr4ModuleTypes[b[3] & 0x0F];

            int devWidth = 4 << (b[12] & 7);              // x4 / x8 / x16 / x32
            info.Ranks = ((b[12] >> 3) & 7) + 1;
            info.DeviceWidth = "x" + devWidth;
            int busWidth = 8 << (b[13] & 7);             // normally 64
            if (busWidth >= devWidth) info.ChipsPerRank = busWidth / devWidth;

            long cap = (256L << (b[4] & 0x0F)) / 8;      // Mbit per device -> MB
            cap *= busWidth / devWidth;                 // chips per rank
            cap *= info.Ranks;
            if ((b[6] & 3) == 2) cap *= ((b[6] >> 4) & 7) + 1; // 3DS: dies per package
            info.CapacityMB = cap;

            info.Banks = (1 << (b[4] >> 6)) * (4 << ((b[4] >> 4) & 3));
            info.Rows = ((b[5] >> 3) & 7) + 12;
            info.Columns = (b[5] & 7) + 9;

            // Manufacturer data lives in bytes 320-349 (512-byte SPD, e.g. via ee1004).
            if (b.Length >= 384)
            {
                if (Written(b, 320, 321)) info.Manufacturer = Manufacturer(b[320], b[321]);
                if (Written(b, 323, 324)) info.MfgDate = ManufactureDate(b[323], b[324]);
                info.PartNumber = PartNumber(b, 329, 349);
            }
            return info;
        }

        static SpdInfo DecodeDdr3(byte[] b)
        {
            var info = new SpdInfo { Generation = "DDR3" };
            if (b[1] != 0xFF) info.Revision = (b[1] >> 4) + "." + (b[1] & 0xF);
            info.ModuleType = b[3] < Ddr3ModuleTypes.Length
                ? Ddr3ModuleTypes[b[3]]
                : "Reserved (0x" + b[3].ToString("X2") + ")";

            info.Ranks = ((b[7] >> 3) & 31) + 1;
            int devWidth = 1 << ((b[7] & 7) + 2);        // x4 / x8 / x16
            info.DeviceWidth = "x" + devWidth;
            int busWidth = 8 << (b[8] & 7);             // normally 64
            if (busWidth >= devWidth) info.ChipsPerRank = busWidth / devWidth;

            int capExp = (b[4] & 15) + 28 + (b[8] & 7) + 3 - ((b[7] & 7) + 2) - 23;
            if (capExp > 0 && capExp < 63) info.CapacityMB = (1L << capExp) * info.Ranks;

            info.Banks = 1 << (((b[4] >> 4) & 7) + 3);
            info.Rows = ((b[5] >> 3) & 31) + 12;
            info.Columns = (b[5] & 7) + 9;

            // Manufacturer data lives in bytes 117-149.
            if (b.Length >= 150)
            {
                if (Written(b, 117, 118)) info.Manufacturer = Manufacturer(b[117], b[118]);
                if (Written(b, 120, 121)) info.MfgDate = ManufactureDate(b[120], b[121]);
                info.PartNumber = PartNumber(b, 128, 146);
            }
            return info;
        }

        // decode-dimms check_crc(): CRC over bytes 0..cover, cover = 116 or 125
        // depending on bit 7 of byte 0; compared against bytes 126-127 (LE).
        // Used to reject garbage from raw I2C probes.
        public static bool CrcOk(byte[] b)
        {
            if (b == null || b.Length < 128) return false;
            int cover = (b[0] & 0x80) != 0 ? 116 : 125;
            int crc = Crc16(b, 0, cover + 1);
            return crc == (b[126] | (b[127] << 8));
        }

        // CRC-16/CCITT (poly 0x1021, init 0, MSB-first) - same as decode-dimms calculate_crc().
        public static int Crc16(byte[] b, int start, int len)
        {
            int crc = 0;
            for (int i = start; i < start + len && i < b.Length; i++)
            {
                crc ^= b[i] << 8;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
            return crc;
        }

        // JEDEC manufacturer ID (decode-dimms manufacturer_ddr3): count byte + code byte.
        static string Manufacturer(int countByte, int codeByte)
        {
            if ((countByte == 0 && codeByte == 0) || (countByte == 0xFF && codeByte == 0xFF))
                return "Undefined";
            int code = codeByte & 0x7F;
            if (Parity(codeByte) != 1 || code == 0) return "Invalid";
            int count = countByte & 0x7F;
            if (count >= JedecVendors.Banks.Length || code - 1 >= JedecVendors.Banks[count].Length)
                return "Unknown";
            string name = JedecVendors.Banks[count][code - 1];
            if (Parity(countByte) != 1) name += "? (Invalid parity)";
            return name;
        }

        // decode-dimms part_number(): printable ASCII up to the first non-printable byte.
        static string PartNumber(byte[] b, int from, int to)
        {
            var sb = new StringBuilder();
            for (int i = from; i < to && i < b.Length; i++)
            {
                if (b[i] < 32 || b[i] >= 127) break;
                sb.Append((char)b[i]);
            }
            return sb.ToString().Trim();
        }

        // decode-dimms spd_written(): false when all bytes are 0x00 or all are 0xFF.
        static bool Written(byte[] b, int from, int to)
        {
            for (int i = from; i < to && i < b.Length; i++)
                if (b[i] != 0x00 && b[i] != 0xFF) return true;
            return false;
        }

        // Replicates decode-dimms manufacture_date(): BCD first (with a 19xx/20xx
        // century heuristic), then binary, then raw hex as a last resort.
        static string ManufactureDate(int year, int week)
        {
            if ((year & 0xF0) <= 0x90 && (year & 0x0F) <= 9 && (week & 0xF0) <= 0x90 && (week & 0x0F) <= 9)
                return (year >= 0x80 ? "19" : "20") + year.ToString("X2") + "-W" + week.ToString("X2");
            if (year <= 99 && week >= 1 && week <= 53)
                return (year >= 80 ? "19" : "20") + year.ToString("D2") + "-W" + week.ToString("D2");
            return "0x" + year.ToString("X2") + week.ToString("X2");
        }

        static int Parity(int n)
        {
            int p = 0;
            while (n != 0) { p += n & 1; n >>= 1; }
            return p & 1;
        }
    }
}