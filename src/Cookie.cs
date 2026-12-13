using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HotCookie
{
    /// <summary>Fun facts, some made from the recorded readings. Never reads browser cookies or other apps' data.</summary>
    static class Trivia
    {
        const double Day = 86400, Slice = 60;
        static int next;

        /// <summary>Total of an average-per-second reading over the last day, skipping gaps.</summary>
        static double Total(Store store, M metric)
        {
            double now = Store.ToUnix(DateTime.UtcNow), sum = 0;
            foreach (float f in store.Query(metric, now - Day, now, Slice).Avg) sum += f * Slice;
            return sum;
        }

        static float Peak(Store store, M metric)
        {
            double now = Store.ToUnix(DateTime.UtcNow);
            float max = float.NaN;
            foreach (float f in store.Query(metric, now - Day, now, Slice).Max) if (!(max >= f)) max = f;
            return max;
        }

        public static string Next(Store store)
        {
            var facts = new List<string>();
            facts.Add("How many browser cookies are on your PC? No idea. I never peek at your browser. The only cookie I can vouch for is me.");

            float cpu = Peak(store, M.cpu_temp_c), gpu = Peak(store, M.gpu_temp_c);
            bool useGpu = !(cpu >= gpu) && !float.IsNaN(gpu);
            float hot = useGpu ? gpu : cpu;
            if (!float.IsNaN(hot))
                facts.Add("Your " + (useGpu ? "GPU" : "CPU") + " peaked at " + hot.ToString("0") + " °C in the last 24 hours. Cookies bake at about 175 °C, so please keep using the oven.");

            double kwh = (Total(store, M.cpu_w) + Total(store, M.gpu_w)) / 3.6e6;
            if (kwh >= 0.1)
                facts.Add("Your CPU and GPU used about " + kwh.ToString("0.0") + " kWh in the last 24 hours. At roughly 1 kWh per oven batch, that's " +
                          (kwh < 0.95 ? "not quite one batch" : kwh < 1.5 ? "about one batch" : "about " + kwh.ToString("0") + " batches") + " of cookies.");

            facts.Add("Web cookies were invented in 1994 by Lou Montulli at Netscape. They contain no chocolate.");

            double gb = Total(store, M.net_down_mbps) / 8000;
            if (gb >= 0.1) facts.Add("You downloaded about " + gb.ToString("0.0") + " GB in the last 24 hours. Number of those bytes that were edible: 0.");

            facts.Add("The chocolate chip cookie came from Ruth Wakefield's Toll House Inn in Massachusetts in the 1930s.");
            facts.Add("Chocolate starts to melt at around 34 °C, so your graphics card is a terrible place to store it.");
            facts.Add("\"Cookie\" comes from the Dutch word \"koekje\", meaning little cake.");
            facts.Add("Web cookies are named after \"magic cookies\", an older programming term for a small token passed between programs.");
            return facts[next++ % facts.Count];
        }
    }

    /// <summary>A cookie in the toolbar. Each click takes a bite and tells a fact; the last bite makes it rain.</summary>
    sealed class CookieButton : Button
    {
        public const int BitesPerCookie = 6;
        readonly Bitmap cookie;
        int bites;

        public CookieButton(Icon icon)
        {
            using (var big = new Icon(icon, 64, 64)) cookie = big.ToBitmap();
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            AccessibleName = "Cookie. Press for a fun fact";
        }

        /// <summary>Returns true when that was the last bite.</summary>
        public bool Bite()
        {
            bites = (bites + 1) % BitesPerCookie;
            Invalidate();
            return bites == 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float d = Math.Min(Width, Height) * 0.82f, x = (Width - d) / 2, y = (Height - d) / 2;
            // Bites go clockwise from the one already in the artwork.
            using (var left = new Region(new RectangleF(x, y, d, d)))
            {
                for (int i = 1; i <= bites; i++)
                    using (var hole = new GraphicsPath())
                    {
                        double a = (-45 + i * 360.0 / BitesPerCookie) * Math.PI / 180;
                        float r = d * 0.27f, cx = x + d / 2 + (float)Math.Cos(a) * d * 0.4f, cy = y + d / 2 + (float)Math.Sin(a) * d * 0.4f;
                        hole.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
                        left.Exclude(hole);
                    }
                g.Clip = left;
                g.DrawImage(cookie, x, y, d, d);
                g.ResetClip();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) cookie.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Cookies falling over the charts for a few seconds.</summary>
    sealed class CookieRain : IDisposable
    {
        sealed class Crumb { public float X, Y, Speed, Size, Angle, Spin; }

        readonly Control target;
        readonly Bitmap cookie;
        readonly List<Crumb> crumbs = new List<Crumb>();
        readonly Random random = new Random();
        readonly Timer timer = new Timer { Interval = 33 };

        public CookieRain(Control target, Icon icon)
        {
            this.target = target;
            using (var big = new Icon(icon, 64, 64)) cookie = big.ToBitmap();
            timer.Tick += delegate { Step(); };
        }

        public void Start()
        {
            if (!SystemInformation.UIEffectsEnabled) return; // the user turned animations off
            crumbs.Clear();
            for (int i = 0; i < 45; i++)
                crumbs.Add(new Crumb
                {
                    X = (float)random.NextDouble() * target.Width, Y = -(float)random.NextDouble() * target.Height - 60,
                    Speed = 9 + 9 * (float)random.NextDouble(), Size = 24 + 36 * (float)random.NextDouble(),
                    Angle = random.Next(360), Spin = random.Next(-6, 7)
                });
            timer.Start();
        }

        void Step()
        {
            foreach (var c in crumbs) { c.Y += c.Speed * target.Height / 600f; c.Angle += c.Spin; }
            crumbs.RemoveAll(c => c.Y > target.Height + 60);
            if (crumbs.Count == 0 || !target.Visible) { crumbs.Clear(); timer.Stop(); }
            target.Invalidate();
        }

        public void Paint(Graphics g)
        {
            foreach (var c in crumbs)
            {
                var old = g.Save();
                g.TranslateTransform(c.X, c.Y);
                g.RotateTransform(c.Angle);
                g.DrawImage(cookie, -c.Size / 2, -c.Size / 2, c.Size, c.Size);
                g.Restore(old);
            }
        }

        public void Dispose() { timer.Dispose(); cookie.Dispose(); }
    }
}
