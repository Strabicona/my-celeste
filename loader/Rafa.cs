using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

// "Rafa" controls (asked 9 Dec 2026): a switch that changes the keyboard keys
// on the spot, mid-level, no restart:
//   Jump: Space, V   Move: arrow keys   Climb: Z   Dash: X   Demo dash: C
//
// The game's saved controls (Settings.Instance, saved in settings.celeste and
// shared by every link) are never touched. Instead the game's live inputs
// (Celeste.Input.Jump, MoveX, Aim...) are pointed at copies of those bindings
// with Rafa's keys; switching off points them back at the saved ones.
// Controllers keep working as before (the copies keep the controller buttons).
//
// Celeste rebuilds its live inputs when its own controls menu is closed; that
// undoes the swap, so it is checked again at every room load.
public static partial class CelesteLoader
{
    static bool rafaOn;
    static readonly List<(object obj, FieldInfo field, object saved)> rafaSwaps = new();

    // keyboard keys per saved binding name while Rafa is on (empty = no keys)
    static readonly Dictionary<string, string[]> rafaKeys = new()
    {
        ["Jump"] = new[] { "Space", "V" },
        ["Dash"] = new[] { "X" },
        ["Grab"] = new[] { "Z" },
        ["DemoDash"] = new[] { "C" },
        ["Left"] = new[] { "Left" },
        ["Right"] = new[] { "Right" },
        ["Up"] = new[] { "Up" },
        ["Down"] = new[] { "Down" },
        ["LeftMoveOnly"] = new string[0],
        ["RightMoveOnly"] = new string[0],
        ["UpMoveOnly"] = new string[0],
        ["DownMoveOnly"] = new string[0],
        ["LeftDashOnly"] = new string[0],
        ["RightDashOnly"] = new string[0],
        ["UpDashOnly"] = new string[0],
        ["DownDashOnly"] = new string[0],
    };

    [JSExport]
    internal static Task<string> SetRafa(bool on)
    {
        var done = new TaskCompletionSource<string>();
        Action run = () =>
        {
            try
            {
                rafaOn = on;
                done.TrySetResult(on ? RafaApply() : RafaUndo());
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

    // at every room load: put Rafa's keys back if the game rebuilt its inputs
    static void RafaCheck()
    {
        if (!rafaOn) return;
        try
        {
            if (rafaSwaps.Count == 0 || rafaSwaps.Any(s => !ReferenceEquals(s.field.GetValue(s.obj), RafaCopyOf(s.saved))))
            {
                rafaSwaps.Clear();
                Console.WriteLine("[rafa] put back after the game reset its controls: " + RafaApply());
            }
        }
        catch (Exception e) { Console.WriteLine("[rafa] check failed: " + e.Message); }
    }

    static readonly Dictionary<object, object> rafaCopies = new(ReferenceEqualityComparer.Instance);
    static object RafaCopyOf(object saved) => rafaCopies.TryGetValue(saved, out var c) ? c : null;

    static string RafaApply()
    {
        RafaUndo();
        var settingsType = celeste.GetType("Celeste.Settings");
        var settings = settingsType.GetField("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
        if (settings == null) return "no settings yet";
        var bindingType = celeste.GetType("Monocle.Binding");
        var keyboardField = bindingType.GetField("Keyboard", BindingFlags.Instance | BindingFlags.Public);
        var keysType = keyboardField.FieldType.GetGenericArguments()[0];
        var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        // saved binding object -> its Rafa copy
        rafaCopies.Clear();
        var missing = new List<string>();
        foreach (var (name, keys) in rafaKeys)
        {
            var f = settingsType.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            var saved = f?.GetValue(settings);
            if (saved == null) { missing.Add(name); continue; }
            var copy = clone.Invoke(saved, null);
            var list = (IList)Activator.CreateInstance(keyboardField.FieldType);
            foreach (var k in keys) list.Add(Enum.Parse(keysType, k));
            keyboardField.SetValue(copy, list);
            rafaCopies[saved] = copy;
        }

        // every live input (Celeste.Input.*) that uses one of those bindings
        var inputType = celeste.GetType("Celeste.Input");
        foreach (var f in inputType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var input = f.GetValue(null);
            if (input == null) continue;
            if (input is Array arr) { foreach (var item in arr) if (item != null) RafaSwapIn(item, bindingType); }
            else RafaSwapIn(input, bindingType);
        }
        return $"on: {rafaSwaps.Count} inputs switched" + (missing.Count > 0 ? " (not in this game: " + string.Join(", ", missing) + ")" : "");
    }

    static void RafaSwapIn(object input, Type bindingType)
    {
        for (var t = input.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var bf in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (bf.FieldType != bindingType) continue;
                var saved = bf.GetValue(input);
                if (saved != null && rafaCopies.TryGetValue(saved, out var copy))
                {
                    bf.SetValue(input, copy);
                    rafaSwaps.Add((input, bf, saved));
                }
            }
    }

    static string RafaUndo()
    {
        int n = 0;
        foreach (var (obj, field, saved) in rafaSwaps)
        {
            if (ReferenceEquals(field.GetValue(obj), RafaCopyOf(saved))) { field.SetValue(obj, saved); n++; }
        }
        rafaSwaps.Clear();
        return $"off: {n} inputs back to your own keys";
    }

    // test links: which game inputs are held right now
    [JSExport]
    internal static Task<string> TestRafaInputs() => Task.FromResult(RafaInputsNow());

    static string RafaInputsNow()
    {
        try
        {
            var input = celeste.GetType("Celeste.Input");
            var parts = new List<string>();
            foreach (var n in new[] { "Jump", "Dash", "Grab", "CrouchDash" })
            {
                var o = input.GetField(n, BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                var c = o?.GetType().GetProperty("Check")?.GetValue(o);
                parts.Add($"{n}={c ?? "?"}");
            }
            foreach (var n in new[] { "MoveX", "MoveY" })
            {
                var o = input.GetField(n, BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                var v = o?.GetType().GetField("Value")?.GetValue(o) ?? o?.GetType().GetProperty("Value")?.GetValue(o);
                parts.Add($"{n}={v ?? "?"}");
            }
            return string.Join(" ", parts);
        }
        catch (Exception e) { return "failed: " + e.Message; }
    }
}
