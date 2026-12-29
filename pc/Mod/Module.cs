// The in-game half of the PC version. Does what the web page does around the
// game (frontend/src/away.ts, rafa.ts, session.ts), natively:
//  - 30 s without a game key, or another window in front: pause, save, and hold
//    the clocks until a game key is pressed
//  - F9: Rafa controls on/off, without touching the saved controls
//  - a red line while saves are not reaching the cloud, and a notice when
//    Celeste was opened on another computer (F10 = play here)
// It talks to the launcher through small files in MY_CELESTE_LINK.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace MyCelestePC;

public class MyCelestePCModule : EverestModule
{
    const double IDLE_SECONDS = 30;
    static string link;
    static bool away, saved;
    static int asks;
    static DateTime lastInput = DateTime.UtcNow, lastAsk, lastLook;
    static KeyboardState before;
    static string pads = "";
    static HashSet<Keys> gameKeys = new();
    static string state = "ok", stateText = "";
    static string note; static DateTime noteUntil;
    static bool asked, told;

    public override void Load()
    {
        link = Environment.GetEnvironmentVariable("MY_CELESTE_LINK");
        if (string.IsNullOrEmpty(link)) return; // not started by the launcher: do nothing
        On.Monocle.Engine.Update += Update;
        On.Monocle.Engine.RenderCore += Render;
        On.Celeste.Level.UpdateTime += UpdateTime;
        Rafa.On = Read("rafa.txt") == "1";
        Hair.Load();
        Tuning.Load();
        Selftest.Begin(link);
        Log("loaded" + (Rafa.On ? ", Rafa controls on" : ""));
    }
    public override void Unload()
    {
        if (string.IsNullOrEmpty(link)) return;
        On.Monocle.Engine.Update -= Update;
        On.Monocle.Engine.RenderCore -= Render;
        On.Celeste.Level.UpdateTime -= UpdateTime;
        Rafa.Undo();
        Tuning.Unload();
        Hair.Unload();
    }
    internal static void Log(string s) => Logger.Log(LogLevel.Info, "MyCelestePC", s);
    static string Read(string f) { try { var p = Path.Combine(link, f); return File.Exists(p) ? File.ReadAllText(p).Trim() : ""; } catch { return null; } }
    static void Write(string f, string s) { try { File.WriteAllText(Path.Combine(link, f), s); } catch (Exception e) { Log(f + ": " + e.Message); } }

    static bool failed;
    static void Update(On.Monocle.Engine.orig_Update orig, Engine self, GameTime time)
    {
        orig(self, time);
        try { Selftest.Tick(); Tick(self); }
        catch (Exception e) { if (!failed) { failed = true; Logger.Log(LogLevel.Error, "MyCelestePC", e.ToString()); } }
    }

    static void Tick(Engine self)
    {
        var now = DateTime.UtcNow;
        // the launcher sends no save before it has read this
        if (!told && Engine.Scene is Overworld o && o.Current != null)
        {
            told = true;
            var needs = Environment.GetEnvironmentVariable("MY_CELESTE_NEEDS");
            bool there = string.IsNullOrEmpty(needs) || Everest.Modules.Any(m => m.Metadata.Name == needs);
            Write("ready.txt", (there ? "ok|" : "missing|") + Everest.Modules.Count + " mods, " + AreaData.Areas.Count + " maps");
            Log("pack " + (there ? "loaded" : "MISSING: " + needs));
        }
        if ((now - lastLook).TotalSeconds >= 1)
        {
            lastLook = now;
            var s = Read("status.txt");
            if (!string.IsNullOrEmpty(s))
            {
                var p = s.Split(new[] { '|' }, 2);
                if (p[0] != state) Log("cloud: " + s);
                state = p[0]; stateText = p.Length > 1 ? p[1] : "";
                sentAfterSave = away && saved && state == "ok" && stateText != "";
            }
            gameKeys = KeysThatPlay();
            if (Rafa.On) Rafa.Check();
        }

        var keys = Keyboard.GetState();
        bool front = self.IsActive || Selftest.Active;
        if (Selftest.Active && !Selftest.Resting) lastInput = now;
        if (front)
        {
            if (keys.IsKeyDown(Keys.F9) && !before.IsKeyDown(Keys.F9))
            {
                Rafa.On = !Rafa.On;
                Log("rafa " + (Rafa.On ? Rafa.Apply() : Rafa.Undo()));
                Write("rafa.txt", Rafa.On ? "1" : "0");
                note = Rafa.On ? "Rafa controls ON" : "Rafa controls OFF (your own keys)"; noteUntil = now.AddSeconds(2);
                gameKeys = KeysThatPlay();
            }
            if (state == "lost" && !asked && keys.IsKeyDown(Keys.F10) && !before.IsKeyDown(Keys.F10)) { asked = true; Write("request.txt", "playhere"); }
            if (keys.GetPressedKeys().Any(gameKeys.Contains) || PadUsed()) Played(now);
        }
        before = keys;

        bool shouldRest = !front || state == "lost" || (now - lastInput).TotalSeconds > IDLE_SECONDS;
        if (shouldRest && !away) { away = true; saved = false; asks = 0; Log(state == "lost" ? "another computer plays" : front ? "idle" : "another window is in front"); }
        if (away && !saved && Engine.Scene is Level level)
        {
            if (!level.Paused && asks < 3)
            {
                if (asks == 0 || (now - lastAsk).TotalSeconds >= 1)
                {
                    asks++; lastAsk = now;
                    if (level.CanPause) level.Pause();
                }
            }
            // paused, or it cannot pause right now (cutscene): save anyway
            else if (state == "lost") saved = true;
            else saved = Save(level);
        }
    }
    // for Selftest
    internal static bool IsAway => away;
    internal static bool HasSaved => away && saved;
    internal static bool Sent => sentAfterSave;
    internal static string SentAt => stateText;
    static bool sentAfterSave;
    internal static void PretendIdle() { Selftest.Resting = true; away = false; sentAfterSave = false; lastInput = DateTime.UtcNow.AddSeconds(-IDLE_SECONDS - 1); }
    internal static void PretendBack() { Selftest.Resting = false; Played(DateTime.UtcNow); }
    static void Played(DateTime now)
    {
        lastInput = now;
        if (away && state != "lost" && !Selftest.Resting) { away = false; Log("back"); }
    }
    static bool PadUsed()
    {
        var s = "";
        for (int i = 0; i < 4; i++)
        {
            var g = GamePad.GetState((PlayerIndex)i);
            if (!g.IsConnected) continue;
            Func<float, int> r = v => (int)Math.Round(v * 4);
            s += i + ":" + g.Buttons.GetHashCode() + "," + g.DPad.GetHashCode() + "," + r(g.ThumbSticks.Left.X) + "," + r(g.ThumbSticks.Left.Y) + "," + r(g.ThumbSticks.Right.X) + "," + r(g.ThumbSticks.Right.Y) + "," + r(g.Triggers.Left) + "," + r(g.Triggers.Right) + "|";
        }
        bool used = s != pads && pads != ""; pads = s;
        return used;
    }
    // the keys the player set for the game (and Rafa's while they are on)
    static HashSet<Keys> KeysThatPlay()
    {
        var set = new HashSet<Keys> { Keys.Escape };
        if (Settings.Instance != null)
            foreach (var f in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (f.GetValue(Settings.Instance) is Binding b) set.UnionWith(b.Keyboard);
        if (Rafa.On) set.UnionWith(Rafa.AllKeys);
        return set;
    }

    // the same save Celeste makes itself, with the room you are in
    static bool Save(Level level)
    {
        if (UserIO.Saving) return false;
        if (SaveData.Instance == null || !ReferenceEquals(level.Session, SaveData.Instance.CurrentSession)) { Log("not saved: this level is not the file's current run"); return true; }
        UserIO.SaveHandler(true, false);
        Log("saved (" + (level.Paused ? "paused" : "could not pause") + ")");
        return true;
    }

    static void UpdateTime(On.Celeste.Level.orig_UpdateTime orig, Level self)
    {
        if (away && self.Paused) return; // file, chapter and run time all wait
        orig(self);
    }

    static void Render(On.Monocle.Engine.orig_RenderCore orig, Engine self)
    {
        orig(self);
        if (state == "ok" && DateTime.UtcNow > noteUntil) return;
        if (Dialog.Language == null || ActiveFont.Font == null) return;
        try
        {
            Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone, null, Engine.ScreenMatrix);
            if (state == "lost")
            {
                Draw.Rect(-10, -10, 1940, 1100, Color.Black * 0.88f);
                Text(stateText + ".", 440, 0.9f, Color.White);
                Text("This PC stopped sending saves, so it cannot overwrite that progress.", 520, 0.7f, Color.White);
                Text(asked ? "Restarting with the newest save..." : "Press F10 to play here", 640, 1f, Calc.HexToColor("CBA6F7"));
            }
            else
            {
                if (state == "error") Text(stateText, 40, 0.6f, Calc.HexToColor("FF5555"));
                if (DateTime.UtcNow <= noteUntil) Text(note, 90, 0.8f, Color.White);
            }
            Draw.SpriteBatch.End();
        }
        catch (Exception e) { if (!failed) { failed = true; Log("draw: " + e); } }
    }
    static void Text(string s, float y, float size, Color c)
    {
        s = new string(s.Where(ch => ActiveFont.FontSize.Characters.ContainsKey(ch)).ToArray());
        ActiveFont.DrawOutline(s, new Vector2(960, y), new Vector2(0.5f, 0.5f), Vector2.One * size, c, 2f, Color.Black);
    }
}
