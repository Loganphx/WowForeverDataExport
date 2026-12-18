using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

sealed class CompanionWindow : Form
{
    readonly TextBox server = new TextBox { Text = "http://127.0.0.1:5087" };
    readonly TextBox guild = new TextBox { Text = "Stood In Fire" };
    readonly ComboBox character = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox guid = new TextBox { ReadOnly = true };
    readonly TextBox wowFolder = new TextBox();
    readonly ComboBox exports = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox token = new TextBox { UseSystemPasswordChar = true };
    readonly TextBox guildCharacter = new TextBox();
    readonly CheckBox[] categories = {
        Category("Bags"), Category("Bank"), Category("Gold"), Category("XP"),
        Category("Professions"), Category("Equipment"), Category("Reputations"), Category("Quests"),
        Category("Recipes"), Category("Market"), Category("Auction"), Category("Presence"), Category("Loot"), Category("Travel")
    };
    readonly TextBox output = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    readonly CheckBox hostedTravel = Category("Share exact travel with guild");
    readonly Button guildDashboard = new Button { Text = "Open guild dashboard", AutoSize = true };
    readonly Button dashboard = new Button { Text = "Open local dashboard", AutoSize = true };
    readonly Button stop = new Button { Text = "Stop sync", AutoSize = true, Enabled = false };
    readonly TableLayoutPanel settings = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Top };
    readonly FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
    readonly NotifyIcon tray = new NotifyIcon { Text = "Forever Pool Companion" };
    readonly string portableEngine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine", "Companion.exe");
    readonly bool hostedOnly = !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local-api", "ForeverPool.dll"));
    readonly string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Companion.dll");
    readonly string dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    ExportIdentity identity;
    readonly string profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ForeverPool", "local-sync.json");
    readonly string guildProfilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ForeverPool", "guild-sync.json");
    Process localServer;
    Process worker;
    bool busy;
    bool quitting;

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var atSignIn = args.Contains("--startup", StringComparer.Ordinal);
        bool first;
        using (var instance = new Mutex(true, @"Local\ForeverPoolCompanion", out first))
        {
            if (first) Application.Run(new CompanionWindow(atSignIn));
            else if (!atSignIn) MessageBox.Show("Forever Pool is already running. Look for it in the Windows notification area.",
                "Forever Pool Companion", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    CompanionWindow(bool atSignIn)
    {
        Text = "Forever Pool Companion";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        tray.Icon = Icon;
        ClientSize = new Size(820, 530);
        MinimumSize = new Size(665, 450);
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont;
        Padding = new Padding(14);
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        if (!hostedOnly)
        {
            Row("API address", server);
            Row("Guild", guild);
            Row("Access token", token);
            Row("Guild character (optional)", guildCharacter);
            Row("Character", character);
            var load = new Button { Text = "Load characters", AutoSize = true };
            load.Click += async delegate { await LoadCharacters(); };
            settings.Controls.Add(load, 2, settings.RowCount - 1);
            foreach (var field in new[] { server, guild, token })
                field.TextChanged += delegate { character.Items.Clear(); };
        }

        Row("WoW folder", wowFolder);
        var folderButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += async delegate
        {
            using (var dialog = new FolderBrowserDialog { Description = "Choose World of Warcraft or its _forever_ folder",
                ShowNewFolderButton = false, SelectedPath = wowFolder.Text.Trim() })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                wowFolder.Text = dialog.SelectedPath;
                await ScanWowFolder();
            }
        };
        var scan = new Button { Text = "Scan", AutoSize = true };
        scan.Click += async delegate { await ScanWowFolder(); };
        folderButtons.Controls.AddRange(new Control[] { browse, scan });
        settings.Controls.Add(folderButtons, 2, settings.RowCount - 1);
        wowFolder.TextChanged += delegate { ClearExports(); };
        wowFolder.KeyDown += async delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await ScanWowFolder();
        };
        if (!hostedOnly)
        {
            Row("Saved character", exports);
            exports.SelectionChangeCommitted += async delegate { await LoadSelectedExport(); };
            Row("Player GUID", guid);
        }
        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        choices.Controls.AddRange(categories);
        if (hostedOnly) categories.Single(box => box.Text == "Travel").Visible = false;
        Row("Share categories", choices);
        settings.SetColumnSpan(choices, 2);
        Row("Guild location", hostedTravel);

        if (!hostedOnly)
        {
            AddAction("Preview", "preview");
            AddAction("Enable sharing", "enable");
            AddAction("Start sync", "sync");
            AddAction("Revoke sharing", "revoke");
        }
        var local = new Button { Text = "Auto sync all", AutoSize = true };
        local.Click += async delegate { await RunLocalAuto(); };
        if (!hostedOnly) actions.Controls.Add(local);
        var guildSync = new Button { Text = "Start guild sync", AutoSize = true };
        guildSync.Click += async delegate { await RunGuildSync(false); };
        actions.Controls.Add(guildSync);
        var guildRevoke = new Button { Text = "Revoke guild data", AutoSize = true };
        guildRevoke.Click += async delegate { await RevokeGuildData(); };
        actions.Controls.Add(guildRevoke);
        var revokeLocal = new Button { Text = "Revoke local data", AutoSize = true };
        revokeLocal.Click += async delegate
        {
            var selected = categories.Where(box => box.Checked).Select(box => box.Text.ToLowerInvariant()).ToArray();
            if (selected.Length == 0 || localServer == null || localServer.HasExited)
            {
                Append("Start local sync once and select the categories to revoke.");
                return;
            }
            if (MessageBox.Show(this, "Remove selected categories for the discovered local characters?",
                "Revoke local data", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            SetBusy(true, false);
            try { await RunWorker("local-revoke", new[] { wowFolder.Text.Trim(), guild.Text.Trim() }, selected); }
            catch (Exception e) { if (!quitting) Append(e.Message); }
            finally { if (!quitting) SetBusy(false, false); }
        };
        if (!hostedOnly) actions.Controls.Add(revokeLocal);
        dashboard.Click += delegate
        {
            try { Process.Start("http://127.0.0.1:5089/"); }
            catch (Exception e) { Append(e.Message); }
        };
        if (!hostedOnly) actions.Controls.Add(dashboard);
        stop.Click += delegate { PauseSync(); };
        actions.Controls.Add(stop);
        output.Dock = DockStyle.Fill;
        output.Font = new Font(FontFamily.GenericMonospace, 9);
        if (hostedOnly)
        {
            var bundledAddress = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dashboard-url.txt");
            server.Text = File.Exists(bundledAddress) ? File.ReadAllText(bundledAddress).Trim() :
                "https://stood-in-fire-pool.onrender.com";
        }
        output.Text = (hostedOnly
            ? "Click Start guild sync once your WoW folder is filled in. Review what you want to share, then confirm."
            : "Choose Auto sync all for this PC, or enter the hosted dashboard address and invite token for guild sync.")
            + Environment.NewLine;
        Controls.Add(output);
        Controls.Add(actions);
        Controls.Add(settings);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Forever Pool", null, delegate { RestoreWindow(); });
        menu.Items.Add("Stop sync", null, delegate { if (stop.Enabled) PauseSync(); });
        menu.Items.Add("Exit", null, delegate { Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { RestoreWindow(); };
        Resize += delegate
        {
            if (WindowState == FormWindowState.Minimized)
            {
                tray.Visible = true;
                Hide();
            }
        };
        Shown += async delegate
        {
            if (atSignIn && File.Exists(guildProfilePath)) WindowState = FormWindowState.Minimized;
            if (!await RestoreGuildProfile() && !hostedOnly) await RestoreLocalProfile();
            if (!quitting && string.IsNullOrWhiteSpace(wowFolder.Text)) FillWowFolder();
        };
        FormClosing += delegate
        {
            quitting = true;
            StopWorker();
            if (localServer != null)
            {
                if (!localServer.HasExited) localServer.Kill();
                localServer.Dispose();
            }
            tray.Visible = false;
            tray.Dispose();
        };
    }

    async Task RestoreLocalProfile()
    {
        categories.Single(box => box.Text == "Travel").Checked = true;
        try
        {
            if (!File.Exists(profilePath)) return;
            var profile = json.Deserialize<LocalProfile>(File.ReadAllText(profilePath));
            wowFolder.Text = profile.Folder;
            guild.Text = profile.Guild;
            foreach (var choice in categories)
                choice.Checked = profile.Categories.Contains(choice.Text.ToLowerInvariant()) ||
                    (choice.Text == "Travel" && !profile.TravelConfigured);
            if (profile.Resume) await RunLocalAuto();
        }
        catch (Exception e) { if (!quitting) Append(e.Message); }
    }

    async Task<bool> RestoreGuildProfile()
    {
        if (!File.Exists(guildProfilePath)) return false;
        try
        {
            var profile = json.Deserialize<GuildProfile>(File.ReadAllText(guildProfilePath));
            wowFolder.Text = profile.Folder;
            RestoreGuildCategories(profile.Categories);
            if (hostedOnly)
            {
                if (!string.Equals((profile.Address ?? "").TrimEnd('/'), server.Text.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(guild.Text, profile.Guild, StringComparison.OrdinalIgnoreCase))
                {
                    Append("Your existing profile uses another dashboard. Click Start guild sync to review sharing with this guild.");
                    return true;
                }
            }
            else
            {
                server.Text = profile.Address;
                guild.Text = profile.Guild;
            }
            guildCharacter.Text = profile.CharacterName ?? "";
            token.Text = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(profile.ProtectedToken), null, DataProtectionScope.CurrentUser));
            if (profile.Resume) await RunGuildSync(true);
        }
        catch (Exception error) { if (!quitting) Append("Guild profile: " + error.Message); }
        return true;
    }

    string[] GuildSettings(bool requireToken = true)
    {
        Uri origin;
        if (!Uri.TryCreate(server.Text.Trim(), UriKind.Absolute, out origin) ||
            origin.Scheme != "https" || origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0 || string.IsNullOrWhiteSpace(guild.Text))
            throw new InvalidOperationException(hostedOnly ? "The companion's guild dashboard address is invalid." :
                "Enter the HTTPS guild dashboard address and guild name.");
        if (requireToken && string.IsNullOrWhiteSpace(token.Text))
            throw new InvalidOperationException(hostedOnly ? "Start guild sync first to set up uploads." :
                "Enter your member upload token.");
        return new[] { wowFolder.Text.Trim(), guild.Text.Trim(), origin.GetLeftPart(UriPartial.Authority) };
    }

    async Task RunGuildSync(bool resume)
    {
        if (busy) return;
        var selected = GuildCategories();
        SetBusy(true, false);
        try
        {
            var settings = GuildSettings(resume || !hostedOnly);
            if (selected.Length == 0) throw new InvalidOperationException("Choose the categories to share.");
            FindExports(settings[0]);
            if (!resume)
            {
                output.Clear();
                Append("Preparing a summary of the selected character data...");
                var previewFile = Path.Combine(Path.GetTempPath(), "ForeverPool-review-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    var clock = Stopwatch.StartNew();
                    if (await RunWorker("guild-review", settings, selected, previewFile) != 0 || quitting) return;
                    Append("Trace sync: preview ready in " + clock.ElapsedMilliseconds + " ms");
                    if (!ConfirmGuildReview(settings, selected, previewFile)) return;
                }
                finally
                {
                    try { if (File.Exists(previewFile)) File.Delete(previewFile); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (hostedOnly && string.IsNullOrWhiteSpace(token.Text))
                {
                    Append("Setting up guild uploads...");
                    await EnrollForGuildSync(settings, selected);
                    if (quitting) return;
                }
                var protectedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(token.Text.Trim()), null,
                    DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(guildProfilePath));
                File.WriteAllText(guildProfilePath, json.Serialize(new GuildProfile
                {
                    Folder = settings[0], Guild = settings[1], Address = settings[2], Categories = selected,
                    ProtectedToken = Convert.ToBase64String(protectedToken), Resume = true, CharacterName = guildCharacter.Text.Trim()
                }));
            }

            stop.Enabled = true;
            Append("Guild sync target: " + settings[2]);
            await RunWorker("guild-auto", settings, selected);
        }
        catch (Exception error) { if (!quitting) Append(error.Message); }
        finally { if (!quitting) SetBusy(false, false); }
    }

    bool ConfirmGuildReview(string[] fields, string[] selected, string previewFile)
    {
        using (var dialog = new Form { Text = "Confirm guild sync", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(505, 245), Font = Font, Padding = new Padding(12) })
        {
            var location = selected.Contains("travel") ? "\r\n\r\nExact travel includes your character's in-game map and coordinates." : "";
            var message = new Label { Dock = DockStyle.Fill, Text = "Share the selected categories with " + fields[1] +
                " at " + fields[2] + "?\r\n\r\nYour character and category summary is in the companion window. " +
                "Open the full export to inspect the actual payload. The public dashboard displays shared roster, progression, recipes, prices and pooled loot." + location };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var confirm = new Button { Text = "Start sharing", AutoSize = true, DialogResult = DialogResult.Yes };
            var view = new Button { Text = "View full export", AutoSize = true };
            view.Click += delegate
            {
                try { Process.Start("notepad.exe", QuoteArgument(previewFile)); }
                catch (Exception error) { MessageBox.Show(dialog, error.Message, "Could not open preview"); }
            };
            buttons.Controls.AddRange(new Control[] { confirm, cancel, view });
            dialog.Controls.Add(message);
            dialog.Controls.Add(buttons);
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(this) == DialogResult.Yes;
        }
    }

    async Task EnrollForGuildSync(string[] fields, string[] selected)
    {
        var start = CreateWorker(new[] { "guild-enroll" }.Concat(fields).Concat(selected));
        using (var process = Process.Start(start))
        {
            worker = process;
            try
            {
                process.StandardInput.Close();
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                await Task.Run(() => process.WaitForExit());
                if (quitting) return;
                if (process.ExitCode != 0)
                {
                    var failure = (await stderr).Trim();
                    throw new InvalidOperationException(string.IsNullOrEmpty(failure) ?
                        "Guild upload setup failed. Try starting guild sync again." : failure);
                }
                token.Text = (await stdout).Trim();
            }
            finally { worker = null; }
        }
    }

    async Task RevokeGuildData()
    {
        if (busy) return;
        var selected = GuildCategories();
        if (selected.Length == 0) { Append("Select the guild categories to revoke."); return; }
        SetBusy(true, false);
        try
        {
            var settings = GuildSettings();
            if (MessageBox.Show(this, "Remove the selected categories for all of your characters on " + settings[2] + "?",
                "Revoke guild data", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            await RunWorker("guild-revoke", settings, selected);
        }
        catch (Exception error) { if (!quitting) Append(error.Message); }
        finally { if (!quitting) SetBusy(false, false); }
    }

    sealed class GuildProfile
    {
        public string Folder { get; set; }
        public string Guild { get; set; }
        public string Address { get; set; }
        public string[] Categories { get; set; }
        public string ProtectedToken { get; set; }
        public string CharacterName { get; set; }
        public bool Resume { get; set; }
    }

    async Task RunLocalAuto()
    {
        if (busy) return;
        var folder = wowFolder.Text.Trim();
        var guildName = guild.Text.Trim();
        var selected = categories.Where(box => box.Checked).Select(box => box.Text.ToLowerInvariant()).ToArray();
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(guildName) || selected.Length == 0)
        {
            Append("Choose your WoW folder and at least one category.");
            return;
        }

        SetBusy(true, true);
        try
        {
            FindExports(folder);
            var serverFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local-api");
            var serverDll = Path.Combine(serverFolder, "ForeverPool.dll");
            if (localServer == null || localServer.HasExited)
            {
                if (localServer != null) localServer.Dispose();
                var start = new ProcessStartInfo(dotnet, QuoteArgument(serverDll))
                {
                    WorkingDirectory = serverFolder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                start.EnvironmentVariables["LocalAuto"] = "true";
                start.EnvironmentVariables["LocalPort"] = "5089";
                start.EnvironmentVariables["Logging__LogLevel__Default"] = "Warning";
                start.EnvironmentVariables["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
                start.EnvironmentVariables["LocalGuild"] = guildName;
                localServer = Process.Start(start);
                localServer.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { Post(e.Data); };
                localServer.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { Post(e.Data); };
                localServer.BeginErrorReadLine();
                localServer.BeginOutputReadLine();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(profilePath));
            File.WriteAllText(profilePath, json.Serialize(new LocalProfile {
                Folder = folder, Guild = guildName, Categories = selected, Resume = true, TravelConfigured = true
            }));
            Append("Local dashboard: http://127.0.0.1:5089/");
            await RunWorker("local-auto", new[] { folder, guildName }, selected);
        }
        catch (Exception e)
        {
            if (!quitting) Append(e.Message);
        }
        finally
        {
            if (!quitting) SetBusy(false, false);
        }
    }

    void PauseSync()
    {
        StopWorker();
        try
        {
            if (File.Exists(guildProfilePath))
            {
                var current = json.Deserialize<GuildProfile>(File.ReadAllText(guildProfilePath));
                current.Resume = false;
                File.WriteAllText(guildProfilePath, json.Serialize(current));
            }
            if (!File.Exists(profilePath)) return;
            var profile = json.Deserialize<LocalProfile>(File.ReadAllText(profilePath));
            profile.Resume = false;
            File.WriteAllText(profilePath, json.Serialize(profile));
        }
        catch (Exception e) { Append(e.Message); }
    }

    string[] GuildCategories()
    {
        return categories.Where(box => box.Checked && box.Text != "Travel")
            .Select(box => box.Text.ToLowerInvariant())
            .Concat(hostedTravel.Checked ? new[] { "travel" } : new string[0])
            .ToArray();
    }

    void RestoreGuildCategories(string[] saved)
    {
        foreach (var choice in categories)
            choice.Checked = saved.Contains(choice.Text.ToLowerInvariant());
        hostedTravel.Checked = saved.Contains("travel");
    }

    sealed class LocalProfile
    {
        public string Folder { get; set; }
        public string Guild { get; set; }
        public string[] Categories { get; set; }
        public bool TravelConfigured { get; set; }
        public bool Resume { get; set; }
    }

    static CheckBox Category(string name) { return new CheckBox { Text = name, AutoSize = true, Checked = true }; }

    void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        tray.Visible = false;
    }

    void Row(string label, Control control)
    {
        var row = settings.RowCount++;
        settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        settings.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        control.Dock = DockStyle.Fill;
        settings.Controls.Add(control, 1, row);
    }

    void AddAction(string text, string mode)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async delegate { await RunAction(mode); };
        actions.Controls.Add(button);
    }

    async Task RunAction(string mode)
    {
        if (busy) return;
        var selected = mode == "revoke" ? categories.Where(box => box.Checked)
            .Select(box => box.Text.ToLowerInvariant()).ToArray() : GuildCategories();
        var rosterCharacter = character.SelectedItem as RosterCharacter;
        var export = exports.SelectedItem as SavedCharacter;
        var fields = new[] { server.Text.Trim(), guild.Text.Trim(), rosterCharacter == null ? "" : rosterCharacter.id,
            guid.Text.Trim(), export == null ? "" : export.Path };
        var missingTarget = string.IsNullOrWhiteSpace(fields[0]) || string.IsNullOrWhiteSpace(fields[1]) ||
            (mode != "preview" && rosterCharacter == null);
        var missingExport = mode != "revoke" && (identity == null || string.IsNullOrWhiteSpace(fields[4]));
        if (missingTarget || missingExport || selected.Length == 0 ||
            (mode != "preview" && string.IsNullOrWhiteSpace(token.Text)))
        {
            Append("Scan your WoW folder, choose a saved character, and select a category. For server actions, enter a token and load your character.");
            return;
        }

        if ((mode == "enable" || mode == "sync") && !string.IsNullOrWhiteSpace(identity.Name) &&
            !string.Equals(identity.Name, rosterCharacter.name, StringComparison.OrdinalIgnoreCase))
        {
            Append("The export belongs to " + identity.Name + ". Choose the matching roster character.");
            return;
        }
        if (mode == "preview" && rosterCharacter == null) fields[2] = "-";
        if (mode == "revoke") { fields[3] = "-"; fields[4] = "-"; }
        SetBusy(true, mode == "sync");
        output.Clear();
        try
        {
            if (mode == "enable")
            {
                if (await RunWorker("preview", fields, selected) != 0 || quitting) return;
                if (MessageBox.Show(this, "Enable sharing for " + string.Join(", ", selected) +
                    "? Review the payload in the output pane.", "Confirm sharing",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }
            if (mode == "revoke" && MessageBox.Show(this,
                "Remove previously shared " + string.Join(", ", selected) + " from guild access?",
                "Revoke sharing", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            await RunWorker(mode, fields, selected);
        }
        catch (Exception error)
        {
            if (!quitting) Append(error.Message);
        }
        finally
        {
            if (!quitting) SetBusy(false, false);
        }
    }

    async Task LoadCharacters()
    {
        character.Items.Clear();
        if (string.IsNullOrWhiteSpace(token.Text) || string.IsNullOrWhiteSpace(guild.Text))
        {
            Append("Enter the guild and access token, then load characters.");
            return;
        }
        await Lookup(new[] { "characters", server.Text.Trim(), guild.Text.Trim() }, data =>
        {
            var entries = json.Deserialize<RosterCharacter[]>(data);
            character.Items.AddRange(entries);
            SelectMatchingCharacter();
            if (entries.Length == 0) Append("This token has no characters in the API roster.");
            else if (entries.Length == 1 && identity == null) character.SelectedIndex = 0;
        });
        if (identity == null && exports.SelectedIndex < 0) await SelectInitialExport();
    }

    async Task ScanWowFolder()
    {
        if (string.IsNullOrWhiteSpace(wowFolder.Text) && !FillWowFolder()) return;
        ClearExports();
        try
        {
            var found = FindExports(wowFolder.Text.Trim());
            exports.Items.AddRange(found);
            if (found.Length == 0)
                Append("No Forever Pool exports found. Enable local capture in WoW and log out normally, then scan again.");
            else
                await SelectInitialExport();
        }
        catch (Exception error)
        {
            Append(error.Message);
        }
    }

    bool FillWowFolder()
    {
        var found = DiscoverWowFolder();
        if (found == null)
        {
            Append("Could not identify one WoW Forever folder. Open WoW Forever and click Scan, or choose the folder with Browse.");
            return false;
        }
        wowFolder.Text = found;
        Append("WoW Forever folder found: " + found);
        return true;
    }

    static string DiscoverWowFolder()
    {
        var running = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName("Wow"))
        {
            using (process)
            {
                try
                {
                    var folder = Path.GetDirectoryName(process.MainModule.FileName);
                    if (IsForeverClient(folder)) running.Add(folder);
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        if (running.Count != 0) return running.Count == 1 ? running.First() : null;

        for (var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            directory != null; directory = directory.Parent)
            if (IsForeverClient(directory.FullName)) return directory.FullName;

        var roots = new System.Collections.Generic.List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var wow = machine.OpenSubKey(@"SOFTWARE\Blizzard Entertainment\World of Warcraft"))
                    if (wow != null) roots.Add(wow.GetValue("InstallPath") as string);
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }

        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var programs = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(programs)) roots.Add(Path.Combine(programs, "World of Warcraft"));
        }
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
        {
            roots.Add(Path.Combine(drive.Name, "World of Warcraft"));
            roots.Add(Path.Combine(drive.Name, "Wow", "World of Warcraft"));
            roots.Add(Path.Combine(drive.Name, "Games", "World of Warcraft"));
        }
        return FindSingleForeverClient(roots);
    }

    static string FindSingleForeverClient(System.Collections.Generic.IEnumerable<string> roots)
    {
        var matches = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            try
            {
                var path = Path.GetFullPath(root.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar);
                var forever = IsForeverClient(path) ? path : Path.Combine(path, "_forever_");
                if (IsForeverClient(forever)) matches.Add(forever);
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
        }
        return matches.Count == 1 ? matches.First() : null;
    }

    static bool IsForeverClient(string folder)
    {
        return string.Equals(Path.GetFileName(folder), "_forever_", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(folder, "Wow.exe"));
    }

    static SavedCharacter[] FindExports(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException("Choose your World of Warcraft or _forever_ folder.");

        var accountRoot = new[] {
            Path.Combine(folder, "_forever_", "WTF", "Account"),
            Path.Combine(folder, "WTF", "Account")
        }.FirstOrDefault(Directory.Exists);
        if (accountRoot == null)
            throw new DirectoryNotFoundException("No Forever WTF\\Account folder found under the selected folder.");

        return (from account in Directory.EnumerateDirectories(accountRoot)
                from realm in Directory.EnumerateDirectories(account)
                from player in Directory.EnumerateDirectories(realm)
                let path = Path.Combine(player, "SavedVariables", "ForeverPool.lua")
                where File.Exists(path)
                orderby player
                select new SavedCharacter { Name = Path.GetFileName(player), Realm = Path.GetFileName(realm),
                    Account = Path.GetFileName(account), Path = path }).ToArray();
    }

    void ClearExports()
    {
        exports.Items.Clear();
        guid.Clear();
        identity = null;
    }

    async Task SelectInitialExport()
    {
        var rosterCharacter = character.SelectedItem as RosterCharacter;
        if (exports.Items.Count == 1) exports.SelectedIndex = 0;
        else if (rosterCharacter != null)
        {
            var folderName = rosterCharacter.name.Replace(' ', '-');
            var matches = exports.Items.Cast<SavedCharacter>().Where(entry =>
                string.Equals(entry.Name, folderName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1) exports.SelectedItem = matches[0];
        }
        if (exports.SelectedIndex >= 0) await LoadSelectedExport();
    }

    async Task LoadSelectedExport()
    {
        guid.Clear();
        identity = null;
        var export = exports.SelectedItem as SavedCharacter;
        if (export == null) return;
        await Lookup(new[] { "identify", export.Path }, data =>
        {
            identity = json.Deserialize<ExportIdentity>(data);
            guid.Text = identity.Guid;
            Append("Export: " + identity.Name + " (" + identity.Realm + ")");
            SelectMatchingCharacter();
        });
    }

    sealed class SavedCharacter
    {
        public string Name;
        public string Realm;
        public string Account;
        public string Path;
        public override string ToString() { return Name + " (" + Realm + ", " + Account + ")"; }
    }

    void SelectMatchingCharacter()
    {
        if (identity == null) return;
        var candidates = character.Items.Cast<RosterCharacter>().Where(c =>
            string.Equals(c.name, identity.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var realmMatches = candidates.Where(c =>
            string.Equals(c.realm, identity.Realm, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (realmMatches.Length == 1) character.SelectedItem = realmMatches[0];
        else if (candidates.Length == 1) character.SelectedItem = candidates[0];
        else character.SelectedIndex = -1;
    }

    async Task Lookup(string[] arguments, Action<string> apply)
    {
        SetBusy(true, false);
        try
        {
            using (var process = Process.Start(CreateWorker(arguments)))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                await Task.Run(() => process.WaitForExit());
                if (quitting) return;
                if (process.ExitCode == 0) apply(await stdout);
                else Append((await stderr).Trim());
            }
        }
        catch (Exception e)
        {
            if (!quitting) Append(e.Message);
        }
        finally
        {
            if (!quitting) SetBusy(false, false);
        }
    }

    sealed class RosterCharacter
    {
        public string id { get; set; }
        public string name { get; set; }
        public string realm { get; set; }
        public override string ToString() { return name + " (" + realm + ")"; }
    }

    sealed class ExportIdentity
    {
        public string Guid { get; set; }
        public string Name { get; set; }
        public string Realm { get; set; }
    }

    void SetBusy(bool active, bool canStop)
    {
        busy = active;
        settings.Enabled = !active;
        foreach (Control action in actions.Controls) action.Enabled = !active;
        stop.Enabled = active && canStop;
        dashboard.Enabled = true;
        guildDashboard.Enabled = true;
    }

    ProcessStartInfo CreateWorker(System.Collections.Generic.IEnumerable<string> arguments)
    {
        var portable = File.Exists(portableEngine);
        if (!portable && (!File.Exists(engine) || !File.Exists(dotnet)))
            throw new FileNotFoundException("Keep the executable with the files from the same companion package.");

        var commandLine = (portable ? arguments : new[] { engine }.Concat(arguments)).Select(QuoteArgument);
        var start = new ProcessStartInfo(portable ? portableEngine : dotnet, string.Join(" ", commandLine))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        };
        start.EnvironmentVariables["FOREVER_POOL_TOKEN"] = token.Text.Trim();
        start.EnvironmentVariables["FOREVER_POOL_GUILD_CHARACTER"] = guildCharacter.Text.Trim();
        start.EnvironmentVariables["LocalPort"] = "5089";
        return start;
    }

    async Task<int> RunWorker(string mode, string[] fields, string[] selected, string previewFile = null)
    {
        var start = CreateWorker(new[] { mode }.Concat(fields).Concat(selected));
        if (previewFile != null) start.EnvironmentVariables["FOREVER_POOL_PREVIEW_PATH"] = previewFile;
        using (var process = new Process { StartInfo = start })
        {
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { Post(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { Post(e.Data); };
            process.Start();
            worker = process;
            try
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (mode == "enable") process.StandardInput.WriteLine("SHARE");
                process.StandardInput.Close();
                await Task.Run(() => process.WaitForExit());
                return process.ExitCode;
            }
            finally
            {
                worker = null;
            }
        }
    }

    static string QuoteArgument(string value)
    {
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slashes++; continue; }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    void StopWorker()
    {
        if (worker == null || worker.HasExited) return;
        try { worker.Kill(); }
        catch (InvalidOperationException) { return; }
        if (!quitting) Append("Sync stopped. Previously shared data stays visible until revoked.");
    }

    void Post(string text)
    {
        if (text == null || quitting || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { if (!quitting) Append(text); })); }
        catch (InvalidOperationException) { }
    }

    void Append(string text)
    {
        if (text.StartsWith("Trace sync: ", StringComparison.Ordinal))
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForeverPool");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "sync-trace.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
                    File.WriteAllText(file, "");
                File.AppendAllText(file, DateTimeOffset.Now.ToString("o") + " " + text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (output.TextLength > 150000) output.Clear();
        output.AppendText(text + Environment.NewLine);
    }
}


