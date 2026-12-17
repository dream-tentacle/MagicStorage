// Controlled native boundaries based on the RimSage 1.6/1.7 source. Tests execute
// the production transpiler through real Harmony, without starting the game.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace UnityEngine { public sealed class Event { } }
namespace Verse
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class StaticConstructorOnStartupAttribute : Attribute { }
    public static class Find
    {
        public static Map CurrentMap;
        public static readonly WindowStack WindowStack = new WindowStack();
        public static readonly DesignatorManager DesignatorManager = new DesignatorManager();
    }
    public class DesignatorManager { public void Select(Designator d) {} }
    public class WindowStack { public Action<FloatMenu> OnAdd; public void Add(FloatMenu menu) => OnAdd?.Invoke(menu); }
    public class FloatMenu
    {
        public Action onCloseCallback;
        public List<FloatMenuOption> Options;
        public FloatMenu(List<FloatMenuOption> options) { Options = options; }
    }
    public class FloatMenuOption
    {
        public string tutorTag;
        public ThingDef Item;
        public FloatMenuOption(string label, Action action, ThingDef item) { Item = item; }
    }
    public static class GenLabel { public static string ThingLabel(ThingDef building, ThingDef stuff) => ""; }
    public static class Translation
    {
        public static string Translate(this string text, params object[] args) => text;
        public static string CapitalizeFirst(this string text) => text;
    }
    public static class Messages { public static void Message(string text, object kind, bool historical) {} }
    public class Designator
    {
        public bool CanInteract = true;
        public Sound.SoundDef CurActivateSound => null;
        protected bool CheckCanInteract() => CanInteract;
    }
    public static class DebugSettings { public static bool godMode; }
    public static class DefDatabase<T> { public static readonly List<T> AllDefsListForReading = new List<T>(); }
    public static class Log { public static readonly List<string> Errors = new List<string>(); public static void Error(string text) => Errors.Add(text); public static void Warning(string text) => Errors.Add(text); }
    public sealed class Faction { public static readonly Faction OfPlayer = new Faction(); }
    public sealed class StuffProperties
    {
        public float commonality;
        public string Category = "Metal";
        public bool CanMake(ThingDef building) => building.MadeFromStuff && building.stuffCategories.Contains(Category);
    }
    public sealed class ThingDef
    {
        public bool IsStuff = true, MadeFromStuff;
        public string defName, LabelAsStuff, Label;
        public float BaseMarketValue;
        public StuffProperties stuffProps = new StuffProperties();
        public readonly List<string> stuffCategories = new List<string> { "Metal" };
    }
    public sealed class Thing
    { public ThingDef def; public int stackCount = 1; public bool Destroyed; public object holdingOwner; }
    public sealed class ListerThings
    {
        public readonly Dictionary<ThingDef, List<Thing>> ByDef = new Dictionary<ThingDef, List<Thing>>();
        public int Queries;
        private readonly List<Thing> empty = new List<Thing>();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public List<Thing> ThingsOfDef(ThingDef def) { Queries++; return ByDef.TryGetValue(def, out var list) ? list : empty; }
    }
    public struct IntVec3
    {
        public bool InFog;
        public bool Fogged(Map map) => InFog;
    }
    public sealed class Map
    {
        public readonly ListerThings listerThings = new ListerThings();
        public readonly RimWorld.ResourceCounter resourceCounter = new RimWorld.ResourceCounter();
        public MagicStorage.MapComponent_StorageNetworks Manager = new MagicStorage.MapComponent_StorageNetworks();
        public T GetComponent<T>() where T : class => Manager as T;
    }
}
namespace MagicStorage
{
    using Verse;
    internal static class MagicStorageMod { internal static readonly MagicStorageSettings Settings = new MagicStorageSettings(); }
    internal sealed class MagicStorageSettings { public bool AllowAllMaterials, ForceCompatBuildMaterials; }
    public sealed class MapComponent_StorageNetworks
    { public readonly List<Building_StorageUnit> StorageUnits = new List<Building_StorageUnit>(); }
    public sealed class Building_StorageUnit
    {
        public Map Map;
        public Faction Faction = Faction.OfPlayer;
        public bool Spawned = true, Destroyed;
        public IntVec3 Position;
        public readonly StorageInventory Inventory = new StorageInventory();
    }
    public sealed class StorageInventory
    {
        public readonly object Contents = new object();
        public readonly Dictionary<ThingDef, List<Thing>> Stacks = new Dictionary<ThingDef, List<Thing>>();
        public int CountQueries;
        public IEnumerable<ThingDef> IndexedDefs => Stacks.Keys;
        public long GetTotalCount(ThingDef def)
        { CountQueries++; return Stacks.TryGetValue(def, out var list) ? list.Sum(t => (long)t.stackCount) : 0; }
        public Thing StackAt(ThingDef def, int index) => Stacks.TryGetValue(def, out var list) && index < list.Count ? list[index] : null;
    }
}
namespace RimWorld
{
    using Verse;
    public sealed class ResourceCounter
    { public readonly Dictionary<ThingDef, int> AllCountedAmounts = new Dictionary<ThingDef, int>(); }
    public static class MessageTypeDefOf { public static object RejectInput; }
    public sealed class Designator_Build : Designator
    {
        public ThingDef sourcePrecept, stuffDef;
        public bool writeStuff;
        public object PlacingDef => Building;
        public int Rejections, NonStuffInputs;
        public readonly ThingDef Building = new ThingDef { MadeFromStuff = true };
        public readonly List<ThingDef> Options = new List<ThingDef>();
        public Map Map => Find.CurrentMap;

        // Retain the original filtering, short circuits, ordering and empty-menu exit.
        // UI creation is reduced to recording which material options would be offered.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void ProcessInput(UnityEngine.Event ev)
        {
            if (!CanInteract) return;
            if (Building.MadeFromStuff)
            {
                var options = new List<ThingDef>();
                foreach (ThingDef item in Map.resourceCounter.AllCountedAmounts.Keys
                    .OrderByDescending(d => d.stuffProps?.commonality ?? float.PositiveInfinity).ThenBy(d => d.BaseMarketValue))
                {
                    if (item.IsStuff && item.stuffProps.CanMake(Building) &&
                        (DebugSettings.godMode || Map.listerThings.ThingsOfDef(item).Count > 0))
                        options.Add(item);
                }
                if (options.Count == 0) { Rejections++; return; }
                Options.AddRange(options);
            }
            else NonStuffInputs++;
        }
    }
}
namespace Verse.Sound { public class SoundDef { public void PlayOneShotOnCamera() {} } }
namespace ShowBuildableMaterialCount
{
    using Verse;
    public static class Buildables
    {
        public static bool Clicked;
        public static bool Prefix() { Clicked = true; return true; }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int doBuildable(ThingDef def) =>
            Find.CurrentMap.listerThings.ThingsOfDef(def).Count > 0
                ? Find.CurrentMap.resourceCounter.AllCountedAmounts[def] : -1;
    }
}
namespace BetterArchitect
{
    using Verse;
    public class MaterialInfo { public ThingDef def; }
    public static class Designator_Build_ProcessInput_Transpiler { public static bool shouldSkipFloatMenu; }
    public static class ArchitectCategoryTab_DesignationTabOnGUI_Patch
    {
        public static MaterialInfo selectedMaterial;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool PopulateMaterials(ThingDef def) => Find.CurrentMap.listerThings.ThingsOfDef(def).Any();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool GetStuffFrom(ThingDef def) => Find.CurrentMap.listerThings.ThingsOfDef(def).Count > 0;
    }
}
