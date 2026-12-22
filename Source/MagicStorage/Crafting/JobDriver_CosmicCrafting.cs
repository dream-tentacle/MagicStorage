using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace MagicStorage
{
    internal interface ICraftingWorkBehavior
    {
        Toil MakeWorkToil(JobDriver_CosmicCrafting driver);
    }
    internal sealed class VanillaCraftingWorkBehavior : ICraftingWorkBehavior
    {
        public Toil MakeWorkToil(JobDriver_CosmicCrafting driver)
        {
            var toil = ToilMaker.MakeToil("CosmicCraftingWork");
            toil.initAction = () =>
            {
                driver.WorkStartedAt = Find.TickManager.TicksGame;
                if (!driver.BeginBatch()) driver.EndJobWith(JobCondition.Incompletable);
            };
            toil.tickIntervalAction = delta =>
            {
                var pawn = toil.actor;
                var order = driver.Order;
                if (order?.Batch == null || !order.Batch.Valid(order))
                { driver.EndJobWith(JobCondition.Incompletable); return; }
                order.Batch.WorkWith(order, driver, delta);
                pawn.GainComfortFromCellIfPossible(delta, chairsOnly: true);
                if (order.Batch.Finished) { driver.FinishBatch(); return; }
                // Port of Toils_Recipe.DoRecipeWork's long-work override. Unlike normal
                // finite recipes, every test recipe needs this because none will finish.
                if (Find.TickManager.TicksGame - driver.WorkStartedAt >= 3000 && pawn.IsHashIntervalTick(1000, delta))
                    pawn.jobs.CheckForJobOverride();
            };
            toil.defaultCompleteMode = ToilCompleteMode.Never;
            toil.WithEffect(() => driver.Order?.Recipe.effectWorking, TargetIndex.A);
            toil.PlaySustainerOrSound(() => driver.Order?.Recipe.soundWorking);
            toil.activeSkill = () => driver.Order?.Recipe.workSkill;
            // None anchors the vanilla mote to the actor rather than the building.
            toil.WithProgressBar(TargetIndex.None, () => driver.Order?.Progress ?? 0f, alwaysShow: true);
            return toil;
        }
    }

    public sealed class JobDriver_CosmicCrafting : JobDriver, IStorageNetworkClient, ICraftingExecutor
    {
        private CraftingOrder claimedOrder;
        private MapComponent_CosmicCrafting dispatcher;
        private int revision;
        private bool finishRegistered;
        private StorageRefreshTimer policyTimer;
        private bool policyAllowed = true;
        internal int WorkStartedAt;
        internal Building_CosmicWorkbench Bench => job.GetTarget(TargetIndex.A).Thing as Building_CosmicWorkbench;
        internal Building_StorageCore Core => job.GetTarget(TargetIndex.B).Thing as Building_StorageCore;
        internal CraftingOrder Order => Core?.Crafting.Find(job.count);

        Thing ICraftingExecutor.WorkerThing => pawn;
        Building_StorageCore ICraftingExecutor.Core => Core;
        CraftingOrder ICraftingExecutor.Order => Order;
        bool ICraftingExecutor.AssignmentActive => !ended && pawn?.jobs?.curDriver == this && pawn.CurJob == job;
        bool ICraftingExecutor.Allows(CraftingOrder order) => order.AllowsWorkbench(Bench) && job.workGiverDef != null &&
            Bench?.AllowsWorkType(job.workGiverDef.workType) == true &&
            CraftingServices.Workers.Allows(order, pawn, job.workGiverDef.workType);
        bool ICraftingExecutor.CanContinue() => CanContinue();
        void ICraftingExecutor.CancelAssignment()
        { if (!ended) EndJobWith(JobCondition.Incompletable); ReleaseAssignment(); }
        void ICraftingExecutor.ReleaseAssignment() => ReleaseAssignment();
        float ICraftingExecutor.WorkSpeed(RecipeDef recipe) =>
            CraftingServices.Production.WorkSpeed(recipe, pawn, Bench) * MagicStorageMod.Settings.CosmicWorkbenchWorkSpeedFactor;
        void ICraftingExecutor.Learn(RecipeDef recipe, int ticks) => CraftingServices.Production.Learn(recipe, pawn, ticks);
        IEnumerable<Thing> ICraftingExecutor.MakeProducts(RecipeDef recipe, List<Thing> ingredients, Thing dominant) =>
            CraftingServices.Production.MakeProducts(recipe, pawn, ingredients, dominant, Order.Precept, Bench);
        void ICraftingExecutor.NotifyCompleted(List<Thing> products) => CraftingServices.Production.NotifyCompleted(pawn, products);

        public override bool? IsSameJobAs(Job other) => other != null && job.def == other.def &&
            job.workGiverDef == other.workGiverDef && job.count == other.count &&
            job.GetTarget(TargetIndex.A).Thing == other.GetTarget(TargetIndex.A).Thing &&
            job.GetTarget(TargetIndex.B).Thing == other.GetTarget(TargetIndex.B).Thing;

        public override string GetReport()
        {
            var recipe = Order?.Recipe;
            if (recipe == null) return base.GetReport();
            if (!string.IsNullOrWhiteSpace(recipe.jobString)) return ReportStringProcessed(recipe.jobString);
            var product = recipe.specialProducts == null && recipe.products?.Count == 1
                ? recipe.products[0].thingDef : null;
            if (Order.Precept == null && !string.IsNullOrWhiteSpace(product?.label))
                return "MS_Craft_WorkReport".Translate(product.label);
            return "MS_Craft_WorkReportRecipe".Translate(CraftingRecipeCatalog.Label(recipe, Order.Precept));
        }

        private void RegisterFinish()
        { if (!finishRegistered) { AddFinishAction(_ => ReleaseAssignment()); finishRegistered = true; } }
        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            RegisterFinish();
            if (Core == null || job.workGiverDef == null) return false;
            pawn.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            if (!MapComponent_CosmicCrafting.CanUseBench(pawn, Bench, Core.Network, job.workGiverDef.workType)) return false;
            if (!pawn.Reserve(Bench, job, 1, -1, null, errorOnFailed) ||
                !pawn.ReserveSittableOrSpot(Bench.InteractionCell, job, errorOnFailed)) return false;
            // Ordered jobs first run this on Job.GetCachedDriver, then StartJob
            // creates a new driver. Only the actual current driver may own a
            // prepared batch or assignment; the cached driver only checks eligibility.
            if (pawn.jobs.curDriver != this)
                return pawn.Map.GetComponent<MapComponent_CosmicCrafting>().CanStartOrder(this);
            return EnsureAssignment();
        }
        private bool EnsureAssignment()
        {
            if (claimedOrder != null && claimedOrder.Batch != null && dispatcher?.IsAssigned(claimedOrder, this) == true)
                return claimedOrder.Batch.Valid(claimedOrder);
            if (pawn.Map == null || Core == null || job.workGiverDef == null ||
                !MapComponent_CosmicCrafting.CanUseBench(pawn, Bench, Core.Network, job.workGiverDef.workType)) return false;
            dispatcher = pawn.Map.GetComponent<MapComponent_CosmicCrafting>();
            if (!dispatcher.TryClaim(this)) return false;
            claimedOrder = Order; revision = claimedOrder.Revision;
            return true;
        }
        internal bool BeginBatch() => Order?.Batch?.Valid(Order) == true;
        internal void FinishBatch()
        {
            var order = Order;
            if (order?.Batch == null || !order.Batch.CompleteWith(order, this))
            { EndJobWith(JobCondition.Incompletable); return; }
            order.Batch = null;
            EndJobWith(JobCondition.Succeeded);
        }
        internal bool CanContinue()
        {
            if (ended || pawn == null || !pawn.Spawned || pawn.Dead || pawn.Map != Bench?.Map) return false;
            pawn.Map?.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            if (Core == null || !Core.Spawned || Bench == null || !Bench.Spawned || Order == null ||
                Bench.IsForbidden(pawn) || Bench.IsBurning() || Bench.Network != Core.Network ||
                Bench.Faction != pawn.Faction || Core.Faction != pawn.Faction ||
                Bench.InteractionCell.IsForbidden(pawn) || job.workGiverDef == null || !Core.CanWork ||
                !Order.AllowsWorkbench(Bench) || !Bench.AllowsWorkType(job.workGiverDef.workType)) return false;
            if (!EnsureAssignment() || Order != claimedOrder || claimedOrder.Revision != revision) return false;
            if (!policyTimer.IsDue(StorageRefreshTask.CraftingPolicy, Find.TickManager.TicksGame)) return policyAllowed;
            policyAllowed = dispatcher.CanRun(Core, claimedOrder) &&
                CraftingServices.Workers.Allows(claimedOrder, pawn, job.workGiverDef.workType);
            return policyAllowed;
        }
        void IStorageNetworkClient.OnStorageNetworksRebuilt()
        {
            if (!ended && !CanContinue()) pawn.Map.GetComponent<MapComponent_StorageNetworks>().Defer(() =>
            { if (!ended) EndJobWith(JobCondition.Incompletable); });
        }
        internal void ReleaseAssignment()
        {
            dispatcher?.Release(claimedOrder, this);
            claimedOrder = null;
        }
        protected override IEnumerable<Toil> MakeNewToils()
        {
            RegisterFinish();
            this.FailOn(() => !CanContinue());
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.InteractionCell);
            yield return CraftingServices.Work.MakeWorkToil(this);
        }
        public override void ExposeData()
        { base.ExposeData(); Scribe_Values.Look(ref WorkStartedAt, "cosmicWorkStartedAt"); }
    }
}
