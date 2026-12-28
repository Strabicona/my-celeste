// Runs only when the launcher starts the game with MY_CELESTE_SELFTEST (its
// "--selftest", on the throwaway save): loads the save, plays through the steps
// by itself, writes what happened to selftest-<pack>.txt and closes the game.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace MyCelestePC;

static class Selftest
{
    static string dir, pack; static IEnumerator run; static DateTime until; static Func<bool> cond; static bool timedOut;
    static readonly DateTime start = DateTime.UtcNow;
    static readonly List<string> lines = new();
    public static bool Active => run != null;
    public static bool Resting; // pretending nobody plays
    static readonly System.Diagnostics.Stopwatch frame = new(); static double longest, total; static int frames;
    static void Measure() { longest = total = 0; frames = 0; }

    public static void Begin(string link)
    {
        pack = Environment.GetEnvironmentVariable("MY_CELESTE_SELFTEST");
        if (string.IsNullOrEmpty(pack)) return;
        dir = link; run = Steps(); until = DateTime.MinValue;
        Say("game code loaded");
    }
    static void Say(string s)
    {
        lines.Add($"{(DateTime.UtcNow - start).TotalSeconds,6:0.0}s {s}");
        try { File.WriteAllLines(Path.Combine(dir, "selftest-" + pack + ".txt"), lines); } catch { }
    }
    static object Wait(double max, Func<bool> c = null) { until = DateTime.UtcNow.AddSeconds(max); cond = c; return null; }
    public static void Tick()
    {
        if (run == null) return;
        if (frame.IsRunning) { var ms = frame.Elapsed.TotalMilliseconds; longest = Math.Max(longest, ms); total += ms; frames++; }
        frame.Restart();
        if (cond != null && cond()) { cond = null; timedOut = false; }
        else if (DateTime.UtcNow < until) return;
        else { timedOut = cond != null; cond = null; }
        try { if (!run.MoveNext()) run = null; }
        catch (Exception e) { Say("FAILED: " + e); run = null; Engine.Instance.Exit(); }
    }
    static void Picture(string name)
    {
        try
        {
            var g = Engine.Instance.GraphicsDevice; int w = g.PresentationParameters.BackBufferWidth, h = g.PresentationParameters.BackBufferHeight;
            var data = new Color[w * h]; g.GetBackBufferData(data);
            for (int i = 0; i < data.Length; i++) data[i].A = 255;
            using var t = new Texture2D(g, w, h); t.SetData(data);
            using var f = File.Create(Path.Combine(dir, "selftest-" + pack + "-" + name + ".png")); t.SaveAsPng(f, w, h);
        }
        catch (Exception e) { Say("no picture: " + e.Message); }
    }

    static IEnumerator Steps()
    {
        Engine.Instance.InactiveSleepTime = TimeSpan.Zero; // measure as if the window were in front
        yield return Wait(600, () => Engine.Scene is Overworld o && (o.Current is OuiTitleScreen || o.Current is OuiMainMenu));
        Say(timedOut ? "FAILED: no title screen, scene is " + Engine.Scene?.GetType().Name : $"title screen, {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds:0.0} s after starting, {GC.GetTotalMemory(false) >> 20} MB game memory, {Environment.WorkingSet >> 20} MB in all");
        if (timedOut) { Engine.Instance.Exit(); yield break; }
        yield return Wait(2);
        Picture("title");
        var sets = AreaData.Areas.GroupBy(a => { var s = a.SID ?? ""; int i = s.IndexOf('/'); return i > 0 ? s[..i] : s; });
        Say($"{AreaData.Areas.Count} maps: " + string.Join(", ", sets.Select(g => g.Key + " " + g.Count())));
        Say($"{Everest.Modules.Count} mods: " + string.Join(", ", Everest.Modules.Select(m => m.Metadata.Name + " " + m.Metadata.VersionString)));
        var waiting = typeof(Everest.Loader).GetField("Delayed", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as ICollection;
        Say("mods that could not load: " + (waiting?.Count.ToString() ?? "?"));

        SaveData save = null;
        if (UserIO.Open(UserIO.Mode.Read)) { save = UserIO.Load<SaveData>(SaveData.GetFilename(0)); UserIO.Close(); }
        if (save == null) { Say("FAILED: the save did not load"); Engine.Instance.Exit(); yield break; }
        save.AfterInitialize(); SaveData.Start(save, 0);
        Say($"save loaded: {save.Name}, {save.TotalDeaths} deaths, {save.TotalStrawberries} berries, {TimeSpan.FromTicks(save.Time).TotalHours:0.0} h, version {save.Version}");

        var first = AreaData.Areas.FirstOrDefault(a => a.SID == "StrawberryJam2021/0-Lobbies/3-Advanced")
            ?? AreaData.Areas.FirstOrDefault(a => a.SID != null && !a.SID.StartsWith("Celeste/") && !a.Interlude);
        foreach (var area in new[] { AreaData.Areas.First(a => a.SID == "Celeste/1-ForsakenCity"), first })
        {
            if (area == null) { Say("FAILED: no map of this pack"); continue; }
            LevelEnter.Go(new Session(area.ToKey()), false);
            yield return Wait(90, () => Engine.Scene is Level l && l.Tracker.GetEntity<Player>() != null && !l.Transitioning);
            var level = Engine.Scene as Level;
            if (timedOut || level == null) { Say("FAILED: " + area.SID + " did not open, scene is " + Engine.Scene?.GetType().Name); continue; }
            Say("opened " + area.SID + ", " + level.Entities.Count + " things in the room");
            if (level.Tracker.GetEntity<Player>() is { } who) Say($"  dashes {who.Dashes}, hair {who.Hair.Color}");
            yield return Wait(6); Picture(area.SID.Replace('/', '_'));
            Measure(); yield return Wait(8);
            Say($"  standing 8 s: {frames * 1000 / total:0.0} fps, longest frame {longest:0} ms");
            Measure(); int full = GC.CollectionCount(2), died = 0; var worst = new List<double>();
            for (int i = 0; i < 8; i++)
            {
                if ((Engine.Scene as Level)?.Tracker.GetEntity<Player>() is not { Dead: false } pl) break;
                longest = 0; pl.Die(Vector2.Zero, true, false); died++;
                yield return Wait(1);
                yield return Wait(10, () => Engine.Scene is Level l2 && l2.Tracker.GetEntity<Player>() is { Dead: false } p2 && p2.StateMachine.State == Player.StNormal);
                worst.Add(longest);
            }
            Say($"  {died} deaths: longest frame of each " + string.Join(", ", worst.Select(w => $"{w:0}")) + $" ms; full clean-ups {GC.CollectionCount(2) - full}, skipped {Tuning.Skipped}, {GC.GetTotalMemory(false) >> 20} MB");
        }
        {
            bool was = Rafa.On;
            Rafa.On = true; Say("F9 " + Rafa.Apply()); Rafa.On = false; Say("F9 " + Rafa.Undo()); Rafa.On = was;
        }
        var lv = Engine.Scene as Level; long t = 0;
        if (lv != null)
        {
            MyCelestePCModule.PretendIdle();
            yield return Wait(20, () => MyCelestePCModule.HasSaved && !UserIO.Saving);
            Say(timedOut ? "FAILED: no save while idle" : "idle: paused " + lv.Paused + ", saved");
            t = SaveData.Instance.Time; long r = lv.Session.Time;
            yield return Wait(5);
            Say(SaveData.Instance.Time == t && lv.Session.Time == r ? "clock held for 5 s" : "FAILED: the clock ran while idle");
            Picture("idle");
            yield return Wait(30, () => MyCelestePCModule.Sent);
            Say(timedOut ? "launcher did not say the save was sent" : "launcher says: sent " + MyCelestePCModule.SentAt);
            MyCelestePCModule.PretendBack(); lv.Paused = false; yield return Wait(1);
            t = SaveData.Instance.Time; yield return Wait(2); Say(SaveData.Instance.Time > t ? "clock runs again" : "FAILED: the clock stays stopped");

            // Speedrun Tool's save state and load state
            var t0 = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } }).FirstOrDefault(x => x.FullName == "Celeste.Mod.SpeedrunTool.SaveLoad.StateManager");
            var sm = t0?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) ?? t0?.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
            if (sm == null) Say("save states: not found (" + (t0 == null ? "no Speedrun Tool" : "no instance") + ")");
            else foreach (var n in new[] { "SaveState", "LoadState" })
                {
                    string res;
                    try
                    {
                        var m = t0.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(x => x.Name == n).OrderBy(x => x.GetParameters().Length).First();
                        res = "" + m.Invoke(sm, m.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : p.ParameterType == typeof(string) ? "" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
                    }
                    catch (Exception e) { res = "FAILED: " + (e.InnerException ?? e); }
                    Say(n + ": " + res);
                    yield return Wait(5);
                }
            Say("still running, scene " + Engine.Scene?.GetType().Name + ", " + Engine.FPS + " fps");
        }
        Say("DONE");
        yield return Wait(1);
        Engine.Instance.Exit();
    }
}
