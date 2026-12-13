using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace HotCookie
{
    sealed class Theme
    {
        public Color Page, Card, Border, Grid, Text, Muted, Blue, Orange, Aqua, Yellow, Violet;

        public static readonly Theme Dark = new Theme
        {
            Page = C("#111111"), Card = C("#191919"), Border = C("#2a2a2a"), Grid = C("#2c2c2c"),
            Text = C("#efefef"), Muted = C("#9c9c9c"),
            Blue = C("#338ced"), Orange = C("#e76624"), Aqua = C("#00a888"), Yellow = C("#d28e05"), Violet = C("#9887ef")
        };
        public static readonly Theme Light = new Theme
        {
            Page = C("#f4f4f4"), Card = C("#ffffff"), Border = C("#e0e0e0"), Grid = C("#e8e8e8"),
            Text = C("#191919"), Muted = C("#666666"),
            Blue = C("#257de0"), Orange = C("#f47230"), Aqua = C("#00b894"), Yellow = C("#f2a600"), Violet = C("#6a4ce2")
        };
        static Color C(string hex) { return ColorTranslator.FromHtml(hex); }
    }

    /// <summary>Tiles and charts, painted on one surface so a single crosshair spans every chart.</summary>
    sealed class Dashboard : Control
    {
        sealed class Line
        {
            public M Metric;
            public string Name;
            public Func<Theme, Color> Color;
            public Series Data = new Series();
        }

        sealed class Chart
        {
            public string Title, Unit;
            public bool Percent, FromZero;
            public Line[] Lines;
            public RectangleF Box, Plot;
            public double Bucket;
            public float Lo, Hi, Step;
        }

        sealed class Tile
        {
            public string Label, Unit;
            public M Metric;
            public Func<float[], string> Detail;
            public float Min = float.NaN, Max = float.NaN;
            public RectangleF Box;
        }

        readonly Store store;
        readonly Recorder recorder;
        readonly Chart[] charts;
        readonly Tile[] tiles;
        public Theme Theme = Theme.Dark;
        public Action<Graphics> Overlay;
        double range = 24 * 3600, from, to;
        string rangeName = "24 h";
        float s = 1; // DPI scale
        int mouseX = -1;
        Chart hoverChart;
        Font fSmall, fBody, fTitle, fValue, fBold;

        public double From { get { return from; } }
        public double To { get { return to; } }

        public Dashboard(Store store, Recorder recorder)
        {
            this.store = store;
            this.recorder = recorder;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleName = "Temperature and usage charts";

            Func<Theme, Color> blue = t => t.Blue, orange = t => t.Orange, aqua = t => t.Aqua,
                               yellow = t => t.Yellow, violet = t => t.Violet;
            charts = new[]
            {
                MakeChart("Temperature", "°C", false, false, L(M.cpu_temp_c, "CPU", blue), L(M.gpu_temp_c, "GPU", orange), L(M.ssd_temp_c, "SSD", aqua)),
                MakeChart("Usage", "%", true, true, L(M.cpu_pct, "CPU", blue), L(M.gpu_pct, "GPU", orange), L(M.ram_pct, "Memory", aqua)),
                MakeChart("Power", "W", false, true, L(M.cpu_w, "CPU", blue), L(M.gpu_w, "GPU", orange)),
                MakeChart("Network", "Mbps", false, true, L(M.net_down_mbps, "Down", yellow), L(M.net_up_mbps, "Up", violet)),
                MakeChart("Disk", "MB/s", false, true, L(M.disk_read_mbs, "Read", yellow), L(M.disk_write_mbs, "Write", violet)),
            };
            tiles = new[]
            {
                new Tile { Label = "CPU temperature", Unit = "°C", Metric = M.cpu_temp_c, Detail = v => Num(v, M.cpu_w, " W") },
                new Tile { Label = "GPU temperature", Unit = "°C", Metric = M.gpu_temp_c, Detail = v => Join(Num(v, M.gpu_w, " W"), Num(v, M.gpu_fan_pct, "% fan")) },
                new Tile { Label = "SSD temperature", Unit = "°C", Metric = M.ssd_temp_c, Detail = v => "" },
                new Tile { Label = "CPU usage", Unit = "%", Metric = M.cpu_pct, Detail = v => float.IsNaN(v[(int)M.cpu_ghz]) ? "" : v[(int)M.cpu_ghz].ToString("0.0") + " GHz" },
                new Tile { Label = "GPU usage", Unit = "%", Metric = M.gpu_pct, Detail = v => Num(v, M.vram_pct, "% video memory") },
                new Tile { Label = "Memory usage", Unit = "%", Metric = M.ram_pct, Detail = v => "" },
            };
        }

        static Line L(M m, string name, Func<Theme, Color> c) { return new Line { Metric = m, Name = name, Color = c }; }
        static Chart MakeChart(string t, string u, bool pct, bool zero, params Line[] lines)
        {
            return new Chart { Title = t, Unit = u, Percent = pct, FromZero = zero, Lines = lines };
        }
        static string Num(float[] v, M m, string unit)
        {
            float f = v[(int)m];
            return float.IsNaN(f) ? "" : f.ToString("0") + unit;
        }
        static string Join(string a, string b) { return a == "" ? b : b == "" ? a : a + " · " + b; }

        public void SetRange(double seconds, string name) { range = seconds; rangeName = name; Reload(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            fSmall = new Font("Segoe UI", 8.5f);
            fBody = new Font("Segoe UI", 9f);
            fBold = new Font("Segoe UI Semibold", 9f);
            fTitle = new Font("Segoe UI Semibold", 10.5f);
            fValue = new Font("Segoe UI Semibold", 20f);
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Reload(); }

        // ---- layout and data ----

        void DoLayout()
        {
            float pad = 16 * s, gap = 12 * s, w = Width - 2 * pad, y = 4 * s;
            float tw = (w - gap * (tiles.Length - 1)) / tiles.Length, th = 104 * s;
            for (int i = 0; i < tiles.Length; i++) tiles[i].Box = new RectangleF(pad + i * (tw + gap), y, tw, th);
            y += th + gap;
            float rest = Math.Max(300 * s, Height - y - pad - 2 * gap);
            float h1 = rest * 0.38f, h2 = rest * 0.33f, h3 = rest * 0.29f;
            charts[0].Box = new RectangleF(pad, y, w, h1);
            charts[1].Box = new RectangleF(pad, y + h1 + gap, w, h2);
            float cw = (w - 2 * gap) / 3;
            for (int i = 0; i < 3; i++)
                charts[2 + i].Box = new RectangleF(pad + i * (cw + gap), y + h1 + h2 + 2 * gap, cw, h3);
            foreach (var c in charts)
                c.Plot = RectangleF.FromLTRB(c.Box.Left + 48 * s, c.Box.Top + 40 * s, c.Box.Right - 16 * s, c.Box.Bottom - 28 * s);
        }

        /// <summary>Pulls fresh data for the current range and redraws.</summary>
        public void Reload()
        {
            if (!IsHandleCreated || Width < 50 || Height < 50) return;
            DoLayout();
            to = Store.ToUnix(DateTime.UtcNow);
            from = to - range;
            foreach (var c in charts)
            {
                c.Bucket = Math.Max(Recorder.IntervalMs / 1000.0, range / Math.Max(50, c.Plot.Width / (2 * s)));
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (var l in c.Lines)
                {
                    l.Data = store.Query(l.Metric, from, to, c.Bucket);
                    foreach (float f in l.Data.Min) if (f < lo) lo = f;
                    foreach (float f in l.Data.Max) if (f > hi) hi = f;
                }
                SetAxis(c, lo, hi);
            }
            foreach (var t in tiles)
            {
                t.Min = t.Max = float.NaN;
                foreach (var c in charts)
                    foreach (var l in c.Lines)
                        if (l.Metric == t.Metric && l.Data.T.Count > 0)
                        {
                            t.Min = float.MaxValue; t.Max = float.MinValue;
                            foreach (float f in l.Data.Min) t.Min = Math.Min(t.Min, f);
                            foreach (float f in l.Data.Max) t.Max = Math.Max(t.Max, f);
                        }
            }
            Invalidate();
        }

        static void SetAxis(Chart c, float lo, float hi)
        {
            if (c.Percent) { c.Lo = 0; c.Hi = 100; c.Step = 25; return; }
            if (hi < lo) { lo = c.FromZero ? 0 : 30; hi = c.FromZero ? 1 : 90; } // nothing recorded yet
            if (c.FromZero) lo = 0;
            else { lo -= 2; hi += 2; }
            double raw = Math.Max(hi - lo, c.FromZero ? 1 : 10) / 4;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double n = raw / mag;
            c.Step = (float)((n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag);
            c.Lo = (float)Math.Floor(lo / c.Step) * c.Step;
            c.Hi = (float)Math.Ceiling(Math.Max(hi, lo + c.Step) / c.Step) * c.Step;
        }

        float X(Chart c, double t) { return (float)(c.Plot.Left + (t - from) / range * c.Plot.Width); }
        static float Y(Chart c, float v) { return c.Plot.Bottom - (v - c.Lo) / (c.Hi - c.Lo) * c.Plot.Height; }

        // ---- mouse ----

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Chart h = null;
            foreach (var c in charts)
                if (c.Box.Contains(e.Location) && e.X >= c.Plot.Left && e.X <= c.Plot.Right) h = c;
            if (h == null && hoverChart == null) return;
            hoverChart = h;
            mouseX = e.X;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverChart = null; Invalidate(); }

        // ---- painting ----

        void Draw(Graphics g, string t, Font f, Color c, float x, float y)
        {
            TextRenderer.DrawText(g, t, f, new Point((int)x, (int)y), c, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        Size Measure(Graphics g, string t, Font f)
        {
            return TextRenderer.MeasureText(g, t, f, new Size(9999, 999), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Page);
            if (fBody == null || tiles[0].Box.Width <= 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float[] now = store.Latest();
            foreach (var t in tiles) PaintTile(g, t, now);
            foreach (var c in charts) PaintChart(g, c);
            if (hoverChart != null) PaintHover(g);
            if (Overlay != null) Overlay(g);
        }

        void PaintCard(Graphics g, RectangleF r)
        {
            using (var p = Rounded(r, 8 * s))
            using (var b = new SolidBrush(Theme.Card))
            using (var pen = new Pen(Theme.Border))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
        }

        static GraphicsPath Rounded(RectangleF r, float d)
        {
            var p = new GraphicsPath();
            d *= 2;
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void PaintTile(Graphics g, Tile t, float[] now)
        {
            PaintCard(g, t.Box);
            float x = t.Box.Left + 14 * s, y = t.Box.Top + 10 * s;
            Draw(g, t.Label, fBody, Theme.Muted, x, y);
            float v = now == null ? float.NaN : now[(int)t.Metric];
            string val = float.IsNaN(v) ? "–" : v.ToString("0");
            Draw(g, val, fValue, Theme.Text, x, y + 17 * s);
            float after = x + Measure(g, val, fValue).Width + 4 * s;
            if (!float.IsNaN(v)) Draw(g, t.Unit, fBody, Theme.Muted, after, y + 33 * s);

            string detail = now == null ? "" : t.Detail(now);
            if (detail != "")
            {
                var m = Measure(g, detail, fSmall);
                float dx = t.Box.Right - 14 * s - m.Width;
                if (dx > after + 24 * s) Draw(g, detail, fSmall, Theme.Muted, dx, y + 34 * s);
            }
            string foot = "No data in the last " + rangeName;
            string problem = t.Metric == M.cpu_temp_c && recorder != null ? recorder.CpuTempProblem : null;
            if (problem != null && float.IsNaN(v)) foot = problem; // say why it is blank, even when older data exists
            else if (!float.IsNaN(t.Min)) foot = "Low " + t.Min.ToString("0") + "   High " + t.Max.ToString("0") + "   (" + rangeName + ")";
            var area = new Rectangle((int)x, (int)(y + 66 * s), (int)(t.Box.Width - 24 * s), (int)(18 * s));
            TextRenderer.DrawText(g, foot, fSmall, area, Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void PaintChart(Graphics g, Chart c)
        {
            PaintCard(g, c.Box);
            float x = c.Box.Left + 14 * s, y = c.Box.Top + 10 * s;
            Draw(g, c.Title, fTitle, Theme.Text, x, y);
            x += Measure(g, c.Title, fTitle).Width + 6 * s;
            Draw(g, c.Unit, fBody, Theme.Muted, x, y + 2 * s);

            // Legend, right-aligned in the title row.
            float lx = c.Box.Right - 16 * s;
            for (int i = c.Lines.Length - 1; i >= 0; i--)
            {
                var l = c.Lines[i];
                string label = l.Data.T.Count == 0 ? l.Name + " (no data)" : l.Name;
                lx -= Measure(g, label, fBody).Width;
                Draw(g, label, fBody, Theme.Muted, lx, y + 2 * s);
                lx -= 20 * s;
                using (var pen = new Pen(l.Color(Theme), 3 * s))
                    g.DrawLine(pen, lx, y + 10 * s, lx + 14 * s, y + 10 * s);
                lx -= 14 * s;
            }

            using (var grid = new Pen(Theme.Grid))
            {
                g.SmoothingMode = SmoothingMode.None;
                int steps = (int)Math.Round((c.Hi - c.Lo) / c.Step);
                int every = Math.Max(1, (int)Math.Ceiling(steps * 18 * s / Math.Max(1, c.Plot.Height)));
                for (int i = 0; i <= steps; i += every)
                {
                    float v = c.Lo + i * c.Step, gy = Y(c, v);
                    g.DrawLine(grid, c.Plot.Left, gy, c.Plot.Right, gy);
                    string t = v.ToString(c.Step < 1 ? "0.##" : "#,0");
                    var m = Measure(g, t, fSmall);
                    Draw(g, t, fSmall, Theme.Muted, c.Plot.Left - 8 * s - m.Width, gy - m.Height / 2f);
                }
                PaintTimeAxis(g, c);
                g.SmoothingMode = SmoothingMode.AntiAlias;
            }

            var clip = g.Save();
            g.SetClip(RectangleF.Inflate(c.Plot, 1, 2 * s));
            foreach (var l in c.Lines) PaintLine(g, c, l);
            g.Restore(clip);
        }

        void PaintTimeAxis(Graphics g, Chart c)
        {
            double[] steps = { 60, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172800 };
            double step = steps[steps.Length - 1];
            foreach (double st in steps)
                if (st / range * c.Plot.Width >= 64 * s) { step = st; break; }
            string fmt = step >= 86400 ? "ddd d" : "t";
            // Start from local midnight so ticks land on round local times.
            DateTime tick = Store.ToLocal(from).Date;
            DateTime end = Store.ToLocal(to);
            for (; tick <= end; tick = tick.AddSeconds(step))
            {
                double u = Store.ToUnix(tick.ToUniversalTime());
                if (u < from) continue;
                string t = tick.ToString(fmt, CultureInfo.CurrentCulture);
                if (step < 86400 && range > 86400 && tick.TimeOfDay == TimeSpan.Zero) t = tick.ToString("ddd d");
                var m = Measure(g, t, fSmall);
                float tx = X(c, u) - m.Width / 2f;
                if (tx < c.Plot.Left - 10 * s || tx + m.Width > c.Box.Right - 4 * s) continue;
                Draw(g, t, fSmall, Theme.Muted, tx, c.Plot.Bottom + 7 * s);
            }
        }

        void PaintLine(Graphics g, Chart c, Line l)
        {
            var d = l.Data;
            double gap = Math.Max(15, c.Bucket * 2.5); // longer than this means the PC was off or asleep
            Color col = l.Color(Theme);
            using (var pen = new Pen(col, 2 * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var band = new SolidBrush(Color.FromArgb(50, col)))
            using (var dot = new SolidBrush(col))
            {
                int i = 0;
                while (i < d.T.Count)
                {
                    int j = i;
                    while (j + 1 < d.T.Count && d.T[j + 1] - d.T[j] <= gap) j++;
                    int n = j - i + 1;
                    var mid = new PointF[n];
                    var edge = new PointF[2 * n];
                    for (int k = 0; k < n; k++)
                    {
                        float x = X(c, d.T[i + k]);
                        mid[k] = new PointF(x, Y(c, d.Avg[i + k]));
                        edge[k] = new PointF(x, Y(c, d.Max[i + k]));
                        edge[2 * n - 1 - k] = new PointF(x, Y(c, d.Min[i + k]));
                    }
                    if (n == 1) g.FillEllipse(dot, mid[0].X - 2 * s, mid[0].Y - 2 * s, 4 * s, 4 * s);
                    else
                    {
                        if (c.Bucket > 4) g.FillPolygon(band, edge);
                        g.DrawLines(pen, mid);
                    }
                    i = j + 1;
                }
            }
        }

        static int Nearest(List<double> t, double at, double within)
        {
            if (t.Count == 0) return -1;
            int i = t.BinarySearch(at);
            if (i < 0) i = ~i;
            if (i == t.Count || (i > 0 && at - t[i - 1] < t[i] - at)) i--;
            return Math.Abs(t[i] - at) <= within ? i : -1;
        }

        void PaintHover(Graphics g)
        {
            double at = from + (mouseX - hoverChart.Plot.Left) / (double)hoverChart.Plot.Width * range;
            foreach (var c in charts)
            {
                float x = X(c, at);
                using (var pen = new Pen(Theme.Muted)) g.DrawLine(pen, x, c.Plot.Top, x, c.Plot.Bottom);
                foreach (var l in c.Lines)
                {
                    int i = Nearest(l.Data.T, at, Math.Max(15, c.Bucket * 1.5));
                    if (i < 0) continue;
                    float px = X(c, l.Data.T[i]), py = Y(c, l.Data.Avg[i]);
                    using (var ring = new SolidBrush(Theme.Card)) g.FillEllipse(ring, px - 6 * s, py - 6 * s, 12 * s, 12 * s);
                    using (var b = new SolidBrush(l.Color(Theme))) g.FillEllipse(b, px - 4 * s, py - 4 * s, 8 * s, 8 * s);
                }
            }

            // One tooltip with every series of the chart under the pointer.
            var h = hoverChart;
            bool showPeak = h.Bucket > 4;
            string head = (range > 86400 ? Store.ToLocal(at).ToString("ddd d MMM, ") : "") + Store.ToLocal(at).ToString(range > 3600 ? "t" : "T");
            var rows = new List<string[]>();
            var cols = new List<Color>();
            string num = h.Title == "Network" || h.Title == "Disk" ? "0.0" : "0";
            foreach (var l in h.Lines)
            {
                int i = Nearest(l.Data.T, at, Math.Max(15, h.Bucket * 1.5));
                string val = i < 0 ? "–" : l.Data.Avg[i].ToString(num) + " " + h.Unit;
                string note = l.Name;
                if (i >= 0 && showPeak) note += ", peak " + l.Data.Max[i].ToString(num);
                rows.Add(new[] { val, note });
                cols.Add(l.Color(Theme));
            }
            float valW = 0, noteW = 0, line = 20 * s;
            foreach (var r in rows)
            {
                valW = Math.Max(valW, Measure(g, r[0], fBold).Width);
                noteW = Math.Max(noteW, Measure(g, r[1], fBody).Width);
            }
            float w = Math.Max(Measure(g, head, fBody).Width, 22 * s + valW + 10 * s + noteW) + 24 * s;
            float hgt = line * (rows.Count + 1) + 16 * s;
            float bx = mouseX + 14 * s;
            if (bx + w > Width - 8 * s) bx = mouseX - 14 * s - w;
            float by = Math.Max(4 * s, Math.Min(h.Plot.Top, Height - hgt - 4 * s));
            PaintCard(g, new RectangleF(bx, by, w, hgt));
            float ty = by + 8 * s;
            Draw(g, head, fBody, Theme.Muted, bx + 12 * s, ty);
            for (int i = 0; i < rows.Count; i++)
            {
                ty += line;
                using (var pen = new Pen(cols[i], 3 * s)) g.DrawLine(pen, bx + 12 * s, ty + 9 * s, bx + 26 * s, ty + 9 * s);
                Draw(g, rows[i][0], fBold, Theme.Text, bx + 34 * s, ty);
                Draw(g, rows[i][1], fBody, Theme.Muted, bx + 34 * s + valW + 10 * s, ty);
            }
        }
    }
}
