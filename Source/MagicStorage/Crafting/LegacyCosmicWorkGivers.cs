using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal static class LegacyCosmicWorkGivers
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "MS_CosmicFSFButcher", "MS_CosmicAuto_FSFButcher" },
            { "MS_CosmicFSFDrugs", "MS_CosmicAuto_FSFDrugs" },
            { "MS_CosmicFSFMachining", "MS_CosmicAuto_FSFMachining" },
            { "MS_CosmicFSFFabrication", "MS_CosmicAuto_FSFFabrication" },
            { "MS_CosmicFSFRefining", "MS_CosmicAuto_FSFRefining" },
            { "MS_CosmicFSFProduction", "MS_CosmicAuto_FSFProduction" },
            { "MS_CosmicFSFSmelt", "MS_CosmicAuto_FSFSmelt" },
            { "MS_CosmicFSFStoneCut", "MS_CosmicAuto_FSFStoneCut" }
        };
        private static bool installed;

        private static bool CanReplace(string oldName, string newName) =>
            DefDatabase<WorkGiverDef>.GetNamedSilentFail(oldName) == null &&
            DefDatabase<WorkGiverDef>.GetNamedSilentFail(newName)?.giverClass == typeof(WorkGiver_CosmicCrafting);

        internal static void InstallIfNeeded()
        {
            if (installed) return;
            foreach (var pair in Names)
            {
                if (!CanReplace(pair.Key, pair.Value)) continue;
                new Harmony("mjcg.magicstorage.legacyworkgivers").Patch(
                    AccessTools.Method(typeof(BackCompatibility), nameof(BackCompatibility.BackCompatibleDefName)),
                    postfix: new HarmonyMethod(typeof(LegacyCosmicWorkGivers), nameof(Remap)) { priority = Priority.Last });
                installed = true;
                return;
            }
        }

        // Vanilla skips its converters when the game build and mod list match the save.
        // Leave successful conversions and existing defs alone, including after a defs reload.
        internal static void Remap(Type defType, string defName, bool forDefInjections, ref string __result)
        {
            if (defType != typeof(WorkGiverDef) || Scribe.mode != LoadSaveMode.LoadingVars ||
                forDefInjections || defName == null || __result != defName) return;
            if (Names.TryGetValue(defName, out var replacement) && CanReplace(defName, replacement))
                __result = replacement;
        }
    }
}
