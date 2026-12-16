using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class Installer : Form
{
    const string AppFile = "Forever Pool Companion.exe";
    const string EngineFile = "Companion.exe";
    const string StartupName = "Forever Pool Companion";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly CheckBox startup = new CheckBox { Text = "Start Forever Pool when I sign in", Checked = true, AutoSize = true };
    readonly Button install = new Button { Text = "Install", AutoSize = true };
    readonly Label status = new Label { AutoSize = true };
    bool installing;
    string launch;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Installer());
    }

    Installer()
    {
        Text = "Forever Pool Companion Setup";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(460, 224);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Font = SystemFonts.MessageBoxFont;
        var layout = new FlowLayoutPanel
        {
            Padding = new Padding(20), Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        var title = new Label { Text = "Install Forever Pool Companion", AutoSize = true,
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold), Margin = new Padding(0, 0, 0, 10) };
        layout.Controls.Add(title);
        layout.Controls.Add(new Label
        {
            Text = "Set up the Windows companion for the Stood In Fire dashboard.",
            AutoSize = true, Margin = new Padding(0, 0, 0, 14)
        });
        layout.Controls.Add(startup);
        install.Margin = new Padding(0, 12, 0, 8);
        layout.Controls.Add(install);
        status.MaximumSize = new Size(410, 0);
        layout.Controls.Add(status);
        Controls.Add(layout);
        AcceptButton = install;
        install.Click += async delegate
        {
            if (launch != null)
            {
                try { Process.Start(launch); Close(); }
                catch (Exception error) { status.Text = error.Message; }
                return;
            }
            installing = true;
            install.Enabled = startup.Enabled = false;
            status.Text = "Installing…";
            var startOnSignIn = startup.Checked;
            try
            {
                launch = await Task.Run(() => Install(startOnSignIn));
                status.Text = "Installed. Open Forever Pool Companion from the Start menu.";
                install.Text = "Open Forever Pool";
                install.Enabled = true;
            }
            catch (Exception error)
            {
                status.Text = error.Message;
                install.Enabled = startup.Enabled = true;
            }
            finally { installing = false; }
        };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = installing; };
    }

    static string Install(bool startOnSignIn)
    {
        int session;
        using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppFile)))
        {
            using (process)
                if (process.SessionId == session)
                    throw new InvalidOperationException("Exit Forever Pool Companion from its tray icon, then click Install again.");
        }

        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        var executable = InstallFiles(programs);
        CreateShortcut(executable);
        using (var registry = Registry.CurrentUser.CreateSubKey(RunKey))
            SetStartup(registry, executable, startOnSignIn);
        return executable;
    }

    static void SetStartup(RegistryKey registry, string executable, bool startOnSignIn)
    {
        if (startOnSignIn) registry.SetValue(StartupName, "\"" + executable + "\" --startup", RegistryValueKind.String);
        else registry.DeleteValue(StartupName, false);
    }

    static string InstallFiles(string programs)
    {
        var target = Path.Combine(programs, "Forever Pool Companion");
        if (Directory.Exists(target) && !File.Exists(Path.Combine(target, AppFile)))
            throw new InvalidOperationException("The Forever Pool Companion installation folder already exists. Move it before installing.");
        var key = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(programs, "Forever Pool setup " + key);
        var previous = Path.Combine(programs, "Forever Pool previous " + key);
        Directory.CreateDirectory(Path.Combine(stage, "engine"));
        try
        {
            Extract("ForeverPool.App", Path.Combine(stage, AppFile));
            Extract("ForeverPool.Engine", Path.Combine(stage, "engine", EngineFile));
            Extract("ForeverPool.Dashboard", Path.Combine(stage, "dashboard-url.txt"));
            if (Directory.Exists(target)) Directory.Move(target, previous);
            try { Directory.Move(stage, target); }
            catch
            {
                if (Directory.Exists(previous)) Directory.Move(previous, target);
                throw;
            }
            if (Directory.Exists(previous)) Directory.Delete(previous, true);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }

        return Path.Combine(target, AppFile);
    }

    static void Extract(string resource, string destination)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        using (var output = File.Create(destination))
            input.CopyTo(output);
    }

    static void CreateShortcut(string executable)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Forever Pool Companion.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = executable;
        link.WorkingDirectory = Path.GetDirectoryName(executable);
        link.Save();
    }
}
