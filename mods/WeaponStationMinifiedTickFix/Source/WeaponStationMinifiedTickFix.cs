using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.WeaponStationMinifiedTickFix;

[StaticConstructorOnStartup]
internal static class WeaponStationMinifiedTickFix
{
    private const string LogPrefix = "[Weapon Station Minified Tick Fix]";

    static WeaponStationMinifiedTickFix()
    {
        var harmony = new Harmony("whitegiver.weaponstation.minifiedtickfix");
        Patch(harmony, "WeaponStation.Building_WeaponStation");
        Patch(harmony, "WeaponStation_CE.Building_WeaponStationCE", optional: true);
    }

    private static void Patch(Harmony harmony, string name, bool optional = false)
    {
        try
        {
            Type? type = AccessTools.TypeByName(name);
            if (type == null)
            {
                if (!optional) Log.Warning($"{LogPrefix} {name} not found; patch inactive.");
                return;
            }

            // Never fall back to a shared turret Tick if the station stops overriding it.
            MethodInfo? tick = AccessTools.DeclaredMethod(type, "Tick", Type.EmptyTypes);
            if (!typeof(Building_Turret).IsAssignableFrom(type) || tick == null || tick.DeclaringType != type ||
                tick.IsStatic || tick.IsAbstract || tick.ContainsGenericParameters || tick.ReturnType != typeof(void) ||
                tick.GetBaseDefinition().DeclaringType != typeof(Entity))
            {
                Log.Warning($"{LogPrefix} Expected {name} to override void Verse.Entity.Tick(); skipping this station type.");
                return;
            }

            harmony.Patch(tick, prefix: new HarmonyMethod(typeof(WeaponStationMinifiedTickFix), nameof(Prefix)));
            Log.Message($"{LogPrefix} Patched {name}.Tick().");
        }
        catch (Exception ex)
        {
            Log.Warning($"{LogPrefix} Failed to patch {name}.Tick(): {ex}");
        }
    }

    // The crate can be spawned while the station inside it has no map or initialized power comp.
    private static bool Prefix(Thing __instance) => __instance.Spawned;
}
