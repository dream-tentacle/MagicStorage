using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class StorageWealthPatch
    {
        static StorageWealthPatch()
        {
            new Harmony("mjcg.magicstorage.wealth").Patch(
                AccessTools.Method(typeof(WealthWatcher), nameof(WealthWatcher.WealthItemsFilter)),
                postfix: new HarmonyMethod(typeof(StorageWealthPatch), nameof(FilterUnit)));
        }

        private static void FilterUnit(IThingHolder __0, ref bool __result)
        {
            if (__0 is Building_StorageUnit && !MagicStorageMod.Settings.CountStoredItemWealth)
                __result = false;
        }
    }
}
