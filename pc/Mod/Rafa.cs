// "Rafa" controls, the same as on the web (loader/Rafa.cs): Jump Space/V, move
// arrows, climb Z, dash X, demo dash C. The game's live inputs are pointed at
// copies of the saved bindings; the saved controls never change.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Celeste;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace MyCelestePC;

static class Rafa
{
    public static bool On;
    static readonly Dictionary<string, Keys[]> keys = new()
    {
        ["Jump"] = [Keys.Space, Keys.V], ["Dash"] = [Keys.X], ["Grab"] = [Keys.Z], ["DemoDash"] = [Keys.C],
        ["Left"] = [Keys.Left], ["Right"] = [Keys.Right], ["Up"] = [Keys.Up], ["Down"] = [Keys.Down],
        ["LeftMoveOnly"] = [], ["RightMoveOnly"] = [], ["UpMoveOnly"] = [], ["DownMoveOnly"] = [],
        ["LeftDashOnly"] = [], ["RightDashOnly"] = [], ["UpDashOnly"] = [], ["DownDashOnly"] = [],
    };
    public static IEnumerable<Keys> AllKeys => keys.Values.SelectMany(k => k);
    static readonly List<(object obj, FieldInfo field, Binding saved, Binding copy)> swaps = new();
    static readonly MethodInfo clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

    // the game rebuilds its inputs when its controls menu closes: put them back
    public static void Check()
    {
        if (Settings.Instance == null || Input.Jump == null) return;
        if (swaps.Count == 0 || swaps.Any(s => !ReferenceEquals(s.field.GetValue(s.obj), s.copy)) || !swaps.Any(s => ReferenceEquals(s.obj, Input.Jump)))
            MyCelestePCModule.Log("rafa " + Apply());
    }
    public static string Apply()
    {
        Undo();
        if (Settings.Instance == null) return "waits for the settings";
        var copies = new Dictionary<Binding, Binding>(ReferenceEqualityComparer.Instance);
        foreach (var (name, ks) in keys)
        {
            if (typeof(Settings).GetField(name)?.GetValue(Settings.Instance) is not Binding saved) continue;
            var copy = (Binding)clone.Invoke(saved, null);
            copy.Keyboard = ks.ToList();
            copies[saved] = copy;
        }
        foreach (var f in typeof(Input).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var v = f.GetValue(null);
            if (v is Array a) { foreach (var i in a) if (i != null) Swap(i, copies); }
            else if (v is VirtualInput) Swap(v, copies);
        }
        return $"on: {swaps.Count} inputs switched";
    }
    static void Swap(object input, Dictionary<Binding, Binding> copies)
    {
        for (var t = input.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (f.FieldType == typeof(Binding) && f.GetValue(input) is Binding saved && copies.TryGetValue(saved, out var copy))
                {
                    f.SetValue(input, copy);
                    swaps.Add((input, f, saved, copy));
                }
    }
    public static string Undo()
    {
        int n = 0;
        foreach (var (obj, field, saved, copy) in swaps)
            if (ReferenceEquals(field.GetValue(obj), copy)) { field.SetValue(obj, saved); n++; }
        swaps.Clear();
        return $"off: {n} inputs back to your own keys";
    }
}
