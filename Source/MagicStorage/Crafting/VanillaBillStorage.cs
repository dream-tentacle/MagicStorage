using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace MagicStorage
{
    // Extend bill searches and delivery while preserving vanilla's choice of
    // primary material when stored ingredients arrive before hauled ones.
    [StaticConstructorOnStartup]
    internal static class VanillaBillStorage
    {
        private sealed class PlanHolder
        {
            internal BillStorageSupplyPlan Plan;
            // Delivery clears Plan before the pawn has hauled the remaining ingredients.
            internal ThingDef PendingStuff;
        }

        private sealed class SearchScope
        {
            internal SearchScope Previous;
            internal Bill Bill;
            internal List<Thing> Ground;
            internal List<Thing> Stock;
            internal IntVec3 RootCell;
        }

        private delegate bool SelectIngredients(List<Thing> available, Bill bill, List<ThingCount> chosen,
            IntVec3 rootCell, bool sorted, List<IngredientCount> missing);
        private static readonly SelectIngredients selectIngredients = (SelectIngredients)AccessTools.Method(
            typeof(WorkGiver_DoBill), "TryFindBestBillIngredientsInSet").CreateDelegate(typeof(SelectIngredients));
        private static readonly Func<Thing, Pawn, IntVec3> rootCell = (Func<Thing, Pawn, IntVec3>)AccessTools.Method(
            typeof(WorkGiver_DoBill), "GetBillGiverRootCell").CreateDelegate(typeof(Func<Thing, Pawn, IntVec3>));
        private static readonly ConditionalWeakTable<Job, PlanHolder> plans = new ConditionalWeakTable<Job, PlanHolder>();
        [ThreadStatic] private static SearchScope search;
        private static bool reportedFailure;

        static VanillaBillStorage()
        {
            var harmony = new Harmony("mjcg.magicstorage.billSupply");
            SurgeryMenuStorage.Apply(harmony);
            harmony.Patch(AccessTools.Method(typeof(WorkGiver_DoBill), "TryFindBestBillIngredients"),
                prefix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(SearchPreferredSource)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(TryStorageFallback)),
                finalizer: new HarmonyMethod(typeof(VanillaBillStorage), nameof(EndSearch)));
            harmony.Patch(AccessTools.Method(typeof(WorkGiver_DoBill), "TryFindBestBillIngredientsInSet"),
                prefix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(RememberGround)));
            harmony.Patch(AccessTools.Method(typeof(WorkGiver_DoBill), nameof(WorkGiver_DoBill.TryStartNewDoBillJob)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(AttachPlan)));
            harmony.Patch(AccessTools.Method(typeof(JobDriver_DoBill), nameof(JobDriver_DoBill.TryMakePreToilReservations)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(Prepare)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(Toils_Recipe), "CalculateIngredients"),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(RestoreIngredientOrder)));
            harmony.Patch(AccessTools.Method(typeof(Job), nameof(Job.ExposeData)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(ExposePlan)));
            harmony.Patch(AccessTools.Method(typeof(Job), nameof(Job.Clear)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(ClearPlan)));
            harmony.Patch(AccessTools.Method(typeof(Job), nameof(Job.Clone)),
                postfix: new HarmonyMethod(typeof(VanillaBillStorage), nameof(ClonePlan)));
        }

        internal static bool Supports(Bill bill, Pawn pawn, Thing giver)
        {
            if (bill?.recipe == null || bill.recipe.ingredients.Count == 0 ||
                !(giver is IBillGiver owner) || bill.billStack?.billGiver != owner ||
                !giver.Spawned || giver.Destroyed || pawn == null || !pawn.Spawned || pawn.Map != giver.Map ||
                pawn.Faction != Faction.OfPlayer || JobDefOf.DoBill.driverClass != typeof(JobDriver_DoBill)) return false;

            if (giver is Pawn patient)
                return !patient.Dead && bill is Bill_Medical && SupportsSurgery(bill.recipe);
            if (giver.Faction != pawn.Faction) return false;
            if (giver is Building_WorkTableAutonomous)
                return giver.def.IsMechGestator && !(giver is Building_CosmicMechGestator) &&
                    bill is Bill_ProductionMech manufacture && manufacture.State == FormingState.Gathering &&
                    !bill.recipe.allowMixingIngredients;
            return giver is Building_WorkTable && bill is Bill_Production && !(bill is Bill_Autonomous) &&
                FortifiedCompatibility.CanSupply(giver) && MendAndRecycleCompatibility.CanSupply(bill.recipe);
        }

        internal static bool SupportsSurgery(RecipeDef recipe) => recipe?.IsSurgery == true;

        // The native job appends these exact objects separately from recipe-selected stacks.
        internal static bool IsSpecifiedIngredient(Bill bill, Thing item) =>
            item != null && bill is Bill_Medical medical &&
            (item == medical.xenogerm || medical.uniqueRequiredIngredients?.Contains(item) == true);

        private static void BeginSearch(Bill bill, Pawn pawn, Thing billGiver, out SearchScope __state)
        {
            __state = new SearchScope { Previous = search };
            search = null;
            try
            {
                if (!Supports(bill, pawn, billGiver)) return;
                __state.Bill = bill;
                search = __state;
            }
            catch (Exception exception) { Report(exception); }
        }

        private static bool SearchPreferredSource(Bill bill, Pawn pawn, Thing billGiver, List<ThingCount> chosen,
            out SearchScope __state, ref bool __result)
        {
            BeginSearch(bill, pawn, billGiver, out __state);
            if (__state.Bill == null || !MagicStorageMod.Settings.PreferProductionNetwork) return true;
            try
            {
                __state.RootCell = rootCell(billGiver, pawn);
                if (__state.RootCell.GetRegion(pawn.Map) == null) return true;
                __state.Stock = CollectIngredients(bill, pawn, billGiver);
                if (__state.Stock.Count == 0) return true;
                // Keep failed attempts out of vanilla's chosen and missing ingredient lists.
                search = null;
                var selected = new List<ThingCount>();
                if (!SelectStock(__state, billGiver, selected, null)) return true;
                chosen.Clear();
                chosen.AddRange(selected);
                __result = true;
                return false;
            }
            catch (Exception exception) { Report(exception); return true; }
            finally { search = __state; }
        }

        private static Exception EndSearch(SearchScope __state, Exception __exception)
        {
            if (__state != null) search = __state.Previous;
            return __exception;
        }

        internal static List<Thing> CollectStock(Map map, Pawn worker, Predicate<ThingDef> defFilter,
            Predicate<Thing> itemFilter, bool firstOnly = false)
        {
            var result = new List<Thing>();
            var manager = map.GetComponent<MapComponent_StorageNetworks>();
            if (manager == null) return result;
            manager.EnsureCurrent();
            var stacks = new List<Thing>();
            foreach (var network in manager.Networks)
            {
                if (!CanSupplyMap(network, map)) continue;
                stacks.Clear();
                network.GetMatchingStacks(defFilter, stacks);
                foreach (var item in stacks)
                {
                    var unit = item.holdingOwner?.Owner as Building_StorageUnit;
                    // Native selection reads stackCount. Exclude partly claimed stacks
                    // rather than temporarily rewriting real items to fake availability.
                    if (unit != null && unit.Spawned && unit.Map == map && unit.Network == network &&
                        unit.Faction == Faction.OfPlayer && !Forbidden(unit, worker) && !unit.Position.Fogged(unit.Map) &&
                        !item.Destroyed && !item.Spawned && item.stackCount > 0 &&
                        network.AvailableToWithdraw(item) == item.stackCount &&
                        !Forbidden(item, worker) && (worker == null || worker.CanReserve(item)) && itemFilter(item))
                    {
                        result.Add(item);
                        if (firstOnly) return result;
                    }
                }
            }
            return result;
        }

        // Menu queries have a patient but no assigned doctor.
        private static bool Forbidden(Thing item, Pawn worker) =>
            worker == null ? item.IsForbidden(Faction.OfPlayer) : item.IsForbidden(worker);

        internal static bool AllowsIngredient(Bill bill, Thing item) =>
            StoredFilterGuard.IsUsable(item) && !IsSpecifiedIngredient(bill, item) &&
            (!(bill.billStack?.billGiver is Pawn patient) || !item.def.IsMedicine ||
                WorkGiver_DoBill.GetMedicalCareCategory(patient).AllowsMedicine(item.def)) &&
            StoredFilterGuard.IsFixedOrAllowedIngredient(bill, item) &&
            StoredFilterGuard.AnyIngredientAllows(bill.recipe, item);

        internal static bool CanSupply(StorageNetwork network, Map map, Pawn pawn) =>
            pawn?.Faction == Faction.OfPlayer && CanSupplyMap(network, map);

        internal static bool CanSupplyMap(StorageNetwork network, Map map) =>
            network?.CanWork == true && network.HasOutputOn(map) && network.Core != null &&
            network.Core.Spawned && !network.Core.Destroyed &&
            network.Core.Faction == Faction.OfPlayer;

        private static void RememberGround(Bill bill, List<Thing> availableThings, IntVec3 rootCell)
        {
            if (search == null || search.Bill != bill) return;
            search.RootCell = rootCell;
            if (search.Ground == null) search.Ground = new List<Thing>();
            // Vanilla may sort the previous batch, then appends newly reached stacks.
            // Its scratch list is cleared before the outer search returns.
            for (int i = search.Ground.Count; i < availableThings.Count; i++)
                search.Ground.Add(availableThings[i]);
        }

        private static void TryStorageFallback(Bill bill, Pawn pawn, Thing billGiver, List<ThingCount> chosen,
            List<IngredientCount> missingIngredients, SearchScope __state, ref bool __result)
        {
            if (__result || __state?.Ground == null) return;
            bool triedStock = __state.Stock != null;
            try { if (!triedStock) __state.Stock = CollectIngredients(bill, pawn, billGiver); }
            catch (Exception exception) { Report(exception); return; }
            if (__state.Stock.Count == 0) return;
            search = null; // Fallback solver calls must not append their inputs to Ground.
            if (!triedStock && SelectStock(__state, billGiver, chosen, missingIngredients))
            {
                __result = true;
                return;
            }
            var gestator = billGiver as Building_MechGestator;
            if (__state.Ground.Any(t => gestator == null || !gestator.innerContainer.Contains(t)))
                __result = Select(__state, billGiver, __state.Ground.Union(__state.Stock).ToList(), chosen, missingIngredients);
        }

        private static List<Thing> CollectIngredients(Bill bill, Pawn pawn, Thing giver) =>
            CollectStock(giver.Map, pawn, bill.IsFixedOrAllowedIngredient, item => AllowsIngredient(bill, item));

        private static bool SelectStock(SearchScope state, Thing giver, List<ThingCount> chosen, List<IngredientCount> missing)
        {
            // Ingredients already inside the gestator have been delivered and must count in both attempts.
            var warehouse = giver is Building_MechGestator gestator
                ? gestator.innerContainer.Concat(state.Stock).ToList() : state.Stock;
            return Select(state, giver, warehouse, chosen, missing);
        }

        private static bool Select(SearchScope state, Thing giver, List<Thing> candidates,
            List<ThingCount> chosen, List<IngredientCount> missing)
        {
            if (giver is Pawn patient)
                candidates = candidates.Where(t => !t.def.IsMedicine || AllowsIngredient(state.Bill, t))
                    .OrderByDescending(t => t.def.IsMedicine)
                    .ThenByDescending(t => t.def.IsMedicine ? t.GetStatValue(StatDefOf.MedicalPotency) : 0f)
                    .ThenBy(t => t.PositionHeld.DistanceToSquared(patient.Position)).ToList();
            return selectIngredients(candidates, state.Bill, chosen, state.RootCell,
                giver is Pawn || giver is Building_MechGestator, missing);
        }

        private static void AttachPlan(Pawn pawn, Bill bill, IBillGiver giver, ref Job __result)
        {
            Job job = __result;
            if (job == null || job.def != JobDefOf.DoBill || job.bill != bill ||
                job.targetA.Thing != giver || !Supports(bill, pawn, giver as Thing) || job.targetQueueB == null) return;
            // Fortified replaces this temporary job. Capture only its final job.
            if (FortifiedCompatibility.IsTable(giver as Thing)) return;
            AttachStoredPlan(pawn, ref __result);
        }

        internal static void AttachStoredPlan(Pawn pawn, ref Job __result)
        {
            Job job = __result;
            if (job == null || !Supports(job.bill, pawn, job.targetA.Thing) || job.targetQueueB == null) return;
            bool hasStoredMaterial = false;
            foreach (var target in job.targetQueueB)
                if (target.Thing?.holdingOwner?.Owner is Building_StorageUnit && !target.Thing.Spawned &&
                    !IsSpecifiedIngredient(job.bill, target.Thing))
                    hasStoredMaterial = true;
            if (!hasStoredMaterial) return;
            try
            {
                Thing first = job.targetQueueB[0].Thing;
                var plan = BillStorageSupplyPlan.Capture(job, pawn, job.targetA.Thing);
                if (plan == null) { __result = null; return; }
                var holder = plans.GetValue(job, _ => new PlanHolder());
                holder.Plan = plan;
                // Capture removes stored stacks. If the original first ingredient remains,
                // the pawn will deliver it after the network has registered its materials.
                if (job.def == JobDefOf.DoBill && job.bill is Bill_Production && !(job.bill is Bill_Autonomous) &&
                    job.RecipeDef.productHasIngredientStuff && first != null &&
                    job.targetQueueB.Count > 0 && job.targetQueueB[0].Thing == first)
                    holder.PendingStuff = first.def;
            }
            catch (Exception exception) { __result = null; Report(exception); }
        }

        private static void RestoreIngredientOrder(Job job, List<Thing> __result)
        {
            if (!plans.TryGetValue(job, out var holder) || holder.PendingStuff == null) return;
            ThingDef stuff = holder.PendingStuff;
            holder.PendingStuff = null;
            if (job.targetB.Thing is UnfinishedThing || job.RecipeDef?.productHasIngredientStuff != true ||
                __result.NullOrEmpty()) return;

            // Hauling may split or merge stacks. Move only the first match, keeping all other ingredients in order.
            int index = __result.FindIndex(t => t.def == stuff);
            if (index <= 0) return;
            Thing primary = __result[index];
            __result.RemoveAt(index);
            __result.Insert(0, primary);
        }

        private static void Prepare(JobDriver_DoBill __instance, ref bool __result)
            => PrepareForDriver(__instance, ref __result);

        internal static void PrepareForDriver(JobDriver __instance, ref bool __result, ThingOwner container = null)
        {
            Job job = __instance.job;
            if (job == null || !plans.TryGetValue(job, out var holder) || holder.Plan == null || !__result) return;
            // Vanilla also calls reservation checks while evaluating a future job.
            // Those probes may validate a plan but must never materialize it.
            if (__instance.pawn.CurJob != job)
            {
                try { __result = holder.Plan.CanPrepare(job, __instance.pawn, container); }
                catch (Exception exception) { __result = false; Report(exception); }
                return;
            }
            try { __result = holder.Plan.Prepare(job, __instance.pawn, container); }
            catch (Exception exception) { __result = false; Report(exception); }
            finally
            {
                // Keep failed plans attached: a retry must validate/pay again.
                if (__result) holder.Plan = null;
                if (!__result && job.bill != null)
                    job.bill.nextTickToSearchForIngredients = GenTicks.TicksGame + 60;
            }
        }

        private static void ExposePlan(Job __instance)
        {
            if (Scribe.mode == LoadSaveMode.Saving && !plans.TryGetValue(__instance, out _)) return;
            if (Scribe.mode == LoadSaveMode.Inactive) return;
            var holder = plans.GetValue(__instance, _ => new PlanHolder());
            Scribe_Deep.Look(ref holder.Plan, "MS_productionSupply");
            Scribe_Defs.Look(ref holder.PendingStuff, "MS_pendingStuff");
        }

        private static void ClearPlan(Job __instance) => plans.Remove(__instance);

        private static void ClonePlan(Job __instance, Job __result)
        {
            if (__result == null || !plans.TryGetValue(__instance, out var holder) ||
                (holder.Plan == null && holder.PendingStuff == null)) return;
            var copy = plans.GetValue(__result, _ => new PlanHolder());
            copy.Plan = holder.Plan?.Copy();
            copy.PendingStuff = holder.PendingStuff;
        }

        internal static void Report(Exception exception)
        {
            if (reportedFailure) return;
            reportedFailure = true;
            Log.Error("[MagicStorage] Production material supply failed: " + exception);
        }
    }
}
