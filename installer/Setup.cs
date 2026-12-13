using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("HotCookie Setup")]
[assembly: AssemblyProduct("HotCookie")]

/// <summary>
/// Installs to Program Files\HotCookie, or removes it with /uninstall. Add /S for no windows.
/// With /S, /autostart also makes HotCookie start with Windows.
/// </summary>
static class Setup
{
    const string Name = "HotCookie", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Name;
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Name);
    static readonly string Exe = Path.Combine(Dir, Name + ".exe");
    static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Name + ".lnk");

    static bool Has(string[] args, string a) { return Array.FindIndex(args, x => x.Equals(a, StringComparison.OrdinalIgnoreCase)) >= 0; }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        bool silent = Has(args, "/S"), remove = Has(args, "/uninstall");
        try
        {
            if (remove)
            {
                if (!silent && MessageBox.Show("Remove HotCookie? Your recorded logs are kept.", Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 2;
                Uninstall();
                if (!silent) MessageBox.Show("HotCookie was removed. Your logs are still in\n%LOCALAPPDATA%\\HotCookie", Name);
                return 0;
            }
            if (silent) { Install(Has(args, "/autostart")); return 0; }
            bool autostart;
            if (!Ask(out autostart)) return 2;
            Install(autostart);
            // Explorer starts it as the signed-in user instead of passing on this setup's admin rights.
            Process.Start("explorer.exe", "\"" + Exe + "\"");
            return 0;
        }
        catch (Exception e)
        {
            if (!silent) MessageBox.Show("Setup could not finish:\n" + e.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static bool Ask(out bool autostart)
    {
        using (var f = new Form { Text = "HotCookie Setup", Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location), Font = new Font("Segoe UI", 9f), AutoScaleMode = AutoScaleMode.Font, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink })
        {
            var rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(16) };
            rows.Controls.Add(new Label { Text = "Install HotCookie", Font = new Font("Segoe UI Semibold", 13f), AutoSize = true, Margin = new Padding(3, 3, 3, 8) });
            rows.Controls.Add(new Label { Text = "Location: " + Dir, AutoSize = true, Margin = new Padding(3, 3, 3, 10) });
            var start = new CheckBox { Text = "Start with Windows (as administrator, which CPU temperature needs)", Checked = true, AutoSize = true, Margin = new Padding(3, 3, 3, 14) };
            rows.Controls.Add(start);
            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            var ok = new Button { Text = "Install", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            rows.Controls.Add(buttons);
            f.Controls.Add(rows);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            bool yes = f.ShowDialog() == DialogResult.OK;
            autostart = start.Checked;
            return yes;
        }
    }

    /// <summary>Stops the installed copy only; a portable copy elsewhere is left alone.</summary>
    static void StopInstalledCopy()
    {
        foreach (var p in Process.GetProcessesByName(Name))
        {
            string path;
            try { path = p.MainModule.FileName; } catch (Exception) { continue; }
            if (!path.Equals(Exe, StringComparison.OrdinalIgnoreCase)) continue;
            p.Kill();
            p.WaitForExit(10000);
        }
    }

    static void Install(bool autostart)
    {
        StopInstalledCopy();
        Directory.CreateDirectory(Dir);
        using (var zip = new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")))
            foreach (var entry in zip.Entries)
            {
                string to = Path.Combine(Dir, entry.FullName.Replace('/', '\\'));
                if (entry.Name == "") continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                entry.ExtractToFile(to, true);
            }
        string me = Assembly.GetExecutingAssembly().Location, uninstaller = Path.Combine(Dir, "uninstall.exe");
        if (!me.Equals(uninstaller, StringComparison.OrdinalIgnoreCase)) File.Copy(me, uninstaller, true);

        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = ((dynamic)shell).CreateShortcut(Shortcut);
        link.TargetPath = Exe;
        link.WorkingDirectory = Dir;
        link.Description = "Temperature and usage logger";
        link.Save();

        using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", Name);
            k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            k.SetValue("Publisher", "r-kouki");
            k.SetValue("DisplayIcon", Exe);
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /S");
            k.SetValue("URLInfoAbout", "https://github.com/r-kouki/HotCookie");
            k.SetValue("NoModify", 1);
            k.SetValue("NoRepair", 1);
        }
        if (autostart && Run("--autostart-on") != 0) throw new InvalidOperationException("HotCookie was installed, but starting with Windows could not be turned on.");
    }

    static int Run(string arg)
    {
        using (var p = Process.Start(new ProcessStartInfo(Exe, arg) { UseShellExecute = false }))
        {
            p.WaitForExit();
            return p.ExitCode;
        }
    }

    static void Uninstall()
    {
        StopInstalledCopy();
        if (File.Exists(Exe)) Run("--autostart-off");
        File.Delete(Shortcut);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        // This program runs from that folder, so a short-lived command removes it after we exit.
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Process.Start(new ProcessStartInfo(cmd, "/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + Dir + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
    }
}
