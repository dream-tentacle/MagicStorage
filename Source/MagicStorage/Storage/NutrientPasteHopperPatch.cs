using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class NutrientPasteHopperPatch
    {
        static NutrientPasteHopperPatch()
        {
            var harmony = new Harmony("mjcg.magicstorage.nutrientpaste");
            harmony.Patch(AccessTools.Method(typeof(Building_NutrientPasteDispenser),
                    nameof(Building_NutrientPasteDispenser.HasEnoughFeedstockInHoppers)),
                postfix: new HarmonyMethod(typeof(NutrientPasteHopperPatch), nameof(CountAllStacks))
                {
                    priority = Priority.First
                });
        }

        private static void CountAllStacks(Building_NutrientPasteDispenser __instance, bool __runOriginal, ref bool __result)
        {
            // Vanilla counts only the last eligible stack per cell. Respect other mods' replacements.
            if (__result || !__runOriginal) return;

            float required = __instance.def.building.nutritionCostPerDispense;
            float nutrition = 0f;
            var cells = __instance.AdjCellsCardinalInBounds;
            for (int i = 0; i < cells.Count; i++)
            {
                var things = cells[i].GetThingList(__instance.Map);
                if (things.Count < 2) continue;

                bool hasHopper = false;
                for (int j = 0; j < things.Count; j++)
                {
                    if (!things[j].IsHopper()) continue;
                    hasHopper = true;
                    break;
                }
                if (!hasHopper) continue;

                for (int j = things.Count - 1; j >= 0; j--)
                {
                    Thing thing = things[j];
                    if (!Building_NutrientPasteDispenser.IsAcceptableFeedstock(thing.def)) continue;
                    nutrition += thing.stackCount * thing.GetStatValue(StatDefOf.Nutrition);
                    if (nutrition >= required)
                    {
                        __result = true;
                        return;
                    }
                }
            }
        }
    }
}
