// Controlled engine boundaries. Production allocation, order, worker-policy,
// dispatcher and driver code are linked below; navigation/rendering/Scribe are not simulated.
using System;
using System.Collections.Generic;
using System.Linq;
using MagicStorage;
using Verse;
using Verse.AI;

namespace Verse
{
    public class PriorityWork
    {
        public bool IsPrioritized;
        public IntVec3 Cell;
        public RimWorld.WorkGiverDef WorkGiver;
        public void Set(IntVec3 cell, RimWorld.WorkGiverDef giver)
        { Cell = cell; WorkGiver = giver; IsPrioritized = true; }
        public void Clear() { IsPrioritized = false; WorkGiver = null; }
    }
    public static class Scribe_Defs
    {
        public static Func<string, object, object> Boundary;
        public static void Look<T>(ref T value, string key)
        { if (Boundary != null) value = (T)Boundary(key, value); }
    }
    public partial class RoomRoleDef
    {
        public string defName, label;
        public string LabelCap => label.CapitalizeFirst();
    }
    public static class Scribe_References { public static void Look<T>(ref T value, string key) { } }
    public struct IntRange { public int min, max; public IntRange(int a, int b) { min = a; max = b; } }
    public struct FloatRange { public float min, max; public FloatRange(float a, float b) { min = a; max = b; } public bool IncludesEpsilon(float v) => v >= min && v <= max; }
    public class SkillDef { public string LabelCap => "Social"; }
    public class SkillRequirement { public int minLevel; public SkillDef skill; }
    public static class Rand
    {
        internal static int Draws;
        internal static Queue<float> Values = new Queue<float>();
        public static float Value { get { Draws++; return Values.Count > 0 ? Values.Dequeue() : .5f; } }
    }
    public class RecipeDef
    {
        public string jobString;
        public string label = "test recipe";
        public bool AvailableNow = true, allowMixingIngredients, ignoreIngredientCountTakeEntireStacks, interruptIfIngredientIsRotting, mechanitorOnlyRecipe;
        public RimWorld.ThingFilter fixedIngredientFilter = new RimWorld.ThingFilter(), defaultIngredientFilter;
        public List<IngredientCount> ingredients = new List<IngredientCount>();
        public IngredientValueGetter IngredientValueGetter = new IngredientValueGetter();
        public RecipeWorker Worker = new RecipeWorker();
        public SkillDef workSkill;
        public object workSpeedStat, efficiencyStat;
        public List<SkillRequirement> skillRequirements;
        public int minimumSkill;
        public object effectWorking, soundWorking;
        public object specialProducts;
        public List<ThingDefCountClass> products = new List<ThingDefCountClass>();
        public ThingDef ProducedThingDef => products.FirstOrDefault()?.thingDef;
        public RimWorld.WorkGiverDef route;
        public object FirstSkillRequirementPawnDoesntSatisfy(Pawn pawn) => (pawn.skills?.GetSkill(workSkill).Level ?? pawn.RaceProps.mechFixedSkillLevel) < minimumSkill ? new object() : null;
    }
    public class IngredientValueGetter
    { public readonly Dictionary<ThingDef, float> Values = new Dictionary<ThingDef, float>(); public float ValuePerUnitOf(ThingDef def) => Values.TryGetValue(def, out var v) ? v : 1; }
    public class IngredientCount
    {
        public RimWorld.ThingFilter filter = new RimWorld.ThingFilter();
        public bool IsFixedIngredient => filter.Allowed.Count == 1;
        public ThingDef FixedIngredient => filter.Allowed.First();
        public string SummaryFor(RecipeDef recipe)
        {
            var kind = filter.Allowed.FirstOrDefault(recipe.fixedIngredientFilter.Allows);
            float value = kind == null ? 1 : recipe.IngredientValueGetter.ValuePerUnitOf(kind);
            return (value == 0 ? count : count / value) + "x " + filter.Summary;
        }
        public float count;
        public float GetBaseCount() => count;
        public int CountRequiredOfFor(ThingDef def, RecipeDef recipe, RimWorld.Bill bill = null) =>
            (int)Math.Ceiling((bill == null ? count : recipe.Worker.GetIngredientCount(this, bill)) / recipe.IngredientValueGetter.ValuePerUnitOf(def));
    }
    public class RecipeWorker
    { public virtual float GetIngredientCount(IngredientCount ingredient, RimWorld.Bill bill) => ingredient.GetBaseCount(); }
    public class ThingDefCountClass
    {
        public ThingDef thingDef; public int count;
        public ThingDefCountClass() { }
        public ThingDefCountClass(ThingDef def, int count) { thingDef = def; this.count = count; }
    }
    public enum ThingRequestGroup { MinifiedThing, Blueprint, BuildingFrame, Refuelable }
    public partial struct IntVec3 { public bool Standable(Map map) => true; public bool Fogged(Map map) => map.Fog.Contains(this); }
    public enum Danger { Some, Deadly }
    public partial class Thing { public string LabelShort => "test thing"; public string LabelShortCap => "test pawn"; public RimWorld.RotStage GetRotStage() => stale ? RimWorld.RotStage.Rotting : RimWorld.RotStage.Fresh; }
    public static partial class GenAdj
    { public static IEnumerable<IntVec3> CellsOccupiedBy(Thing thing) { yield return thing.Position; } }
    public partial class ThingDef
    {
        public Type thingClass = typeof(Thing);
        public bool useHitPoints = true, MadeFromStuff, hasQualityComp;
        public RimWorld.ApparelProperties apparel;
        public bool HasComp(Type type) => type == typeof(RimWorld.CompQuality) && hasQualityComp;
    }
    public partial class Thing
    {
        public int MaxHitPoints = 100;
        public ThingDef Stuff;
        public RimWorld.QualityCategory quality;
        public bool hasQuality;
        public void Destroy() { holdingOwner?.Remove(this); Destroyed = true; }
        public bool TryGetQuality(out RimWorld.QualityCategory result) { result = quality; return hasQuality; }
        public bool SpawnedOrAnyParentSpawned => Spawned;
        public IntVec3 PositionHeld => !Spawned && holdingOwner?.Owner is Thing holder ? holder.PositionHeld : Position;
        public Map MapHeld => Map;
    }
    public partial class ThingOwner { public List<Thing>.Enumerator GetEnumerator() => items.GetEnumerator(); }
    public partial class Map
    {
        public ThingLister listerThings = new ThingLister();
    }
    public class ThingLister
    {
        public List<Thing> Things = new List<Thing>();
        public List<Thing> AllThings => Things;
        public IEnumerable<Thing> ThingsOfDef(ThingDef def) => Things.Where(t => t.def == def);
        public IEnumerable<Thing> ThingsInGroup(ThingRequestGroup group) => Things.Where(t =>
#if TRANSPORT_SUPPLIER_TESTS
            group == ThingRequestGroup.Refuelable ? t.TryGetComp<RimWorld.CompRefuelable>() != null :
#endif
            group == ThingRequestGroup.Blueprint ? t is RimWorld.Blueprint :
            group == ThingRequestGroup.BuildingFrame ? t is RimWorld.Frame : t is MinifiedThing);
    }
    public partial class Pawn
    {
        public bool Dead, IsSlave, IsColonyMech, IsColonySubhuman, mechanitor;
        public RimWorld.WorkTags DisabledTags;
        public WorkSettings workSettings = new WorkSettings();
        public Skills skills = new Skills();
        public Job CurJob => jobs.curJob;
        public int ComfortTicks;
        public float CraftingXp;
        public bool IsFreeColonist = true;
        public PawnEquipment equipment = new PawnEquipment();
        public PawnApparel apparel = new PawnApparel();
        public bool WorkTypeIsDisabled(RimWorld.WorkTypeDef type) => workSettings.Disabled.Contains(type);
        public bool WorkTagIsDisabled(RimWorld.WorkTags tags) => (DisabledTags & tags) != 0;
        public bool CanReserveAndReach(Thing target, PathEndMode mode, Danger danger) => !Unreachable.Contains(target) && !Map.reservationManager.Reserved.Contains(target);
        public bool CanReserveSittableOrSpot(IntVec3 cell) => true;
        public bool ReserveSittableOrSpot(IntVec3 cell, Job job, bool error) => true;
        public void GainComfortFromCellIfPossible(int delta, bool chairsOnly) { ComfortTicks += delta; }
        public bool IsHashIntervalTick(int interval, int delta) => Find.TickManager.TicksGame % interval < delta;
    }
    public class WorkSettings
    {
        public HashSet<RimWorld.WorkTypeDef> Disabled = new HashSet<RimWorld.WorkTypeDef>();
        public HashSet<RimWorld.WorkTypeDef> Unassigned = new HashSet<RimWorld.WorkTypeDef>();
        public bool WorkIsActive(RimWorld.WorkTypeDef type) => !Disabled.Contains(type) && !Unassigned.Contains(type);
    }
    public class Skills
    {
        public SkillRecord record = new SkillRecord();
        public readonly Dictionary<SkillDef, SkillRecord> Records = new Dictionary<SkillDef, SkillRecord>();
        public SkillRecord GetSkill(SkillDef def) => def != null && Records.TryGetValue(def, out var value) ? value : record;
    }
    public class SkillRecord { public int Level = 10; public bool TotallyDisabled; }
    public static class PrinterStatBoundary
    { public static float GetStatValue(this Pawn pawn, object stat) => 1f; }
    public class PawnEquipment { public List<Thing> AllEquipmentListForReading = new List<Thing>(); }
    public partial class PawnApparel { public List<RimWorld.Apparel> WornApparel = new List<RimWorld.Apparel>(); }
    public static class ModsConfig { public static bool BiotechActive = true; }
}
namespace RimWorld
{
    public static class RoomRoleDefOf
    {
        public static readonly RoomRoleDef Workshop = new RoomRoleDef { defName = "Workshop", label = "workshop" };
        public static readonly RoomRoleDef Laboratory = new RoomRoleDef { defName = "Laboratory", label = "laboratory" };
    }
    public interface IBillGiver
    {
        Map Map { get; }
        BillStack BillStack { get; }
        IEnumerable<IntVec3> IngredientStackCells { get; }
        string LabelShort { get; }
        bool CurrentlyUsableForBills();
        bool UsableForBillsAfterFueling();
        void Notify_BillDeleted(Bill bill);
    }
    public class BillStack : List<Bill>
    {
        public readonly IBillGiver billGiver;
        public BillStack(IBillGiver giver) { billGiver = giver; }
    }
    public class Precept_ThingStyle { public string LabelCap = "Cultural sculpture"; }
    public static class QualityUtility
    {
        internal static int LastSkill;
        internal static bool LastInspired;
        public static QualityCategory GenerateQualityCreatedByPawn(int skill, bool inspired)
        { LastSkill = skill; LastInspired = inspired; return QualityCategory.Normal; }
    }
    // Vanilla helpers are engine boundaries; production calls these methods directly.
    public class Bill
    {
        public RecipeDef recipe;
        public ThingFilter ingredientFilter;
        public bool IsFixedOrAllowedIngredient(ThingDef def) =>
            recipe.ingredients.Any(i => i.IsFixedIngredient && i.filter.Allows(def)) ||
            (recipe.fixedIngredientFilter.Allows(def) && ingredientFilter.Allows(def));
        public bool IsFixedOrAllowedIngredient(Thing thing) =>
            recipe.ingredients.Any(i => i.IsFixedIngredient && i.filter.Allows(thing)) ||
            (recipe.fixedIngredientFilter.Allows(thing) && ingredientFilter.Allows(thing));
    }
    public class Bill_Production : Bill { }
    public partial class ApparelProperties { public bool careIfWornByCorpse = true; }
    public class CompQuality { }
    public enum RotStage { Fresh, Rotting }
    public enum QualityCategory { Awful, Poor, Normal, Good, Excellent, Masterwork, Legendary }
    public struct QualityRange
    { public QualityCategory min, max; public static QualityRange All => new QualityRange { max = QualityCategory.Legendary }; public bool Includes(QualityCategory v) => v >= min && v <= max; }
    public partial class Apparel : Thing { public bool WornByCorpse; }
    public class WorkTypeDef { }
    [Flags] public enum WorkTags { None = 0, Intellectual = 1 }
    public class WorkGiverDef
    { public WorkTypeDef workType; public bool nonColonistsCanDo, canBeDoneByMechs = true; public WorkTags workTags; public List<object> requiredCapacities = new List<object>(); }
    public abstract class WorkGiver { public WorkGiverDef def; public virtual Job NonScanJob(Pawn pawn) => null; }
    public abstract class WorkGiver_Scanner : WorkGiver
    {
        public virtual PathEndMode PathEndMode => PathEndMode.Touch;
        public virtual IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn) => null;
        public virtual Job JobOnThing(Pawn pawn, Thing thing, bool forced = false) => null;
        public virtual bool HasJobOnThing(Pawn pawn, Thing thing, bool forced = false) => JobOnThing(pawn, thing, forced) != null;
    }
    public static class JobFailReason
    {
        public static string Reason;
        public static void Is(string reason) { Reason = reason; }
        public static void Clear() { Reason = null; }
    }
    public static class FloatMenuMakerMap { public static Pawn makingFor; }
    public static class MechanitorUtility { public static bool IsMechanitor(Pawn pawn) => pawn.mechanitor; }
}
namespace Verse.AI
{
    public enum ToilCompleteMode { Never }
    public static class ToilMaker { public static Toil MakeToil(string name) => new Toil(); }
    public static class CraftingToilExtensions
    {
        public static void WithEffect(this Toil toil, Func<object> effect, TargetIndex index) { }
        public static void PlaySustainerOrSound(this Toil toil, Func<object> sound) { }
        public static void WithProgressBar(this Toil toil, TargetIndex target, Func<float> progress, bool alwaysShow)
        { toil.ProgressTarget = target; toil.ProgressGetter = progress; }
    }
    public partial class Pawn_JobTracker
    { public int OverrideChecks; public Action OnOverride; public void CheckForJobOverride() { OverrideChecks++; OnOverride?.Invoke(); } }
}
namespace MagicStorage
{
    internal static class CosmicWorkGiverRegistration { internal static void Install() { } }
#if !COSMIC_ROOM_ROLE_TESTS
    // Room evaluation is exercised by the dedicated room-role test project.
    internal static class CosmicWorkbenchRoomRoles
    {
        internal static bool Supports(RoomRoleDef role) => role != null;
        internal static void Refresh(Building_CosmicWorkbench bench) { }
    }
#endif
    internal sealed class Dialog_CosmicWorkbenchWorkTypes
    { internal Dialog_CosmicWorkbenchWorkTypes(Building_CosmicWorkbench bench) { } }
    internal static class CraftingRecipeCatalog
    {
        internal static readonly List<RimWorld.WorkTypeDef> WorkTypes = new List<RimWorld.WorkTypeDef>();
        internal static string Label(RecipeDef recipe) => recipe.label;
        internal static string Label(RecipeDef recipe, RimWorld.Precept_ThingStyle precept) => precept?.LabelCap ?? recipe.label;
        internal static bool Supports(RecipeDef recipe) => recipe != null;
        internal static bool HasType(RecipeDef recipe, RimWorld.WorkTypeDef type) => recipe.route.workType == type;
        internal static IReadOnlyList<RimWorld.WorkGiverDef> Routes(RecipeDef recipe) => new[] { recipe.route };
    }
    internal sealed class TestProductCounter : ICraftingProductCounter
    {
        internal long Amount;
        internal int Calls;
        public bool CanCount(RecipeDef recipe) => true;
        public long Count(Building_StorageCore core, CraftingOrder order, long stopAt = long.MaxValue)
        { Calls++; return System.Math.Min(Amount, stopAt); }
    }
    // Product/skill/game notification boundary; batch lifecycle remains production code.
    internal class TestProductionPolicy : ICraftingProductionPolicy
    {
        internal float Required = 10000, Speed = 1;
        internal int MakeCalls, ConsumeCalls, NotifyCalls;
        internal RimWorld.Precept_ThingStyle LastPrecept;
        internal RimWorld.IBillGiver LastBillGiver;
        internal bool ThrowGeneration, ThrowPreparation;
        internal ThingDef Product = new ThingDef();
        internal int ProductCount = 4;
        public Thing SelectDominant(RecipeDef recipe, List<Thing> input) => input.FirstOrDefault();
        public float WorkRequired(RecipeDef recipe, Thing dominant)
        { if (ThrowPreparation) throw new Exception("controlled preparation failure"); return Required; }
        public float WorkSpeed(RecipeDef recipe, Pawn pawn, Building_CosmicWorkbench bench) => Speed;
        public void Learn(RecipeDef recipe, Pawn worker, int ticks) { worker.CraftingXp += ticks * 0.1f; }
        public IEnumerable<Thing> MakeProducts(RecipeDef recipe, Pawn worker, List<Thing> input, Thing dominant,
            RimWorld.Precept_ThingStyle precept = null, RimWorld.IBillGiver billGiver = null)
        {
            MakeCalls++;
            LastPrecept = precept;
            LastBillGiver = billGiver;
            yield return new Thing { def = Product, stackCount = ProductCount };
            if (ThrowGeneration) throw new Exception("controlled generation failure");
        }
        public void Consume(RecipeDef recipe, Thing item, Map map) { ConsumeCalls++; item.Destroy(); }
        public void NotifyCompleted(Pawn worker, List<Thing> products) { NotifyCalls++; }
    }
    internal sealed class VanillaCraftingProductionPolicy : TestProductionPolicy { }
}

namespace Verse
{
    public interface IRenameable
    {
        string RenamableLabel { get; set; }
        string BaseLabel { get; }
        string InspectLabel { get; }
    }
    public struct AcceptanceReport
    {
        public static implicit operator AcceptanceReport(bool accepted) => new AcceptanceReport();
    }
    public abstract class Dialog_Rename<T> where T : class, IRenameable
    {
        protected Dialog_Rename(T target) { }
        protected virtual AcceptanceReport NameIsValid(string name) => true;
    }
    public static class TexButton { public static UnityEngine.Texture2D Rename; }
}
