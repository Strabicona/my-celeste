// Purple hair, the same as on the web (loader/Hair.cs). Only Madeline's normal
// colour: blue still means no dash left, pink means two.
using Celeste;
using Microsoft.Xna.Framework;

namespace MyCelestePC;

static class Hair
{
    static Color was;
    public static void Load() { was = Player.NormalHairColor; Player.NormalHairColor = new Color(0x8E, 0x44, 0xEC); }
    public static void Unload() => Player.NormalHairColor = was;
}
