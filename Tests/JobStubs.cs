// Minimal job engine boundary. The production driver is linked into the test assembly.
// Navigation and native item reservations are deliberately not simulated here.
using System;
using System.Collections.Generic;
using Verse;

namespace Verse
{
    public static class GenTicks { public const int TicksPerRealSecond = 60; }
    public static class Scribe_Values
    {
        public static Func<string, object, object, object> Boundary;
        public static void Look<T>(ref T value, string key, T fallback = default(T))
        { if (Boundary != null) value = (T)Boundary(key, value, fallback); }
        public static void Look(ref bool value, string key, bool fallback) => Look<bool>(ref value, key, fallback);
        public static void Look(ref IntVec3 value, string key) { }
    }
    public class MinifiedThing : Thing { public Thing InnerThing; }
    public enum PathEndMode { ClosestTouch, Touch, OnCell, InteractionCell }
    public struct LocalTargetInfo
    {
        public Thing Thing;
        private IntVec3 cell;
        private bool hasCell;
        public LocalTargetInfo(IntVec3 value) { cell = value; hasCell = true; Thing = null; }
        public Pawn Pawn => Thing as Pawn;
        public bool HasThing => Thing != null;
        public bool IsValid => HasThing || hasCell;
        public IntVec3 Cell => Thing?.Position ?? cell;
        public static implicit operator LocalTargetInfo(Thing thing) => new LocalTargetInfo { Thing = thing };
        public static implicit operator LocalTargetInfo(IntVec3 value) => new LocalTargetInfo(value);
    }
    public partial class Pawn : Thing
    {
        public Verse.AI.Pawn_JobTracker jobs = new Verse.AI.Pawn_JobTracker();
        public Pawn_CarryTracker carryTracker = new Pawn_CarryTracker();
        public bool Reserve(LocalTargetInfo target, Verse.AI.Job job, int maxPawns, int stackCount, object layer, bool error) => true;
    }
    public class Pawn_CarryTracker
    {
        private readonly Pawn pawn;
        public Pawn_CarryTracker(Pawn pawn = null) { this.pawn = pawn; }
        public int MaxStackSpaceEver(ThingDef def) => def.stackLimit;
        public int AvailableStackSpace(ThingDef def) => Math.Max(0, MaxStackSpaceEver(def) - (CarriedThing?.stackCount ?? 0));
        public ThingOwner innerContainer = new ThingOwner(null);
        public Thing CarriedThing => innerContainer.Count > 0 ? innerContainer[0] : null;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public bool TryDropCarriedThing(IntVec3 dropLoc, ThingPlaceMode mode, out Thing resultingThing,
            Action<Thing, int> placedAction = null) =>
            innerContainer.TryDrop(CarriedThing, dropLoc, pawn.Map, mode, out resultingThing, placedAction);
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public bool TryDropCarriedThing(IntVec3 dropLoc, int count, ThingPlaceMode mode, out Thing resultingThing,
            Action<Thing, int> placedAction = null)
        {
            Thing carried = CarriedThing;
            if (count >= carried.stackCount)
                return innerContainer.TryDrop(carried, dropLoc, pawn.Map, mode, out resultingThing, placedAction);
            Thing part = carried.SplitOff(count);
            innerContainer.TryAdd(part, false);
            bool result = innerContainer.TryDrop(part, dropLoc, pawn.Map, mode, out resultingThing, placedAction);
            if (innerContainer.Contains(part)) carried.TryAbsorbStack(part, true);
            return result;
        }
    }
    public partial class ReservationManager
    {
        public void Release(LocalTargetInfo target, Pawn pawn, Verse.AI.Job job) { }
    }
}
namespace Verse.AI
{
    public enum TargetIndex { A, B, C, None }
    public enum JobCondition { Succeeded, Incompletable, InterruptForced }
    public partial class Job
    {
        public JobDef def;
        public RimWorld.HaulMode haulMode;
        public Thing targetA, targetB;
        public LocalTargetInfo targetC, targetBCell;
        public bool playerForced, ignoreForbidden, overeat;
        public int count;
        public RimWorld.WorkGiverDef workGiverDef;
        public LocalTargetInfo GetTarget(TargetIndex index) => index == TargetIndex.A ? targetA : index == TargetIndex.C ? targetC : targetB != null ? (LocalTargetInfo)targetB : targetBCell;
        public void SetTarget(TargetIndex index, Thing thing) { if (index == TargetIndex.A) targetA = thing; else targetB = thing; }
    }
    public partial class Pawn_JobTracker { public JobDriver curDriver; public Job curJob; }
    public class Toil
    {
        public Action initAction; public Pawn actor;
        public Action<int> tickIntervalAction;
        public ToilCompleteMode defaultCompleteMode;
        public Func<object> activeSkill;
        public Func<float> ProgressGetter;
        public TargetIndex ProgressTarget;
    }
    public abstract class JobDriver
    {
        public Pawn pawn;
        public Job job;
        public Thing TargetThingA => job.targetA;
        public bool ended;
        public JobCondition? EndCondition;
        public readonly List<Toil> TestToils = new List<Toil>();
        private int jumpIndex = -1;
        private readonly List<Action<JobCondition>> finish = new List<Action<JobCondition>>();
        private Func<JobCondition, Job> finalizer;
        protected void SetFinalizerJob(Func<JobCondition, Job> factory) { finalizer = factory; }
        public Job GetFinalizerJob(JobCondition condition) => finalizer?.Invoke(condition);
        public virtual bool TryMakePreToilReservations(bool error) => true;
        public virtual string GetReport() => "";
        protected string ReportStringProcessed(string text) => text;
        public virtual bool? IsSameJobAs(Job other) => null;
        protected abstract IEnumerable<Toil> MakeNewToils();
        public virtual void ExposeData() { }
        public void AddFinishAction(Action<JobCondition> action) { finish.Add(action); }
        public void SetupToils() { TestToils.Clear(); foreach (var toil in MakeNewToils()) { toil.actor = pawn; TestToils.Add(toil); } }
        public void JumpToToil(Toil toil) { jumpIndex = TestToils.IndexOf(toil); }
        // Execute only init actions and explicit jumps. Pathfinding/ticks/serialization remain stubbed.
        public void RunTestToils(int startIndex = 0)
        {
            pawn.jobs.curDriver = this; pawn.jobs.curJob = job;
            int remaining = 20;
            for (int index = startIndex; index < TestToils.Count && !ended;)
            {
                if (--remaining < 0) throw new Exception("Test toil loop");
                jumpIndex = -1;
                TestToils[index].initAction?.Invoke();
                index = jumpIndex >= 0 ? jumpIndex : index + 1;
            }
        }
        public void Cleanup(JobCondition condition) { foreach (var action in finish) action(condition); }
        public void EndJobWith(JobCondition condition) { EndCondition = condition; ended = true; Cleanup(condition); }
    }
    public static class ToilExtensions
    {
        public static T FailOnDestroyedOrNull<T>(this T value, TargetIndex index) => value;
        public static T FailOnForbidden<T>(this T value, TargetIndex index) => value;
        public static T FailOnSelfAndParentsDespawnedOrNull<T>(this T value, TargetIndex index) => value;
        public static T FailOn<T>(this T value, Func<bool> predicate) => value;
    }
    public static class Toils_Goto
    {
        public static int SourceVisits, DestinationVisits;
        public static Toil GotoCell(TargetIndex index, PathEndMode end) => GotoThing(index, end);
        public static Toil GotoThing(TargetIndex index, PathEndMode end, bool canGotoSpawnedParent = false) =>
            new Toil { initAction = () => { if (index == TargetIndex.A) SourceVisits++; else DestinationVisits++; } };
    }
    public static class Toils_Haul
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static Toil CheckForGetOpportunityDuplicate(Toil getHaulTargetToil, TargetIndex haulableInd,
            TargetIndex storeCellInd, bool takeFromValidStorage = false, Predicate<Thing> extraValidator = null) => new Toil();

        public static int PickupCalls;
        public static Toil StartCarryThing(TargetIndex index, bool canTakeFromInventory = false)
        {
            var toil = new Toil();
            toil.initAction = () =>
            {
                PickupCalls++;
                var pawn = toil.actor; var job = pawn.jobs.curJob; var item = job.GetTarget(index).Thing;
                int space = pawn.carryTracker.AvailableStackSpace(item.def);
                if (space <= 0) throw new Exception("StartCarryThing got availableStackSpace 0");
                var taken = item.SplitOff(Math.Min(job.count, Math.Min(space, item.stackCount)));
                if (!pawn.carryTracker.innerContainer.TryAdd(taken)) throw new Exception("Test pickup rejected");
                job.targetA = pawn.carryTracker.CarriedThing;
            };
            return toil;
        }
    }
    public static class Toils_General
    { public static Toil Do(Action action) => new Toil { initAction = action }; }
}
