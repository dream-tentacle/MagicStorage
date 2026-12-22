// Controlled placement/reservation boundaries. Tests link the real shelf and restocking service.
using System.Collections.Generic;
using Verse;
using Verse.AI;
namespace Verse
{
    public partial class Gizmo
    {
        public virtual IEnumerable<FloatMenuOption> RightClickFloatMenuOptions => System.Linq.Enumerable.Empty<FloatMenuOption>();
    }
    public static class Current { public static Game Game = new Game(); }
#if !WORKBENCH_UNLOCK_TESTS
    public class GameComponent { }
#endif
    public partial class Game
    {
        private MagicStorage.GameComponent_StorageNetworks storageNetworks;
        private MagicStorage.GameComponent_StorageNetworks StorageNetworks => storageNetworks ??
            (storageNetworks = new MagicStorage.GameComponent_StorageNetworks(this));
#if !WORKBENCH_UNLOCK_TESTS
        public T GetComponent<T>() where T : GameComponent => StorageNetworks as T;
#endif
        public RimWorld.FoodRestrictionDatabase foodRestrictionDatabase = new RimWorld.FoodRestrictionDatabase();
    }
    public partial class Thing
    {
        public float TestAmbientTemperature = 25f;
        public float AmbientTemperature
        {
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            get { return TestAmbientTemperature; }
        }
    }
    public partial struct Rot4 { public static Rot4 North => new Rot4(); }
    public class Dialog_MessageBox
    {
        public readonly string Text;
        public Dialog_MessageBox(string text, string title = null, string buttonAText = null,
            System.Action buttonAAction = null, string buttonBText = null,
            System.Action acceptAction = null, System.Action cancelAction = null) { Text = text; }
    }
    public partial class ThingDef
    {
        public bool PlayerAcquirable = true, specialDisallowed;
        public ThingDef virtualDefParent;
    }
    public partial struct IntVec3
    { public bool ContainsStaticFire(Map map) => map.ShelfFire; }
    public partial class ReservationManager
    {
        public readonly Dictionary<IntVec3, List<JobDef>> CellJobs = new Dictionary<IntVec3, List<JobDef>>();
        public bool OnlyReservationsForJobDef(IntVec3 cell, JobDef job, bool requireAtLeastOne = false)
        {
            if (!CellJobs.TryGetValue(cell, out var jobs) || jobs.Count == 0) return !requireAtLeastOne;
            return jobs.TrueForAll(reserved => reserved == job);
        }
    }
    public class PhysicalInteractionReservationManager
    {
        public readonly HashSet<Thing> Reserved = new HashSet<Thing>();
        public bool IsReserved(Thing item) => Reserved.Contains(item);
    }
    public partial class Map
    {
        public bool ShelfFire, ShelfBlocked;
        public PhysicalInteractionReservationManager physicalInteractionReservationManager = new PhysicalInteractionReservationManager();
    }
}
namespace RimWorld
{
    public class FoodRestrictionDatabase { public List<FoodPolicy> AllFoodRestrictions = new List<FoodPolicy>(); }
    public class FoodPolicy { public string label; public ThingFilter filter = new ThingFilter(); }
    public class Command_SelectStorage : Command_Action { public Thing Target; }
    public static class ContainingSelectionUtility
    {
        public static Gizmo CreateSelectStorageGizmo(string label, string description, Thing thingToSelect,
            Thing iconThing = null, bool groupable = true) => new Command_SelectStorage
        {
            Target = thingToSelect, defaultLabel = label, defaultDesc = description,
            action = () => Find.Selector.Select(thingToSelect, false, true)
        };
    }
    public static partial class StoreUtility
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static bool IsGoodStoreCell(IntVec3 c, Map map, Thing t, Pawn carrier, Faction faction) =>
            !map.ShelfBlocked && (faction == null || !map.reservationManager.CellJobs.TryGetValue(c, out var jobs) || jobs.Count == 0);
    }
}
namespace MagicStorage
{
    public class Dialog_StorageShelfPresets { public Dialog_StorageShelfPresets(Building_StorageSupplyShelf shelf) { } }
    public class Dialog_StorageSupplyShelf { public Dialog_StorageSupplyShelf(Building_StorageSupplyShelf shelf) { } }
    public class Dialog_StorageShelfSharedFilter { public Dialog_StorageShelfSharedFilter(Building_StorageSupplyShelf shelf) { } }
}
