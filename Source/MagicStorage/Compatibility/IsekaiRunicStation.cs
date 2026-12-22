using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace MagicStorage
{
    internal sealed partial class IsekaiForgeCompatibility
    {
        private static MethodInfo addRune, resolveRune;
        private static FieldInfo stationMap, tupleRune, runeCategory, runeNames, runeRanks;
        private static readonly Dictionary<ThingDef, string> runeCategories = new Dictionary<ThingDef, string>();

        private static void ApplyRunicStation(Harmony harmony, Assembly assembly)
        {
            var station = assembly.GetType("IsekaiLeveling.Forge.Window_RunicStation", true);
            stationMap = AccessTools.Field(station, "map");
            addRune = AccessTools.Method(enhancement, "TryAddRune");
            resolveRune = AccessTools.Method(station, "FindRuneDefAndRankForItem");
            tupleRune = AccessTools.Field(resolveRune.ReturnType, "Item1");
            runeCategory = AccessTools.Field(tupleRune.FieldType, "category");
            runeNames = AccessTools.Field(enhancement, "appliedRuneDefNames");
            runeRanks = AccessTools.Field(enhancement, "appliedRuneRanks");
            if (stationMap == null || runeCategory == null || runeNames == null || runeRanks == null)
                throw new MissingFieldException("Unexpected ISEKAI runic station fields");

            HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(IsekaiForgeCompatibility), name);
            harmony.Patch(AccessTools.Method(station, "DrawAvailableRunes"), transpiler: Hook(nameof(RouteRunePayment)));
            harmony.Patch(AccessTools.Method(enhancement, "RemoveRuneAt"),
                prefix: Hook(nameof(CheckRemoval)), postfix: Hook(nameof(AfterRemoval)));
            harmony.Patch(AccessTools.Method(station, "GetAllEquipment"), postfix: Hook(nameof(RunicEquipment)));
            harmony.Patch(AccessTools.Method(station, "GetAvailableRuneItems"), postfix: Hook(nameof(RunicStock)));
        }

        private static void RunicEquipment(Map ___map, ref Thing ___selectedItem, ref int ___selectedSlotIndex, List<Thing> __result)
        {
            AppendEquipment(___map, ref ___selectedItem, __result, true);
            if (___selectedItem == null) ___selectedSlotIndex = -1;
        }

        private static string Category(ThingDef def)
        {
            if (def.category != ThingCategory.Item || !def.defName.StartsWith("Isekai_Rune_", StringComparison.Ordinal))
                return null;
            if (!runeCategories.TryGetValue(def, out string category))
            {
                // Let ISEKAI resolve its own rank suffixes and modded rune definitions.
                var rune = tupleRune.GetValue(resolveRune.Invoke(null, new object[] { def.defName }));
                category = rune == null ? null : runeCategory.GetValue(rune).ToString();
                runeCategories[def] = category;
            }
            return category;
        }

        private static void RunicStock(Map ___map, ThingComp __0, List<Thing> __result)
        {
            if (__0?.parent == null || !IsekaiForgeSupply.Active(___map)) return;
            string category = __0.parent.def.IsWeapon ? "Weapon" : "Armor";
            __result.AddRange(VanillaBillStorage.CollectStock(___map, null,
                def => Category(def) == category, item => CanUse(item, ___map)));
        }

        // Removal runs later in a confirmation callback. Validate again and leave the
        // destruction of the socketed rune and its side effects to ISEKAI.
        private static bool CheckRemoval(ThingComp __instance)
        {
            var item = __instance.parent;
            return !(item?.holdingOwner?.Owner is Building_StorageUnit unit) ||
                (unit.Spawned && Validate(item, unit.Map));
        }

        private static void AfterRemoval(ThingComp __instance, bool __result)
        {
            if (__result) RefreshEquipment(__instance.parent);
        }

        // The boolean controls only the original stack decrement. A stored rune has
        // already been paid for by the transaction and must never reach that block.
        private static bool ShouldConsumeLocally(ThingComp comp, object def, int rank, Thing rune, Map map)
        {
            var gear = comp.parent;
            if (!Validate(gear, map) || rune == null || rune.Destroyed) return false;
            bool Apply() => (bool)addRune.Invoke(comp, new[] { def, (object)rank });
            if (!(rune.holdingOwner?.Owner is Building_StorageUnit) || (Prefs.DevMode && DebugSettings.godMode))
            {
                if (!Apply()) return false;
                RefreshEquipment(gear);
                return true;
            }

            var names = (List<string>)runeNames.GetValue(comp);
            var ranks = (List<int>)runeRanks.GetValue(comp);
            int oldNames = names.Count, oldRanks = ranks.Count, hp = gear.HitPoints;
            void Rollback()
            {
                if (names.Count > oldNames) names.RemoveRange(oldNames, names.Count - oldNames);
                if (ranks.Count > oldRanks) ranks.RemoveRange(oldRanks, ranks.Count - oldRanks);
                gear.HitPoints = hp;
            }
            if (IsekaiForgeSupply.SocketStored(map, rune, Apply, Rollback)) RefreshEquipment(gear);
            return false;
        }

        private static IEnumerable<CodeInstruction> RouteRunePayment(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var count = AccessTools.Field(typeof(Thing), nameof(Thing.stackCount));
            int replaced = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(addRune)) { yield return code[i]; continue; }
                // Both UI skins branch past payment when TryAddRune fails. Reuse the
                // exact stack local from that block, without hardcoding a local index.
                var branch = code[i + 1];
                if (branch.opcode != OpCodes.Brfalse && branch.opcode != OpCodes.Brfalse_S)
                    throw new InvalidOperationException("Unexpected ISEKAI socket branch");
                int j = i + 2;
                while (j < code.Count && !code[j].labels.Contains((Label)branch.operand) && !code[j].LoadsField(count)) j++;
                if (j >= code.Count || !code[j].LoadsField(count) || !code[j - 1].IsLdloc())
                    throw new InvalidOperationException("Missing ISEKAI rune stack");
                yield return new CodeInstruction(code[j - 1].opcode, code[j - 1].operand).MoveLabelsFrom(code[i]);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, stationMap);
                yield return CodeInstruction.Call(typeof(IsekaiForgeCompatibility), nameof(ShouldConsumeLocally));
                replaced++;
            }
            if (replaced != 2) throw new InvalidOperationException("Unexpected ISEKAI rune payment paths");
        }
    }
}
