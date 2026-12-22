using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using MagicStorage;
using RimWorld;
using Verse;
using ShowBuildableMaterialCount;
using Floors = BetterArchitect.ArchitectCategoryTab_DesignationTabOnGUI_Patch;

internal static class StorageBuildMaterialTests
{
    private static int checks;
    private static void Equal<T>(T expected, T actual, string reason)
    { checks++; if (!Equals(expected, actual)) throw new Exception(reason + ": expected " + expected + ", got " + actual); }

    private sealed class Fixture
    {
        internal readonly Map Map = new Map();
        internal readonly ThingDef Material = new ThingDef();
        internal readonly Building_StorageUnit Unit;
        internal Fixture()
        {
            Find.CurrentMap = Map;
            Map.resourceCounter.AllCountedAmounts.Add(Material, 0);
            Unit = new Building_StorageUnit { Map = Map };
            Map.Manager.StorageUnits.Add(Unit);
        }
        internal Thing Store(Building_StorageUnit unit, ThingDef def, int count = 1)
        {
            var item = new Thing { def = def, stackCount = count, holdingOwner = unit.Inventory.Contents };
            if (!unit.Inventory.Stacks.TryGetValue(def, out var list)) unit.Inventory.Stacks.Add(def, list = new List<Thing>());
            list.Add(item);
            return item;
        }
        internal Designator_Build Open()
        {
            var build = new Designator_Build();
            Find.WindowStack.OnAdd = menu => build.Options.AddRange(menu.Options.Select(o => o.Item));
            build.ProcessInput(new UnityEngine.Event());
            return build;
        }
    }

    public static int Main()
    {
        try
        {
            RegistrationModes();
            Equal(0, Log.Errors.Count, "production patch matched the native-shaped call site");
            StoredAndGround(); Eligibility(); NativeRules(); AllMaterials(); MenuCompatibility(); GuardedRewrite();
            Console.WriteLine("PASS: " + checks + " build material assertions (production Harmony transpiler executed; game UI and inventory boundaries stubbed).");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void RegistrationModes()
    {
        const string owner = "mjcg.magicstorage.buildmaterials";
        var target = AccessTools.Method(typeof(Designator_Build), nameof(Designator_Build.ProcessInput));
        var settings = MagicStorageMod.Settings;
        // Leave the ordinary mode installed for the existing transpiler tests.
        for (int mode = 3; mode >= 0; mode--)
        {
            settings.AllowAllMaterials = (mode & 1) != 0;
            settings.ForceCompatBuildMaterials = (mode & 2) != 0;
            StorageBuildMaterialPatches.Install(settings);
            var patches = Harmony.GetPatchInfo(target);
            Equal(1, patches.Prefixes.Count(p => p.owner == owner), "menu prefix in mode " + mode);
            Equal(mode == 0 ? 1 : 0, patches.Transpilers.Count(p => p.owner == owner), "transpiler in mode " + mode);
            var f = new Fixture();
            f.Store(f.Unit, f.Material);
            DefDatabase<ThingDef>.AllDefsListForReading.Add(f.Material);
            Equal(f.Material, f.Open().Options.Single(), "storage-only material in mode " + mode);
            DefDatabase<ThingDef>.AllDefsListForReading.Clear();
            if (mode != 0) new Harmony(owner).Unpatch(target, HarmonyPatchType.All, owner);
        }
    }

    private static void StoredAndGround()
    {
        var f = new Fixture();
        Equal(1, f.Open().Rejections, "no stock retains native rejection");
        Thing stack = f.Store(f.Unit, f.Material);
        Designator_Build build = f.Open();
        Equal(f.Material, build.Options.Single(), "one stored unit opens the menu without any ground material");
        Equal(0, build.Rejections, "storage-only stock avoids native empty-menu rejection");
        Equal(0, f.Map.resourceCounter.AllCountedAmounts[f.Material], "no resource refresh is needed or performed");
        var absent = new ThingDef();
        f.Map.resourceCounter.AllCountedAmounts.Add(absent, 500);
        Equal(false, f.Open().Options.Contains(absent), "absent compatible material stays hidden even with a stale positive resource count");
        Equal(1, f.Open().Options.Count, "owning one material does not reveal other compatible materials");
        f.Map.resourceCounter.AllCountedAmounts.Remove(absent);
        Equal(0, f.Map.listerThings.ThingsOfDef(f.Material).Count, "ordinary map queries still exclude stored stock");
        Equal(f.Unit.Inventory.Contents, stack.holdingOwner, "query does not transfer or mutate stored items");
        var second = new Building_StorageUnit { Map = f.Map };
        f.Map.Manager.StorageUnits.Add(second); f.Store(second, f.Material, 40);
        Equal(1, f.Open().Options.Count, "multiple storage units do not duplicate a material");
        var ground = new List<Thing> { new Thing { def = f.Material } };
        f.Map.listerThings.ByDef.Add(f.Material, ground);
        f.Unit.Inventory.CountQueries = second.Inventory.CountQueries = 0;
        Equal(1, f.Open().Options.Count, "ground and stored material produce only one option");
        Equal(0, f.Unit.Inventory.CountQueries + second.Inventory.CountQueries, "existing ground material skips inventory queries");
        Equal(1, ground.Count, "native ground list is never appended to");
        f.Map.listerThings.ByDef.Clear(); f.Unit.Inventory.Stacks.Clear(); second.Inventory.Stacks.Clear();
        Equal(1, f.Open().Rejections, "withdrawing the last stack immediately removes the option");
        f.Store(f.Unit, f.Material);
        var other = new Fixture();
        Equal(0, other.Open().Options.Count, "another map does not inherit stored material");
        Find.CurrentMap = f.Map;
        Equal(f.Material, f.Open().Options.Single(), "switching back reads the original map");
    }

    private static void Eligibility()
    {
        var f = new Fixture(); Thing stack = f.Store(f.Unit, f.Material);
        f.Unit.Faction = new Faction(); Equal(0, f.Open().Options.Count, "foreign stock excluded");
        f.Unit.Faction = Faction.OfPlayer; f.Unit.Spawned = false; Equal(0, f.Open().Options.Count, "unspawned storage excluded");
        f.Unit.Spawned = true; f.Unit.Destroyed = true; Equal(0, f.Open().Options.Count, "destroyed storage excluded");
        f.Unit.Destroyed = false; f.Unit.Map = new Map(); Equal(0, f.Open().Options.Count, "storage on another map excluded");
        f.Unit.Map = f.Map; f.Unit.Position = new IntVec3 { InFog = true }; Equal(0, f.Open().Options.Count, "fogged storage excluded");
        f.Unit.Position = new IntVec3(); stack.stackCount = 0; Equal(0, f.Open().Options.Count, "zero quantity excluded");
        stack.stackCount = 1; stack.Destroyed = true; Equal(0, f.Open().Options.Count, "destroyed stack excluded");
        stack.Destroyed = false; stack.holdingOwner = new object(); Equal(0, f.Open().Options.Count, "removed stack excluded even before index refresh");
        stack.holdingOwner = f.Unit.Inventory.Contents; Equal(1, f.Open().Options.Count, "valid stock restored without rebuilding network");
        f.Map.Manager.StorageUnits.Clear(); Equal(0, f.Open().Options.Count, "unregistered units excluded");
        f.Map.Manager = null; Equal(1, f.Open().Rejections, "missing manager retains native result");
    }

    private static void NativeRules()
    {
        var f = new Fixture(); f.Store(f.Unit, f.Material);
        f.Material.IsStuff = false; Equal(0, f.Open().Options.Count, "nonmaterial definitions excluded");
        f.Material.IsStuff = true; f.Material.stuffProps.Category = "Fabric";
        Equal(0, f.Open().Options.Count, "incompatible material categories excluded");
        f.Material.stuffProps.Category = "Metal";
        var rare = new ThingDef { BaseMarketValue = 100 };
        var common = new ThingDef(); common.stuffProps.commonality = 10;
        f.Map.resourceCounter.AllCountedAmounts.Add(rare, 0); f.Map.resourceCounter.AllCountedAmounts.Add(common, 0);
        f.Store(f.Unit, rare); f.Store(f.Unit, common);
        Equal(true, f.Open().Options.SequenceEqual(new[] { common, f.Material, rare }), "native material ordering retained");
        var blocked = new Designator_Build { CanInteract = false }; blocked.ProcessInput(new UnityEngine.Event());
        Equal(0, blocked.Options.Count, "interaction rejection cannot be bypassed");
        var fixedMaterial = new Designator_Build(); fixedMaterial.Building.MadeFromStuff = false;
        fixedMaterial.ProcessInput(new UnityEngine.Event()); Equal(1, fixedMaterial.NonStuffInputs, "fixed-material building uses native path");
        f.Unit.Inventory.Stacks.Clear(); DebugSettings.godMode = true;
        try { Equal(3, f.Open().Options.Count, "god mode still permits absent materials"); }
        finally { DebugSettings.godMode = false; }
    }

    private static void AllMaterials()
    {
        var f = new Fixture();
        Equal(false, MagicStorageMod.Settings.AllowAllMaterials, "all materials defaults off");
        var uncounted = new ThingDef { BaseMarketValue = 100 };
        var incompatible = new ThingDef(); incompatible.stuffProps.Category = "Fabric";
        var notStuff = new ThingDef { IsStuff = false };
        DefDatabase<ThingDef>.AllDefsListForReading.AddRange(new[] { uncounted, incompatible, notStuff, f.Material });
        try
        {
            MagicStorageMod.Settings.AllowAllMaterials = true;
            Equal(true, f.Open().Options.SequenceEqual(new[] { f.Material, uncounted }),
                "enabled menu includes absent and uncounted legal materials in native order");
            Equal(0, f.Map.listerThings.Queries, "enabled menu never queries ground items");
            Equal(0, f.Unit.Inventory.CountQueries, "enabled menu never queries inventory");
            f.Map.Manager = null;
            Equal(2, f.Open().Options.Count, "enabled menu needs no storage manager");
            var blocked = new Designator_Build { CanInteract = false }; blocked.ProcessInput(new UnityEngine.Event());
            Equal(0, blocked.Options.Count, "enabled menu preserves interaction restrictions");
            var fixedMaterial = new Designator_Build(); fixedMaterial.Building.MadeFromStuff = false;
            fixedMaterial.ProcessInput(new UnityEngine.Event());
            Equal(1, fixedMaterial.NonStuffInputs, "enabled mode preserves fixed-material building input");
            MagicStorageMod.Settings.AllowAllMaterials = false;
            Equal(1, f.Open().Rejections, "disabling immediately restores stock requirement");
            f.Map.Manager = new MapComponent_StorageNetworks(); f.Map.Manager.StorageUnits.Add(f.Unit);
            f.Store(f.Unit, f.Material);
            Equal(f.Material, f.Open().Options.Single(), "disabling restores stored-material recognition");
        }
        finally
        {
            MagicStorageMod.Settings.AllowAllMaterials = false;
            DefDatabase<ThingDef>.AllDefsListForReading.Clear();
        }
    }

    private static void MenuCompatibility()
    {
        var f = new Fixture();
        var harmony = new Harmony("fixture.materialmenus");
        new BetterArchitectCompatibility().Apply(harmony);
        new ShowBuildableMaterialCountCompatibility().Apply(harmony);
        new Harmony("bp.show.buildable.material.count").Patch(
            AccessTools.Method(typeof(Designator_Build), "ProcessInput"),
            prefix: new HarmonyMethod(typeof(Buildables), "Prefix"));
        Equal(0, Log.Errors.Count, "optional menu queries match");
        Equal(false, Floors.PopulateMaterials(f.Material), "missing floor material stays hidden");
        f.Store(f.Unit, f.Material, 8);
        f.Map.resourceCounter.AllCountedAmounts[f.Material] = 8;
        Equal(true, Floors.PopulateMaterials(f.Material), "stored floor material via Any");
        Equal(true, Floors.GetStuffFrom(f.Material), "stored material via Count");
        Equal(8, Buildables.doBuildable(f.Material), "storage-only resource count");
        Equal(0, f.Map.listerThings.ThingsOfDef(f.Material).Count, "no global material injection");
        f.Map.listerThings.ByDef[f.Material] = new List<Thing> { new Thing { def = f.Material } };
        f.Map.resourceCounter.AllCountedAmounts[f.Material] = 9;
        Equal(9, Buildables.doBuildable(f.Material), "mixed inventory counted once");
        MagicStorageMod.Settings.ForceCompatBuildMaterials = true;
        bool marked = false;
        Find.WindowStack.OnAdd = menu => marked = Buildables.Clicked;
        new Designator_Build().ProcessInput(new UnityEngine.Event());
        Equal(true, marked, "count mod prefix runs before forced menu opens");
        BetterArchitect.Designator_Build_ProcessInput_Transpiler.shouldSkipFloatMenu = true;
        Floors.selectedMaterial = new BetterArchitect.MaterialInfo { def = f.Material };
        marked = false;
        new Designator_Build().ProcessInput(new UnityEngine.Event());
        Equal(false, marked, "floor selection passes through the forced menu");
        MagicStorageMod.Settings.ForceCompatBuildMaterials = false;
    }

    private static void GuardedRewrite()
    {
        var query = AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsOfDef));
        var count = AccessTools.PropertyGetter(typeof(List<Thing>), nameof(List<Thing>.Count));
        var keys = AccessTools.PropertyGetter(typeof(Dictionary<ThingDef, int>), nameof(Dictionary<ThingDef, int>.Keys));
        var label = new DynamicMethod("labels", typeof(void), Type.EmptyTypes).GetILGenerator().DefineLabel();
        var call = new CodeInstruction(OpCodes.Callvirt, query); call.labels.Add(label);
        call.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        var countCall = new CodeInstruction(OpCodes.Callvirt, count); countCall.labels.Add(label);
        var code = new[] { call, new CodeInstruction(OpCodes.Nop), countCall, new CodeInstruction(OpCodes.Callvirt, keys) };
        var rewritten = StorageBuildMaterialPatches.IncludeStoredMaterials(code).ToList();
        Equal(4, rewritten.Count, "replacement inserts no instructions or branches");
        Equal(OpCodes.Call, rewritten[0].opcode, "instance call becomes stack-compatible static call");
        Equal(label, rewritten[0].labels.Single(), "branch label retained");
        Equal(ExceptionBlockType.BeginExceptionBlock, rewritten[0].blocks.Single().blockType, "exception boundary retained");
        Equal(OpCodes.Nop, rewritten[2].opcode, "count is supplied directly by replacement");
        Equal(label, rewritten[2].labels.Single(), "count instruction retains branch labels");
        Equal(OpCodes.Call, rewritten[3].opcode, "candidate definitions use a static helper");
        foreach (int matches in new[] { 0, 2 })
        {
            var incompatible = new List<CodeInstruction>();
            incompatible.Add(new CodeInstruction(OpCodes.Callvirt, keys));
            for (int i = 0; i < matches; i++)
            { incompatible.Add(new CodeInstruction(OpCodes.Callvirt, query)); incompatible.Add(new CodeInstruction(OpCodes.Callvirt, count)); }
            var original = incompatible.Select(c => c.operand).ToArray();
            var unchanged = StorageBuildMaterialPatches.IncludeStoredMaterials(incompatible).ToList();
            Equal(true, unchanged.Select(c => c.operand).SequenceEqual(original), "missing or ambiguous match leaves IL unchanged");
        }
        var wrongUse = new[] { new CodeInstruction(OpCodes.Callvirt, query), new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Callvirt, keys) };
        Equal(query, StorageBuildMaterialPatches.IncludeStoredMaterials(wrongUse).First().operand, "query not consumed by Count remains unchanged");
        foreach (int matches in new[] { 0, 2 })
        {
            var incompatible = new List<CodeInstruction>
            { new CodeInstruction(OpCodes.Callvirt, query), new CodeInstruction(OpCodes.Callvirt, count) };
            for (int i = 0; i < matches; i++) incompatible.Add(new CodeInstruction(OpCodes.Callvirt, keys));
            var original = incompatible.Select(c => c.operand).ToArray();
            var unchanged = StorageBuildMaterialPatches.IncludeStoredMaterials(incompatible).ToList();
            Equal(true, unchanged.Select(c => c.operand).SequenceEqual(original), "missing or ambiguous candidate source leaves IL unchanged");
        }
        Equal(5, Log.Errors.Count, "each incompatible call-site shape produces a diagnostic");
    }
}
