using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal sealed class MendAndRecycleCompatibility : IStorageCompatibility
    {
        private static Type customJobWorker;
        public string TargetTypeName => "MendAndRecycle.RecipeWorkerWithJob";

        public void Apply(Harmony harmony)
        {
            customJobWorker = AccessTools.TypeByName(TargetTypeName);
        }

        // Replacement jobs copy the ingredient queue but lose the original job's supply plan.
        internal static bool CanSupply(RecipeDef recipe)
            => customJobWorker == null || !customJobWorker.IsAssignableFrom(recipe.workerClass);
    }
}
