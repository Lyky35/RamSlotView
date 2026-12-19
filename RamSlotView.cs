// RamSlotView - shows motherboard RAM slots in physical order, colored by state.
// Reads the raw SMBIOS table (Type 17 Memory Device) via GetSystemFirmwareTable.
// No admin rights or drivers needed.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("RamSlotView")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace RamSlotView
{
    enum SlotState { Working, Faulty, Empty }

    class Dimm
    {
        public string Locator = "", Bank = "", Manufacturer = "", Serial = "", Part = "";
        public long SizeMB;          // 0 = not installed / not allocated, -1 = unknown
        public int Speed, ConfSpeed;
        public string Key = "";      // normalized slot name, e.g. "A1"
        public bool HasIdentity;     // manufacturer/part/serial look real
    }

    static class Smbios
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[] buf, uint size);

        public static string BoardMaker = "", BoardProduct = "";

        public static byte[] Fake;
        public static List<Dimm> Read()
        {
            if (Fake != null) return Parse(Fake);
            var list = new List<Dimm>();
            const uint RSMB = 0x52534D42;
            uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
            if (size == 0) throw new Exception("Could not read the SMBIOS table (error " + Marshal.GetLastWin32Error() + ").");
            var buf = new byte[size];
            GetSystemFirmwareTable(RSMB, 0, buf, size);
            return Parse(buf);
        }

        public static List<Dimm> Parse(byte[] buf)
        {
            var list = new List<Dimm>();
            int len = BitConverter.ToInt32(buf, 4);
            int p = 8, end = Math.Min(8 + len, buf.Length);

            while (p + 4 <= end)
            {
                byte type = buf[p], flen = buf[p + 1];
                if (flen < 4) break;
                // collect strings
                var strings = new List<string>();
                int s = p + flen;
                while (s < end)
                {
                    int z = s; while (z < end && buf[z] != 0) z++;
                    if (z == s) { s++; break; }
                    strings.Add(Encoding.ASCII.GetString(buf, s, z - s).Trim());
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
                else if (type == 127) break;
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

    class Slot
    {
        public string Name;
        public Dimm D;
        public bool UserMarkedInstalled;
        public SlotState State
        {
            get
            {
                if (D != null && D.SizeMB > 0) return SlotState.Working;
                if (D != null && (D.HasIdentity || D.SizeMB < 0)) return SlotState.Faulty;
                if (UserMarkedInstalled) return SlotState.Faulty;
                return SlotState.Empty;
            }
        }
        public string Reason
        {
            get
            {
                switch (State)
                {
                    case SlotState.Working: return "Working: memory in use";
                    case SlotState.Faulty:
                        if (D != null && D.SizeMB < 0) return "Faulty: BIOS reports unknown size";
                        if (D != null && D.HasIdentity) return "Faulty: stick detected but not allocated";
                        return "Faulty: you marked a stick here but the BIOS isn't using it";
                    default: return D == null ? "Empty: slot not in the SMBIOS table" : "Empty: no module";
                }
            }
        }
    }

    public class MainForm : Form
    {
        const string Socket = "CPU";
        static readonly Dictionary<string, string> KnownLayouts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "X299 PRO", "B1,B2,A1,A2,CPU,C2,C1,D2,D1" },
        };

        string iniPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "RamSlotView.ini");
        string layout = "";
        HashSet<string> marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Dimm> dimms = new List<Dimm>();
        List<Slot> slots = new List<Slot>();
        List<Tuple<Rectangle, Slot>> hit = new List<Tuple<Rectangle, Slot>>();
        Panel canvas; TextBox details; Label header; ToolTip tip = new ToolTip();

        static readonly Color CWork = Color.FromArgb(46, 160, 67), CFault = Color.FromArgb(215, 58, 58),
            CEmpty = Color.FromArgb(150, 150, 150), CBoard = Color.FromArgb(28, 34, 40);

        public MainForm()
        {
            Text = "RamSlotView";
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(900, 600);
            MinimumSize = new Size(600, 450);
            StartPosition = FormStartPosition.CenterScreen;

            header = new Label { Dock = DockStyle.Top, Height = 44, Padding = new Padding(10, 6, 10, 0), Font = new Font("Segoe UI", 10f) };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6, 4, 6, 0) };
            var bRefresh = new Button { Text = "Refresh", AutoSize = true };
            var bLayout = new Button { Text = "Edit slot layout...", AutoSize = true };
            var bCopy = new Button { Text = "Copy report", AutoSize = true };
            bRefresh.Click += (s, e) => Reload();
            bLayout.Click += (s, e) => EditLayout();
            bCopy.Click += (s, e) => { Clipboard.SetText(Report()); MessageBox.Show(this, "Report copied to clipboard.", "RamSlotView"); };
            var hint = new Label { AutoSize = true, Padding = new Padding(10, 7, 0, 0), ForeColor = Color.DimGray,
                Text = "Click a slot to mark that a stick is installed there (catches sticks the BIOS hides completely)." };
            bar.Controls.AddRange(new Control[] { bRefresh, bLayout, bCopy, hint });

            canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(canvas, true, null);
            canvas.Paint += DrawSlots;
            canvas.Resize += (s, e) => canvas.Invalidate();
            canvas.MouseClick += CanvasClick;
            canvas.MouseMove += CanvasMove;

            details = new TextBox { Dock = DockStyle.Bottom, Height = 190, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), BackColor = Color.White };

            Controls.Add(canvas); Controls.Add(details); Controls.Add(bar); Controls.Add(header);
            LoadIni();
            Reload();
        }

        void LoadIni()
        {
            try
            {
                if (!File.Exists(iniPath)) return;
                foreach (var line in File.ReadAllLines(iniPath))
                {
                    int i = line.IndexOf('='); if (i < 0) continue;
                    string k = line.Substring(0, i).Trim().ToLowerInvariant(), v = line.Substring(i + 1).Trim();
                    if (k == "layout") layout = v;
                    if (k == "installed") foreach (var x in v.Split(new[] { ',' })) if (x.Trim() != "") marked.Add(x.Trim());
                }
            }
            catch { }
        }

        void SaveIni()
        {
            try { File.WriteAllLines(iniPath, new[] { "layout=" + layout, "installed=" + string.Join(",", marked) }); }
            catch { }
        }

        string EffectiveLayout()
        {
            if (layout != "") return layout;
            foreach (var kv in KnownLayouts)
                if (Smbios.BoardProduct.ToUpperInvariant().Contains(kv.Key.ToUpperInvariant())) return kv.Value;
            // Fallback: sort by name (A1, A2, B1, B2 ...).
            // Boards with 4 or fewer slots (consumer) have every slot to the right of the socket,
            // A1 nearest the CPU. Boards with more slots (HEDT) split them around the socket.
            var keys = dimms.Select(d => d.Key).Where(k => k != "").Distinct().OrderBy(k => k).ToList();
            keys.Insert(keys.Count <= 4 ? 0 : keys.Count / 2, Socket);
            return string.Join(",", keys);
        }

        void Reload()
        {
            try { dimms = Smbios.Read(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "RamSlotView", MessageBoxButtons.OK, MessageBoxIcon.Error); dimms = new List<Dimm>(); }

            slots.Clear();
            var used = new HashSet<Dimm>();
            foreach (var tok in EffectiveLayout().Split(new[] { ',' }).Select(t => t.Trim()).Where(t => t != ""))
            {
                if (tok.Equals(Socket, StringComparison.OrdinalIgnoreCase) || tok == "|") { slots.Add(null); continue; }
                var d = dimms.FirstOrDefault(x => !used.Contains(x) &&
                    (x.Key.Equals(tok, StringComparison.OrdinalIgnoreCase) || x.Locator.Equals(tok, StringComparison.OrdinalIgnoreCase)));
                if (d != null) used.Add(d);
                slots.Add(new Slot { Name = tok.ToUpperInvariant(), D = d, UserMarkedInstalled = marked.Contains(tok) });
            }

            var real = slots.Where(s => s != null).ToList();
            long work = real.Where(s => s.State == SlotState.Working).Sum(s => s.D.SizeMB);
            int nW = real.Count(s => s.State == SlotState.Working), nF = real.Count(s => s.State == SlotState.Faulty);
            header.Text = string.Format("{0} {1}     Working: {2}   Faulty: {3}   Empty: {4}     Usable RAM: {5} GB",
                Smbios.BoardMaker, Smbios.BoardProduct, nW, nF, real.Count - nW - nF, work / 1024.0);

            var sb = new StringBuilder();
            sb.AppendLine("Slot layout: " + EffectiveLayout() + (layout == "" ? "   (built-in / automatic)" : "   (custom)"));
            var unplaced = dimms.Where(d => !used.Contains(d)).ToList();
            if (unplaced.Any())
                sb.AppendLine("Not shown in layout: " + string.Join(", ", unplaced.Select(d => d.Locator + " (" + d.Key + ")")) + "  -> use Edit slot layout");
            sb.AppendLine();
            sb.AppendLine(string.Format("{0,-6} {1,-8} {2,-20} {3,-14} {4,8} {5,6} {6,-16} {7,-22} {8}",
                "Key", "Status", "DeviceLocator", "BankLocator", "Size MB", "MT/s", "Manufacturer", "Part number", "Serial"));
            foreach (var d in dimms)
            {
                string st = d.SizeMB > 0 ? "Working" : (d.HasIdentity || d.SizeMB < 0) ? "FAULTY" : "Empty";
                sb.AppendLine(string.Format("{0,-6} {1,-8} {2,-20} {3,-14} {4,8} {5,6} {6,-16} {7,-22} {8}",
                    d.Key, st, d.Locator, d.Bank, d.SizeMB < 0 ? "?" : d.SizeMB.ToString(),
                    d.ConfSpeed > 0 ? d.ConfSpeed : d.Speed, d.Manufacturer, d.Part, d.Serial));
            }
            details.Text = sb.ToString();
            canvas.Invalidate();
        }

        void DrawSlots(object sender, PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            hit.Clear();
            int n = slots.Count; if (n == 0) return;
            int W = canvas.ClientSize.Width, H = canvas.ClientSize.Height;
            int pad = 16;
            var board = new Rectangle(pad, pad, W - 2 * pad, H - 2 * pad - 30);
            using (var bb = new SolidBrush(CBoard)) using (var path = Round(board, 10)) g.FillPath(bb, path);

            int nSlots = slots.Count(s => s != null), nSock = n - nSlots;
            float unit = (board.Width - 40f) / (nSlots + nSock * 4.2f);
            float slotW = Math.Min(unit * 0.62f, 46f), sockW = unit * 4.2f;
            float x = board.X + 20, top = board.Y + 34, slotH = board.Height - 90;
            var fName = new Font("Segoe UI", 10f, FontStyle.Bold);
            var fSmall = new Font("Segoe UI", 8f);
            var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            foreach (var s in slots)
            {
                if (s == null)
                {
                    float side = Math.Min(sockW - 20, slotH * 0.75f);
                    var r = new RectangleF(x + (sockW - side) / 2, top + (slotH - side) / 2, side, side);
                    using (var p = new Pen(Color.FromArgb(190, 190, 190), 3)) using (var b = new SolidBrush(Color.FromArgb(60, 66, 74)))
                    { g.FillRectangle(b, r); g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height); }
                    g.DrawString("CPU\nSOCKET", fName, Brushes.Gainsboro, r, center);
                    x += sockW; continue;
                }
                float cx = x + unit / 2;
                var sr = new RectangleF(cx - slotW / 2, top, slotW, slotH);
                Color c = s.State == SlotState.Working ? CWork : s.State == SlotState.Faulty ? CFault : CEmpty;
                using (var path = Round(Rectangle.Round(sr), 4))
                {
                    if (s.State == SlotState.Empty)
                        using (var p = new Pen(c, 2) { DashStyle = DashStyle.Dash }) g.DrawPath(p, path);
                    else using (var b = new SolidBrush(c)) g.FillPath(b, path);
                }
                // latch tabs
                using (var b = new SolidBrush(Color.FromArgb(200, 200, 200)))
                { g.FillRectangle(b, sr.X - 2, sr.Y - 8, sr.Width + 4, 8); g.FillRectangle(b, sr.X - 2, sr.Bottom, sr.Width + 4, 8); }

                string inner = s.State == SlotState.Working ? (s.D.SizeMB / 1024.0) + " GB" : s.State == SlotState.Faulty ? "FAULT" : "";
                if (inner != "")
                {
                    var st = g.Save();
                    g.TranslateTransform(cx, top + slotH / 2); g.RotateTransform(-90);
                    g.DrawString(inner, fName, Brushes.White, new RectangleF(-slotH / 2, -slotW / 2, slotH, slotW), center);
                    g.Restore(st);
                }
                g.DrawString(s.Name, fName, Brushes.White, new RectangleF(cx - unit / 2, top - 32, unit, 22), center);
                string sub = s.State == SlotState.Working ? (s.D.ConfSpeed > 0 ? s.D.ConfSpeed : s.D.Speed) + "" : s.State == SlotState.Faulty ? "!" : "-";
                g.DrawString(sub, fSmall, Brushes.Silver, new RectangleF(cx - unit / 2, sr.Bottom + 12, unit, 18), center);
                hit.Add(Tuple.Create(Rectangle.Round(new RectangleF(cx - unit / 2, top - 32, unit, slotH + 60)), s));
                x += unit;
            }

            // legend
            float lx = board.X, ly = board.Bottom + 8;
            foreach (var item in new[] { Tuple.Create("Populated and working", CWork), Tuple.Create("Populated, not working", CFault), Tuple.Create("Empty", CEmpty) })
            {
                using (var b = new SolidBrush(item.Item2)) g.FillRectangle(b, lx, ly + 3, 14, 14);
                g.DrawString(item.Item1, Font, Brushes.Black, lx + 20, ly + 1);
                lx += 20 + g.MeasureString(item.Item1, Font).Width + 24;
            }
        }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        Slot SlotAt(Point pt) { var h = hit.FirstOrDefault(t => t.Item1.Contains(pt)); return h == null ? null : h.Item2; }

        string lastTip = null;
        void CanvasMove(object sender, MouseEventArgs e)
        {
            var s = SlotAt(e.Location);
            string t = s == null ? "" : SlotText(s) + "\n\nClick to " + (s.UserMarkedInstalled ? "unmark" : "mark") + " a stick as installed here.";
            if (t != lastTip) { lastTip = t; tip.SetToolTip(canvas, t); }
        }

        string SlotText(Slot s)
        {
            var sb = new StringBuilder(s.Name + " - " + s.Reason);
            if (s.D != null)
            {
                if (s.D.SizeMB > 0) sb.Append("\n" + s.D.SizeMB / 1024.0 + " GB @ " + (s.D.ConfSpeed > 0 ? s.D.ConfSpeed : s.D.Speed) + " MT/s");
                if (s.D.HasIdentity) sb.Append("\n" + s.D.Manufacturer + " " + s.D.Part + (s.D.Serial != "" ? "  S/N " + s.D.Serial : ""));
                sb.Append("\nSMBIOS: " + s.D.Locator + " / " + s.D.Bank);
            }
            if (s.UserMarkedInstalled) sb.Append("\n(marked as installed by you)");
            return sb.ToString();
        }

        void CanvasClick(object sender, MouseEventArgs e)
        {
            var s = SlotAt(e.Location); if (s == null) return;
            if (marked.Contains(s.Name)) marked.Remove(s.Name); else marked.Add(s.Name);
            SaveIni(); lastTip = null; Reload();
        }

        void EditLayout()
        {
            var f = new Form { Text = "Slot layout", ClientSize = new Size(560, 250), FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, Font = Font };
            var lbl = new Label { Left = 12, Top = 10, Width = 536, Height = 128, Text =
                "List the slots from left to right as they sit on the board, separated by commas.\n" +
                "Put CPU where the socket is. Use slot names like A1, B2 (or the exact DeviceLocator text).\n\n" +
                "Example (MSI X299 PRO):  B1,B2,A1,A2,CPU,C2,C1,D2,D1\n" +
                "Example (4-slot consumer board):  CPU,A1,A2,B1,B2\n" +
                "Leave empty to use the built-in layout for this board, or automatic ordering.\n" +
                "Slots found on this system: " + string.Join(", ", dimms.Select(d => d.Key)) };
            var tb = new TextBox { Left = 12, Top = 144, Width = 536, Text = layout == "" ? EffectiveLayout() : layout };
            var ok = new Button { Text = "Save", Left = 300, Top = 200, Width = 80, DialogResult = DialogResult.OK };
            var reset = new Button { Text = "Use default", Left = 386, Top = 200, Width = 80 };
            var cancel = new Button { Text = "Cancel", Left = 472, Top = 200, Width = 76, DialogResult = DialogResult.Cancel };
            reset.Click += (s, e) => { tb.Text = ""; f.DialogResult = DialogResult.OK; };
            f.Controls.AddRange(new Control[] { lbl, tb, ok, reset, cancel });
            f.AcceptButton = ok; f.CancelButton = cancel;
            if (f.ShowDialog(this) != DialogResult.OK) return;
            layout = tb.Text.Trim(); SaveIni(); Reload();
        }

        string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine(Smbios.BoardMaker + " " + Smbios.BoardProduct + " - RAM slot check");
            foreach (var s in slots.Where(x => x != null))
            {
                string st = s.State == SlotState.Working ? "working (" + s.D.SizeMB / 1024.0 + " GB)" : s.State == SlotState.Faulty ? "NOT WORKING" : "empty";
                sb.AppendLine(s.Name + ": " + st);
            }
            sb.AppendLine(header.Text.Substring(header.Text.IndexOf("Working:")));
            return sb.ToString();
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
