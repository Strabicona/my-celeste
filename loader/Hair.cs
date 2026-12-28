using System;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;

// Purple hair (asked 28 Dec 2026), on the web and in the PC version
// (pc/Mod/Hair.cs; keep both the same). Only Madeline's normal colour changes:
// blue still means the dash is used up and pink means two dashes. It is a plain
// value in the game, so no game code is changed.
public static partial class CelesteLoader
{
    static readonly Color purpleHair = new Color(0x8E, 0x44, 0xEC);

    [JSExport]
    internal static Task<string> SetHair()
    {
        var done = new TaskCompletionSource<string>();
        Action run = () =>
        {
            try
            {
                var f = celeste.GetType("Celeste.Player").GetField("NormalHairColor", BindingFlags.Static | BindingFlags.Public);
                var was = f.GetValue(null);
                f.SetValue(null, purpleHair);
                done.TrySetResult($"was {was}, now {f.GetValue(null)}");
            }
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

    // test links: the colour on her head right now
    [JSExport]
    internal static Task<string> TestHair()
    {
        try
        {
            var scene = celeste.GetType("Monocle.Engine").GetProperty("Scene", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            var tracker = scene.GetType().GetProperty("Tracker", BindingFlags.Instance | BindingFlags.Public).GetValue(scene);
            var playerType = celeste.GetType("Celeste.Player");
            var player = tracker.GetType().GetMethod("GetEntity").MakeGenericMethod(playerType).Invoke(tracker, null);
            if (player == null) return Task.FromResult("no player");
            var hair = playerType.GetField("Hair", BindingFlags.Instance | BindingFlags.Public).GetValue(player);
            return Task.FromResult("dashes " + playerType.GetField("Dashes").GetValue(player) + ", hair " + hair.GetType().GetField("Color").GetValue(hair));
        }
        catch (Exception e) { return Task.FromResult("failed: " + (e.InnerException ?? e).Message); }
    }
}
