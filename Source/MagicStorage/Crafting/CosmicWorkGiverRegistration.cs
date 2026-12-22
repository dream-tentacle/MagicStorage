using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal static class CosmicWorkGiverRegistration
    {
        internal static void Install()
        {
            var harmony = new Harmony("mjcg.magicstorage.crafting.worktypes");
            harmony.Patch(AccessTools.Method(typeof(DefGenerator), nameof(DefGenerator.GenerateImpliedDefs_PreResolve)),
                postfix: new HarmonyMethod(typeof(CosmicWorkGiverRegistration), nameof(Register)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(FloatMenuOptionProvider_WorkGivers), "GetWorkGiverOption"),
                postfix: new HarmonyMethod(typeof(CosmicWorkGiverRegistration), nameof(ShowWorkType)));
        }

        // WorkTypeDef.ResolveReferences builds the pawn scheduling lists. Register before that,
        // without populating ThingDef.AllRecipes caches while other mods are still adding defs.
        private static void Register(bool hotReload)
        {
            var template = DefDatabase<WorkGiverDef>.GetNamed("MS_CosmicCrafting");
            var byTable = DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.recipeUsers != null)
                .SelectMany(r => r.recipeUsers, (r, t) => new { Table = t, Recipe = r })
                .ToLookup(pair => pair.Table, pair => pair.Recipe);
            IEnumerable<RecipeDef> Recipes(ThingDef table) =>
                table.recipes == null ? byTable[table] : table.recipes.Concat(byTable[table]);

            foreach (var type in CraftingRecipeCatalog.MissingWorkTypes(Recipes))
            {
                DefGenerator.AddImpliedDef(new WorkGiverDef
                {
                    defName = "MS_CosmicAuto_" + type.defName,
                    modContentPack = template.modContentPack,
                    label = "MS_Craft_WorkTypeLabel".Translate(type.labelShort ?? type.label ?? type.defName),
                    workType = type,
                    giverClass = template.giverClass,
                    priorityInType = template.priorityInType,
                    scanThings = template.scanThings,
                    directOrderable = template.directOrderable,
                    prioritizeSustains = template.prioritizeSustains,
                    requiredCapacities = new List<PawnCapacityDef>(template.requiredCapacities),
                    verb = template.verb,
                    gerund = template.gerund
                }, hotReload);
            }
            LegacyCosmicWorkGivers.InstallIfNeeded();
        }

        private static void ShowWorkType(WorkGiverDef workGiver, LocalTargetInfo target, FloatMenuOption __result)
        {
            if (__result == null || workGiver.giverClass != typeof(WorkGiver_CosmicCrafting) ||
                !(target.Thing is Building_CosmicWorkbench)) return;
            var type = workGiver.workType;
            __result.Label = "MS_Craft_WorkOption".Translate(__result.Label, type.labelShort ?? type.label ?? type.defName);
        }
    }
}
