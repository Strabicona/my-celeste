using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

// 20 Dec 2026: GravityHelper changes many mods' code (detours) the moment a
// gravity map loads, and undoes it outside them; in the browser any of those
// changes can freeze the game (his save froze resuming into SJ's Vamp). The
// pack's GravityHelper is patched so updateHooks always loads everything and
// never undoes it (tools/upload_packs.py ARG_FIXED); this makes it happen once
// at the title screen, right after a memory clean-up, instead of mid-load.
public static partial class CelesteLoader
{
    [JSExport]
    internal static Task<string> PreloadGravity()
    {
        var done = new TaskCompletionSource<string>();
        Action run = () =>
        {
            try { done.TrySetResult(PreloadGravityNow()); }
            catch (Exception e) { done.TrySetResult("failed: " + (e.InnerException ?? e).Message); }
        };
        try
        {
            var scene = celeste.GetType("Monocle.Engine").GetProperty("Scene", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            if (scene != null) OnGameThread(scene, run); else run();
        }
        catch { run(); }
        return done.Task;
    }

    static string PreloadGravityNow()
    {
        var module = FindType("Celeste.Mod.GravityHelper.GravityHelperModule");
        if (module == null) return "no gravity mod in this pack";
        var update = module.GetMethod("updateHooks", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var level = module.GetField("CurrentHookLevel", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (update == null || level == null) return "gravity mod without updateHooks";
        var before = level.GetValue(null)?.ToString();
        if (before == "GravityHelperMap" || before == "Forced") return "already loaded (" + before + ")";
        GC.Collect();
        var clock = Stopwatch.StartNew();
        var arg = Enum.ToObject(update.GetParameters()[0].ParameterType, 2);
        Console.WriteLine("[gravity] loading all of the gravity mod's code changes at the title screen...");
        update.Invoke(null, new[] { arg });
        return $"loaded at the title in {clock.ElapsedMilliseconds} ms (was {before}, now {level.GetValue(null)})";
    }
}
