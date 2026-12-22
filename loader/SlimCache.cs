using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using System.Threading.Tasks;

// Small copies of the maps (asked 22 Dec 2026: faster loading).
//
// Celeste reads all 147 Strawberry Jam maps completely at every start, and
// SlimMaps.cs then throws their rooms' contents away again. Here, the first
// start writes a small copy of each map next to the game (only what the game
// and the mods count: strawberries, hearts, checkpoints, cassettes, spawn
// points; no tiles, decorations or other objects), and later starts read those
// instead. They go through the game's own map reader, so every total is worked
// out by the same code as before. A map is still read in full from the mod when
// it is entered (SlimEnsure -> Reload).
//
// How: Everest keeps a list of all mod files (Everest.Content.Map). Before the
// game starts loading, the maps in that list are pointed at the small copies;
// at the title screen the real ones are put back. No code of the game is
// changed for this: a first version did (a hook on the map reader), and
// changing code while the game's loading threads run crashed one start in two.
//
// Same maps as SlimMaps.cs: never lobbies, gyms or vanilla maps. The copies
// live in Celeste/SlimMaps/<key>, and the key changes with the mod files, so
// other mod versions never read old copies. ?slimcache=0 turns it off.
public static partial class CelesteLoader
{
    const string SlimCacheVersion = "2";
    const string SlimCacheRoot = "/libsdl/Celeste/SlimMaps";
    const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static string slimCacheDir;
    static bool slimUsed; // this start read small copies
    static readonly Dictionary<string, object> slimRealAssets = new();

    static IDictionary SlimContent() =>
        (IDictionary)celeste.GetType("Celeste.Mod.Everest+Content")?.GetField("Map", AnyMember)?.GetValue(null);

    static string SlimCopyOf(string sid) => slimCacheDir + "/" + sid.Replace("%", "%25").Replace("/", "%2F") + ".bin";

    // the mod maps in Everest's list: key, map name, asset
    static List<(string key, string sid, object asset)> SlimMapAssets(IDictionary content)
    {
        var list = new List<(string, string, object)>();
        foreach (DictionaryEntry e in content)
        {
            if (e.Value == null || e.Key is not string key || !key.StartsWith("Maps/")) continue;
            if ((F(e.Value, "Type")?.GetValue(e.Value) as Type)?.Name != "AssetTypeMap") continue;
            var sid = key.Substring(5);
            if (GroupOf(sid) != null) list.Add((key, sid, e.Value));
        }
        return list;
    }

    // Called and waited for before the game's first frame, when nothing else
    // of the game is running yet.
    [JSExport]
    internal static Task<string> UseSmallMaps() => Task.FromResult(UseSmallMapsNow());

    static string UseSmallMapsNow()
    {
        try
        {
            var mods = Directory.GetFiles("/libsdl/Celeste/Mods", "*.zip").OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var content = SlimContent();
            if (mods.Length == 0 || content == null) return "no mods";
            // no per-map loading, no small copies: a map must be read in full when entered
            if (!InstallSlimHook()) return "off";
            ulong h = 14695981039346656037;
            foreach (var b in Encoding.UTF8.GetBytes(SlimCacheVersion + string.Concat(mods.Select(m => "|" + Path.GetFileName(m) + ":" + new FileInfo(m).Length))))
                h = (h ^ b) * 1099511628211;
            slimCacheDir = SlimCacheRoot + "/" + h.ToString("x16");
            // only a finished set is used (the file "done" is written last)
            if (!File.Exists(slimCacheDir + "/done")) return "none yet, made at the title screen";
            var ctor = celeste.GetType("Celeste.Mod.FileSystemModAsset").GetConstructors(AnyMember).First(c => !c.IsStatic);
            int full = 0;
            lock (content)
                foreach (var (key, sid, real) in SlimMapAssets(content))
                {
                    var copy = SlimCopyOf(sid);
                    if (!File.Exists(copy)) { full++; continue; }
                    var small = ctor.Invoke(new object[] { null, copy });
                    foreach (var name in new[] { "Source", "Type", "Format", "PathVirtual", "Children", "Targets" })
                    {
                        var f = AssetField(small, name);
                        f?.SetValue(small, f.GetValue(real));
                    }
                    slimRealAssets[key] = real;
                    content[key] = small;
                }
            slimUsed = slimRealAssets.Count > 0;
            return $"{slimRealAssets.Count} maps read from small copies" + (full > 0 ? $", {full} in full" : "");
        }
        catch (Exception e)
        {
            SlimRealMapsBack();
            return "off: " + (e.InnerException ?? e).Message;
        }
    }

    // the field on ModAsset itself (ModAsset<T> hides Source with a property)
    static FieldInfo AssetField(object asset, string name)
    {
        for (var t = asset.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly) is { } f) return f;
        return null;
    }

    // From here on every map is read in full again.
    static void SlimRealMapsBack()
    {
        if (slimRealAssets.Count == 0) return;
        var content = SlimContent();
        lock (content)
            foreach (var (key, real) in slimRealAssets) content[key] = real;
        slimRealAssets.Clear();
    }

    // Per-map loading did not start: no map may stay in its small form.
    static void SlimUndo()
    {
        SlimRealMapsBack();
        if (!slimUsed) return;
        slimUsed = false;
        int n = 0;
        var areas = (IList)celeste.GetType("Celeste.AreaData").GetField("Areas", AnyMember).GetValue(null);
        foreach (var ad in areas)
        {
            if (ad == null || GroupOf(SidOf(ad)) == null) continue;
            if (F(ad, "Mode")?.GetValue(ad) is not Array modes) continue;
            foreach (var mp in modes)
            {
                var map = mp == null ? null : F(mp, "MapData")?.GetValue(mp);
                if (map != null) { Reload(map); n++; }
            }
        }
        Console.WriteLine($"[slim] read {n} maps in full again");
    }

    // At the title screen of a start without small copies: make them.
    static void SlimMakeCopies()
    {
        if (slimCacheDir == null || File.Exists(slimCacheDir + "/done")) return;
        try
        {
            var clock = Stopwatch.StartNew();
            // copies made for other mod versions
            if (Directory.Exists(SlimCacheRoot))
                foreach (var d in Directory.GetDirectories(SlimCacheRoot).Where(d => Path.GetFullPath(d) != Path.GetFullPath(slimCacheDir)).Skip(1))
                    try { Directory.Delete(d, true); } catch { }
            Directory.CreateDirectory(slimCacheDir);
            var names = SlimCountedNames();
            var content = SlimContent();
            List<(string key, string sid, object asset)> maps;
            lock (content) maps = SlimMapAssets(content);
            long from = 0, to = 0;
            int failed = 0;
            foreach (var (_, sid, asset) in maps)
            {
                try
                {
                    var bytes = (byte[])asset.GetType().GetProperty("Data").GetValue(asset);
                    var small = SlimFile.Make(bytes, names);
                    File.WriteAllBytes(SlimCopyOf(sid), small);
                    from += bytes.Length;
                    to += small.Length;
                }
                catch (Exception e)
                {
                    try { File.Delete(SlimCopyOf(sid)); } catch { }
                    if (failed++ == 0) Console.WriteLine($"[slim] no small copy of {sid}: {(e.InnerException ?? e).Message}");
                }
            }
            File.WriteAllText(slimCacheDir + "/done", maps.Count.ToString());
            Console.WriteLine($"[slim] made small copies of {maps.Count - failed} maps ({from >> 20} -> {to >> 20} MB) in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception e) { Console.WriteLine("[slim] could not make small copies: " + (e.InnerException ?? e).Message); }
    }

    // names the game or a mod looks at while counting a map
    static readonly string[] SlimAlways = { "player", "strawberry", "goldenBerry", "memorialTextController", "checkpoint", "cassette", "blackGem" };
    static readonly string[] SlimParts = { "berry", "heart", "gem", "cassette", "checkpoint", "collab", "spawn" };

    static HashSet<string> SlimCountedNames()
    {
        var names = new HashSet<string>(SlimAlways, StringComparer.OrdinalIgnoreCase);
        var berries = celeste.GetType("Celeste.Mod.StrawberryRegistry").GetMethod("GetBerryNames", AnyMember).Invoke(null, null);
        foreach (var b in (IEnumerable)berries) names.Add((string)b);
        // what each mod registered to be told about ("entity:<name>", "trigger:<name>")
        var areas = (IList)celeste.GetType("Celeste.AreaData").GetField("Areas", AnyMember).GetValue(null);
        var mode = ((Array)F(areas[0], "Mode").GetValue(areas[0])).GetValue(0);
        var map = F(mode, "MapData").GetValue(mode);
        var fixupT = celeste.GetType("Celeste.Mod.MapDataFixup");
        var fixup = fixupT.GetConstructors(AnyMember).First(x => !x.IsStatic && x.GetParameters().Length == 1).Invoke(new[] { map });
        foreach (var p in (IEnumerable)fixupT.GetField("Processors", AnyMember).GetValue(fixup))
        {
            var steps = p.GetType().GetProperty("Steps", AnyMember).GetValue(p) as IDictionary;
            var whole = new List<string>();
            if (steps != null)
                foreach (string s in steps.Keys)
                {
                    int i = s.IndexOf(':');
                    if (i > 0) names.Add(s.Substring(i + 1)); else whole.Add(s);
                }
            Console.WriteLine($"[slim] counts maps: {p.GetType().FullName}{(whole.Count > 0 ? " (" + string.Join(", ", whole) + ")" : "")}");
        }
        Console.WriteLine($"[slim] keeping {names.Count} kinds of objects in the small copies");
        return names;
    }

    // Reads a map file and writes it again in the same format, without what
    // only matters while playing it.
    internal sealed class SlimFile
    {
        sealed class Node
        {
            public string Name;
            public List<(string key, object value)> Attrs = new();
            public List<Node> Kids = new();
        }

        // a run-length packed text (tiles), kept packed
        sealed class Packed { public byte[] Bytes; }

        static readonly HashSet<string> Tiles = new() { "solids", "bg", "objtiles", "fgtiles", "bgtiles" };
        string[] read;
        readonly Dictionary<string, short> lookup = new();
        readonly List<string> strings = new();
        HashSet<string> keep;

        public static byte[] Make(byte[] map, HashSet<string> keep) => new SlimFile { keep = keep }.Run(map);

        byte[] Run(byte[] map)
        {
            var r = new BinaryReader(new MemoryStream(map));
            var header = r.ReadString();
            if (header != "CELESTE MAP") throw new Exception("not a map file");
            var package = r.ReadString();
            read = new string[r.ReadInt16()];
            for (int i = 0; i < read.Length; i++) read[i] = r.ReadString();
            var root = Read(r);

            var body = new MemoryStream();
            var w = new BinaryWriter(body);
            Write(w, root, 0, null);
            w.Flush();
            var file = new MemoryStream();
            var f = new BinaryWriter(file);
            f.Write(header);
            f.Write(package);
            f.Write(checked((short)strings.Count));
            foreach (var s in strings) f.Write(s);
            f.Flush();
            body.WriteTo(file);
            return file.ToArray();
        }

        Node Read(BinaryReader r)
        {
            var n = new Node { Name = read[r.ReadInt16()] };
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                var key = read[r.ReadInt16()];
                byte type = r.ReadByte();
                n.Attrs.Add((key, type switch
                {
                    0 => r.ReadBoolean(),
                    1 => (int)r.ReadByte(),
                    2 => (int)r.ReadInt16(),
                    3 => r.ReadInt32(),
                    4 => r.ReadSingle(),
                    5 => read[r.ReadInt16()],
                    6 => r.ReadString(),
                    7 => new Packed { Bytes = r.ReadBytes(r.ReadInt16()) },
                    _ => throw new Exception("unknown value type " + type),
                }));
            }
            int kids = r.ReadInt16();
            for (int i = 0; i < kids; i++) n.Kids.Add(Read(r));
            return n;
        }

        short Str(string s)
        {
            if (lookup.TryGetValue(s, out var i)) return i;
            i = checked((short)strings.Count);
            strings.Add(s);
            return lookup[s] = i;
        }

        bool Keep(string n) => keep.Contains(n) || SlimParts.Any(p => n.Contains(p, StringComparison.OrdinalIgnoreCase));

        // depth: 0 map, 1 its parts, 2 a room (inside "levels"), 3 the room's parts
        void Write(BinaryWriter w, Node n, int depth, string parent)
        {
            bool room = depth == 3 && parent == "level";
            bool tiles = room && Tiles.Contains(n.Name);
            bool decals = room && (n.Name == "fgdecals" || n.Name == "bgdecals");
            bool objects = room && (n.Name == "entities" || n.Name == "triggers");
            w.Write(Str(n.Name));
            var attrs = tiles ? n.Attrs.Where(a => a.key != "innerText").ToList() : n.Attrs;
            w.Write(checked((byte)attrs.Count));
            foreach (var (key, value) in attrs)
            {
                w.Write(Str(key));
                switch (value)
                {
                    case bool b: w.Write((byte)0); w.Write(b); break;
                    case int i: w.Write((byte)3); w.Write(i); break;
                    case float f: w.Write((byte)4); w.Write(f); break;
                    case string s: w.Write((byte)6); w.Write(s); break;
                    case Packed p: w.Write((byte)7); w.Write((short)p.Bytes.Length); w.Write(p.Bytes); break;
                }
            }
            var kids = decals ? new List<Node>() : objects ? n.Kids.Where(k => Keep(k.Name)).ToList() : n.Kids;
            w.Write(checked((short)kids.Count));
            var tag = depth == 1 && n.Name == "levels" ? "levels" : depth == 2 && parent == "levels" ? "level" : "";
            foreach (var kid in kids) Write(w, kid, depth + 1, tag);
        }
    }
}
