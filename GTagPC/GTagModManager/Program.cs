using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GTagModManager
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    class ModEntry
    {
        public string Name;
        public string Path;      // file or folder
        public bool Enabled;
        public bool IsFolder;
    }

    class MainForm : Form
    {
        const string BepInExUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.2/BepInEx_win_x64_5.4.23.2.zip";
        const string SteamAppId = "1533390";
        static readonly string SettingsFile = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GTagModManager", "gamepath.txt");

        readonly TextBox _pathBox = new TextBox { Dock = DockStyle.Fill };
        readonly Label _status = new Label { Dock = DockStyle.Fill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        readonly ListView _mods = MakeList(true);
        readonly ListView _downloads = MakeList(false);
        readonly Button _bepBtn = new Button { Text = "Install BepInEx", AutoSize = true };
        bool _loading;

        string GamePath => _pathBox.Text.Trim();
        string PluginsDir => System.IO.Path.Combine(GamePath, "BepInEx", "plugins");
        string DisabledDir => System.IO.Path.Combine(GamePath, "BepInEx", "plugins_disabled");
        static string DownloadsDir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        public MainForm()
        {
            Text = "GTag Mod Manager";
            Size = new Size(820, 620);
            MinimumSize = new Size(640, 480);
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;

            // --- top: game path ---
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 4, Padding = new Padding(6) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Gorilla Tag folder:", AutoSize = true, Anchor = AnchorStyles.Left });
            top.Controls.Add(_pathBox);
            top.Controls.Add(Btn("Browse…", Browse));
            top.Controls.Add(Btn("Auto-detect", () => { _pathBox.Text = DetectGamePath() ?? ""; RefreshAll(); }));

            // --- tabs ---
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var modsTab = new TabPage("Installed mods");
            var dlTab = new TabPage("Downloads folder");
            tabs.TabPages.Add(modsTab);
            tabs.TabPages.Add(dlTab);

            _mods.Columns.Add("Mod", 380);
            _mods.Columns.Add("State", 90);
            _mods.Columns.Add("Type", 90);
            _mods.ItemChecked += (s, e) => { if (!_loading) Toggle((ModEntry)e.Item.Tag, e.Item.Checked); };
            modsTab.Controls.Add(_mods);
            modsTab.Controls.Add(Bar(
                Btn("Enable all", () => SetAll(true)),
                Btn("Disable all", () => SetAll(false)),
                Btn("Delete selected", DeleteSelected),
                Btn("Open plugins folder", () => OpenFolder(PluginsDir)),
                Btn("Refresh", RefreshAll)));

            _downloads.Columns.Add("File in Downloads", 420);
            _downloads.Columns.Add("Size", 90);
            _downloads.Columns.Add("Modified", 140);
            _downloads.DoubleClick += (s, e) => InstallSelected();
            dlTab.Controls.Add(_downloads);
            dlTab.Controls.Add(Bar(
                Btn("Install selected", InstallSelected),
                Btn("Install other file…", InstallOther),
                Btn("Open Downloads", () => OpenFolder(DownloadsDir)),
                Btn("Refresh", RefreshDownloads)));

            // --- bottom ---
            _bepBtn.Click += async (s, e) => await InstallBepInEx();
            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 42, ColumnCount = 3, Padding = new Padding(6) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(_status);
            bottom.Controls.Add(_bepBtn);
            bottom.Controls.Add(Btn("▶ Launch Gorilla Tag", Launch));

            Controls.Add(tabs);
            Controls.Add(top);
            Controls.Add(bottom);

            _pathBox.Leave += (s, e) => RefreshAll();
            Load += (s, e) =>
            {
                _pathBox.Text = LoadSavedPath() ?? DetectGamePath() ?? "";
                RefreshAll();
                RefreshDownloads();
            };
        }

        // ================================================================== UI helpers

        static ListView MakeList(bool checkboxes) => new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = checkboxes,
            FullRowSelect = true, HideSelection = false, MultiSelect = true
        };

        static Button Btn(string text, Action a)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(3) };
            b.Click += (s, e) => { try { a(); } catch (Exception ex) { Error(ex.Message); } };
            return b;
        }

        static FlowLayoutPanel Bar(params Control[] controls)
        {
            var p = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(3) };
            p.Controls.AddRange(controls);
            return p;
        }

        static void Error(string msg) => MessageBox.Show(msg, "GTag Mod Manager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        void SetStatus(string s) => _status.Text = s;

        // ================================================================== game path

        void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Select your Gorilla Tag folder (contains Gorilla Tag.exe)" })
                if (d.ShowDialog(this) == DialogResult.OK) { _pathBox.Text = d.SelectedPath; RefreshAll(); }
        }

        static string LoadSavedPath()
        {
            try { var p = File.ReadAllText(SettingsFile).Trim(); return IsGameDir(p) ? p : null; } catch { return null; }
        }

        void SavePath()
        {
            try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SettingsFile)); File.WriteAllText(SettingsFile, GamePath); } catch { }
        }

        static bool IsGameDir(string p) =>
            !string.IsNullOrEmpty(p) && File.Exists(System.IO.Path.Combine(p, "Gorilla Tag.exe"));

        static string DetectGamePath()
        {
            var candidates = new List<string>();
            try
            {
                var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                            ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
                if (steam != null)
                {
                    steam = steam.Replace('/', '\\');
                    candidates.Add(System.IO.Path.Combine(steam, @"steamapps\common\Gorilla Tag"));
                    var vdf = System.IO.Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf))
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s*\"([^\"]+)\""))
                            candidates.Add(System.IO.Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), @"steamapps\common\Gorilla Tag"));
                }
            }
            catch { }
            candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Gorilla Tag");
            candidates.Add(@"C:\Program Files\Oculus\Software\Software\another-axiom-gorilla-tag");
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
                candidates.Add(System.IO.Path.Combine(d.Name, @"SteamLibrary\steamapps\common\Gorilla Tag"));
            return candidates.FirstOrDefault(IsGameDir);
        }

        // ================================================================== installed mods

        void RefreshAll()
        {
            bool ok = IsGameDir(GamePath);
            bool bep = ok && File.Exists(System.IO.Path.Combine(GamePath, "BepInEx", "core", "BepInEx.dll"));
            _bepBtn.Text = bep ? "Reinstall BepInEx" : "Install BepInEx";
            _bepBtn.Enabled = ok;
            if (ok) SavePath();

            _loading = true;
            _mods.BeginUpdate();
            _mods.Items.Clear();
            if (ok)
            {
                Directory.CreateDirectory(PluginsDir);
                foreach (var m in Scan(PluginsDir, true).Concat(Scan(DisabledDir, false)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var it = new ListViewItem(new[] { m.Name, m.Enabled ? "Enabled" : "Disabled", m.IsFolder ? "Folder" : "DLL" })
                    { Checked = m.Enabled, Tag = m, ForeColor = m.Enabled ? SystemColors.WindowText : Color.Gray };
                    _mods.Items.Add(it);
                }
            }
            _mods.EndUpdate();
            _loading = false;

            int on = _mods.Items.Cast<ListViewItem>().Count(i => i.Checked);
            SetStatus(!ok ? "Game folder not found — click Browse or Auto-detect."
                    : !bep ? "BepInEx not installed — click 'Install BepInEx' first."
                    : $"{_mods.Items.Count} mods ({on} enabled). Tick/untick to enable/disable.");
        }

        static IEnumerable<ModEntry> Scan(string dir, bool enabled)
        {
            if (!Directory.Exists(dir)) yield break;
            foreach (var d in Directory.GetDirectories(dir))
                yield return new ModEntry { Name = System.IO.Path.GetFileName(d), Path = d, Enabled = enabled, IsFolder = true };
            foreach (var f in Directory.GetFiles(dir, "*.dll"))
                yield return new ModEntry { Name = System.IO.Path.GetFileNameWithoutExtension(f), Path = f, Enabled = enabled };
        }

        bool GameRunning() => Process.GetProcessesByName("Gorilla Tag").Length > 0;

        void Toggle(ModEntry m, bool enable)
        {
            if (m.Enabled == enable) return;
            if (GameRunning()) Error("Gorilla Tag is running — changes take effect after you restart the game.");
            var targetDir = enable ? PluginsDir : DisabledDir;
            Directory.CreateDirectory(targetDir);
            var dest = System.IO.Path.Combine(targetDir, System.IO.Path.GetFileName(m.Path));
            try
            {
                if (m.IsFolder)
                {
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    Directory.Move(m.Path, dest);
                }
                else
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(m.Path, dest);
                }
            }
            catch (Exception ex) { Error($"Could not move {m.Name}: {ex.Message}"); }
            BeginInvoke((Action)RefreshAll);
        }

        void SetAll(bool enable)
        {
            foreach (ListViewItem it in _mods.Items) Toggle((ModEntry)it.Tag, enable);
        }

        void DeleteSelected()
        {
            var sel = _mods.SelectedItems.Cast<ListViewItem>().Select(i => (ModEntry)i.Tag).ToList();
            if (sel.Count == 0) return;
            if (MessageBox.Show($"Delete {sel.Count} mod(s)?\n\n" + string.Join("\n", sel.Select(m => m.Name)),
                    "Delete mods", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var m in sel)
            {
                try { if (m.IsFolder) Directory.Delete(m.Path, true); else File.Delete(m.Path); }
                catch (Exception ex) { Error($"{m.Name}: {ex.Message}"); }
            }
            RefreshAll();
        }

        // ================================================================== downloads

        void RefreshDownloads()
        {
            _downloads.BeginUpdate();
            _downloads.Items.Clear();
            if (Directory.Exists(DownloadsDir))
            {
                var files = new DirectoryInfo(DownloadsDir).GetFiles()
                    .Where(f => f.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTime);
                foreach (var f in files)
                    _downloads.Items.Add(new ListViewItem(new[] { f.Name, $"{f.Length / 1024.0:0} KB", f.LastWriteTime.ToString("g") }) { Tag = f.FullName });
            }
            _downloads.EndUpdate();
        }

        void InstallSelected()
        {
            foreach (ListViewItem it in _downloads.SelectedItems) InstallFile((string)it.Tag);
            RefreshAll();
        }

        void InstallOther()
        {
            using (var d = new OpenFileDialog { Filter = "Mods (*.dll;*.zip)|*.dll;*.zip", Multiselect = true })
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    foreach (var f in d.FileNames) InstallFile(f);
                    RefreshAll();
                }
        }

        void InstallFile(string file)
        {
            if (!IsGameDir(GamePath)) { Error("Set your Gorilla Tag folder first."); return; }
            Directory.CreateDirectory(PluginsDir);
            var name = System.IO.Path.GetFileName(file);

            if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, System.IO.Path.Combine(PluginsDir, name), true);
                SetStatus($"Installed {name}");
                return;
            }

            using (var zip = ZipFile.OpenRead(file))
            {
                // Zip already laid out as "BepInEx/plugins/..." -> extract to game root.
                bool rooted = zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase));
                string baseDir = rooted ? GamePath : System.IO.Path.Combine(PluginsDir, System.IO.Path.GetFileNameWithoutExtension(file));
                string baseFull = System.IO.Path.GetFullPath(baseDir) + System.IO.Path.DirectorySeparatorChar;

                foreach (var e in zip.Entries)
                {
                    var dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, e.FullName));
                    if (!dest.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase)) continue; // block "../" paths
                    if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            }
            SetStatus($"Installed {name}");
        }

        // ================================================================== BepInEx / launch

        async Task InstallBepInEx()
        {
            if (!IsGameDir(GamePath)) { Error("Set your Gorilla Tag folder first."); return; }
            if (GameRunning()) { Error("Close Gorilla Tag first."); return; }
            _bepBtn.Enabled = false;
            SetStatus("Downloading BepInEx 5…");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BepInEx_gtag.zip");
                using (var http = new HttpClient())
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("GTagModManager/1.0");
                    File.WriteAllBytes(tmp, await http.GetByteArrayAsync(BepInExUrl));
                }
                using (var zip = ZipFile.OpenRead(tmp))
                    foreach (var e in zip.Entries)
                    {
                        var dest = System.IO.Path.Combine(GamePath, e.FullName);
                        if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); continue; }
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
                        e.ExtractToFile(dest, true);
                    }
                Directory.CreateDirectory(PluginsDir);
                MessageBox.Show("BepInEx installed.\n\nStart Gorilla Tag once so BepInEx can finish setting up, then close it and add your mods.",
                    "GTag Mod Manager", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { Error("BepInEx install failed: " + ex.Message); }
            finally { _bepBtn.Enabled = true; RefreshAll(); }
        }

        void Launch()
        {
            if (!IsGameDir(GamePath)) { Error("Set your Gorilla Tag folder first."); return; }
            if (File.Exists(System.IO.Path.Combine(GamePath, "steam_api64.dll")) || GamePath.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0)
                Process.Start(new ProcessStartInfo("steam://rungameid/" + SteamAppId) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(System.IO.Path.Combine(GamePath, "Gorilla Tag.exe")) { UseShellExecute = true, WorkingDirectory = GamePath });
        }

        static void OpenFolder(string dir)
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
    }
}
