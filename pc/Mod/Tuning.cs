// Speed on a PC with plenty of memory (asked 28 Dec 2026).
//  - Celeste stops everything for a full memory clean-up at every death. With a
//    big map pack loaded that is a visible hitch. Here it only happens once
//    memory has really piled up; .NET keeps cleaning in small steps by itself.
//  - long blocking clean-ups are avoided while playing
//  - the game gets a little priority over background programs
using System;
using System.Diagnostics;
using System.Runtime;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace MyCelestePC;

static class Tuning
{
    // a quarter of the PC's memory, at most 8 GB, may pile up first
    static readonly long PILE = Math.Min(8L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4);
    static long after; static bool on;
    public static int Skipped, Done;

    public static void Load()
    {
        if (Environment.GetEnvironmentVariable("MY_CELESTE_TUNING") == "0") return;
        on = true;
        IL.Celeste.Level.Reload += Reload;
        try { GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency; } catch (Exception e) { MyCelestePCModule.Log("latency mode: " + e.Message); }
        try { using var p = Process.GetCurrentProcess(); p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch (Exception e) { MyCelestePCModule.Log("priority: " + e.Message); }
    }
    public static void Unload() { if (on) IL.Celeste.Level.Reload -= Reload; on = false; }

    static void Reload(ILContext il)
    {
        var c = new ILCursor(il); int n = 0;
        while (c.TryGotoNext(i => i.OpCode == OpCodes.Call && i.Operand is Mono.Cecil.MethodReference m && m.DeclaringType.FullName == "System.GC" && m.Name == "Collect" && m.Parameters.Count == 0))
        {
            c.Remove(); c.EmitDelegate<Action>(Collect); n++;
        }
        MyCelestePCModule.Log("clean-ups at a death: " + n + " now only when needed");
    }
    static void Collect()
    {
        long now = GC.GetTotalMemory(false);
        if (after == 0) after = now;
        if (now < after + PILE) { Skipped++; return; }
        GC.Collect(); Done++;
        after = GC.GetTotalMemory(false);
    }
}
