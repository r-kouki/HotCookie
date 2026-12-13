using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace ThermalLog
{
    /// <summary>One series reduced to time buckets, ready to draw.</summary>
    sealed class Series
    {
        public readonly List<double> T = new List<double>();
        public readonly List<float> Avg = new List<float>(), Min = new List<float>(), Max = new List<float>();
    }

    /// <summary>The last 7 days in memory, backed by one CSV file per day on disk.</summary>
    sealed class Store
    {
        public const int KeepDaysInMemory = 7, KeepDaysOnDisk = 30;
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public readonly string Folder;
        readonly object gate = new object();
        readonly List<double> times = new List<double>();
        readonly List<float>[] cols = new List<float>[Sensors.Count];
        DateTime lastCleanup;
        public string WriteError { get; private set; }

        public static double ToUnix(DateTime utc) { return (utc - Epoch).TotalSeconds; }
        public static DateTime ToLocal(double unix) { return Epoch.AddSeconds(unix).ToLocalTime(); }

        public Store(string folder)
        {
            Folder = folder;
            for (int i = 0; i < cols.Length; i++) cols[i] = new List<float>();
            Directory.CreateDirectory(folder);
            Load();
        }

        static string Header()
        {
            return "time,unix," + string.Join(",", Enum.GetNames(typeof(M)));
        }

        static string Row(double t, Func<int, float> get)
        {
            var sb = new StringBuilder(ToLocal(t).ToString("yyyy-MM-dd HH:mm:ss", Inv));
            sb.Append(',').Append(t.ToString("0.0", Inv));
            for (int i = 0; i < Sensors.Count; i++)
            {
                float f = get(i);
                sb.Append(',');
                if (!float.IsNaN(f)) sb.Append(f.ToString("0.##", Inv));
            }
            return sb.ToString();
        }

        void Load()
        {
            double cutoff = ToUnix(DateTime.UtcNow.AddDays(-KeepDaysInMemory));
            var files = Directory.GetFiles(Folder, "log-*.csv");
            Array.Sort(files, StringComparer.Ordinal);
            string oldest = "log-" + DateTime.Now.AddDays(-KeepDaysInMemory - 1).ToString("yyyy-MM-dd", Inv);
            foreach (string file in files)
            {
                if (string.CompareOrdinal(Path.GetFileName(file), oldest) < 0) continue;
                try
                {
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var r = new StreamReader(fs))
                    {
                        string line = r.ReadLine();
                        if (line == null) continue;
                        // Match columns by name so older logs still load if columns change.
                        string[] head = line.Split(',');
                        int[] map = new int[Sensors.Count];
                        for (int i = 0; i < map.Length; i++) map[i] = Array.IndexOf(head, ((M)i).ToString());
                        while ((line = r.ReadLine()) != null)
                        {
                            string[] p = line.Split(',');
                            double t;
                            // A power cut can leave a half-written row: skip it.
                            if (p.Length != head.Length || !double.TryParse(p[1], NumberStyles.Float, Inv, out t)) continue;
                            if (t < cutoff || (times.Count > 0 && t <= times[times.Count - 1])) continue;
                            times.Add(t);
                            for (int i = 0; i < map.Length; i++)
                            {
                                float f;
                                bool ok = map[i] >= 0 && float.TryParse(p[map[i]], NumberStyles.Float, Inv, out f);
                                cols[i].Add(ok ? float.Parse(p[map[i]], Inv) : float.NaN);
                            }
                        }
                    }
                }
                catch (IOException) { }
            }
        }

        public void Add(DateTime utc, float[] v)
        {
            double t = ToUnix(utc);
            lock (gate)
            {
                // If the clock was set back, drop the newer points so time stays in order on screen.
                int keep = LowerBound(t);
                if (keep < times.Count) Cut(keep, times.Count - keep);
                times.Add(t);
                for (int i = 0; i < cols.Length; i++) cols[i].Add(v[i]);
                int old = LowerBound(t - KeepDaysInMemory * 86400.0);
                if (old > 2000) Cut(0, old);
            }
            try
            {
                string file = Path.Combine(Folder, "log-" + utc.ToLocalTime().ToString("yyyy-MM-dd", Inv) + ".csv");
                bool fresh = !File.Exists(file);
                using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    if (fresh) w.WriteLine(Header());
                    w.WriteLine(Row(t, delegate(int i) { return v[i]; }));
                }
                WriteError = null;
                if ((DateTime.UtcNow - lastCleanup).TotalHours > 6) { lastCleanup = DateTime.UtcNow; DeleteOldLogs(); }
            }
            catch (IOException e) { WriteError = e.Message; }
            catch (UnauthorizedAccessException e) { WriteError = e.Message; }
        }

        void Cut(int start, int n)
        {
            times.RemoveRange(start, n);
            foreach (var c in cols) c.RemoveRange(start, n);
        }

        void DeleteOldLogs()
        {
            string oldest = "log-" + DateTime.Now.AddDays(-KeepDaysOnDisk).ToString("yyyy-MM-dd", Inv) + ".csv";
            foreach (string f in Directory.GetFiles(Folder, "log-????-??-??.csv"))
                if (string.CompareOrdinal(Path.GetFileName(f), oldest) < 0) File.Delete(f);
        }

        int LowerBound(double t)
        {
            int i = times.BinarySearch(t);
            return i < 0 ? ~i : i;
        }

        public Series Query(M metric, double from, double to, double bucket)
        {
            var s = new Series();
            var col = cols[(int)metric];
            lock (gate)
            {
                double cur = double.NaN, sumT = 0, sum = 0;
                float min = 0, max = 0;
                int n = 0;
                for (int i = LowerBound(from); i < times.Count && times[i] <= to; i++)
                {
                    float f = col[i];
                    if (float.IsNaN(f)) continue;
                    // Buckets sit on absolute time so the drawn shape does not shimmer as it scrolls.
                    double b = Math.Floor(times[i] / bucket);
                    if (b != cur && n > 0) { s.T.Add(sumT / n); s.Avg.Add((float)(sum / n)); s.Min.Add(min); s.Max.Add(max); n = 0; }
                    if (n == 0) { cur = b; sumT = sum = 0; min = max = f; }
                    n++; sumT += times[i]; sum += f;
                    if (f < min) min = f;
                    if (f > max) max = f;
                }
                if (n > 0) { s.T.Add(sumT / n); s.Avg.Add((float)(sum / n)); s.Min.Add(min); s.Max.Add(max); }
            }
            return s;
        }

        /// <summary>Returns the newest reading, or null when it is stale.</summary>
        public float[] Latest()
        {
            lock (gate)
            {
                int n = times.Count;
                if (n == 0 || ToUnix(DateTime.UtcNow) - times[n - 1] > 15) return null;
                var v = new float[cols.Length];
                for (int i = 0; i < v.Length; i++) v[i] = cols[i][n - 1];
                return v;
            }
        }

        public double OldestTime()
        {
            lock (gate) return times.Count > 0 ? times[0] : double.NaN;
        }

        public int Export(string path, double from, double to)
        {
            var rows = new List<string>();
            lock (gate)
            {
                for (int i = LowerBound(from); i < times.Count && times[i] <= to; i++)
                {
                    int k = i;
                    rows.Add(Row(times[i], delegate(int c) { return cols[c][k]; }));
                }
            }
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                w.WriteLine(Header());
                foreach (string r in rows) w.WriteLine(r);
            }
            return rows.Count;
        }
    }

    /// <summary>Samples the sensors on a background thread for as long as the app runs.</summary>
    sealed class Recorder
    {
        public const int IntervalMs = 2000;
        readonly Store store;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Thread thread;
        volatile string cpuTempProblem;
        volatile string error;

        public string CpuTempProblem { get { return cpuTempProblem; } }
        public string Error { get { return error ?? store.WriteError; } }

        public Recorder(Store s)
        {
            store = s;
            thread = new Thread(Run) { IsBackground = true, Name = "Recorder" };
            thread.Start();
        }

        void Run()
        {
            Sensors sensors;
            try { sensors = new Sensors(); }
            catch (Exception e) { error = e.Message; return; }
            while (!stop.WaitOne(IntervalMs - (int)(DateTime.UtcNow.Ticks / 10000 % IntervalMs)))
            {
                try
                {
                    float[] v = sensors.Read();
                    cpuTempProblem = sensors.CpuTempProblem;
                    store.Add(DateTime.UtcNow, v);
                    error = null;
                }
                catch (Exception e) { error = e.Message; } // keep recording; the window shows the message
            }
            sensors.Close();
        }

        public void Stop() { stop.Set(); thread.Join(3000); }
    }
}
