using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

// Small copies of the maps (asked 22 Dec 2026: faster loading).
//
// Celeste reads all 147 Strawberry Jam maps completely at every start, and
// SlimMaps.cs then throws their rooms' contents away again. Here, the first
// start writes a small copy of each map next to the game (only what the game
// and the mods count: strawberries, hearts, checkpoints, cassettes, spawn
// points; no tiles, decorations or other objects), and later starts read those
// small copies instead. They go through the game's own map reader, so every
// total is worked out by the same code as before. A map is still read in full
// from the mod when it is entered (SlimEnsure -> Reload).
//
// Same maps as SlimMaps.cs: never lobbies, gyms or vanilla maps. The copies
// live in Celeste/SlimMaps/<key>, and the key changes with the mod files, so
// other mod versions never read old copies. ?slimcache=0 turns it off.
public static partial class CelesteLoader
{
    const string SlimCacheVersion = "1";
    const string SlimCacheRoot = "/libsdl/Celeste/SlimMaps";
    static bool slimCacheOn;          // only while the game loads its maps at the start
    static string slimCacheDir;
    static HashSet<string> slimNames; // object names that are kept
    static int slimServed, slimSaved, slimSaveFailed;
    static long slimReadMs, slimSaveMs, slimCountMs;
    static ILHook slimReadHook;
    [ThreadStatic] static string slimPending;
    [ThreadStatic] static Stopwatch slimReadClock;

    static string SlimCacheStart()
    {
        try
        {
            var mods = Directory.GetFiles("/libsdl/Celeste/Mods", "*.zip").OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (mods.Length == 0) return "no mods";
            ulong h = 14695981039346656037;
            foreach (var b in Encoding.UTF8.GetBytes(SlimCacheVersion + string.Concat(mods.Select(m => "|" + Path.GetFileName(m) + ":" + new FileInfo(m).Length))))
                h = (h ^ b) * 1099511628211;
            slimCacheDir = SlimCacheRoot + "/" + h.ToString("x16");
            Directory.CreateDirectory(slimCacheDir);
            // copies made for older mod versions
            foreach (var d in Directory.GetDirectories(SlimCacheRoot).Where(d => d != slimCacheDir).Skip(2))
                try { Directory.Delete(d, true); } catch { }

            var packer = celeste.GetType("Celeste.BinaryPacker");
            var read = packer.GetMethod("FromBinary", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (read == null) return "map reader not found";
            slimReadHook = new ILHook(read, il =>
            {
                var c = new ILCursor(il);
                c.Emit(OpCodes.Ldarg_0);
                c.Emit(OpCodes.Call, typeof(CelesteLoader).GetMethod(nameof(SlimReadPath)));
                c.Emit(OpCodes.Starg, 0);
                while (c.TryGotoNext(MoveType.AfterLabel, i => i.MatchRet()))
                {
                    c.Emit(OpCodes.Dup);
                    c.Emit(OpCodes.Call, typeof(CelesteLoader).GetMethod(nameof(SlimReadDone)));
                    c.Index++;
                }
            });
            slimCacheOn = true;
            return $"on, {Directory.GetFiles(slimCacheDir, "*.bin").Length} small copies here";
        }
        catch (Exception e) { slimCacheOn = false; return "off: " + (e.InnerException ?? e).Message; }
    }

    // "/Content/Maps/StrawberryJam2021/3-Advanced/Vamp.bin" -> its small copy
    static string SlimCopyOf(string path)
    {
        int i = path?.LastIndexOf("/Maps/", StringComparison.Ordinal) ?? -1;
        if (i < 0 || !path.EndsWith(".bin")) return null;
        var sid = path.Substring(i + 6, path.Length - i - 10);
        if (GroupOf(sid) == null) return null;
        return slimCacheDir + "/" + sid.Replace("%", "%25").Replace("/", "%2F") + ".bin";
    }

    // called at the start of the game's map reader: which file to read
    public static string SlimReadPath(string path)
    {
        slimPending = null;
        slimReadClock = null;
        if (!slimCacheOn) return path;
        slimReadClock = Stopwatch.StartNew();
        try
        {
            var copy = SlimCopyOf(path);
            if (copy == null) return path;
            if (File.Exists(copy)) { slimServed++; return copy; }
            slimPending = copy;
        }
        catch { }
        return path;
    }

    // called when the map reader is done, before anything changes what it read
    public static void SlimReadDone(object root)
    {
        if (slimReadClock != null) slimReadMs += slimReadClock.ElapsedMilliseconds;
        slimReadClock = null;
        var copy = slimPending;
        slimPending = null;
        if (copy == null || !slimCacheOn || root == null) return;
        var clock = Stopwatch.StartNew();
        try
        {
            slimNames ??= SlimCountedNames();
            var bytes = new SlimWriter(root.GetType(), slimNames).Write(root);
            File.WriteAllBytes(copy + ".tmp", bytes);
            File.Move(copy + ".tmp", copy, true);
            slimSaved++;
        }
        catch (Exception e)
        {
            if (slimSaveFailed++ == 0) Console.WriteLine("[slim] could not keep a small copy: " + (e.InnerException ?? e).Message);
        }
        slimSaveMs += clock.ElapsedMilliseconds;
    }

    // names the game or a mod looks at while counting a map
    static readonly string[] SlimAlways = { "player", "strawberry", "goldenBerry", "memorialTextController", "checkpoint", "cassette", "blackGem" };
    static readonly string[] SlimParts = { "berry", "heart", "gem", "cassette", "checkpoint", "collab", "spawn" };

    static HashSet<string> SlimCountedNames()
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var names = new HashSet<string>(SlimAlways, StringComparer.OrdinalIgnoreCase);
        var berries = celeste.GetType("Celeste.Mod.StrawberryRegistry").GetMethod("GetBerryNames", any).Invoke(null, null);
        foreach (var b in (IEnumerable)berries) names.Add((string)b);
        // what each mod registered to be told about ("entity:<name>", "trigger:<name>")
        var areas = (IList)celeste.GetType("Celeste.AreaData").GetField("Areas", any).GetValue(null);
        var mode = ((Array)F(areas[0], "Mode").GetValue(areas[0])).GetValue(0);
        var map = F(mode, "MapData").GetValue(mode);
        var fixupT = celeste.GetType("Celeste.Mod.MapDataFixup");
        var fixup = fixupT.GetConstructors(any).First(x => !x.IsStatic && x.GetParameters().Length == 1).Invoke(new[] { map });
        foreach (var p in (IEnumerable)fixupT.GetField("Processors", any).GetValue(fixup))
        {
            var steps = p.GetType().GetProperty("Steps", any).GetValue(p) as IDictionary;
            var whole = new List<string>();
            if (steps != null)
                foreach (string s in steps.Keys)
                {
                    int i = s.IndexOf(':');
                    if (i > 0) names.Add(s.Substring(i + 1)); else whole.Add(s);
                }
            bool ownRun = p.GetType().GetMethod("Run", any).DeclaringType.Name != "EverestMapDataProcessor";
            Console.WriteLine($"[slim] counts maps: {p.GetType().FullName}, {steps?.Count ?? 0} steps{(whole.Count > 0 ? " (" + string.Join(", ", whole) + ")" : "")}{(ownRun ? ", own Run" : "")}");
        }
        Console.WriteLine($"[slim] keeping {names.Count} kinds of objects in the small copies: {string.Join(", ", names)}");
        return names;
    }

    // Maps read from small copies must never stay that way if per-map loading
    // could not start: read them all in full again.
    static void SlimCacheUndo()
    {
        slimCacheOn = false;
        if (slimServed == 0) return;
        int n = 0;
        foreach (var map in SlimAllMaps()) { Reload(map); n++; }
        slimServed = 0;
        Console.WriteLine($"[slim] read {n} maps in full again");
    }

    static IEnumerable<object> SlimAllMaps()
    {
        var areas = (IList)celeste.GetType("Celeste.AreaData").GetField("Areas", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        foreach (var ad in areas)
        {
            if (ad == null || GroupOf(SidOf(ad)) == null) continue;
            if (F(ad, "Mode")?.GetValue(ad) is not Array modes) continue;
            foreach (var mp in modes)
            {
                var map = mp == null ? null : F(mp, "MapData")?.GetValue(mp);
                if (map != null) yield return map;
            }
        }
    }

    // Writes a map in Celeste's own file format, without what only matters
    // while playing it.
    internal sealed class SlimWriter
    {
        readonly FieldInfo package, name, attributes, children;
        readonly HashSet<string> keep;
        readonly Dictionary<string, short> lookup = new();
        readonly List<string> strings = new();
        static readonly HashSet<string> Tiles = new() { "solids", "bg", "objtiles", "fgtiles", "bgtiles" };

        public SlimWriter(Type element, HashSet<string> keep)
        {
            this.keep = keep;
            package = element.GetField("Package");
            name = element.GetField("Name");
            attributes = element.GetField("Attributes");
            children = element.GetField("Children");
            if (package == null || name == null || attributes == null || children == null) throw new Exception("unknown map element");
        }

        public byte[] Write(object root)
        {
            var body = new MemoryStream();
            var w = new BinaryWriter(body);
            Element(w, root, 0, null);
            w.Flush();
            var file = new MemoryStream();
            var f = new BinaryWriter(file);
            f.Write("CELESTE MAP");
            f.Write((string)package.GetValue(root) ?? "");
            f.Write(checked((short)strings.Count));
            foreach (var s in strings) f.Write(s);
            f.Flush();
            body.WriteTo(file);
            return file.ToArray();
        }

        short Str(string s)
        {
            if (lookup.TryGetValue(s, out var i)) return i;
            i = checked((short)strings.Count);
            strings.Add(s);
            return lookup[s] = i;
        }

        bool Keep(string n) => keep.Contains(n) || SlimParts.Any(p => n.Contains(p, StringComparison.OrdinalIgnoreCase));

        // depth: 0 map, 1 its parts, 2 a room (in "levels"), 3 the room's parts
        void Element(BinaryWriter w, object el, int depth, string parent)
        {
            var n = (string)name.GetValue(el) ?? "";
            bool room = depth == 3 && parent == "level";
            bool tiles = room && Tiles.Contains(n);
            bool decals = room && (n == "fgdecals" || n == "bgdecals");
            bool objects = room && (n == "entities" || n == "triggers");
            w.Write(Str(n));
            var attrs = attributes.GetValue(el) as Dictionary<string, object>;
            if (attrs == null) w.Write((byte)0);
            else
            {
                bool drop = tiles && attrs.ContainsKey("innerText");
                w.Write(checked((byte)(attrs.Count - (drop ? 1 : 0))));
                foreach (var (k, v) in attrs)
                {
                    if (drop && k == "innerText") continue;
                    w.Write(Str(k));
                    switch (v)
                    {
                        case bool b: w.Write((byte)0); w.Write(b); break;
                        case int i: w.Write((byte)3); w.Write(i); break;
                        case float f: w.Write((byte)4); w.Write(f); break;
                        case string s: w.Write((byte)6); w.Write(s); break;
                        default: throw new Exception("unknown value " + (v?.GetType().Name ?? "null") + " in " + n);
                    }
                }
            }
            var kids = children.GetValue(el) as IList;
            if (kids == null || decals) { w.Write((short)0); return; }
            var list = new List<object>(objects ? 8 : kids.Count);
            foreach (var kid in kids)
                if (!objects || Keep((string)name.GetValue(kid) ?? "")) list.Add(kid);
            w.Write(checked((short)list.Count));
            // every room counts as "level", whatever its element is called
            var tag = depth == 0 ? n : depth == 1 ? (n == "levels" ? "levels" : "") : depth == 2 && parent == "levels" ? "level" : "";
            foreach (var kid in list) Element(w, kid, depth + 1, tag);
        }
    }
}
