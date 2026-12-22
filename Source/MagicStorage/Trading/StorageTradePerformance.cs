using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class StorageTradePerformance
    {
        private static readonly MethodInfo[] matchingMethods =
        {
            AccessTools.Method(typeof(TransferableUtility), "TradeableMatching"),
            AccessTools.Method(typeof(TransferableUtility), "TransferAsOne",
                new[] { typeof(Thing), typeof(Thing), typeof(TransferAsOneMode) }),
            AccessTools.Method(typeof(ThingWithComps), "CanStackWith"),
            AccessTools.Method(typeof(CompArt), "AllowStackWith")
        };
        private static readonly MethodInfo compare = AccessTools.Method(typeof(TransferableComparer_MarketValue), "Compare");

        static StorageTradePerformance()
        {
            var harmony = new Harmony("mjcg.magicstorage.tradesort");
            harmony.Patch(AccessTools.Method(typeof(Dialog_Trade), "CacheTradeables"),
                prefix: new HarmonyMethod(typeof(StorageTradePerformance), nameof(BeginSort)),
                finalizer: new HarmonyMethod(typeof(StorageTradePerformance), nameof(EndSort)));
        }

        // Recheck once per refill, including after a third party installs a late patch.
        internal static bool NativeMatching()
        {
            foreach (var method in matchingMethods)
                if (method == null || Harmony.GetPatchInfo(method) != null) return false;
            return true;
        }

        internal static bool CannotJoin(Thing item)
        {
            // TransferAsOne unwraps minified items and handles corpses and pawns
            // specially. Restrict the shortcut to ordinary, unmodified item classes.
            if (item.def.category != ThingCategory.Item || item.GetType() != typeof(ThingWithComps)) return false;
            if (item.def.tradeNeverStack) return true;
            var art = item.TryGetComp<CompArt>();
            return art != null && art.GetType() == typeof(CompArt) && art.Active;
        }

        // The native sorter compares AnyThing.MarketValue for every comparison.
        // Give this one dialog a fresh comparer until CacheTradeables returns.
        private sealed class MarketComparer : TransferableComparer
        {
            private readonly Dictionary<Thing, float> values = new Dictionary<Thing, float>();
            public override int Compare(Transferable lhs, Transferable rhs) =>
                Value(lhs.AnyThing).CompareTo(Value(rhs.AnyThing));

            private float Value(Thing item)
            {
                if (!values.TryGetValue(item, out float value)) values.Add(item, value = item.MarketValue);
                return value;
            }
        }

        private static void BeginSort(Dialog_Trade __instance, ref TransferableSorterDef ___sorter1,
            ref TransferableSorterDef ___sorter2, out TransferableSorterDef __state)
        {
            __state = null;
            if (!(__instance is Dialog_StorageTrade)) return;
            var market = TransferableSorterDefOf.MarketValue;
            if ((___sorter1 != market && ___sorter2 != market) || market == null ||
                market.Comparer.GetType() != typeof(TransferableComparer_MarketValue) ||
                compare == null || Harmony.GetPatchInfo(compare) != null) return;
            __state = new TransferableSorterDef { comparerClass = typeof(MarketComparer) };
            if (___sorter1 == market) ___sorter1 = __state;
            if (___sorter2 == market) ___sorter2 = __state;
        }

        private static void EndSort(ref TransferableSorterDef ___sorter1, ref TransferableSorterDef ___sorter2,
            TransferableSorterDef __state)
        {
            if (__state == null) return;
            if (___sorter1 == __state) ___sorter1 = TransferableSorterDefOf.MarketValue;
            if (___sorter2 == __state) ___sorter2 = TransferableSorterDefOf.MarketValue;
        }
    }
}
