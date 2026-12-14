using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MagicStorage;
using RimWorld;
using UnityEngine;
using Verse;
using Link = Verse.Dialog_InfoCard.Hyperlink;

internal static class InfoCardOrderTests
{
    internal static int Run(RecipeDef first, RecipeDef second, ThingDef electric, ThingDef hand)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            checks++;
            if (!value) throw new Exception(message);
        }
        var coreDef = new ThingDef { defName = "MS_StorageCore" };
        DefDatabase<ThingDef>.AllDefsListForReading.Add(coreDef);
        RuntimeHelpers.RunClassConstructor(typeof(InfoCardOrderLink).TypeHandle);
        var product = new ThingDef();
        var wood = new ThingDef { label = "wood" };
        var jade = new ThingDef { label = "jade" };
        GenStuff.Materials.AddRange(new[] { wood, jade });
        first.defName = "A"; second.defName = "B";
        foreach (var recipe in new[] { first, second })
        {
            recipe.products.Add(new ThingDefCountClass { thingDef = product });
            recipe.productHasIngredientStuff = true;
            recipe.ingredients.Add(new IngredientCount());
            DefDatabase<RecipeDef>.AllDefsListForReading.Add(recipe);
        }
        string Draw(StatDrawEntry entry)
        {
            Widgets.Last = null;
            int calls = Widgets.Native;
            foreach (var link in entry.Read()) Widgets.HyperlinkWithIcon(new Rect { width = Widgets.Width, height = 22 }, link);
            Check(Widgets.Native == calls + 1, "ordinary link to the same core still uses native navigation");
            return Widgets.Last;
        }
        var card = Find.WindowStack.Card = new Dialog_InfoCard { def = product, stuff = jade };
        var report = StatsReportUtility.DescriptionEntry(product);
        Widgets.Width = 86;
        Check(Draw(report).Contains("NoCore"), "narrow column keeps the reason");
        Widgets.Width = 400;
        var core = new Building_StorageCore();
        var cores = Find.CurrentMap.Manager.StorageCores;
        cores.Add(core);
        first.AvailableNow = false;
        first.researchPrerequisite = new ResearchProjectDef { label = "research" };
        second.AvailableNow = false;
        Check(Draw(report).Contains("Research") && TooltipHandler.Last.Contains("research"), "missing research in tooltip");
        first.AvailableNow = true;
        electric.IsResearchFinished = hand.IsResearchFinished = false;
        electric.researchPrerequisites = hand.researchPrerequisites = new List<ResearchProjectDef> { first.researchPrerequisite };
        Check(Draw(report).Contains("Research"), "workbench research");
        electric.IsResearchFinished = true; electric.label = "electric";
        CraftingWorkbenchUnlocks.Allows = t => t != electric;
        Check(Draw(report).Contains("Locked") && TooltipHandler.Last.Contains("electric"), "unpaid bench");
        Check(core.Crafting.Count == 0 && !card.Closed, "disabled links never order or close");
        second.AvailableNow = true;
        Check(Draw(report) == "MS_WikiAddOrder" && core.Crafting.Recipe == second, "usable alternative");
        Check(card.Closed && core.Crafting.Count == 1 && !core.Crafting.Ingredients.Allows(wood) &&
            core.Crafting.Ingredients.Allows(jade), "one order with preview material");
        CraftingWorkbenchUnlocks.Allows = t => true;
        card = Find.WindowStack.Card = new Dialog_InfoCard { thing = new Thing { def = product, Stuff = wood } };
        var physical = StatsReportUtility.DescriptionEntry(card.thing);
        Check(Draw(physical) == "MS_WikiAddOrder" && core.Crafting.Count == 2 &&
            !core.Crafting.Ingredients.Allows(jade), "real item stuff");
        first.fixedIngredientFilter.SetAllow(wood, false);
        second.fixedIngredientFilter.SetAllow(wood, false);
        Check(Draw(physical).Contains("Material") && core.Crafting.Count == 2, "incompatible material");
        card = Find.WindowStack.Card = new Dialog_InfoCard { def = first };
        Check(Draw(report) == null, "stale card");
        var other = new Building_StorageCore();
        cores.Add(other);
        var exact = StatsReportUtility.DescriptionEntry(first);
        Draw(exact);
        Check(!card.Closed && Find.WindowStack.Menu.Options.Count == 2, "choose core before ordering");
        first.AvailableNow = false;
        Find.WindowStack.Menu.Options[1].Invoke();
        Check(other.Crafting.Count == 0, "recheck eligibility on selection");
        first.AvailableNow = true;
        Draw(exact); Find.WindowStack.Menu.Options[1].Invoke();
        Check(card.Closed && other.Crafting.Count == 1 && other.Crafting.Recipe == first, "exact recipe and core");
        card = Find.WindowStack.Card = new Dialog_InfoCard { def = new RecipeDef() };
        Check(Draw(StatsReportUtility.DescriptionEntry(card.def)) == null, "unsupported recipe hidden");
        return checks;
    }
}

// Controlled game boundaries. Real Harmony hooks run over these methods.
namespace RimWorld
{
    public class StatDrawEntry
    {
        private IEnumerable<Link> hyperlinks = new[] { new Link(DefDatabase<ThingDef>.GetNamed("MS_StorageCore")) };
        public IEnumerable<Link> Read() => hyperlinks;
    }
    public static class StatsReportUtility
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static StatDrawEntry DescriptionEntry(Def def) => new StatDrawEntry();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static StatDrawEntry DescriptionEntry(Thing thing) => new StatDrawEntry();
    }
    public static class MessageTypeDefOf { public static object PositiveEvent; }
}
namespace UnityEngine
{
    public enum TextAnchor { MiddleLeft }
    public struct Rect
    {
        public float x, y, height, width, xMin;
        public Rect(float a, float b, float c, float d) : this() { }
    }
    public struct Color { public static Color gray; }
    public static class GUI { public static Color color; }
}
namespace Verse
{
    public class StaticConstructorOnStartupAttribute : Attribute { }
    public class Dialog_InfoCard
    {
        public Def def; public ThingDef stuff; public Thing thing;
        public bool Closed;
        public void Close() => Closed = true;
        public struct Hyperlink
        {
            public Def def; public int selectedStatIndex;
            public Hyperlink(Def d, int index = -1) { def = d; selectedStatIndex = index; }
        }
    }
    public static class Widgets
    {
        public static float Width = 400;
        public static int Native; public static string Last; public static Color NormalOptionColor;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void HyperlinkWithIcon(Rect rect, Link hyperlink) => Native++;
        public static void Label(Rect rect, string text) => Last = text;
        public static void DefIcon(Rect rect, Def def) { }
        public static bool ButtonInvisible(Rect rect) => true;
    }
    public static class TooltipHandler { public static string Last; public static void TipRegion(Rect rect, string text) => Last = text; }
    public static class Text
    {
        public static TextAnchor Anchor;
        public static (float x, float y) CalcSize(string text) => (text.Length, 1f);
    }
    public static class Current { public static object Game = new object(); }
    public class Stack
    {
        public Dialog_InfoCard Card; public FloatMenu Menu;
        public T WindowOfType<T>() where T : class => Card as T;
        public void Add(object window) => Menu = window as FloatMenu;
    }
    public static class Find
    {
        public static Stack WindowStack = new Stack();
        public static Map CurrentMap = new Map();
        public static class HiddenItemsManager { public static bool Hidden(ThingDef item) => false; }
    }
    public class FloatMenuOption
    {
        public Action Invoke;
        public FloatMenuOption(string text, Action action) { Invoke = action; }
    }
    public class FloatMenu { public List<FloatMenuOption> Options; public FloatMenu(List<FloatMenuOption> options) { Options = options; } }
    public enum ThingCategory { Item }
    public class ResearchProjectDef : Def { public bool IsFinished; }
    public class Thing { public ThingDef def, Stuff; public Map MapHeld; }
    public class MinifiedThing : Thing { public Thing InnerThing; }
    public class Map
    {
        public MapComponent_StorageNetworks Manager = new MapComponent_StorageNetworks();
        public T GetComponent<T>() where T : class => Manager as T;
    }
    public static class TestExtensions
    {
        public static string Translate(this string key, params object[] args) => key + string.Join("", args);
        public static string Truncate(this string text, float width) => text.Substring(0, Math.Min(text.Length, (int)width));
        public static bool NullOrEmpty<T>(this List<T> list) => list == null || list.Count == 0;
    }
    public static class GenStuff
    {
        public static List<ThingDef> Materials = new List<ThingDef>();
        public static IEnumerable<ThingDef> AllowedStuffsFor(ThingDef def) => Materials;
    }
    public class IngredientCount { public bool IsFixedIngredient; public ThingFilter filter = new ThingFilter(); }
    public class ThingFilter
    {
        private readonly HashSet<ThingDef> excluded = new HashSet<ThingDef>();
        public bool Allows(ThingDef def) => !excluded.Contains(def);
        public void SetAllow(ThingDef def, bool allow) { if (!allow) excluded.Add(def); else excluded.Remove(def); }
    }
    public static class Messages { public static void Message(params object[] args) { } }
}
namespace MagicStorage
{
    public class MapComponent_StorageNetworks { public List<Building_StorageCore> StorageCores = new List<Building_StorageCore>(); }
    public class Building_StorageCore
    {
        public bool Spawned = true;
        public Faction Faction = Faction.OfPlayer;
        public Map Map = Find.CurrentMap;
        public string LabelShort; public (int x, int z) Position;
        public Orders Crafting = new Orders();
    }
    public class Orders
    {
        public int Count; public RecipeDef Recipe; public ThingFilter Ingredients;
        public Orders Add(RecipeDef recipe) { Count++; Recipe = recipe; Ingredients = new ThingFilter(); return this; }
    }
    public class Dialog_CosmicCrafting { public Dialog_CosmicCrafting(Building_StorageCore core) { } }
    public static class RecipeOutputNotice { public static void Warn(RecipeDef recipe) { } }
}
