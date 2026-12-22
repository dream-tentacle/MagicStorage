using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace MagicStorage
{
    public sealed class MapComponent_CosmicCrafting : MapComponent
    {
        private readonly List<Building_StorageCore> cores = new List<Building_StorageCore>();
        private readonly List<Building_CosmicWorkbench> benches = new List<Building_CosmicWorkbench>();
        private readonly Dictionary<WorkTypeDef, int> lastCoreIds = new Dictionary<WorkTypeDef, int>();
        private readonly Dictionary<CraftingOrder, ICraftingExecutor> assignments = new Dictionary<CraftingOrder, ICraftingExecutor>();
        private readonly List<ICraftingExecutor> automaticWorkers = new List<ICraftingExecutor>();
        private StorageRefreshTimer maintenanceTimer;
        public MapComponent_CosmicCrafting(Map map) : base(map) { }
        internal IEnumerable<Thing> Workbenches => benches.Where(b => b.Spawned && b.Map == map);
        internal Building_StorageCore NextPlayerCore(Building_StorageCore selected)
        {
            Building_StorageCore first = null;
            bool takeNext = false;
            // Registration keeps this list in stable thing-ID order, including after loading.
            foreach (Building_StorageCore core in cores)
            {
                if (!core.Spawned || core.Map != map || core.Faction != Faction.OfPlayer) continue;
                if (first == null) first = core;
                if (takeNext) return core;
                if (core == selected) takeNext = true;
            }
            return first;
        }
        internal void Register(Building_StorageCore core) { if (!cores.Contains(core)) { cores.Add(core); cores.Sort((a,b) => a.thingIDNumber.CompareTo(b.thingIDNumber)); } }
        internal void Register(Building_CosmicWorkbench bench) { if (!benches.Contains(bench)) benches.Add(bench); }
        internal void Unregister(Building_StorageCore core) { cores.Remove(core); CancelWhere(d => d.Core == core); }
        internal void Unregister(Building_CosmicWorkbench bench) { benches.Remove(bench); CancelWhere(d => d is JobDriver_CosmicCrafting driver && driver.Bench == bench); }
        internal void RegisterAutomatic(ICraftingExecutor executor) { if (!automaticWorkers.Contains(executor)) automaticWorkers.Add(executor); }
        internal void UnregisterAutomatic(ICraftingExecutor executor)
        { automaticWorkers.Remove(executor); executor.CancelAssignment(); }
        private void CancelWhere(System.Predicate<ICraftingExecutor> predicate)
        {
            foreach (var driver in assignments.Values.ToList())
                if (predicate(driver)) map.GetComponent<MapComponent_StorageNetworks>().Defer(() =>
                { driver.CancelAssignment(); });
        }
        internal Thing AssignedThing(CraftingOrder order) => order?.AssignedExecutor is ICraftingExecutor executor &&
            executor.AssignmentActive ? executor.WorkerThing : null;
        internal Pawn AssignedWorker(CraftingOrder order) => AssignedThing(order) as Pawn;
        internal bool IsAssigned(CraftingOrder order, ICraftingExecutor driver) =>
            order?.AssignedExecutor == driver && driver != null;
        internal void Release(CraftingOrder order, ICraftingExecutor driver)
        {
            if (order == null) return;
            if (order.AssignedExecutor == driver) order.AssignedExecutor = null;
            if (assignments.TryGetValue(order, out var owner) && owner == driver) assignments.Remove(order);
        }

        internal bool CanRun(Building_StorageCore core, CraftingOrder order)
        {
            if (!core.CanWork || core.Faction != Faction.OfPlayer || order?.Recipe == null ||
                !order.Recipe.AvailableNow || !CraftingRecipeCatalog.Supports(order.Recipe)) return false;
            if (order.Batch != null && !order.Batch.Valid(order)) return false;
            if (order.Batch?.Committed == true) return !order.Suspended;
            // Preserve ShouldRun's pause-state bookkeeping without evaluating any inventory.
            if (order.Suspended) return order.ShouldRun(0);
            if (order.Mode == CraftingRepeatMode.TargetCount && !CraftingServices.Products.CanCount(order.Recipe)) return false;
            return order.ShouldRun(order.Mode == CraftingRepeatMode.TargetCount
                ? CraftingServices.Products.Count(core, order, order.ProductCountLimit) : 0);
        }
        internal bool CanClaimOrder(Building_StorageCore core, CraftingOrder order, Pawn pawn, WorkGiverDef giver) =>
            core != null && order != null && giver != null && AssignedThing(order) == null &&
            CraftingServices.Workers.Allows(order, pawn, giver.workType) && CanRun(core, order);

        private bool MaterialsAvailable(Building_StorageCore core, CraftingOrder order, bool immediate = false)
        {
            int tick = Find.TickManager.TicksGame;
            if (!immediate && order.LastMaterialFailureTick is int last && tick >= last &&
                (long)tick - last < MagicStorageMod.Settings.CraftingMaterialRecheckTicks) return false;
            return CheckMaterials(core, order, out _);
        }

        private static bool CheckMaterials(Building_StorageCore core, CraftingOrder order, out Dictionary<Thing, int> plan)
        {
            var missing = new List<string>();
            bool available = CraftingServices.Materials.TryPlan(core.Network, order, out plan, missing);
            order.LastMaterialFailureTick = available ? (int?)null : Find.TickManager.TicksGame;
            order.LastMaterialFailureDetails = available ? null : string.Join("\n", missing);
            return available;
        }

        // Tooltip rendering reads the last real check and the retry setting only. It must
        // never trigger a plan, reset the retry deadline, or query current inventory.
        internal static string StatusDetails(CraftingOrder order, string status)
            => status == "MS_Craft_MissingMaterials".Translate().ToString() ? MaterialFailureDetails(order) : status;

        private static string MaterialFailureDetails(CraftingOrder order)
        {
            string details = "MS_Craft_MaterialShortage".Translate();
            if (!string.IsNullOrEmpty(order.LastMaterialFailureDetails)) details += "\n" + order.LastMaterialFailureDetails;
            if (order.LastMaterialFailureTick.HasValue)
            {
                details += "\n\n" + "MS_Craft_MaterialLastCheck".Translate() + "\n" +
                    "MS_Craft_MaterialRecheck".Translate(MagicStorageMod.Settings.CraftingMaterialRecheckSeconds);
            }
            return details;
        }

        internal bool CanStartOrder(JobDriver_CosmicCrafting driver)
        {
            var core = driver.Core; var order = driver.Order;
            return order != null && order.AllowsWorkbench(driver.Bench) && CanClaimOrder(core, order, driver.pawn, driver.job.workGiverDef) &&
                (order.Batch != null || MaterialsAvailable(core, order, true));
        }

        internal bool TryClaim(JobDriver_CosmicCrafting driver) => TryClaim((ICraftingExecutor)driver);

        internal bool TryClaim(ICraftingExecutor driver)
        {
            var core = driver.Core; var order = driver.Order;
            if (core == null || order == null || AssignedThing(order) != null || !driver.Allows(order) || !CanRun(core, order)) return false;
            if (order.Batch == null)
            {
                if (!CheckMaterials(core, order, out var plan)) return false;
                if (!CraftingMaterialPreparation.Prepare(core, order, plan)) return false;
            }
            order.AssignedExecutor = driver;
            assignments[order] = driver;
            return true;
        }

        internal CraftingOrder FindAutomaticOrder(ICraftingExecutor executor)
        {
            var core = executor.Core;
            if (core == null || !core.CanWork) return null;
            foreach (var order in core.Crafting.Orders)
            {
                if (!executor.Allows(order) || AssignedThing(order) != null || !CanRun(core, order)) continue;
                if (order.Batch == null && !MaterialsAvailable(core, order)) continue;
                return order;
            }
            return null;
        }
        internal Job FindJob(Pawn pawn, WorkGiverDef giver)
        {
            map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            // A periodic vanilla override must be allowed to keep the current job.
            if (pawn.jobs.curDriver is JobDriver_CosmicCrafting active && !active.ended &&
                pawn.CurJob.workGiverDef == giver && active.CanContinue()) return pawn.CurJob;
            // Search the cores reachable through local benches without moving pawns between maps.
            var candidates = cores;
            foreach (var bench in benches)
            {
                var remote = bench.Network?.Core;
                if (remote == null || remote.Map == map || candidates.Contains(remote)) continue;
                if (candidates == cores) candidates = new List<Building_StorageCore>(cores);
                candidates.Add(remote);
            }
            if (candidates.Count == 0) return null;
            if (candidates != cores) candidates.Sort((a,b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
            lastCoreIds.TryGetValue(giver.workType, out int lastId);
            int start = candidates.FindIndex(c => c.thingIDNumber > lastId);
            if (start < 0) start = 0;
            for (int n = 0; n < candidates.Count; n++)
            {
                var core = candidates[(start + n) % candidates.Count];
                if (!core.CanWork || core.Faction != pawn.Faction) continue;
                var order = FindOrder(pawn, giver, core, out _, FloatMenuMakerMap.makingFor == pawn, false);
                if (order == null) continue;
                var bench = FindBench(pawn, core.Network, giver.workType, order);
                if (bench == null) continue;
                lastCoreIds[giver.workType] = core.thingIDNumber;
                return MakeJob(giver, bench, core, order);
            }
            return null;
        }
        private CraftingOrder FindOrder(Pawn pawn, WorkGiverDef giver, Building_StorageCore core, out string reason,
            bool immediate = false, bool reportFailure = true, Building_CosmicWorkbench requiredBench = null)
        {
            reason = null;
            foreach (var order in core.Crafting.Orders)
            {
                if (!CraftingRecipeCatalog.HasType(order.Recipe, giver.workType)) continue;
                // Only this pawn's eligible orders may contribute an availability reason.
                // This also avoids counting products or scanning materials for excluded orders.
                if (!CraftingServices.Workers.Allows(order, pawn, giver.workType)) continue;
                if (requiredBench != null ? !order.AllowsWorkbench(requiredBench)
                    : FindBench(pawn, core.Network, giver.workType, order) == null) continue;
                string failure = null;
                var worker = AssignedThing(order);
                if (worker != null)
                { if (!reportFailure) continue; failure = "MS_Craft_Assigned".Translate(worker.LabelShortCap); }
                else if (!CanRun(core, order))
                { if (!reportFailure) continue; failure = Status(core, order, false); }
                else if (order.Batch == null && !MaterialsAvailable(core, order, immediate))
                { if (!reportFailure) continue; failure = MaterialFailureDetails(order); }
                if (failure == null) return order;
                if (reason == null) reason = failure;
            }
            if (reportFailure && reason == null) reason = "MS_Craft_NoOrdersForWorkType".Translate();
            return null;
        }
        private static Job MakeJob(WorkGiverDef giver, Building_CosmicWorkbench bench, Building_StorageCore core, CraftingOrder order)
        {
            var job = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("MS_CosmicCrafting"), bench, core);
            job.count = order.Id;
            job.workGiverDef = giver;
            return job;
        }
        internal Job FindJobOnBench(Pawn pawn, WorkGiverDef giver, Building_CosmicWorkbench bench, bool forced = false)
        {
            if (bench == null || !bench.Spawned || bench.Map != map || bench.Faction != pawn.Faction) return null;
            // Pawn-level eligibility takes precedence over occupied benches/orders.
            // Vanilla cannot report this itself when our scanner returns no job.
            if (pawn.WorkTypeIsDisabled(giver.workType))
            { JobFailReason.Is("MS_Craft_Incapable".Translate()); return null; }
            if (pawn.workSettings == null || !pawn.workSettings.WorkIsActive(giver.workType))
            { JobFailReason.Is("MS_Craft_WorkDisabled".Translate()); return null; }
            if (!bench.AllowsWorkType(giver.workType))
            { JobFailReason.Is("MS_Craft_WorkTypeNotAllowed".Translate()); return null; }
            map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            var network = bench.Network;
            if (network?.CanWork != true)
            { JobFailReason.Is(StorageNetwork.StatusLabel(network)); return null; }
            // Return the actual running job so vanilla can display "already working".
            if (pawn.jobs.curDriver is JobDriver_CosmicCrafting active && !active.ended &&
                active.Bench == bench && pawn.CurJob.workGiverDef == giver && active.CanContinue()) return pawn.CurJob;
            if (!CanUseBench(pawn, bench, network, giver.workType))
            { JobFailReason.Is("MS_Craft_NoBench".Translate()); return null; }
            var order = FindOrder(pawn, giver, network.Core, out string reason, forced || FloatMenuMakerMap.makingFor == pawn, requiredBench: bench);
            if (order == null) { JobFailReason.Is(reason); return null; }
            return MakeJob(giver, bench, network.Core, order);
        }
        internal Job FindPrioritizedJob(Pawn pawn, WorkGiverDef giver, IntVec3 cell) =>
            FindJobOnBench(pawn, giver, benches.FirstOrDefault(b => b.Spawned && b.Map == map && b.OccupiedRect().Contains(cell)));
        internal static bool CanUseBench(Pawn pawn, Building_CosmicWorkbench bench, StorageNetwork network, WorkTypeDef workType)
        {
            return bench != null && bench.Spawned && bench.Map == pawn.Map && bench.AllowsWorkType(workType) &&
                bench.Network == network && network != null && network.CanWork &&
                bench.Faction == pawn.Faction && !bench.IsForbidden(pawn) && !bench.IsBurning() &&
                bench.InteractionCell.InBounds(pawn.Map) && !bench.InteractionCell.IsForbidden(pawn) &&
                bench.InteractionCell.Standable(pawn.Map) && pawn.CanReserveAndReach(bench, PathEndMode.InteractionCell, Danger.Some) &&
                pawn.CanReserveSittableOrSpot(bench.InteractionCell);
        }
        private Building_CosmicWorkbench FindBench(Pawn pawn, StorageNetwork network, WorkTypeDef workType, CraftingOrder order) => benches
            .Where(b => order.AllowsWorkbench(b) && CanUseBench(pawn, b, network, workType)).OrderBy(b => pawn.Position.DistanceToSquared(b.Position)).FirstOrDefault();

        internal string Status(Building_StorageCore core, CraftingOrder order)
            => Status(core, order, null);

        // A result passed by FindOrder is valid for this immediate call only, not a persistent cache.
        private string Status(Building_StorageCore core, CraftingOrder order, bool? canRun)
        {
            if (!core.CanWork) return StorageNetwork.StatusLabel(core.Network);
            if (order.Batch != null && !order.Batch.Valid(order)) return "MS_Craft_BatchInvalid".Translate();
            if (order.Suspended) return "MS_Craft_Suspended".Translate();
            if (!order.Recipe.AvailableNow) return "MS_Craft_Locked".Translate();
            if (!(canRun ?? CanRun(core, order))) return "MS_Craft_Satisfied".Translate();
            var worker = AssignedThing(order);
            if (worker != null) return "MS_Craft_Assigned".Translate(worker.LabelShortCap);
            if (order.Batch == null && !MaterialsAvailable(core, order)) return "MS_Craft_MissingMaterials".Translate();
            bool hasWorker = false;
            foreach (var site in core.Network.Maps)
            {
                var local = site == map ? this : site.GetComponent<MapComponent_CosmicCrafting>();
                if (local.automaticWorkers.Any(e => e.Core == core && e.Allows(order))) return "MS_Craft_Ready".Translate();
                foreach (var pawn in site.mapPawns.AllPawnsSpawned)
                {
                    if (pawn.Faction != core.Faction) continue;
                    foreach (var route in CraftingRecipeCatalog.Routes(order.Recipe))
                    {
                        if (!CraftingServices.Workers.Allows(order, pawn, route.workType)) continue;
                        hasWorker = true;
                        if (local.FindBench(pawn, core.Network, route.workType, order) != null)
                            return "MS_Craft_Ready".Translate();
                    }
                }
            }
            return hasWorker ? "MS_Craft_NoBench".Translate() : "MS_Craft_NoWorker".Translate();
        }

        public override void MapRemoved()
        {
            foreach (var pair in assignments.ToList()) Release(pair.Key, pair.Value);
        }

        public override void MapComponentTick()
        {
            // Prepared materials belong to the order. Clean abandoned worker assignments
            // independently so one broken driver cannot block other workers from resuming.
            if (!maintenanceTimer.IsDue(StorageRefreshTask.CraftingMaintenance, Find.TickManager.TicksGame)) return;
            foreach (var pair in assignments.ToList())
            {
                var driver = pair.Value;
                bool release = false;
                try
                {
                    if (!driver.AssignmentActive || driver.WorkerThing?.Map != map) release = true;
                    else if (!driver.CanContinue())
                    {
                        release = true;
                        driver.CancelAssignment();
                    }
                }
                catch (System.Exception exception)
                {
                    release = true;
                    Log.Error("[MagicStorage] Could not maintain crafting worker assignment: " + exception);
                }
                finally
                {
                    if (release) { driver.ReleaseAssignment(); Release(pair.Key, driver); }
                }
            }
        }

        public override void FinalizeInit()
        {
            // Old walking jobs have no saved batch: prepare once on load. Existing
            // batches only restore their worker assignment and never take materials again.
            map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            foreach (var pawn in map.mapPawns.AllPawnsSpawned)
                if (pawn.jobs?.curDriver is JobDriver_CosmicCrafting driver && !driver.ended && !driver.CanContinue())
                {
                    try { driver.EndJobWith(JobCondition.Incompletable); }
                    finally { driver.ReleaseAssignment(); }
                }
        }
    }

    public sealed class WorkGiver_CosmicCrafting : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.InteractionCell;
        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn) =>
            pawn.Map?.GetComponent<MapComponent_CosmicCrafting>().Workbenches;
        public override Job JobOnThing(Pawn pawn, Thing thing, bool forced = false) =>
            pawn.Map?.GetComponent<MapComponent_CosmicCrafting>().FindJobOnBench(pawn, def, thing as Building_CosmicWorkbench, forced);
        public override Job NonScanJob(Pawn pawn)
        {
            var dispatcher = pawn.Map?.GetComponent<MapComponent_CosmicCrafting>();
            if (dispatcher == null) return null;
            // Vanilla asks NonScanJob before scanning the prioritized cell. Restrict
            // that entry point too, or subsequent orders could switch workbenches.
            var priority = pawn.mindState.priorityWork;
            if (priority.IsPrioritized && priority.WorkGiver?.workType == def.workType)
                return dispatcher.FindPrioritizedJob(pawn, def, priority.Cell);
            return dispatcher.FindJob(pawn, def);
        }
    }
}
