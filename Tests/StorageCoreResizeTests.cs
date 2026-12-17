// Exercise the real resize command and callbacks with controlled map/UI boundaries.
using System;
using System.Collections.Generic;
using System.Linq;
using Verse;
using RimWorld;

namespace MagicStorage
{
    public sealed partial class Building_StorageCore : Building
    {
        public readonly CompStorageNode Node = new CompStorageNode();
        public T GetComp<T>() where T : class => Node as T;
        public Network Network = new Network();
        public int Cancellations;
        public override void DeSpawn(DestroyMode mode) { Cancellations++; base.DeSpawn(mode); }

        private static int checks;
        private static void Check(bool condition, string what)
        {
            checks++;
            if (!condition) throw new Exception(what);
        }
        private FloatMenu Menu()
        {
            ResizeCommand().action();
            return (FloatMenu)Find.WindowStack.Last;
        }
        private Dialog_MessageBox Prompt(int corner)
        {
            Menu().Options[corner].Click();
            return (Dialog_MessageBox)Find.WindowStack.Last;
        }
        public static void Main()
        {
            var small = new ThingDef { defName = "MS_StorageCore", size = 2 };
            var large = new ThingDef { defName = "MS_StorageCoreLarge", size = 3 };
            DefDatabase<ThingDef>.Values.Add(small.defName, small);
            DefDatabase<ThingDef>.Values.Add(large.defName, large);
            var origin = new IntVec3(10, 0, 10);
            for (int rotation = 0; rotation < 4; rotation++)
            for (int i = 0; i < 4; i++)
            {
                var map = Find.CurrentMap = new Map();
                var core = new Building_StorageCore { def = small, Position = origin, Map = map, Rotation = rotation };
                var old = core.OccupiedRect();
                Check(core.Menu().Options.Count == 4, "four directions");
                var warning = core.Prompt(i);
                Check(warning.Red && warning.Cancel != null, "destructive confirmation and Escape");
                warning.Cancel();
                Check(core.def == small && map.Refreshes == 0, "cancel does not mutate");
                var blocked = core.Prompt(i);
                map.Blockers.Add(new Blueprint());
                blocked.Confirm();
                Check(core.def == small && map.Refreshes == 0, "revalidate after confirmation");
                map.Blockers.Clear();
                var confirm = core.Prompt(i);
                confirm.Confirm();
                confirm.Confirm();
                Check(core.def == large && core.Spawned && map.Refreshes == 1, "single expansion");
                var expanded = core.OccupiedRect();
                Check(expanded.Count == 9 && old.All(expanded.Contains), "expanded footprint");
                Check(expanded.minX == old.minX - (i % 2 == 0 ? 1 : 0), "west/east");
                Check(expanded.minZ == old.minZ - (i < 2 ? 0 : 1), "north/south");
                core.Prompt(3-i).Confirm();
                Check(core.Position == origin && core.def == small && map.Refreshes == 2, "round trip");
                map.FailNextSpawn = true;
                core.Prompt(i).Confirm();
                Check(core.Spawned && core.def == small && core.Position == origin, "rollback");
                Check(!core.Node.ChangingFootprint && core.Cancellations == 0, "keep assignment");
                core.Network.Transferring = true;
                core.Menu().Options[i].Click();
                Check(Find.WindowStack.Last is FloatMenu, "busy network rejects resize");
                core.Network.Transferring = false;
                map.Valid = false;
                core.Menu().Options[i].Click();
                Check(Find.WindowStack.Last is FloatMenu, "illegal placement rejected");
            }
            Console.WriteLine("PASS: " + checks + " resize assertions");
        }
    }
    public class Network { public bool Transferring; }
    public class CompStorageNode { public bool ChangingFootprint; }
    public class MapComponent_StorageNetworks
    {
        public void RefreshCoreFootprint(CompStorageNode node) => Find.CurrentMap.Refreshes++;
    }
    public class MapComponent_CosmicCrafting
    {
        public void Unregister(Building_StorageCore core) { core.Cancellations++; }
    }
}

namespace RimWorld
{
    public enum DesignationDefOf { Deconstruct, Uninstall }
    public enum MessageTypeDefOf { RejectInput }
    public static class InstallBlueprintUtility { public static object ExistingBlueprintFor(Thing t) => null; }
    public static class GenConstruct
    {
        public static List<Thing> GetAttachedBuildings(Thing t) => new List<Thing>();
        public static (bool Accepted, string Reason) CanPlaceBlueprintAt(ThingDef d, IntVec3 p, int r, Map m, Thing thingToIgnore) => (m.Valid, "blocked");
    }
}
namespace Verse
{
    public class Thing { public ThingDef def = new ThingDef(); }
    public class Blueprint : Thing { }
    public class Frame : Thing { }
    public enum ThingCategory { Building, Filth }
    public enum DestroyMode { WillReplace }
    public enum Faction { OfPlayer }
    public class Props { public Type compClass; }
    public class Comp { public Props props; }
    public class ThingDef
    {
        public string defName, LabelCap;
        public struct Side
        {
            public int x;
            public static implicit operator Side(int length) => new Side { x = length };
            public static implicit operator int(Side size) => size.x;
        }
        public Side size;
        public bool CanOverlapZones;
        public object uiIcon;
        public ThingCategory category;
        public Type thingClass => typeof(MagicStorage.Building_StorageCore);
        public List<Props> comps = new List<Props>();
        public bool IsEdifice() => true;
    }
    public static class DefDatabase<T>
    {
        public static Dictionary<string,T> Values = new Dictionary<string,T>();
        public static T GetNamed(string name) => Values[name];
    }
    public class Building : Thing
    {
        public Map Map;
        public IntVec3 Position;
        public int Rotation;
        public Faction Faction;
        public bool Spawned = true, Destroyed;
        public List<Comp> AllComps = new List<Comp>();
        public void Notify_ColorChanged() {}
        public CellRect OccupiedRect() => GenAdj.OccupiedRect(Position, Rotation, def.size);
        public virtual void DeSpawn(DestroyMode mode) { Spawned = false; Map = null; }
        public virtual void SpawnSetup(Map map, bool loading)
        {
            Map = map; Spawned = true;
            if (map.FailNextSpawn) { map.FailNextSpawn = false; throw new Exception("simulated callback failure"); }
        }
    }
    public struct IntVec3
    {
        public int x, z;
        public IntVec3(int x, int y, int z) { this.x=x; this.z=z; }
        public static IntVec3 Zero => default;
        public static bool operator ==(IntVec3 a, IntVec3 b) => a.x == b.x && a.z == b.z;
        public static bool operator !=(IntVec3 a, IntVec3 b) => !(a == b);
        public override bool Equals(object other) => other is IntVec3 p && this == p;
        public override int GetHashCode() => x*31+z;
        public bool InBounds(Map m) => true;
        public bool Fogged(Map m) => false;
        public List<Thing> GetThingList(Map m) => m.Blockers;
    }
    public class CellRect : List<IntVec3> { public int minX, maxX, minZ, maxZ; }
    public static class GenAdj
    {
        public static CellRect OccupiedRect(IntVec3 p, int r, int size)
        {
            int x = p.x - (size == 3 || r == 2 || r == 3 ? 1 : 0);
            int z = p.z - (size == 3 || r == 1 || r == 2 ? 1 : 0);
            var rect = new CellRect { minX=x, minZ=z, maxX=x+size-1, maxZ=z+size-1 };
            for (int i=x; i<=rect.maxX; i++)
                for (int j=z; j<=rect.maxZ; j++) rect.Add(new IntVec3(i,0,j));
            return rect;
        }
    }
    public class Map
    {
        public int Refreshes;
        public bool FailNextSpawn, Valid = true;
        public List<Thing> Blockers = new List<Thing>();
        public T GetComponent<T>() where T : new() => new T();
        public Map designationManager => this;
        public Map physicalInteractionReservationManager => this;
        public Map reservationManager => this;
        public Map zoneManager => this;
        public object DesignationOn(Thing t, DesignationDefOf d) => null;
        public bool IsReserved(Thing t) => false;
        public bool IsReservedByAnyoneOf(Thing t, Faction f) => false;
        public object ZoneAt(IntVec3 c) => null;
    }
    public static class GenSpawn { public static bool SpawningWipes(ThingDef a, ThingDef b) => false; }
    public class Command_Action { public string defaultLabel, defaultDesc; public object icon; public bool groupable; public Action action; }
    public class FloatMenuOption
    {
        public Action Click;
        public FloatMenuOption(string label, Action click) { Click = click; }
    }
    public class FloatMenu { public List<FloatMenuOption> Options; public FloatMenu(List<FloatMenuOption> options) => Options = options; }
    public class Dialog_MessageBox
    {
        public Action Confirm, Cancel;
        public bool Red;
        public Dialog_MessageBox(string text, string buttonAText, Action buttonAAction, string buttonBText,
            string title, bool buttonADestructive, Action cancelAction)
        { Confirm = buttonAAction; Red = buttonADestructive; Cancel = cancelAction; }
    }
    public static class Find
    {
        public static Map CurrentMap;
        public static class WindowStack { public static object Last; public static void Add(object w) => Last = w; }
        public static class Selector { public static bool IsSelected(Thing t) => false; public static void Select(Thing t) {} }
    }
    public static class Messages { public static void Message(string s, MessageTypeDefOf type, bool history) {} }
    public static class Translation { public static string Translate(this string s, params object[] args) => s; }
    public static class Log { public static void Error(string error) {} }
}
