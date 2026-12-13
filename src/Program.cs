using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("HotCookie")]
[assembly: AssemblyProduct("HotCookie")]

namespace HotCookie
{
    static class Program
    {
        // Options: --tray start hidden, --wait wait for the previous copy to exit, --data <folder> use another log folder.
        [STAThread]
        static void Main(string[] args)
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Used by the installer.
            if (args.Length == 1 && args[0].StartsWith("--autostart-"))
            {
                try { Autostart.Set(args[0] == "--autostart-on"); }
                catch (Exception) { Environment.ExitCode = 1; }
                return;
            }

            string data = DefaultDataFolder(), id = "HotCookie";
            int d = Array.IndexOf(args, "--data");
            if (d >= 0 && d + 1 < args.Length)
            {
                data = Path.GetFullPath(args[d + 1]);
                id += "-" + data.ToLowerInvariant().GetHashCode();
            }

            using (var mutex = new Mutex(false, @"Local\" + id))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + id + "-show", out shared, Rules()))
            {
                bool mine;
                try { mine = mutex.WaitOne(Array.IndexOf(args, "--wait") >= 0 ? 15000 : 0); }
                catch (AbandonedMutexException) { mine = true; }
                if (!mine) { show.Set(); return; } // already running: bring that window up instead

                Store store;
                try { store = new Store(data); }
                catch (Exception e)
                {
                    MessageBox.Show("Can't open the log folder:\n" + data + "\n\n" + e.Message, "HotCookie");
                    return;
                }
                var recorder = new Recorder(store);
                using (var form = new MainForm(store, recorder, Array.IndexOf(args, "--tray") >= 0))
                {
                    var h = form.Handle; // created now so the wait callback can reach the UI thread
                    var reg = ThreadPool.RegisterWaitForSingleObject(show, delegate
                    {
                        try { form.BeginInvoke(new Action(form.Restore)); } catch (InvalidOperationException) { }
                    }, null, -1, false);
                    Application.Run(form);
                    reg.Unregister(null);
                }
                recorder.Stop();
                mutex.ReleaseMutex();
            }
        }

        static bool shared;

        /// <summary>Next to the app for a portable copy, in the user's profile when installed in Program Files.</summary>
        static string DefaultDataFolder()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\";
            return here.StartsWith(programs, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HotCookie", "data")
                : Path.Combine(here, "data");
        }

        /// <summary>Lets a normal launch signal a copy that runs as administrator under the same user.</summary>
        static System.Security.AccessControl.EventWaitHandleSecurity Rules()
        {
            var sec = new System.Security.AccessControl.EventWaitHandleSecurity();
            sec.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                WindowsIdentity.GetCurrent().User, System.Security.AccessControl.EventWaitHandleRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            return sec;
        }

        [DllImport("user32")] static extern bool SetProcessDPIAware();
    }

    /// <summary>Start with Windows: a Run entry normally, a scheduled task when admin rights are needed.</summary>
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "HotCookie";
        const string OldName = "ThermalLog"; // what version 1.0.0 was called

        static int SchTasks(string args)
        {
            using (var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        static bool HasRunEntry()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Name) != null;
        }

        public static bool Enabled { get { return HasRunEntry() || SchTasks("/query /tn " + Name) == 0; } }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                foreach (string n in new[] { Name, OldName })
                {
                    k.DeleteValue(n, false);
                    if (SchTasks("/query /tn " + n) == 0 && SchTasks("/delete /f /tn " + n) != 0)
                        throw new InvalidOperationException("Autostart was set up as administrator. Run HotCookie as administrator to change it.");
                }
                if (!on) return;
                if (!Sensors.IsAdmin) { k.SetValue(Name, "\"" + Application.ExecutablePath + "\" --tray"); return; }
            }
            string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><UserId>" + user + "</UserId></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"a\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>" +
                "<Actions Context=\"a\"><Exec><Command>" + SecurityElement.Escape(Application.ExecutablePath) + "</Command><Arguments>--tray</Arguments></Exec></Actions></Task>";
            string tmp = Path.GetTempFileName();
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                if (SchTasks("/create /f /tn " + Name + " /xml \"" + tmp + "\"") != 0)
                    throw new InvalidOperationException("Windows refused to create the startup task.");
            }
            finally { File.Delete(tmp); }
        }
    }

    sealed class MainForm : Form
    {
        readonly Store store;
        readonly Recorder recorder;
        readonly Dashboard dash;
        readonly FlowLayoutPanel bar;
        readonly Label status;
        readonly CheckBox autostart;
        readonly Button admin;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly CookieButton cookie;
        readonly CookieRain rain;
        readonly Label fact;
        readonly System.Windows.Forms.Timer factTimer;
        string typed = "";
        bool hidden, exiting, told, settingBox;

        public MainForm(Store store, Recorder recorder, bool startHidden)
        {
            this.store = store;
            this.recorder = recorder;
            hidden = startHidden;
            float s;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;

            Text = "HotCookie";
            Font = new Font("Segoe UI", 9f);
            Icon = LoadIcon();
            StartPosition = FormStartPosition.CenterScreen;
            var screen = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size((int)Math.Min(1280 * s, screen.Width * 0.92), (int)Math.Min(860 * s, screen.Height * 0.88));
            MinimumSize = new Size((int)Math.Min(1000 * s, screen.Width), (int)Math.Min(640 * s, screen.Height));

            dash = new Dashboard(store, recorder) { Dock = DockStyle.Fill };
            bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding((int)(13 * s), (int)(10 * s), (int)(13 * s), (int)(4 * s)) };

            var quarter = AddRange("15 min", 900, s);
            var hour = AddRange("1 h", 3600, s);
            AddRange("6 h", 6 * 3600, s);
            var day = AddRange("24 h", 24 * 3600, s);
            AddRange("7 days", 7 * 86400, s);

            var export = AddButton("Export CSV…", s);
            export.Margin = new Padding((int)(20 * s), 3, 3, 3);
            export.Click += delegate { Export(); };
            AddButton("Open log folder", s).Click += delegate { Process.Start("explorer.exe", "\"" + store.Folder + "\""); };
            admin = AddButton("Turn on CPU temperature", s);
            admin.Visible = false;
            admin.Click += delegate { RestartAsAdmin(); };

            autostart = new CheckBox { Text = "Start with Windows", AutoSize = true, Margin = new Padding((int)(14 * s), (int)(9 * s), 3, 3) };
            autostart.Checked = Autostart.Enabled;
            autostart.CheckedChanged += delegate { ToggleAutostart(); };
            bar.Controls.Add(autostart);
            status = new Label { AutoSize = true, Margin = new Padding((int)(14 * s), (int)(10 * s), 3, 3) };
            bar.Controls.Add(status);
            cookie = new CookieButton(Icon) { Size = new Size((int)(36 * s), (int)(36 * s)), Margin = new Padding((int)(8 * s), 0, 3, 0) };
            cookie.Click += delegate { EatCookie(); };
            bar.Controls.Add(cookie);

            fact = new Label { AutoSize = true, Visible = false, MaximumSize = new Size((int)(420 * s), 0), Padding = new Padding((int)(12 * s)), BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand };
            fact.Click += delegate { fact.Hide(); };
            factTimer = new System.Windows.Forms.Timer { Interval = 12000 };
            factTimer.Tick += delegate { factTimer.Stop(); fact.Hide(); };
            rain = new CookieRain(dash, Icon);
            dash.Overlay = rain.Paint;
            Controls.Add(fact);

            // Typing "cookie" anywhere in the window also makes it rain.
            KeyPreview = true;
            KeyPress += delegate(object o, KeyPressEventArgs e)
            {
                typed = (typed + char.ToLowerInvariant(e.KeyChar));
                if (typed.Length > 6) typed = typed.Substring(typed.Length - 6);
                if (typed == "cookie") { typed = ""; rain.Start(); }
            };

            Controls.Add(dash);
            Controls.Add(bar);
            // Open on a range the recorded history can fill, so a new install does not show an empty day.
            double age = Store.ToUnix(DateTime.UtcNow) - store.OldestTime();
            (age >= 3600 ? day : age >= 900 ? hour : quarter).Checked = true;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open HotCookie", null, delegate { Restore(); });
            menu.Items.Add("Stop logging and exit", null, delegate { exiting = true; Close(); });
            tray = new NotifyIcon { Icon = new Icon(Icon, SystemInformation.SmallIconSize), Text = "HotCookie", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Restore(); };

            timer = new System.Windows.Forms.Timer { Interval = 2000, Enabled = true };
            timer.Tick += delegate { Tick(); };
            SystemEvents.UserPreferenceChanged += ThemeChanged;
            ApplyTheme();
            Tick();
        }

        RadioButton AddRange(string name, double seconds, float s)
        {
            var b = new RadioButton { Text = name, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, AutoSize = true, Padding = new Padding((int)(6 * s), (int)(2 * s), (int)(6 * s), (int)(2 * s)) };
            b.CheckedChanged += delegate { if (b.Checked) dash.SetRange(seconds, name); };
            bar.Controls.Add(b);
            return b;
        }

        Button AddButton(string text, float s)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, AutoSize = true, Padding = new Padding((int)(6 * s), (int)(2 * s), (int)(6 * s), (int)(2 * s)) };
            bar.Controls.Add(b);
            return b;
        }

        void Tick()
        {
            float[] v = store.Latest();
            string tip = "HotCookie";
            if (v != null)
            {
                if (!float.IsNaN(v[(int)M.cpu_temp_c])) tip += "\nCPU " + v[(int)M.cpu_temp_c].ToString("0") + " °C";
                if (!float.IsNaN(v[(int)M.gpu_temp_c])) tip += "\nGPU " + v[(int)M.gpu_temp_c].ToString("0") + " °C";
                if (!float.IsNaN(v[(int)M.ssd_temp_c])) tip += "\nSSD " + v[(int)M.ssd_temp_c].ToString("0") + " °C";
            }
            tray.Text = tip;
            if (!Visible || WindowState == FormWindowState.Minimized) return;

            admin.Visible = !Sensors.IsAdmin && File.Exists(Sensors.CpuLibrary);
            double first = store.OldestTime();
            if (recorder.Error != null) status.Text = "Logging problem: " + recorder.Error;
            else if (double.IsNaN(first)) status.Text = "Starting…";
            else status.Text = "Logging every 2 s, history since " + Store.ToLocal(first).ToString("ddd d MMM, ") + Store.ToLocal(first).ToString("t");
            dash.Reload();
        }

        void EatCookie()
        {
            bool last = cookie.Bite();
            if (last) rain.Start();
            fact.Text = last ? "You ate the whole cookie! Fresh batch coming out of the oven…" : Trivia.Next(store);
            int x = cookie.Right - fact.PreferredSize.Width;
            fact.Location = new Point(Math.Max(bar.Padding.Left, Math.Min(x, ClientSize.Width - fact.PreferredSize.Width - bar.Padding.Left)), bar.Bottom);
            fact.Show();
            fact.BringToFront();
            factTimer.Stop();
            factTimer.Start();
        }

        void Export()
        {
            double from = dash.From, to = dash.To;
            using (var d = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "HotCookie " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { int n = store.Export(d.FileName, from, to); MessageBox.Show(this, "Saved " + n.ToString("#,0") + " readings.", "HotCookie"); }
                catch (Exception e) { MessageBox.Show(this, "Couldn't save the file: " + e.Message, "HotCookie"); }
            }
        }

        void ToggleAutostart()
        {
            if (settingBox) return;
            try { Autostart.Set(autostart.Checked); }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "HotCookie");
                settingBox = true;
                autostart.Checked = Autostart.Enabled;
                settingBox = false;
            }
        }

        void RestartAsAdmin()
        {
            try
            {
                string args = "--wait --data \"" + store.Folder + "\"";
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--data") < 0) args = "--wait";
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, args) { Verb = "runas", UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception) { return; } // the user said no to the Windows prompt
            exiting = true;
            Close();
        }

        public void Restore()
        {
            hidden = false;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            Tick();
        }

        protected override void SetVisibleCore(bool value) { base.SetVisibleCore(value && !hidden); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // The X button keeps logging in the tray; only Exit, sign-out or shutdown ends it.
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!told) tray.ShowBalloonTip(4000, "Still logging", "HotCookie keeps recording here. Right-click the icon to exit.", ToolTipIcon.Info);
                told = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= ThemeChanged;
            timer.Dispose();
            factTimer.Dispose();
            rain.Dispose();
            tray.Dispose();
            base.OnFormClosed(e);
            Application.ExitThread(); // also ends the app when the window was never shown
        }

        // ---- look ----

        void ThemeChanged(object o, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) ApplyTheme(); }

        void ApplyTheme()
        {
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = light is int && (int)light == 0;
            var t = dark ? Theme.Dark : Theme.Light;
            dash.Theme = t;
            BackColor = bar.BackColor = t.Page;
            ForeColor = t.Text;
            status.ForeColor = t.Muted;
            fact.BackColor = t.Card;
            fact.ForeColor = t.Text;
            foreach (Control c in bar.Controls)
            {
                var b = c as ButtonBase;
                if (b == null || b == autostart) continue;
                if (b == cookie) { b.BackColor = t.Page; b.FlatAppearance.MouseOverBackColor = b.FlatAppearance.MouseDownBackColor = t.Page; continue; }
                b.BackColor = t.Card;
                b.ForeColor = t.Text;
                b.FlatAppearance.BorderColor = t.Border;
                b.FlatAppearance.MouseOverBackColor = t.Border;
                b.FlatAppearance.CheckedBackColor = dark ? Color.FromArgb(0x1b, 0x3f, 0x68) : Color.FromArgb(0xcc, 0xe3, 0xfd);
            }
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref on, 4); // dark title bar
            dash.Invalidate();
        }

        static Icon LoadIcon()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("cookie.ico")) return new Icon(s);
        }

        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    }
}
