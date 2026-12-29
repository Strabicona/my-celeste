// Everything the PC launcher does with the cloud and the files, without any
// window code (so pc/Test can run it against a local copy of the storage).
// The storage API is the web version's: functions/_middleware.ts.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MyCeleste
{
    // ------------------------------------------------------------------ JSON
    // Tiny reader/writer: objects = Dictionary<string, object>, arrays =
    // List<object>, numbers = double.
    public static class Json
    {
        public static object Parse(string s) { int i = 0; var v = Val(s, ref i); return v; }
        public static Dictionary<string, object> Obj(string s) { return Parse(s) as Dictionary<string, object>; }
        static void Ws(string s, ref int i) { while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '\ufeff')) i++; }
        static object Val(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON ended early");
            char c = s[i];
            if (c == '{')
            {
                var o = new Dictionary<string, object>(); i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return o; }
                for (; ; )
                {
                    Ws(s, ref i); var k = Str(s, ref i); Ws(s, ref i);
                    if (s[i++] != ':') throw new FormatException("JSON: expected :");
                    o[k] = Val(s, ref i); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i++] == '}') return o;
                    throw new FormatException("JSON: expected }");
                }
            }
            if (c == '[')
            {
                var a = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return a; }
                for (; ; )
                {
                    a.Add(Val(s, ref i)); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i++] == ']') return a;
                    throw new FormatException("JSON: expected ]");
                }
            }
            if (c == '"') return Str(s, ref i);
            int st = i;
            while (i < s.Length && ",]} \t\r\n".IndexOf(s[i]) < 0) i++;
            var w = s.Substring(st, i - st);
            if (w == "null") return null;
            if (w == "true") return true;
            if (w == "false") return false;
            return double.Parse(w, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("JSON: expected a string");
            i++; var b = new StringBuilder();
            while (s[i] != '"')
            {
                if (s[i] != '\\') { b.Append(s[i++]); continue; }
                i++; char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u': b.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                    default: b.Append(e); break;
                }
            }
            i++; return b.ToString();
        }
        public static string Write(object v)
        {
            if (v == null) return "null";
            if (v is bool) return (bool)v ? "true" : "false";
            if (v is string)
            {
                var b = new StringBuilder("\"");
                foreach (char c in (string)v)
                    if (c == '"' || c == '\\') b.Append('\\').Append(c);
                    else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                    else b.Append(c);
                return b.Append('"').ToString();
            }
            var d = v as System.Collections.IDictionary;
            if (d != null) return "{" + string.Join(",", d.Keys.Cast<object>().Select(k => Write((string)k) + ":" + Write(d[k]))) + "}";
            var l = v as System.Collections.IEnumerable;
            if (l != null) return "[" + string.Join(",", l.Cast<object>().Select(Write)) + "]";
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        public static string S(Dictionary<string, object> o, string k) { object v; return o != null && o.TryGetValue(k, out v) ? v as string : null; }
        public static long N(Dictionary<string, object> o, string k) { object v; return o != null && o.TryGetValue(k, out v) && v is double ? (long)(double)v : 0; }
        public static Dictionary<string, object> O(Dictionary<string, object> o, string k) { object v; return o != null && o.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
    }

    public class LockedException : Exception { public LockedException() : base("The site password is needed") { } }
    public class RefusedException : Exception { public RefusedException(string m) : base(m) { } }

    public static class Util
    {
        public static string LogFile;
        static readonly object logLock = new object();
        public static void Log(string s)
        {
            lock (logLock)
            {
                try
                {
                    if (LogFile == null) { Console.WriteLine(s); return; }
                    if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 2000000)
                    {
                        File.Delete(LogFile + ".old");
                        File.Move(LogFile, LogFile + ".old");
                    }
                    File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n");
                }
                catch { }
            }
        }
        public static string Sha(byte[] b) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(b)); }
        public static string ShaFile(string p) { using (var h = SHA256.Create()) using (var f = File.OpenRead(p)) return Hex(h.ComputeHash(f)); }
        static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        // whole file or nothing: a crash never leaves half a file
        public static void WriteAtomic(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp~";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
        public static void WriteText(string path, string s) { WriteAtomic(path, new UTF8Encoding(false).GetBytes(s)); }
        public static string ReadText(string path) { try { return File.Exists(path) ? File.ReadAllText(path) : null; } catch { return null; } }

        // reads a file the game may be writing right now
        public static byte[] ReadShared(string path)
        {
            for (int t = 0; ; t++)
            {
                try
                {
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var m = new MemoryStream(); f.CopyTo(m); return m.ToArray();
                    }
                }
                catch (IOException) { if (t >= 5) throw; Thread.Sleep(150); }
            }
        }
        public static void DeleteDir(string d) { if (Directory.Exists(d)) Directory.Delete(d, true); }
    }

    // ----------------------------------------------------------------- cloud
    public class Cloud
    {
        public const int PIECE = 1400000;      // bytes per stored piece
        const int PART_CHARS = 1900000;        // a longer save goes up in parts
        readonly string api;
        readonly HttpClient http;
        public string Token;
        public TimeSpan ClockOffset = TimeSpan.Zero; // cloud clock minus this PC's

        public Cloud(string apiBase, string token)
        {
            api = apiBase.TrimEnd('/') + "/api/";
            Token = token;
            http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(100) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("my-celeste-pc");
        }

        async Task<string> Once(string method, string path, string body, string type)
        {
            using (var q = new HttpRequestMessage(new HttpMethod(method), api + path))
            {
                if (Token != null) q.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
                if (body != null) q.Content = new StringContent(body, new UTF8Encoding(false), type);
                using (var r = await http.SendAsync(q).ConfigureAwait(false))
                {
                    if (r.Headers.Date.HasValue) ClockOffset = r.Headers.Date.Value.UtcDateTime - DateTime.UtcNow;
                    var text = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (r.StatusCode == HttpStatusCode.Unauthorized) throw new LockedException();
                    int c = (int)r.StatusCode;
                    if (c == 400 || c == 404 || c == 413) throw new RefusedException("Storage said " + c + ": " + text);
                    if (!r.IsSuccessStatusCode) throw new IOException("Storage error " + c + ": " + (text.Length > 200 ? text.Substring(0, 200) : text));
                    return text;
                }
            }
        }
        public string Call(string method, string path, string body = null, string type = "application/json", int tries = 4)
        {
            for (int t = 1; ; t++)
            {
                try { return Task.Run(() => Once(method, path, body, type)).GetAwaiter().GetResult(); }
                catch (LockedException) { throw; }
                catch (RefusedException) { throw; }
                catch (Exception e)
                {
                    if (t >= tries) throw new IOException("No answer from the cloud: " + (e.InnerException ?? e).Message, e);
                    Thread.Sleep(1000 * t);
                }
            }
        }

        // the password is only sent to the site; what is kept is the key it answers with
        public bool Unlock(string password)
        {
            try { Token = Json.S(Json.Obj(Call("POST", "login", Json.Write(new Dictionary<string, object> { { "password", password } }))), "token"); return Token != null; }
            catch (LockedException) { return false; }
        }

        public class Save { public string Name; public long Modified; }
        public List<Save> List()
        {
            return ((List<object>)Json.Parse(Call("GET", "saves"))).Cast<Dictionary<string, object>>()
                .Select(o => new Save { Name = Json.S(o, "name"), Modified = Json.N(o, "modified") }).ToList();
        }
        public static string Pack(byte[] d)
        {
            if (d.Length < 16000) return Convert.ToBase64String(d);
            var m = new MemoryStream();
            using (var z = new GZipStream(m, CompressionMode.Compress, true)) z.Write(d, 0, d.Length);
            return "gz:" + Convert.ToBase64String(m.ToArray());
        }
        public static byte[] Unpack(string s)
        {
            if (!s.StartsWith("gz:", StringComparison.Ordinal)) return Convert.FromBase64String(s);
            var m = new MemoryStream();
            using (var z = new GZipStream(new MemoryStream(Convert.FromBase64String(s.Substring(3))), CompressionMode.Decompress)) z.CopyTo(m);
            return m.ToArray();
        }
        public byte[] Get(string name) { return Unpack(Call("GET", "saves/" + Uri.EscapeDataString(name))); }
        public long Put(string name, byte[] data)
        {
            var text = Pack(data);
            var path = "saves/" + Uri.EscapeDataString(name);
            var parts = new List<string>();
            for (int i = 0; i < text.Length || i == 0; i += PART_CHARS) parts.Add(text.Substring(i, Math.Min(PART_CHARS, text.Length - i)));
            for (int i = 1; i < parts.Count; i++) Call("PUT", path + "?part=" + i, parts[i], "text/plain");
            return Json.N(Json.Obj(Call("PUT", path + (parts.Count > 1 ? "?parts=" + parts.Count : ""), parts[0], "text/plain")), "modified");
        }
        public Dictionary<string, object> PackInfo(string pack) { return Json.Obj(Call("GET", "pack/" + pack + "/info")); }
        public byte[] Piece(string pack, string version, int i) { return Convert.FromBase64String(Call("GET", "pack/" + pack + "/piece/" + version + "/" + i, null, null, 6)); }

        // plain download (GitHub), with a checksum
        public byte[] Download(string url, string sha256)
        {
            for (int t = 1; ; t++)
            {
                try
                {
                    var b = Task.Run(async () =>
                    {
                        using (var r = await http.GetAsync(url).ConfigureAwait(false))
                        {
                            r.EnsureSuccessStatusCode();
                            return await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        }
                    }).GetAwaiter().GetResult();
                    if (sha256 != null && Util.Sha(b) != sha256) throw new IOException("the download is damaged");
                    return b;
                }
                catch (Exception e)
                {
                    if (t >= 3) throw new IOException("Could not download " + url + ": " + (e.InnerException ?? e).Message, e);
                    Thread.Sleep(1500 * t);
                }
            }
        }
    }

    // --------------------------------------- one computer at a time (session)
    public class Session
    {
        readonly Cloud cloud; readonly string slot;
        readonly string id = Guid.NewGuid().ToString();
        public bool Claimed; public string LostTo;
        public Session(Cloud c, bool test) { cloud = c; slot = test ? "session?scope=test" : "session"; }
        public void Claim()
        {
            cloud.Call("POST", slot, Json.Write(new Dictionary<string, object> { { "id", id }, { "device", "PC (Celeste app)" } }));
            Claimed = true; LostTo = null;
        }
        // false once another computer has started the game
        public bool Still()
        {
            if (!Claimed) return true;
            if (LostTo != null) return false;
            var s = Json.Obj(cloud.Call("GET", slot, null, null, 2));
            var other = Json.S(s, "id");
            if (other == null || other == id) return true;
            var when = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(Json.N(s, "time")).ToLocalTime();
            LostTo = "Celeste was opened on another " + (Json.S(s, "device") ?? "computer") + " at " + when.ToString("HH:mm");
            Util.Log("[session] " + LostTo);
            return false;
        }
    }

    // ----------------------------------------------------------------- saves
    // Keeps Data\Saves in step with the cloud. For every file it remembers what
    // it looked like when both sides last agreed, so "changed here", "changed in
    // the cloud" and "changed in both" are known without comparing clocks. Only
    // when both changed does the newer side win, for all changed files together
    // (they belong to one save), and the other side's files are kept on this PC.
    public class SaveSync
    {
        static readonly Regex SyncedName = new Regex(@"^[A-Za-z0-9 _.'+\-]{1,100}\.celeste$");
        // screen settings belong to each device, not to the shared save
        static readonly string[] Screen = { "Fullscreen", "WindowScale", "ViewportPadding", "VSync" };
        // Everest settings that suit a PC with plenty of memory; the web keeps its own
        static readonly string[][] PcEverest = {
            new[] { "LazyLoading_Yes_I_Know_This_Can_Cause_Bugs", "false" }, // all graphics ready before playing
            new[] { "FastTextureLoading", "true" },
            new[] { "UnloadUnusedAudio", "false" }, // sounds stay loaded
            new[] { "LaunchWithoutIntro", "true" },
            new[] { "AutoUpdateModsOnStartup", "false" }, // the packs come from the cloud
        };
        const string EVEREST = "modsettings-Everest.celeste";
        const int KEEP = 30;

        readonly Cloud cloud; readonly string prefix, dir, stateFile, keptDir, screenFile;
        class Known { public string Hash; public long Modified; }
        readonly Dictionary<string, Known> known = new Dictionary<string, Known>();
        Dictionary<string, object> cloudScreen = new Dictionary<string, object>(), pcScreen = new Dictionary<string, object>();
        struct Look { public long Size, Time; }
        readonly Dictionary<string, Look> last = new Dictionary<string, Look>(), clean = new Dictionary<string, Look>();
        public string LastSent; public int Waiting;

        public SaveSync(Cloud c, string prefix, string dataDir)
        {
            cloud = c; this.prefix = prefix;
            dir = Path.Combine(dataDir, "Saves"); stateFile = Path.Combine(dataDir, "sync.json");
            keptDir = Path.Combine(dataDir, "Kept"); screenFile = Path.Combine(dataDir, "screen.json");
            Directory.CreateDirectory(dir);
            try
            {
                var o = Json.Obj(Util.ReadText(stateFile) ?? "{}");
                var files = Json.O(o, "files");
                if (files != null) foreach (var kv in files) { var f = (Dictionary<string, object>)kv.Value; known[kv.Key] = new Known { Hash = Json.S(f, "h"), Modified = Json.N(f, "m") }; }
                cloudScreen = Json.O(o, "cloudScreen") ?? cloudScreen;
            }
            catch (Exception e) { Util.Log("[saves] could not read sync.json, checking everything again: " + e.Message); known.Clear(); }
            try { pcScreen = Json.Obj(Util.ReadText(screenFile) ?? "{}"); } catch { }
        }
        void Remember()
        {
            var files = known.ToDictionary(k => k.Key, k => (object)new Dictionary<string, object> { { "h", k.Value.Hash }, { "m", k.Value.Modified } });
            Util.WriteText(stateFile, Json.Write(new Dictionary<string, object> { { "files", files }, { "cloudScreen", cloudScreen } }));
        }

        static string Tag(string xml, string t) { var m = Regex.Match(xml, "<" + t + ">([^<]*)</" + t + ">"); return m.Success ? m.Groups[1].Value : null; }
        static string SetTag(string xml, string t, string v) { return Regex.Replace(xml, "<" + t + ">[^<]*</" + t + ">", m => "<" + t + ">" + v + "</" + t + ">"); }
        static Regex Line(string key) { return new Regex("(?m)^" + key + ":[^\r\n]*"); }
        byte[] ToPc(string name, byte[] data)
        {
            if (name == EVEREST)
            {
                var y = Encoding.UTF8.GetString(data);
                foreach (var s in PcEverest)
                {
                    var m = Line(s[0]).Match(y);
                    cloudScreen["everest:" + s[0]] = m.Success ? m.Value : "";
                    y = m.Success ? Line(s[0]).Replace(y, s[0] + ": " + s[1]) : s[0] + ": " + s[1] + "\n" + y;
                }
                return new UTF8Encoding(false).GetBytes(y);
            }
            if (name != "settings.celeste") return data;
            var xml = Encoding.UTF8.GetString(data);
            foreach (var t in Screen)
            {
                var v = Tag(xml, t); if (v == null) continue;
                cloudScreen[t] = v;
                if (Json.S(pcScreen, t) != null) xml = SetTag(xml, t, Json.S(pcScreen, t));
            }
            return new UTF8Encoding(false).GetBytes(xml);
        }
        byte[] ToCloud(string name, byte[] data)
        {
            if (name == EVEREST)
            {
                var y = Encoding.UTF8.GetString(data);
                foreach (var s in PcEverest)
                {
                    var was = Json.S(cloudScreen, "everest:" + s[0]);
                    if (was == "") y = new Regex("(?m)^" + s[0] + ":[^\r\n]*\r?\n?").Replace(y, "");
                    else if (was != null) y = Line(s[0]).Replace(y, m => was);
                }
                return new UTF8Encoding(false).GetBytes(y);
            }
            if (name != "settings.celeste") return data;
            var xml = Encoding.UTF8.GetString(data);
            foreach (var t in Screen)
            {
                var v = Tag(xml, t); if (v == null) continue;
                pcScreen[t] = v;
                if (Json.S(cloudScreen, t) != null) xml = SetTag(xml, t, Json.S(cloudScreen, t));
            }
            Util.WriteText(screenFile, Json.Write(pcScreen));
            return new UTF8Encoding(false).GetBytes(xml);
        }

        Dictionary<string, FileInfo> Local()
        {
            return new DirectoryInfo(dir).GetFiles("*.celeste").Where(f => SyncedName.IsMatch(f.Name)).ToDictionary(f => f.Name);
        }
        static Look LookAt(FileInfo f) { f.Refresh(); return new Look { Size = f.Exists ? f.Length : -1, Time = f.Exists ? f.LastWriteTimeUtc.Ticks : 0 }; }

        string keptNow;
        void Keep(string name, byte[] data, string whose)
        {
            if (keptNow == null) keptNow = Path.Combine(keptDir, DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + " from " + whose);
            Util.WriteAtomic(Path.Combine(keptNow, name), data);
        }
        void TrimKept()
        {
            if (!Directory.Exists(keptDir)) return;
            foreach (var d in Directory.GetDirectories(keptDir).OrderByDescending(x => x).Skip(KEEP)) try { Directory.Delete(d, true); } catch { }
        }

        // Before the game starts. seedPrefix: test starts copy another save the first time.
        public string Pull(string seedPrefix = null)
        {
            keptNow = null;
            var all = cloud.List();
            var remote = all.Where(x => x.Name.StartsWith(prefix, StringComparison.Ordinal)).ToDictionary(x => x.Name.Substring(prefix.Length), x => x);
            if (remote.Count == 0 && seedPrefix != null && Local().Count == 0)
            {
                foreach (var s in all.Where(x => x.Name.StartsWith(seedPrefix, StringComparison.Ordinal) && SyncedName.IsMatch(x.Name.Substring(seedPrefix.Length))))
                { var n = s.Name.Substring(seedPrefix.Length); Util.WriteAtomic(Path.Combine(dir, n), ToPc(n, cloud.Get(s.Name))); }
                return "copied for the test";
            }
            foreach (var bad in remote.Keys.Where(k => !SyncedName.IsMatch(k)).ToList()) remote.Remove(bad);
            var local = Local();
            var here = new List<string>(); var there = new List<string>();
            foreach (var f in local.Values)
            {
                Known k; known.TryGetValue(f.Name, out k);
                if (k == null || k.Hash != Util.Sha(Util.ReadShared(f.FullName))) here.Add(f.Name);
            }
            foreach (var r in remote)
            {
                Known k; known.TryGetValue(r.Key, out k);
                if (k == null || k.Modified != r.Value.Modified || !local.ContainsKey(r.Key)) there.Add(r.Key);
            }
            // fetch all changed cloud files first: nothing is written until all are here
            var got = new Dictionary<string, byte[]>();
            Parallel.ForEach(there, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n => { var b = cloud.Get(remote[n].Name); lock (got) got[n] = b; });
            foreach (var n in there) got[n] = ToPc(n, got[n]);
            // same content on both sides is no difference
            foreach (var n in there.Where(here.Contains).ToList())
                if (Util.Sha(got[n]) == Util.Sha(Util.ReadShared(local[n].FullName)))
                {
                    known[n] = new Known { Hash = Util.Sha(got[n]), Modified = remote[n].Modified };
                    here.Remove(n); there.Remove(n);
                }
            string result;
            bool mine = false;
            if (here.Count > 0 && there.Count > 0)
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var newestHere = here.Max(n => local[n].LastWriteTimeUtc) + cloud.ClockOffset;
                var newestThere = epoch.AddMilliseconds(there.Max(n => remote[n].Modified));
                mine = newestHere > newestThere;
                result = mine ? "this PC's save is newer; the cloud's copy is kept in Data\\Kept" : "the cloud's save is newer; this PC's copy is kept in Data\\Kept";
                if (mine)
                {
                    foreach (var n in there) Keep(n, got[n], "the cloud");
                    // this PC's version of every differing file goes up
                    foreach (var n in there) if (local.ContainsKey(n)) known[n] = new Known { Hash = "", Modified = 0 };
                }
                else foreach (var n in here)
                    {
                        Keep(n, Util.ReadShared(local[n].FullName), "this PC");
                        if (!there.Contains(n))
                        {
                            if (remote.ContainsKey(n)) { got[n] = ToPc(n, cloud.Get(remote[n].Name)); there.Add(n); }
                            else File.Delete(local[n].FullName);
                        }
                    }
                TrimKept();
            }
            else result = there.Count > 0 ? "loaded " + there.Count + " files" : here.Count > 0 ? here.Count + " files wait to be sent" : "already up to date";
            foreach (var n in there)
            {
                if (mine && local.ContainsKey(n)) continue;
                Util.WriteAtomic(Path.Combine(dir, n), got[n]);
                known[n] = new Known { Hash = Util.Sha(got[n]), Modified = remote[n].Modified };
            }
            Remember();
            clean.Clear(); last.Clear();
            Util.Log("[saves] " + result);
            return result;
        }

        // Sends what changed. calm: only files that looked the same twice in a row
        // (the game has finished writing them). Returns how many went up.
        public int Push(bool calm, Func<bool> allowed)
        {
            var todo = new List<FileInfo>(); int restless = 0;
            foreach (var f in Local().Values)
            {
                var now = LookAt(f); Look l;
                if (clean.TryGetValue(f.Name, out l) && l.Equals(now)) continue;
                if (calm && !(last.TryGetValue(f.Name, out l) && l.Equals(now))) { last[f.Name] = now; restless++; continue; }
                todo.Add(f);
            }
            Waiting = todo.Count + restless;
            int sent = 0; Exception first = null; bool asked = false;
            foreach (var f in todo)
            {
                try
                {
                    var look = LookAt(f);
                    var data = Util.ReadShared(f.FullName);
                    if (!LookAt(f).Equals(look) || data.Length == 0) continue; // still being written
                    var hash = Util.Sha(data);
                    Known k;
                    if (known.TryGetValue(f.Name, out k) && k.Hash == hash) { clean[f.Name] = look; Waiting--; continue; }
                    if (!asked) { if (!allowed()) return sent; asked = true; }
                    var m = cloud.Put(prefix + f.Name, ToCloud(f.Name, data));
                    known[f.Name] = new Known { Hash = hash, Modified = m };
                    Remember();
                    clean[f.Name] = look; Waiting--; sent++;
                    Util.Log("[saves] sent " + f.Name);
                }
                catch (LockedException) { throw; }
                catch (Exception e) { if (first == null) first = new IOException("could not send " + f.Name + ": " + e.Message, e); }
            }
            if (sent > 0) LastSent = DateTime.Now.ToString("HH:mm");
            if (first != null) throw first;
            return sent;
        }

        // The game ran without its map pack: nothing it wrote may reach the cloud.
        // Changed files move to Kept and come back from the cloud at the next load.
        // Only what it wrote itself (since); unsent progress from before stays.
        public void Discard(DateTime since)
        {
            keptNow = null;
            foreach (var f in Local().Values)
            {
                if (f.LastWriteTimeUtc < since) continue;
                var data = Util.ReadShared(f.FullName); Known k;
                if (known.TryGetValue(f.Name, out k) && k.Hash == Util.Sha(data)) continue;
                Keep(f.Name, data, "a start without mods");
                File.Delete(f.FullName); known.Remove(f.Name);
            }
            Remember(); clean.Clear(); last.Clear(); TrimKept();
        }
        // one full copy of the save from before the PC version was ever played
        public void FirstCopy(string to)
        {
            if (Directory.Exists(to)) return;
            foreach (var f in Local().Values) Util.WriteAtomic(Path.Combine(to + ".part", f.Name), Util.ReadShared(f.FullName));
            if (Directory.Exists(to + ".part")) Directory.Move(to + ".part", to);
        }

        // first start without internet: no Everest settings yet
        public void PcSettings()
        {
            var p = Path.Combine(dir, EVEREST);
            if (!File.Exists(p)) Util.WriteText(p, string.Concat(PcEverest.Select(s => s[0] + ": " + s[1] + "\n")));
        }
    }

    // ------------------------------------------------- mod packs and Everest
    public static class Install
    {
        // Brings Packs\<pack>\Mods in step with the cloud's pack. Mods the user
        // put there himself are left alone.
        public static void Pack(Cloud cloud, string root, string pack, Action<string, double> progress)
        {
            var home = Path.Combine(root, "Packs", pack); var mods = Path.Combine(home, "Mods"); var mark = Path.Combine(home, "pack.json");
            Directory.CreateDirectory(mods);
            var have = Json.Obj(Util.ReadText(mark) ?? "{}");
            var info = cloud.PackInfo(pack);
            if (info == null) { if (Json.S(have, "key") != null) return; throw new IOException("This map pack is not online"); }
            var version = Json.S(info, "version"); int pieces = (int)Json.N(info, "pieces"); long size = Json.N(info, "size");
            var key = version + "+" + pieces;
            object fl; var old = have.TryGetValue("files", out fl) ? ((List<object>)fl).Cast<string>().ToList() : new List<string>();
            if (Json.S(have, "key") == key && old.All(f => File.Exists(Path.Combine(mods, f)))) return;

            // download, going on where a broken-off download stopped
            var tar = Path.Combine(home, "download.tar"); var doneFile = Path.Combine(home, "download.txt");
            var lines = File.Exists(doneFile) && File.Exists(tar) ? File.ReadAllLines(doneFile) : new string[0];
            var done = new HashSet<int>();
            if (lines.Length > 0 && lines[0] == key) { int x; foreach (var l in lines.Skip(1)) if (int.TryParse(l, out x)) done.Add(x); }
            else { File.Delete(tar); File.WriteAllText(doneFile, key + "\n"); }
            using (var f = new FileStream(tar, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                f.SetLength(size);
                int n = done.Count;
                Parallel.ForEach(Enumerable.Range(0, pieces).Where(i => !done.Contains(i)), new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
                {
                    var b = cloud.Piece(pack, version, i);
                    if (b.Length != Math.Min(Cloud.PIECE, size - (long)i * Cloud.PIECE)) throw new IOException("piece " + i + " has the wrong size");
                    lock (f)
                    {
                        f.Position = (long)i * Cloud.PIECE; f.Write(b, 0, b.Length); f.Flush();
                        File.AppendAllText(doneFile, i + "\n");
                        n++; progress("Downloading the map pack", (double)n / pieces);
                    }
                });
            }
            progress("Unpacking the map pack", 1);
            var fresh = Path.Combine(home, "new"); Util.DeleteDir(fresh); Directory.CreateDirectory(fresh);
            var names = Untar(tar, fresh);
            if (names.Count == 0) throw new IOException("the pack is empty");
            foreach (var f in names) // every zip must open before anything is replaced
                using (var z = ZipFile.OpenRead(Path.Combine(fresh, f))) if (z.Entries.Count == 0) throw new IOException(f + " is empty");
            File.Delete(mark);
            foreach (var f in old.Where(f => !names.Contains(f))) File.Delete(Path.Combine(mods, f));
            foreach (var f in names) { var to = Path.Combine(mods, f); File.Delete(to); File.Move(Path.Combine(fresh, f), to); }
            Util.WriteText(mark, Json.Write(new Dictionary<string, object> { { "key", key }, { "files", names } }));
            Util.DeleteDir(fresh); File.Delete(tar); File.Delete(doneFile);
            Util.Log("[packs] " + pack + " is now " + key + " (" + names.Count + " mods)");
        }
        // Mods that were altered only to survive in a browser (upload_packs.py
        // EMPTIED, ARG_FIXED): the PC uses the same version as its author made it.
        public static void Originals(Cloud cloud, string root, string pack, object list, Action<string, double> progress)
        {
            if (!(list is List<object>)) return;
            foreach (Dictionary<string, object> o in (List<object>)list)
            {
                var file = Json.S(o, "file"); var sha = Json.S(o, "sha256"); var to = Path.Combine(root, "Packs", pack, "Mods", file);
                if (!File.Exists(to) || Util.ShaFile(to) == sha) continue;
                progress("Getting the original " + Path.GetFileNameWithoutExtension(file), 0);
                Util.WriteAtomic(to, cloud.Download(Json.S(o, "url"), sha));
                Util.Log("[packs] original " + file);
            }
        }
        // This Everest always reads Game\Mods, so that folder is a link to the
        // chosen pack's folder.
        public static void Choose(string root, string pack)
        {
            var link = Path.Combine(root, "Game", "Mods"); var target = Path.Combine(root, "Packs", pack, "Mods");
            var d = new DirectoryInfo(link);
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(link, false); // the link only
            else if (d.Exists) Directory.Move(link, Path.Combine(root, "Game", "Mods (unused) " + DateTime.Now.ToString("yyyyMMddHHmmss")));
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true });
            p.WaitForExit();
            if (!Directory.Exists(link) || Directory.GetFiles(link, "*.zip").Length != Directory.GetFiles(target, "*.zip").Length)
                throw new IOException("could not connect the map pack to the game");
        }
        public static bool HavePack(string root, string pack) { return File.Exists(Path.Combine(root, "Packs", pack, "pack.json")); }

        static List<string> Untar(string tar, string to)
        {
            var names = new List<string>(); var h = new byte[512]; var buf = new byte[1 << 20];
            using (var f = File.OpenRead(tar))
                for (; ; )
                {
                    int got = 0; while (got < 512) { int r = f.Read(h, got, 512 - got); if (r <= 0) break; got += r; }
                    if (got < 512 || h.All(b => b == 0)) return names;
                    Func<int, int, string> text = (o, l) => Encoding.UTF8.GetString(h, o, l).Split('\0')[0];
                    var name = text(345, 155); name = (name.Length > 0 ? name + "/" : "") + text(0, 100);
                    long size = Convert.ToInt64(text(124, 12).Trim(), 8);
                    long next = f.Position + (size + 511) / 512 * 512;
                    var file = name.Substring(name.LastIndexOf('/') + 1);
                    if ((h[156] == '0' || h[156] == 0) && name.StartsWith("Celeste/Mods/", StringComparison.Ordinal) && Regex.IsMatch(file, @"^[A-Za-z0-9_.\-]+\.zip$"))
                    {
                        using (var o = File.Create(Path.Combine(to, file)))
                            for (long left = size; left > 0;)
                            {
                                int r = f.Read(buf, 0, (int)Math.Min(left, buf.Length)); if (r <= 0) throw new IOException("the pack ends early");
                                o.Write(buf, 0, r); left -= r;
                            }
                        if (!names.Contains(file)) names.Add(file); // a stand-in is followed by the real one
                    }
                    f.Position = next;
                }
        }

        // The mod loader, the same version the web game runs (so the shared save
        // always fits both). Everest's own installer does the work.
        public static void Everest(Cloud cloud, string root, Dictionary<string, object> want, Action<string, double> progress)
        {
            var game = Path.Combine(root, "Game"); var mark = Path.Combine(root, "Data", "everest.txt");
            var version = Json.N(want, "version").ToString();
            if ((Util.ReadText(mark) ?? "").Trim() == version && File.Exists(Path.Combine(game, "Celeste.dll"))) return;
            progress("Downloading the mod loader", 0);
            var zip = cloud.Download(Json.S(want, "url"), Json.S(want, "sha256"));
            progress("Installing the mod loader (a minute or two)", 1);
            // files copied from a read-only place stay marked read-only on Windows
            foreach (var f in new DirectoryInfo(game).GetFiles("*", SearchOption.AllDirectories)) if (f.IsReadOnly) f.IsReadOnly = false;
            var full = Path.GetFullPath(game) + Path.DirectorySeparatorChar;
            using (var z = new ZipArchive(new MemoryStream(zip)))
                foreach (var e in z.Entries)
                {
                    if (!e.FullName.StartsWith("main/", StringComparison.Ordinal) || e.FullName.EndsWith("/")) continue;
                    var to = Path.GetFullPath(Path.Combine(game, e.FullName.Substring(5)));
                    if (!to.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new IOException("bad file name in the mod loader");
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (var i = e.Open()) using (var o = File.Create(to)) i.CopyTo(o);
                }
            var p = new Process { StartInfo = new ProcessStartInfo(Path.Combine(game, "MiniInstaller-win64.exe")) { WorkingDirectory = game, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true } };
            var log = new StringBuilder();
            DataReceivedEventHandler on = (s, a) => { if (a.Data != null) lock (log) log.AppendLine(a.Data); };
            p.OutputDataReceived += on; p.ErrorDataReceived += on;
            p.Start(); p.StandardInput.Close(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(15 * 60 * 1000)) { p.Kill(); throw new IOException("installing the mod loader took too long"); }
            p.WaitForExit();
            Util.WriteText(Path.Combine(root, "Data", "everest-install.log"), log.ToString());
            if (p.ExitCode != 0 || !File.Exists(Path.Combine(game, "Celeste.dll")) || !File.Exists(Path.Combine(game, "Celeste.Mod.mm.dll")))
                throw new IOException("installing the mod loader failed (Data\\everest-install.log says why)");
            Util.WriteText(mark, version);
            Util.Log("[everest] installed " + version);
        }
    }
}
