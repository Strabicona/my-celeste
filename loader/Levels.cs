using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

// What the game is doing between two places (asked 27 Dec 2026: the Advanced
// lobby did not load in Safari and nothing said why). Every change of screen
// is printed as a [level] line, a screen that keeps loading says every 10 s
// what it is waiting for, and the page (levelguard.ts) reloads the game when
// a level never finishes loading. Only reads the game; changes nothing in it.
public static partial class CelesteLoader
{
    static string levelScene = "", levelMap = "";
    static readonly Stopwatch levelClock = Stopwatch.StartNew();
    static long levelFrames0, levelNextNote;
    static readonly HashSet<string> LevelLoading = new() { "LevelLoader", "LevelExit", "LevelExitToLobby", "LevelEnter", "OverworldLoader" };

    static object StaticMember(string type, string name)
    {
        var t = celeste?.GetType(type);
        if (t == null) return null;
        var p = t.GetProperty(name, AnyMember);
        return p != null ? p.GetValue(null) : t.GetField(name, AnyMember)?.GetValue(null);
    }

    static object MemberOf(object o, string name)
    {
        for (var t = o?.GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField(name, AnyMember | BindingFlags.DeclaredOnly);
            if (f != null) return f.GetValue(o);
            var p = t.GetProperty(name, AnyMember | BindingFlags.DeclaredOnly);
            if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
        }
        return null;
    }

    static long LevelFrames()
    {
        try { return Convert.ToInt64(StaticMember("Monocle.Engine", "FrameCounter") ?? 0L); } catch { return 0; }
    }

    // "Safe" text of one thing the game says about itself
    static string Say(Func<object> f)
    {
        try { return f()?.ToString() ?? "?"; } catch { return "?"; }
    }

    static string LevelDetails(object scene, string name)
    {
        var s = $"frames {LevelFrames() - levelFrames0}, memory {GC.GetTotalMemory(false) >> 20} MB";
        if (name == "LevelLoader") s += $", loaded {Say(() => MemberOf(scene, "Loaded"))}";
        if (name == "Level")
            s += $", player {Say(() => PlayerIn(scene) != null ? "yes" : "no")}, paused {Say(() => MemberOf(scene, "Paused"))}, wipe {Say(() => MemberOf(scene, "Wipe")?.GetType().Name ?? "none")}, room {Say(() => MemberOf(MemberOf(scene, "Session"), "Level"))}";
        s += $", saving {Say(() => StaticMember("Celeste.UserIO", "Saving"))}, save icon {Say(() => StaticMember("Celeste.SaveLoadIcon", "OnScreen"))}";
        return s;
    }

    static object PlayerIn(object scene)
    {
        var tracker = MemberOf(scene, "Tracker");
        var get = tracker.GetType().GetMethods().First(m => m.Name == "GetEntity" && m.IsGenericMethod);
        return get.MakeGenericMethod(celeste.GetType("Celeste.Player")).Invoke(tracker, null);
    }

    // Called by WatchScene about four times a second, on its own thread.
    // Answers "scene|map|frames" for the page.
    static string WatchLevel(object scene)
    {
        try
        {
            var name = scene?.GetType().Name ?? "none";
            if (name != levelScene)
            {
                string map = "";
                if (name == "Level" || name == "LevelLoader")
                    map = Say(() =>
                    {
                        var area = MemberOf(MemberOf(scene, "Session") ?? MemberOf(scene, "session"), "Area");
                        return SidOf(celeste.GetType("Celeste.AreaData").GetMethod("Get", BindingFlags.Static | BindingFlags.Public, null, new[] { area.GetType() }, null).Invoke(null, new[] { area }));
                    });
                Console.WriteLine($"[level] {(levelScene == "" ? "start" : levelScene)} -> {name}{(map == "" ? "" : " " + map)} (the last one took {levelClock.ElapsedMilliseconds} ms, {LevelFrames() - levelFrames0} frames)");
                levelScene = name;
                levelMap = map;
                levelClock.Restart();
                levelFrames0 = LevelFrames();
                levelNextNote = name == "Level" ? 3000 : 10000;
            }
            else if (levelClock.ElapsedMilliseconds > levelNextNote && (LevelLoading.Contains(name) || (name == "Level" && levelNextNote == 3000)))
            {
                levelNextNote = name == "Level" ? long.MaxValue : levelNextNote + 10000;
                Console.WriteLine($"[level] {name} {levelMap} after {levelClock.ElapsedMilliseconds / 1000} s: {LevelDetails(scene, name)}");
            }
        }
        catch { }
        return levelScene + "|" + levelMap + "|" + LevelFrames();
    }

    // Test links only: go back to a lobby the way Strawberry Jam's pause menu
    // does it (CollabUtils2 LevelExitToLobby).
    [JSExport]
    internal static Task<string> TestReturn(string lobby)
    {
        try
        {
            var scene = StaticMember("Monocle.Engine", "Scene");
            if (scene?.GetType().Name != "Level") return Task.FromResult("not in a level: " + scene?.GetType().Name);
            OnGameThread(scene, () =>
            {
                try
                {
                    var module = FindType("Celeste.Mod.CollabUtils2.CollabModule");
                    var instance = module.GetProperty("Instance", AnyMember)?.GetValue(null) ?? module.GetField("Instance", AnyMember)?.GetValue(null);
                    var session = module.GetProperty("Session", AnyMember | BindingFlags.DeclaredOnly).GetValue(instance);
                    session.GetType().GetProperty("LobbySID").SetValue(session, lobby);
                    var exit = FindType("Celeste.Mod.CollabUtils2.UI.LevelExitToLobby");
                    var mode = Enum.Parse(celeste.GetType("Celeste.LevelExit+Mode"), "GiveUp");
                    var next = Activator.CreateInstance(exit, mode, MemberOf(scene, "Session"));
                    celeste.GetType("Monocle.Engine").GetProperty("Scene", BindingFlags.Static | BindingFlags.Public).SetValue(null, next);
                    Console.WriteLine("[test] returning to " + lobby);
                }
                catch (Exception e) { Console.WriteLine("[test] return failed: " + (e.InnerException ?? e).ToString().Replace("\n", " | ")); }
            });
            return Task.FromResult("ok");
        }
        catch (Exception e) { return Task.FromResult("failed: " + e.Message); }
    }
}
