using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace MagicStorage
{
    internal sealed partial class IsekaiForgeCompatibility : IStorageCompatibility
    {
        public string TargetTypeName => "IsekaiLeveling.Forge.ForgeUtility";
        private static Type enhancement;
        private static MethodInfo consumeRecipe, consumeSingle;
        private static FieldInfo steel, component, core, secondary, coreCount, secondaryCount, steelCount, componentCount;
        private static int failed;

        public void Apply(Harmony harmony)
        {
            var utility = AccessTools.TypeByName(TargetTypeName);
            var window = utility.Assembly.GetType("IsekaiLeveling.Forge.Window_Forge", true);
            enhancement = utility.Assembly.GetType("IsekaiLeveling.Forge.CompForgeEnhancement", true);
            var refine = AccessTools.Method(utility, "AttemptRefinement");
            var repair = AccessTools.Method(utility, "RepairItem");
            failed = Convert.ToInt32(Enum.Parse(refine.ReturnType, "Failed"));
            consumeRecipe = AccessTools.Method(utility, "ConsumeMaterials");
            consumeSingle = AccessTools.Method(utility, "ConsumeFromMap");
            var cost = consumeRecipe.GetParameters()[1].ParameterType;
            FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ??
                throw new MissingFieldException(type.FullName, name);
            steel = Field(utility, "_steel");
            component = Field(utility, "_component");
            core = Field(cost, "coreDef");
            secondary = Field(cost, "secondaryCoreDef");
            coreCount = Field(cost, "coreCount");
            secondaryCount = Field(cost, "secondaryCoreCount");
            steelCount = Field(cost, "steel");
            componentCount = Field(cost, "components");

            HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(IsekaiForgeCompatibility), name);
            // Only expose network stock once both payment paths are patched.
            foreach (var method in new[] { refine, repair })
                harmony.Patch(method, transpiler: Hook(nameof(GuardPayment)), finalizer: Hook(nameof(RefreshEquipment)));
            harmony.Patch(AccessTools.Method(utility, "CountOnMap"), prefix: Hook(nameof(Count)));
            harmony.Patch(AccessTools.Method(window, "GetAllEquipment"), postfix: Hook(nameof(Equipment)));
            ApplyRunicStation(harmony, utility.Assembly);
        }

        private static bool Count(Map map, ThingDef def, ref int __result)
        {
            if (def == null || !IsekaiForgeSupply.Active(map)) return true;
            __result = IsekaiForgeSupply.Count(map, def);
            return false;
        }

        private static void Equipment(Map ___map, ref Thing ___selectedItem, List<Thing> __result)
            => AppendEquipment(___map, ref ___selectedItem, __result, false);

        private static void AppendEquipment(Map ___map, ref Thing ___selectedItem, List<Thing> __result, bool excludeStuff)
        {
            if (IsekaiForgeSupply.Active(___map))
            {
                var items = VanillaBillStorage.CollectStock(___map, null,
                    def => def.category == ThingCategory.Item && (def.IsWeapon || def.IsApparel) && (!excludeStuff || !def.IsStuff),
                    t => t is ThingWithComps gear && gear.AllComps.Any(enhancement.IsInstanceOfType) &&
                        CanUse(t, ___map));
                __result.AddRange(items.OrderBy(t => t.def.label));
            }
            // The window stays open while the simulation runs. Drop stale selections.
            if (___selectedItem != null && !__result.Contains(___selectedItem)) ___selectedItem = null;
        }

        private static bool CanUse(Thing item, Map map)
        {
            if (item == null || item.Destroyed) return false;
            if (!(item.holdingOwner?.Owner is Building_StorageUnit unit)) return true;
            var network = unit.Network;
            return VanillaBillStorage.CanSupplyMap(network, map) &&
                IsekaiForgeSupply.Available(map, item, network) == item.stackCount;
        }

        private static bool Validate(Thing item, Map map)
        {
            if (item?.holdingOwner?.Owner is Building_StorageUnit)
                map?.GetComponent<MapComponent_StorageNetworks>()?.EnsureCurrent();
            return CanUse(item, map);
        }

        private static void RefreshEquipment(Thing __0)
        {
            if (__0?.holdingOwner?.Owner is Building_StorageUnit unit)
                unit.Network?.NotifyInventoryChanged(unit, __0.def, 0, __0);
        }

        private static bool PayRecipe(Map map, object cost)
        {
            var needs = new Dictionary<ThingDef, int>();
            void Add(ThingDef def, FieldInfo amount)
            {
                int count = (int)amount.GetValue(cost);
                if (def == null || count <= 0) return;
                needs.TryGetValue(def, out int previous);
                needs[def] = checked(previous + count);
            }
            Add((ThingDef)core.GetValue(cost), coreCount);
            Add((ThingDef)secondary.GetValue(cost), secondaryCount);
            Add((ThingDef)steel.GetValue(null), steelCount);
            Add((ThingDef)component.GetValue(null), componentCount);
            return IsekaiForgeSupply.Pay(map, needs);
        }

        private static bool PayRepair(Map map, ThingDef def, int count) =>
            IsekaiForgeSupply.Pay(map, new Dictionary<ThingDef, int> { [def] = count });

        // ISEKAI's void payment calls cannot signal a shortfall. Branch around just those
        // calls, keeping its original checks, rolls, durability handling and god mode.
        private static IEnumerable<CodeInstruction> GuardPayment(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator, MethodBase original)
        {
            bool repair = original.Name == "RepairItem";
            var payment = repair ? consumeSingle : consumeRecipe;
            var code = instructions.ToList();
            if (payment == null || code.Count(i => i.Calls(payment)) != 1)
                throw new InvalidOperationException("Unexpected ISEKAI payment path in " + original.Name);
            Label start = generator.DefineLabel(), abort = generator.DefineLabel();
            code[0].labels.Add(start);
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return CodeInstruction.Call(typeof(IsekaiForgeCompatibility), nameof(Validate));
            yield return new CodeInstruction(OpCodes.Brtrue, start);
            yield return new CodeInstruction(OpCodes.Ldc_I4, repair ? 0 : failed).WithLabels(abort);
            yield return new CodeInstruction(OpCodes.Ret);
            foreach (var instruction in code)
            {
                if (!instruction.Calls(payment)) { yield return instruction; continue; }
                // Original payment arguments are already on the stack in both branches.
                Label vanilla = generator.DefineLabel(), done = generator.DefineLabel();
                yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                yield return CodeInstruction.Call(typeof(IsekaiForgeSupply), nameof(IsekaiForgeSupply.Active));
                yield return new CodeInstruction(OpCodes.Brfalse, vanilla);
                if (!repair) yield return new CodeInstruction(OpCodes.Box, core.DeclaringType);
                yield return CodeInstruction.Call(typeof(IsekaiForgeCompatibility), repair ? nameof(PayRepair) : nameof(PayRecipe));
                yield return new CodeInstruction(OpCodes.Brfalse, abort);
                yield return new CodeInstruction(OpCodes.Br, done);
                yield return instruction.WithLabels(vanilla);
                yield return new CodeInstruction(OpCodes.Nop).WithLabels(done);
            }
        }
    }
}
