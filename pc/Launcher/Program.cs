// The PC version's start window. It first loads everything (updates, both map
// packs, the save from the cloud) and only then shows the map packs to pick.
//
//   <root>\Celeste Launcher.exe
//   <root>\Game              the game (a copy; made once)
//   <root>\Packs\<pack>\Mods one mods folder per map pack; Game\Mods links to the chosen one
//   <root>\Data              save, key (encrypted), logs, replaced saves
//
// "--test" uses its own throwaway online save and its own folder (Data-test).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MyCeleste
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 16;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var self = Assembly.GetExecutingAssembly().Location;
            bool first;
            using (var one = new Mutex(false, "MyCelesteLauncher", out first))
            {
                bool mine;
                // after an update the old launcher needs a moment to close
                try { mine = one.WaitOne(args.Contains("--updated") || args.Contains("--wait") ? 10000 : 0); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) { MessageBox.Show("Celeste is already open. Look for it on the taskbar.", "Celeste"); return; }
                // leftovers of updates
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(self), Path.GetFileName(self) + ".old*")) try { File.Delete(f); } catch { }
                try { Util.DeleteDir(Path.Combine(Path.GetDirectoryName(self), "_to_delete")); } catch { }
                Application.Run(new Main(Path.GetDirectoryName(self), self, args));
                one.ReleaseMutex();
            }
        }
    }

    class Main : Form
    {
        const string API = "https://my-celeste.pages.dev";
        const string MANIFEST = "https://github.com/Strabicona/my-celeste/releases/download/pc/version.json";
        static readonly Color Back = Color.FromArgb(17, 17, 27), Face = Color.FromArgb(30, 30, 46), Ink = Color.FromArgb(205, 214, 244), Purple = Color.FromArgb(203, 166, 247), Red = Color.FromArgb(243, 139, 168);

        readonly string root, self, data; readonly bool test; readonly string manifestUrl; readonly string[] args;
        readonly Cloud cloud; SaveSync saves; Session session;
        Dictionary<string, object> manifest;
        readonly FlowLayoutPanel buttons = new FlowLayoutPanel(); readonly Label status = new Label(); readonly ProgressBar bar = new ProgressBar(); readonly CheckBox rafa = new CheckBox();
        volatile bool busy = true, playing;

        public Main(string root, string self, string[] args)
        {
            this.root = root; this.self = self; this.args = args;
            test = args.Contains("--test");
            data = Path.Combine(root, test ? "Data-test" : "Data");
            Directory.CreateDirectory(Path.Combine(root, "Data")); Directory.CreateDirectory(Path.Combine(data, "link"));
            Util.LogFile = Path.Combine(data, "launcher.log");
            // only for tests on a local copy of the storage
            var local = Environment.GetEnvironmentVariable("MY_CELESTE_LOCAL");
            if (local == null || !local.StartsWith("http://127.0.0.1:")) local = null;
            manifestUrl = local == null ? MANIFEST : "http://127.0.0.1:8798/version.json";
            cloud = new Cloud(local ?? API, LoadKey());

            Text = test ? "Celeste (test)" : "Celeste"; try { Icon = new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico")); } catch { }
            float k; using (var g = CreateGraphics()) k = g.DpiX / 96f;
            Func<int, int> px = v => (int)(v * k);
            BackColor = Back; ForeColor = Ink; Font = new Font("Segoe UI", 10f); StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; ClientSize = new Size(px(420), px(330));
            var title = new Label { Text = test ? "Celeste (test save)" : "Celeste", Font = new Font("Segoe UI Semibold", 20f), Location = new Point(px(24), px(18)), AutoSize = true };
            buttons.Location = new Point(px(24), px(74)); buttons.Size = new Size(px(372), px(150)); buttons.FlowDirection = FlowDirection.TopDown; buttons.WrapContents = false; buttons.AutoScroll = true;
            rafa.Text = "Rafa controls (F9 while playing)"; rafa.AutoSize = true; rafa.Location = new Point(px(26), px(232)); rafa.Checked = (Util.ReadText(RafaFile) ?? "").Trim() == "1";
            rafa.CheckedChanged += (s, e) => { try { Util.WriteText(RafaFile, rafa.Checked ? "1" : "0"); } catch { } };
            bar.Location = new Point(px(24), px(264)); bar.Size = new Size(px(372), px(8)); bar.Maximum = 1000; bar.Visible = false;
            status.Location = new Point(px(24), px(278)); status.Size = new Size(px(372), px(44)); status.Text = "Looking for updates...";
            Controls.AddRange(new Control[] { title, buttons, rafa, bar, status });
            Shown += (s, e) => Run(Prepare);
            FormClosing += (s, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing) return;
                if (playing) { e.Cancel = true; WindowState = FormWindowState.Minimized; }
                else if (busy && MessageBox.Show(this, "It is still working. Close anyway?", "Celeste", MessageBoxButtons.YesNo) != DialogResult.Yes) e.Cancel = true;
            };
        }
        string RafaFile { get { return Path.Combine(data, "link", "rafa.txt"); } }

        // ---- small helpers
        void Ui(Action a) { try { if (InvokeRequired) Invoke(a); else a(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } }
        void Say(string s, bool bad = false) { Ui(() => { status.Text = s; status.ForeColor = bad ? Red : Ink; }); }
        void Progress(string s, double f) { Ui(() => { bar.Visible = f < 1; bar.Value = (int)(Math.Max(0, Math.Min(1, f)) * 1000); status.ForeColor = Ink; status.Text = s + (f > 0 && f < 1 ? " " + (int)(f * 100) + "%" : "..."); }); }
        void Run(Action a)
        {
            var t = new Thread(() =>
            {
                try { a(); }
                catch (Exception e) { Util.Log("ERROR " + e); Say(e.Message, true); }
                finally { busy = false; playing = false; Ui(() => { bar.Visible = false; foreach (Control c in buttons.Controls) c.Enabled = true; rafa.Checked = (Util.ReadText(RafaFile) ?? "").Trim() == "1"; }); }
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA);
            busy = true; Ui(() => { foreach (Control c in buttons.Controls) c.Enabled = false; }); t.Start();
        }

        // ---- the site key: only readable by this Windows user on this PC
        string KeyFile { get { return Path.Combine(root, "Data", "key.bin"); } }
        string LoadKey() { try { return File.Exists(KeyFile) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null, DataProtectionScope.CurrentUser)) : null; } catch { return null; } }
        void AskPassword()
        {
            string note = "";
            for (; ; )
            {
                string pass = null;
                Ui(() =>
                {
                    using (var f = new Form { Text = "Celeste", BackColor = Back, ForeColor = Ink, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(18) })
                    {
                        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
                        var box = new TextBox { UseSystemPasswordChar = true, Width = Width * 2 / 3 };
                        var ok = Button("Unlock", Width * 2 / 3, Height / 9); ok.DialogResult = DialogResult.OK;
                        p.Controls.Add(new Label { Text = "Type the password of your Celeste site.\nOnly needed once on this PC.", AutoSize = true });
                        p.Controls.Add(box); p.Controls.Add(ok); p.Controls.Add(new Label { Text = note, ForeColor = Red, AutoSize = true });
                        f.Controls.Add(p); f.AcceptButton = ok;
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        if (f.ShowDialog(this) == DialogResult.OK) pass = box.Text;
                    }
                });
                if (pass == null) throw new Exception("The password is needed to load your save.");
                if (pass.Length > 0 && cloud.Unlock(pass))
                {
                    Util.WriteAtomic(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(cloud.Token), null, DataProtectionScope.CurrentUser));
                    return;
                }
                note = "Wrong password.";
            }
        }
        T Unlocked<T>(Func<T> f) { for (; ; ) { if (cloud.Token == null) AskPassword(); try { return f(); } catch (LockedException) { cloud.Token = null; } catch (AggregateException e) { if (e.Flatten().InnerExceptions.Any(x => x is LockedException)) { cloud.Token = null; continue; } throw e.Flatten().InnerExceptions[0]; } } }

        // ---- opening the window: updates of the launcher itself, list of packs
        void Prepare()
        {
            var cached = Path.Combine(root, "Data", "version.json");
            bool online = true;
            try
            {
                var text = Encoding.UTF8.GetString(cloud.Download(manifestUrl + "?t=" + DateTime.UtcNow.Ticks, null));
                manifest = Json.Obj(text); Util.WriteText(cached, text);
            }
            catch (Exception e)
            {
                online = false; Util.Log("no update check: " + e.Message);
                var t = Util.ReadText(cached); if (t == null) throw new Exception("The first start needs the internet.");
                manifest = Json.Obj(t);
            }
            if (online)
            {
                var want = Json.O(manifest, "launcher");
                if (!args.Contains("--updated") && Json.S(want, "sha256") != Util.ShaFile(self)) try { UpdateSelf(want); return; } catch (Exception e) { Util.Log("launcher update failed: " + e); }
                var mod = Json.O(manifest, "mod");
                if (!File.Exists(ModFile) || Util.ShaFile(ModFile) != Json.S(mod, "sha256"))
                    try { Util.WriteAtomic(ModFile, cloud.Download(Json.S(mod, "url"), Json.S(mod, "sha256"))); }
                    catch (Exception e) { if (!File.Exists(ModFile)) throw; Util.Log("in-game part not updated: " + e.Message); }
            }
            Shortcut();

            // everything is loaded before anything can be picked
            if (online)
                try { Unlocked(() => cloud.List().Count); }
                catch (IOException e) { online = false; Util.Log("offline: " + e.Message); }
            object originals; manifest.TryGetValue("originals", out originals);
            var ready = new List<Dictionary<string, object>>();
            if (online) Install.Everest(cloud, root, Json.O(manifest, "everest"), Progress);
            foreach (Dictionary<string, object> p in (List<object>)manifest["packs"])
            {
                string pack = Json.S(p, "pack"), label = Json.S(p, "label");
                if (online)
                    try
                    {
                        Progress("Checking " + label, 0);
                        Unlocked(() => { Install.Pack(cloud, root, pack, (s, f) => Progress(label + ": " + s.ToLowerInvariant(), f)); return 0; });
                        // the browser's altered copy also works, so a failed download never stops the game
                        try { Install.Originals(cloud, root, pack, originals, Progress); } catch (IOException e) { Util.Log("original mod not fetched: " + e.Message); }
                    }
                    catch (IOException e) { Util.Log(label + " not updated: " + e.Message); }
                if (!Install.HavePack(root, pack)) continue;
                File.Copy(ModFile, Path.Combine(root, "Packs", pack, "Mods", "MyCelestePC.zip"), true);
                ready.Add(p);
            }
            if (ready.Count == 0 || !File.Exists(Path.Combine(root, "Game", "Celeste.dll"))) throw new Exception("The game could not be loaded. Check the internet and open this again.");
            saves = new SaveSync(cloud, test ? "pctest~" : "all~", data);
            if (online)
                try
                {
                    Progress("Loading your save from the cloud", 0);
                    Unlocked(() => { saves.Pull(test ? "all~" : null); return 0; });
                    saves.FirstCopy(Path.Combine(data, "Save before the PC version"));
                }
                catch (IOException e) { online = false; Util.Log("[saves] not loaded: " + e.Message); }
            Ui(() =>
            {
                foreach (var p in ready)
                {
                    var pack = p; var b = Button(Json.S(p, "label"), buttons.Width - 26, buttons.Height * 2 / 5 - 8);
                    b.Enabled = false; // Run switches them on when all is done
                    b.Click += (s, e) => { if (!busy) Run(() => Play(pack)); };
                    buttons.Controls.Add(b);
                }
            });
            Say(online ? "Everything is loaded. Pick a map pack." : "No internet: you can play, your save goes up later.");
        }
        string ModFile { get { return Path.Combine(root, "Data", "MyCelestePC.zip"); } }
        static Button Button(string text, int w, int h)
        {
            var b = new Button { Text = text, Width = w, Height = h, FlatStyle = FlatStyle.Flat, BackColor = Purple, ForeColor = Back, Font = new Font("Segoe UI Semibold", 12f), Cursor = Cursors.Hand };
            b.FlatAppearance.BorderSize = 0; return b;
        }
        void UpdateSelf(Dictionary<string, object> want)
        {
            Say("Updating the launcher...");
            var b = cloud.Download(Json.S(want, "url"), Json.S(want, "sha256"));
            File.WriteAllBytes(self + ".new", b);
            File.Delete(self + ".old"); File.Move(self, self + ".old");
            try { File.Move(self + ".new", self); } catch { File.Move(self + ".old", self); throw; }
            Process.Start(new ProcessStartInfo(self, string.Join(" ", args.Concat(new[] { "--updated" }))) { UseShellExecute = false, WorkingDirectory = root });
            Ui(() => { busy = false; Close(); });
        }
        // desktop shortcut, made once; deleting it is fine
        void Shortcut()
        {
            var mark = Path.Combine(root, "Data", "shortcut.txt");
            if (test || File.Exists(mark)) return;
            try
            {
                var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Celeste.lnk");
                if (File.Exists(link)) link = Path.Combine(Path.GetDirectoryName(link), "Celeste PC.lnk"); // never over another shortcut
                if (!File.Exists(link))
                {
                    var t = Type.GetTypeFromProgID("WScript.Shell"); var shell = Activator.CreateInstance(t);
                    var s = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                    Action<string, object> set = (n, v) => s.GetType().InvokeMember(n, BindingFlags.SetProperty, null, s, new[] { v });
                    set("TargetPath", self); set("WorkingDirectory", root); set("Description", "Celeste with your cloud save");
                    s.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
                }
                Util.WriteText(mark, link);
            }
            catch (Exception e) { Util.Log("shortcut: " + e.Message); }
        }

        // ---- playing
        void Play(Dictionary<string, object> which)
        {
            string pack = Json.S(which, "pack"), label = Json.S(which, "label");
            if (GameRunning()) throw new Exception("The game is still open. Close it first.");
            Install.Choose(root, pack);

            bool again;
            do
            {
                again = false;
                session = new Session(cloud, test);
                Say("Checking your save...");
                bool synced = StartSync(); // quick: only what changed since the window opened
                saves.PcSettings();
                var link = Path.Combine(data, "link");
                File.Delete(Path.Combine(link, "request.txt")); File.Delete(Path.Combine(link, "ready.txt")); Status(synced ? "ok|" : "error|No internet: saves wait on this PC");
                playing = true;
                Say("Starting " + label + "...");
                var psi = new ProcessStartInfo(Path.Combine(root, "Game", "Celeste.exe")) { WorkingDirectory = Path.Combine(root, "Game"), UseShellExecute = false };
                psi.EnvironmentVariables["EVEREST_SAVEPATH"] = data;
                psi.EnvironmentVariables["MY_CELESTE_NEEDS"] = Json.S(which, "needs");
                psi.EnvironmentVariables["MY_CELESTE_LINK"] = link;
                psi.EnvironmentVariables["DOTNET_GCgen0size"] = "0x10000000"; // 256 MB between small clean-ups
                Util.Log("[game] starting " + pack);
                var began = DateTime.UtcNow;
                started = Process.Start(psi);
                Ui(() => WindowState = FormWindowState.Minimized);
                bool loaded = false;
                again = Watch(label, ref synced, link, ref loaded);
                playing = false;
                Ui(() => { WindowState = FormWindowState.Normal; Activate(); });
                if (!loaded)
                {
                    // nothing from a start without its mods may reach the cloud
                    saves.Discard(began);
                    throw new Exception(label + " did not load, so the game was not used. Your save is untouched.");
                }
                if (!again) LastSend(synced);
            } while (again);
        }
        // claims this PC and loads the save; false when the cloud cannot be reached
        bool StartSync()
        {
            try { Unlocked(() => { session.Claim(); saves.Pull(test ? "all~" : null); return 0; }); return true; }
            catch (IOException e) { Util.Log("[saves] not loaded: " + e.Message); session.Claimed = false; return false; }
        }
        string lastStatus;
        void Status(string s) { if (s == lastStatus) return; try { Util.WriteText(Path.Combine(data, "link", "status.txt"), s); lastStatus = s; } catch { } }

        Process started;
        bool GameRunning()
        {
            try { if (started != null && !started.HasExited) return true; } catch { }
            // the game restarts itself after changing mods, so also look by name
            var dir = Path.Combine(root, "Game") + Path.DirectorySeparatorChar;
            foreach (var p in Process.GetProcessesByName("Celeste"))
                using (p) try { if (p.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return true; } catch { }
            return false;
        }
        void StopGame()
        {
            try { if (started != null && !started.HasExited) { started.Kill(); started.WaitForExit(10000); } } catch (Exception e) { Util.Log("stopping the game: " + e.Message); }
            var dir = Path.Combine(root, "Game") + Path.DirectorySeparatorChar;
            foreach (var p in Process.GetProcessesByName("Celeste"))
                using (p) try { if (p.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(10000); } } catch { }
        }

        // while the game runs: send saves, notice another computer. True = "Play here".
        bool Watch(string label, ref bool synced, string link, ref bool loaded)
        {
            Thread.Sleep(4000);
            int gone = 0, fails = 0; var nextSession = DateTime.UtcNow.AddSeconds(30); var retry = DateTime.MinValue;
            while (gone < 4)
            {
                Thread.Sleep(1000);
                gone = GameRunning() ? 0 : gone + 1; // Everest restarts itself after changing mods
                if (!loaded)
                {
                    // no save goes up before the game says its map pack is there
                    var said = Util.ReadText(Path.Combine(link, "ready.txt"));
                    if (string.IsNullOrEmpty(said)) { Say(label + " is starting. The first time takes longer."); continue; }
                    Util.Log("[game] " + said);
                    if (!said.StartsWith("ok|")) { StopGame(); return false; }
                    loaded = true;
                }
                var req = Path.Combine(link, "request.txt");
                if (session.LostTo != null && File.Exists(req)) { Util.Log("[session] play here"); StopGame(); return true; }
                if (session.LostTo != null || DateTime.UtcNow < retry) continue;
                try
                {
                    if (!synced)
                    {
                        // started without internet: whoever plays now is claimed, and the
                        // comparison with the cloud happens at the next start
                        retry = DateTime.UtcNow.AddSeconds(30);
                        continue;
                    }
                    if (DateTime.UtcNow > nextSession) { nextSession = DateTime.UtcNow.AddSeconds(30); if (!session.Still()) { Lost(); continue; } }
                    if (saves.Push(true, session.Still) > 0 || fails > 0) { }
                    if (session.LostTo != null) { Lost(); continue; }
                    fails = 0; Status("ok|" + saves.LastSent);
                    Say("Playing " + label + "." + (saves.LastSent != null ? " Last save sent " + saves.LastSent + "." : ""));
                }
                catch (LockedException) { fails++; Status("error|The site password changed: your saves wait on this PC"); retry = DateTime.UtcNow.AddSeconds(30); Say("The cloud asks for the password again. Close the game to type it.", true); }
                catch (Exception e)
                {
                    fails++; Util.Log("[saves] " + e.Message); retry = DateTime.UtcNow.AddSeconds(fails == 1 ? 5 : 30);
                    if (fails >= 2) { Status("error|Saves are not reaching the cloud. They wait on this PC, trying again"); Say("Saves are not reaching the cloud, trying again.", true); }
                }
            }
            return false;
        }
        void Lost() { Status("lost|" + session.LostTo); Say(session.LostTo + ". This PC stopped sending saves.", true); }

        void LastSend(bool synced)
        {
            if (session.LostTo != null) { Say(session.LostTo + ". Pick a map pack to play here again.", true); return; }
            Say("Sending your save...");
            try
            {
                Unlocked(() =>
                {
                    // played without internet: compare with the cloud before sending
                    if (!synced) { session.Claim(); saves.Pull(); }
                    saves.Push(false, session.Still); return 0;
                });
                if (session.LostTo != null) Lost(); else Say("Your save is in the cloud." + " Pick a map pack to play again.");
            }
            catch (Exception e) { Util.Log("[saves] last send: " + e.Message); Say("Your save is on this PC but not in the cloud yet. It goes up the next time you open this with internet.", true); }
        }
    }
}
