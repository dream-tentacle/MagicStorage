using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class FacilitySupply
    {
        static FacilitySupply()
        {
            var harmony = new Harmony("mjcg.magicstorage.facilitySupply");
            void After(Type type, string method, string hook) =>
                harmony.Patch(AccessTools.Method(type, method),
                    postfix: new HarmonyMethod(typeof(FacilitySupply), hook) { priority = Priority.Last });

            After(typeof(WorkGiver_HaulToSubcoreScanner), "FindIngredients", nameof(FindContainerStock));
            After(typeof(WorkGiver_HaulToGrowthVat), "FindNutrition", nameof(FindContainerStock));
            After(typeof(WorkGiver_HaulToBiosculpterPod), "FindNutrition", nameof(FindPodStock));
            After(typeof(WorkGiver_FillFermentingBarrel), "FindWort", nameof(FindWort));
            foreach (string method in new[] { "HasJobOnThing", "JobOnThing" })
                harmony.Patch(AccessTools.Method(typeof(WorkGiver_HaulToAtomizer), method),
                    transpiler: new HarmonyMethod(typeof(FacilitySupply), nameof(IncludeWastepacks)));
            foreach (Type driver in new[] { typeof(JobDriver_HaulToContainer),
                typeof(JobDriver_FillFermentingBarrel), typeof(JobDriver_HaulToAtomizer) })
                After(driver, "TryMakePreToilReservations", nameof(Prepare));
        }

        private static void FindContainerStock(Pawn __0, Thing __1, ref ThingCount __result)
        {
            if (__result.Thing != null && !MagicStorageMod.Settings.PreferProductionNetwork) return;
            var stock = Find(__0, __1);
            if (stock.Thing != null) __result = stock;
        }

        private static void FindPodStock(Pawn __0, CompBiosculpterPod __1, ref ThingCount __result)
        {
            FindContainerStock(__0, __1.parent, ref __result);
        }

        private static void FindWort(Pawn __0, Building_FermentingBarrel __1, ref Thing __result)
        {
            if (__result == null || MagicStorageMod.Settings.PreferProductionNetwork)
                __result = Find(__0, __1).Thing ?? __result;
        }

        // Extend only the atomizer's two searches. The same utility also supplies mech carriers.
        private static IEnumerable<CodeInstruction> IncludeWastepacks(IEnumerable<CodeInstruction> instructions)
        {
            var search = AccessTools.Method(typeof(HaulAIUtility), nameof(HaulAIUtility.FindFixedIngredientCount));
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (!instruction.Calls(search)) continue;
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Ldarg_2);
                yield return CodeInstruction.Call(typeof(FacilitySupply), nameof(AddWastepacks));
            }
        }

        private static List<Thing> AddWastepacks(List<Thing> found, Pawn pawn, Thing target)
        {
            if (!found.NullOrEmpty() && !MagicStorageMod.Settings.PreferProductionNetwork) return found;
            Thing item = Find(pawn, target).Thing;
            return item == null ? found : new List<Thing> { item };
        }

        private static ThingCount Find(Pawn pawn, Thing target)
        {
            try
            {
                if (pawn?.Faction != Faction.OfPlayer || !pawn.Spawned || target?.Map != pawn.Map ||
                    target.Faction != pawn.Faction) return default;
                Predicate<ThingDef> filter;
                if (target is Building_SubcoreScanner scanner)
                    filter = def => scanner.GetRequiredCountOf(def) > 0;
                else if (target is Building_FermentingBarrel)
                    filter = def => def == ThingDefOf.Wort;
                else if (target.TryGetComp<CompAtomizer>() is CompAtomizer atomizer)
                    filter = def => def == atomizer.Props.thingDef;
                else
                    filter = def => ThingRequestGroup.FoodSourceNotPlantOrTree.Includes(def);

                int count = 0;
                var stock = VanillaBillStorage.CollectStock(pawn.Map, pawn, filter, item =>
                {
                    if (!StoredFilterGuard.IsUsable(item)) return false;
                    count = Amount(target, item);
                    return count > 0;
                }, firstOnly: true);
                if (stock.Count != 0 && BillStorageSupplyPlan.PickupCell(stock[0], target, pawn).IsValid)
                    return new ThingCount(stock[0], count);
            }
            catch (Exception e) { VanillaBillStorage.Report(e); }
            return default;
        }

        private static int Amount(Thing target, Thing item)
        {
            int limit = Math.Min(item.stackCount, item.def.stackLimit);
            if (target is Building_SubcoreScanner scanner)
                return scanner.State == SubcoreScannerState.WaitingForIngredients && scanner.CanAcceptIngredient(item)
                    ? Math.Min(limit, scanner.GetRequiredCountOf(item.def)) : 0;
            if (target is Building_FermentingBarrel barrel)
                return item.def == ThingDefOf.Wort && !barrel.Fermented ? Math.Min(limit, barrel.SpaceLeftForWort) : 0;
            if (target.TryGetComp<CompAtomizer>() is CompAtomizer atomizer)
                return item.def == atomizer.Props.thingDef ? Math.Min(limit, atomizer.SpaceLeft) : 0;
            if (!ThingRequestGroup.FoodSourceNotPlantOrTree.Includes(item.def)) return 0;
            float needed;
            if (target is Building_GrowthVat vat)
            {
                // Leave the selected embryo branch alone when the nutrition buffer is filled.
                needed = vat.NutritionNeeded;
                if (needed <= 2.5f || !vat.CanAcceptNutrition(item) ||
                    item.def.GetStatValueAbstract(StatDefOf.Nutrition) > needed) return 0;
            }
            else if (target.TryGetComp<CompBiosculpterPod>() is CompBiosculpterPod pod)
            {
                if (!pod.PowerOn || pod.State != BiosculpterPodState.LoadingNutrition ||
                    !pod.CanAcceptNutrition(item)) return 0;
                needed = pod.RequiredNutritionRemaining;
            }
            else return 0;
            float nutrition = item.GetStatValue(StatDefOf.Nutrition);
            return nutrition > 0f ? Math.Min(limit, (int)Math.Ceiling(needed / nutrition)) : 0;
        }

        // The native job retains its source reference through queueing and save/load.
        // Only an active job with successful native reservations can withdraw it.
        private static void Prepare(JobDriver __instance, ref bool __result)
        {
            Pawn pawn = __instance.pawn;
            Job job = __instance.job;
            if (!__result || pawn.CurJob != job) return;
            bool container = job.def == JobDefOf.HaulToContainer;
            bool waste = job.def == JobDefOf.HaulToAtomizer;
            if (!container && !waste && job.def != JobDefOf.FillFermentingBarrel) return;
            Thing target = container ? job.targetB.Thing : job.targetA.Thing;
            Thing item = container ? job.targetA.Thing : waste ?
                (job.targetQueueB?.Count == 1 ? job.targetQueueB[0].Thing : null) : job.targetB.Thing;
            if (!(item?.holdingOwner?.Owner is Building_StorageUnit unit)) return;
            if (container && !(target is Building_SubcoreScanner) && !(target is Building_GrowthVat) &&
                target.TryGetComp<CompBiosculpterPod>() == null) return;
            __result = false;
            try
            {
                Map map = pawn.Map;
                map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
                if (target?.Map != map || target.Faction != pawn.Faction || unit.Map != map || unit.Faction != pawn.Faction ||
                    unit.IsForbidden(pawn) || unit.Position.Fogged(map) || item.IsForbidden(pawn) ||
                    !VanillaBillStorage.CanSupply(unit.Network, map, pawn) ||
                    !map.reservationManager.ReservedBy(item, pawn, job)) return;
                int count = Amount(target, item);
                if (container || waste) count = Math.Min(job.count, count);
                if (count <= 0) return;
                Thing delivered = BillStorageSupplyPlan.StagePickup(pawn, job, target, unit.Network, item, count);
                if (delivered == null) return;
                if (container) job.targetA = delivered;
                else if (waste) job.targetQueueB[0] = delivered;
                else job.targetB = delivered;
                job.count = count;
                __result = true;
                if (item != delivered && map.reservationManager.ReservedBy(item, pawn, job))
                    map.reservationManager.Release(item, pawn, job);
            }
            catch (Exception e) { VanillaBillStorage.Report(e); }
        }
    }

    internal sealed partial class BillStorageSupplyPlan
    {
        internal static IntVec3 PickupCell(Thing item, Thing target, Pawn pawn)
        {
            foreach (var cell in GenRadial.RadialCellsAround(target.Position, 3f, false))
                if (cell.InBounds(target.Map) && cell.Standable(target.Map) && !cell.IsForbidden(pawn) &&
                    CanPlace(item, cell, target, pawn)) return cell;
            return IntVec3.Invalid;
        }

        internal static Thing StagePickup(Pawn pawn, Job job, Thing target, StorageNetwork network, Thing item, int count)
        {
            Map map = target.Map;
            IntVec3 cell = PickupCell(item, target, pawn);
            if (!cell.IsValid) return null;
            using (var transfer = new StorageMaterialTransaction(map, cell))
            {
                if (!transfer.Add(item, count, network, network.Core) || !transfer.TryStage()) return null;
                var request = transfer.Requests[0];
                var receipts = new List<Receipt>();
                bool accepted = false;
                try
                {
                    transfer.Deliver(request, part =>
                    {
                        if (pawn.CurJob != job || target.Map != map || !CanPlace(part, cell, target, pawn)) return false;
                        var staging = part.holdingOwner;
                        receipts.Add(new Receipt { Item = part, Count = count, Cell = cell, Staging = staging, Request = request });
                        if (staging.Take(part, count) != part) return false;
                        if (GenSpawn.Spawn(part, cell, map) != part || part.Map != map || part.Position != cell ||
                            part.stackCount != count || pawn.CurJob != job || target.Map != map ||
                            !pawn.Reserve(part, job, 1, -1, null, false)) return false;
                        accepted = true;
                        return true;
                    });
                    if (!accepted) return null;
                }
                finally
                {
                    if (!accepted) Rollback(receipts, job, pawn, map, map.GetComponent<MapComponent_StorageNetworks>());
                }
                if (MagicStorageMod.Settings.ShowProductionOutputBeams)
                {
                    try { ShowDeliveryBeam(target, network); }
                    catch (Exception e) { VanillaBillStorage.Report(e); }
                }
                return request.Received;
            }
        }
    }
}
