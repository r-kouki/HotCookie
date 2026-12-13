using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ThermalLog
{
    /// <summary>Column order of the log. Names double as CSV headers.</summary>
    enum M
    {
        cpu_temp_c, gpu_temp_c, ssd_temp_c,
        cpu_pct, gpu_pct, ram_pct,
        cpu_w, gpu_w,
        net_down_mbps, net_up_mbps,
        disk_read_mbs, disk_write_mbs,
        cpu_ghz, gpu_fan_pct, vram_pct
    }

    /// <summary>Reads every sensor. A sensor that cannot be read yields NaN, never a made-up value.</summary>
    sealed class Sensors
    {
        public static readonly int Count = Enum.GetValues(typeof(M)).Length;
        public static readonly string CpuLibrary =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lib", "LibreHardwareMonitorLib.dll");

        readonly PerformanceCounter cpuUse, cpuPerf, cpuFreq, cpuPower, diskRead, diskWrite;
        readonly GpuReader gpu = new GpuReader();
        readonly CpuTempReader cpuTemp = new CpuTempReader();
        readonly List<int> ssdDrives = new List<int>();
        readonly Dictionary<string, long[]> netLast = new Dictionary<string, long[]>();
        DateTime netTime;

        public string CpuTempProblem { get { return cpuTemp.Problem; } }

        public static bool IsAdmin
        {
            get
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public Sensors()
        {
            cpuUse = Counter("Processor Information", "% Processor Utility", "_Total");
            cpuPerf = Counter("Processor Information", "% Processor Performance", "_Total");
            cpuFreq = Counter("Processor Information", "Processor Frequency", "_Total");
            cpuPower = Counter("Energy Meter", "Power", "RAPL_Package0_PKG");
            diskRead = Counter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
            diskWrite = Counter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
            for (int i = 0; i < 16; i++)
                if (!float.IsNaN(DriveTemp(i))) ssdDrives.Add(i);
            ReadNetwork(new float[Count]);
        }

        static PerformanceCounter Counter(string category, string name, string instance)
        {
            try
            {
                var c = new PerformanceCounter(category, name, instance, true);
                c.NextValue(); // the first reading of a rate counter is always 0
                return c;
            }
            catch { return null; }
        }

        static float Next(PerformanceCounter c)
        {
            if (c == null) return float.NaN;
            try { return c.NextValue(); } catch { return float.NaN; }
        }

        public float[] Read()
        {
            var v = new float[Count];
            for (int i = 0; i < v.Length; i++) v[i] = float.NaN;

            v[(int)M.cpu_temp_c] = cpuTemp.Read();
            gpu.Read(v);
            foreach (int d in ssdDrives)
            {
                float t = DriveTemp(d);
                if (!float.IsNaN(t) && !(v[(int)M.ssd_temp_c] >= t)) v[(int)M.ssd_temp_c] = t;
            }

            float use = Next(cpuUse);
            v[(int)M.cpu_pct] = float.IsNaN(use) ? use : Math.Min(100f, use);
            v[(int)M.cpu_ghz] = Next(cpuFreq) * Next(cpuPerf) / 100f / 1000f;
            v[(int)M.cpu_w] = Next(cpuPower) / 1000f;
            v[(int)M.disk_read_mbs] = Next(diskRead) / 1e6f;
            v[(int)M.disk_write_mbs] = Next(diskWrite) / 1e6f;

            var mem = new MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref mem))
                v[(int)M.ram_pct] = 100f * (mem.ullTotalPhys - mem.ullAvailPhys) / mem.ullTotalPhys;

            ReadNetwork(v);
            return v;
        }

        /// <summary>Sums adapters that have a gateway, so virtual switches are not counted twice.</summary>
        void ReadNetwork(float[] v)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                double secs = (now - netTime).TotalSeconds;
                long down = 0, up = 0;
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    if (nic.GetIPProperties().GatewayAddresses.Count == 0) continue;
                    var s = nic.GetIPStatistics();
                    long[] last;
                    if (netLast.TryGetValue(nic.Id, out last))
                    {
                        down += Math.Max(0, s.BytesReceived - last[0]);
                        up += Math.Max(0, s.BytesSent - last[1]);
                    }
                    netLast[nic.Id] = new[] { s.BytesReceived, s.BytesSent };
                }
                if (netTime != DateTime.MinValue && secs > 0.1)
                {
                    v[(int)M.net_down_mbps] = (float)(down * 8 / 1e6 / secs);
                    v[(int)M.net_up_mbps] = (float)(up * 8 / 1e6 / secs);
                }
                netTime = now;
            }
            catch (NetworkInformationException) { }
        }

        public void Close() { cpuTemp.Close(); }

        // ---- NVMe drive temperature, through the standard Windows storage query (no admin needed) ----

        static float DriveTemp(int drive)
        {
            using (var h = CreateFile(@"\\.\PhysicalDrive" + drive, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return float.NaN;
                var query = new byte[12];
                query[0] = 52; // StorageDeviceTemperatureProperty
                var buf = new byte[512];
                int n;
                if (!DeviceIoControl(h, 0x2D1400, query, query.Length, buf, buf.Length, out n, IntPtr.Zero) || n < 28)
                    return float.NaN;
                if (BitConverter.ToUInt16(buf, 12) == 0) return float.NaN;
                short t = BitConverter.ToInt16(buf, 26);
                return t > 0 && t < 150 ? t : float.NaN;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                         ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] i, int il, byte[] o, int ol, out int n, IntPtr ov);
    }

    /// <summary>NVIDIA GPU through nvml.dll, which ships with the driver.</summary>
    sealed class GpuReader
    {
        IntPtr dev;
        bool ready;
        DateTime nextTry;

        public void Read(float[] v)
        {
            if (!ready)
            {
                if (DateTime.UtcNow < nextTry) return;
                nextTry = DateTime.UtcNow.AddSeconds(30);
                try { ready = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out dev) == 0; }
                catch (DllNotFoundException) { nextTry = DateTime.MaxValue; }
                catch (EntryPointNotFoundException) { nextTry = DateTime.MaxValue; }
                if (!ready) return;
            }
            uint x;
            if (nvmlDeviceGetTemperature(dev, 0, out x) != 0)
            {
                // Happens when the driver is updated or restarted: reconnect later.
                ready = false;
                nvmlShutdown();
                return;
            }
            v[(int)M.gpu_temp_c] = x;
            Util u;
            if (nvmlDeviceGetUtilizationRates(dev, out u) == 0) v[(int)M.gpu_pct] = u.gpu;
            if (nvmlDeviceGetPowerUsage(dev, out x) == 0) v[(int)M.gpu_w] = x / 1000f;
            if (nvmlDeviceGetFanSpeed(dev, out x) == 0) v[(int)M.gpu_fan_pct] = x;
            Mem m;
            if (nvmlDeviceGetMemoryInfo(dev, out m) == 0 && m.total > 0) v[(int)M.vram_pct] = 100f * m.used / m.total;
        }

        struct Util { public uint gpu, mem; }
        struct Mem { public ulong total, free, used; }
        [DllImport("nvml")] static extern int nvmlInit_v2();
        [DllImport("nvml")] static extern int nvmlShutdown();
        [DllImport("nvml")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr d);
        [DllImport("nvml")] static extern int nvmlDeviceGetTemperature(IntPtr d, int sensor, out uint t);
        [DllImport("nvml")] static extern int nvmlDeviceGetUtilizationRates(IntPtr d, out Util u);
        [DllImport("nvml")] static extern int nvmlDeviceGetPowerUsage(IntPtr d, out uint mw);
        [DllImport("nvml")] static extern int nvmlDeviceGetFanSpeed(IntPtr d, out uint pct);
        [DllImport("nvml")] static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out Mem m);
    }

    /// <summary>
    /// CPU package temperature. Windows has no built-in way to read it, so this uses
    /// LibreHardwareMonitorLib.dll from the lib folder when present, which needs admin rights.
    /// </summary>
    sealed class CpuTempReader
    {
        // The library's concrete classes are internal, so everything goes through its public interfaces.
        object computer, hardware, sensor;
        Type computerType;
        MethodInfo update;
        PropertyInfo value;
        public string Problem { get; private set; }

        public CpuTempReader()
        {
            if (!File.Exists(Sensors.CpuLibrary)) { Problem = "Sensor library not installed"; return; }
            using (var driver = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                if (driver == null) { Problem = "Needs the PawnIO driver (pawnio.eu)"; return; }
            if (!Sensors.IsAdmin) { Problem = "Needs administrator rights"; return; }
            try { Open(); }
            catch (Exception e)
            {
                if (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
                Problem = "Sensor error: " + e.Message;
            }
        }

        void Open()
        {
            string dir = Path.GetDirectoryName(Sensors.CpuLibrary);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs a)
            {
                string f = Path.Combine(dir, new AssemblyName(a.Name).Name + ".dll");
                return File.Exists(f) ? Assembly.LoadFrom(f) : null;
            };
            Assembly lib = Assembly.LoadFrom(Sensors.CpuLibrary);
            const string ns = "LibreHardwareMonitor.Hardware.";
            computerType = lib.GetType(ns + "Computer", true);
            Type iHardware = lib.GetType(ns + "IHardware", true), iSensor = lib.GetType(ns + "ISensor", true);
            update = iHardware.GetMethod("Update");
            value = iSensor.GetProperty("Value");
            PropertyInfo sensors = iHardware.GetProperty("Sensors"), type = iSensor.GetProperty("SensorType"), label = iSensor.GetProperty("Name");

            computer = Activator.CreateInstance(computerType);
            computerType.GetProperty("IsCpuEnabled").SetValue(computer, true);
            computerType.GetMethod("Open", Type.EmptyTypes).Invoke(computer, null);
            int best = 0;
            foreach (object hw in (IEnumerable)computerType.GetProperty("Hardware").GetValue(computer))
            {
                update.Invoke(hw, null);
                foreach (object s in (IEnumerable)sensors.GetValue(hw))
                {
                    if (type.GetValue(s).ToString() != "Temperature") continue;
                    string name = (string)label.GetValue(s);
                    // Intel reports "CPU Package"; AMD reports "Core (Tctl/Tdie)".
                    int rank = name == "CPU Package" ? 3 : name.Contains("Tdie") || name.Contains("Tctl") ? 2 : 1;
                    if (rank > best) { best = rank; sensor = s; hardware = hw; }
                }
            }
            if (best == 0) Problem = "No CPU sensor found";
        }

        public float Read()
        {
            if (sensor == null) return float.NaN;
            try
            {
                update.Invoke(hardware, null);
                var t = (float?)value.GetValue(sensor);
                bool ok = t.HasValue && t.Value > 0 && t.Value < 150;
                Problem = ok ? null : "Sensor driver gave no reading";
                return ok ? t.Value : float.NaN;
            }
            catch (Exception e) { Problem = "Sensor error: " + e.Message; return float.NaN; }
        }

        public void Close()
        {
            try { if (computer != null) computerType.GetMethod("Close", Type.EmptyTypes).Invoke(computer, null); } catch { }
        }
    }
}
