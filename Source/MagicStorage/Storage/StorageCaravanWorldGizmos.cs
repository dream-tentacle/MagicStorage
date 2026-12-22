using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using MapParent = RimWorld.Planet.MapParent;

namespace MagicStorage
{
    internal static class StorageCaravanWorldGizmos
    {
        private static readonly FieldInfo settlementsField = AccessTools.Field(typeof(WorldGizmoUtility), "settlements");
        private static readonly FieldInfo possibleField = AccessTools.Field(typeof(WorldGizmoUtility), "possible");

        internal static IEnumerable<CodeInstruction> InsertCommands(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo getCaravan = AccessTools.Method(typeof(WorldGizmoUtility), nameof(WorldGizmoUtility.TryGetCaravanGizmo));
            MethodInfo add = AccessTools.Method(typeof(List<object>), nameof(List<object>.Add));
            bool foundCaravan = false;
            for (int i = 0; i < code.Count; i++)
            {
                if (Equals(code[i].operand, getCaravan)) foundCaravan = true;
                if (!foundCaravan || !Equals(code[i].operand, add)) continue;
                CodeInstruction loadGizmo = code[i - 1];
                if (loadGizmo.opcode != OpCodes.Ldloc && loadGizmo.opcode != OpCodes.Ldloc_S &&
                    loadGizmo.opcode != OpCodes.Ldloc_0 && loadGizmo.opcode != OpCodes.Ldloc_1 &&
                    loadGizmo.opcode != OpCodes.Ldloc_2 && loadGizmo.opcode != OpCodes.Ldloc_3)
                    throw new InvalidOperationException("[MagicStorage] Native caravan gizmo local could not be identified.");
                // Append to the same collection immediately after the original command is added.
                // The native branch and tile-picker checks also govern this call.
                code.InsertRange(i + 1, new[]
                {
                    new CodeInstruction(loadGizmo.opcode, loadGizmo.operand),
                    new CodeInstruction(OpCodes.Ldsfld, AccessTools.Field(typeof(WorldGizmoUtility), "tmpObjectsList")),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StorageCaravanWorldGizmos), nameof(AppendCommands)))
                });
                return code;
            }
            throw new InvalidOperationException("[MagicStorage] Native caravan gizmo insertion point could not be found.");
        }

        private static void AppendCommands(Gizmo original, List<object> objects)
        {
            if (!(original is Command_Action command)) return;
            Settlement settlement = SelectedSettlement(out PlanetTile tile);
            if (command.defaultLabel == "CommandFormCaravan".Translate())
            {
                Map map = SourceMap(settlement, tile);
                if (map != null) objects.AddRange(CommandsFor(map));
            }
            else if (command.defaultLabel == "CommandSendCaravan".Translate() ||
                command.defaultLabel == "CommandSendCaravanMultiple".Translate())
                objects.Add(SendCommand(command, settlement?.Tile ?? tile));
        }

        private static Settlement SelectedSettlement(out PlanetTile tile)
        {
            tile = Find.WorldSelector.SelectedTile;
            Settlement settlement = null;
            foreach (WorldObject selected in Find.WorldSelector.SelectedObjects)
            {
                if (selected is Settlement candidate) settlement = candidate;
                if (!tile.Valid) tile = selected.Tile;
            }
            return settlement ?? Find.WorldObjects.SettlementAt(tile);
        }

        private static Map SourceMap(Settlement settlement, PlanetTile tile)
        {
            if (settlement != null) return settlement.Faction == Faction.OfPlayer ? settlement.Map : null;
            MapParent parent = Find.WorldObjects.MapParentAt(tile);
            FormCaravanComp forming = parent?.GetComponent<FormCaravanComp>();
            if (forming != null && parent.HasMap && parent.Map.mapPawns.ColonistCount > 0 && !forming.Reform)
                return parent.Map;
            if (tile.Valid) return null;
            var settlements = (List<MapParent>)settlementsField.GetValue(null);
            return settlements.Count > 0 ? settlements[0].Map : null;
        }

        private static Command_Action SendCommand(Command_Action original, PlanetTile destination)
        {
            var command = new Command_Action
            {
                defaultLabel = "MS_Caravan_WorldSend".Translate(),
                defaultDesc = "MS_Caravan_OpenDesc".Translate(),
                icon = original.icon
            };
            if (original.Disabled)
            {
                command.Disable(original.disabledReason);
                return command;
            }

            var options = new List<FloatMenuOption>();
            foreach (MapParent origin in (List<MapParent>)possibleField.GetValue(null))
            {
                Map map = origin.Map;
                foreach (Building_StorageCore core in WorkingCores(map))
                {
                    if (FindTeleporter(core, map) == null) continue;
                    string label = origin.LabelCap + " — " + LocationLabel(core, map);
                    options.Add(new FloatMenuOption(label, () => Open(core, map, destination)));
                }
            }
            if (options.Count == 0) command.Disable("MS_Caravan_NoDeparturePoint".Translate());
            else if (options.Count == 1) command.action = options[0].action;
            else command.action = () => Find.WindowStack.Add(new FloatMenu(options) { absorbInputAroundWindow = true });
            return command;
        }

        private static IEnumerable<Building_StorageCore> WorkingCores(Map map)
        {
            var manager = map.GetComponent<MapComponent_StorageNetworks>();
            manager.EnsureCurrent();
            foreach (Building_StorageCore core in manager.Networks.Where(n => n.CanWork && n.ContainsMap(map))
                .Select(n => n.Core).OrderBy(core => core.thingIDNumber))
            {
                if (!core.Spawned || core.Faction != Faction.OfPlayer ||
                    !core.CanWork || core.Network.Core != core) continue;
                yield return core;
            }
        }

        internal static IEnumerable<Command_Action> CommandsFor(Map map)
        {
            foreach (Building_StorageCore core in WorkingCores(map))
            {
                Building_CaravanTeleporter teleporter = FindTeleporter(core, map);
                var command = new Command_Action
                {
                    defaultLabel = "MS_Caravan_WorldOpen".Translate(),
                    defaultDesc = "MS_Caravan_OpenDesc".Translate() + "\n\n" +
                        LocationLabel(core, map),
                    icon = FormCaravanComp.FormCaravanCommand,
                    // Identical labels must remain separate when a map has several networks.
                    groupable = false,
                    action = () => Open(core, map)
                };
                if (teleporter == null) command.Disable("MS_Caravan_NoTeleporter".Translate());
                else if (!map.Tile.LayerDef.canFormCaravans) command.Disable("MS_Caravan_LayerUnavailable".Translate());
                yield return command;
            }
        }

        private static string LocationLabel(Building_StorageCore core, Map map)
        {
            if (core.Map == map) return "MS_Caravan_CorePosition".Translate(core.Position.x, core.Position.z);
            var terminal = FindTeleporter(core, map);
            return terminal == null ? core.LabelCap.ToString() : terminal.LabelCap + " " + terminal.Position;
        }

        private static Building_CaravanTeleporter FindTeleporter(Building_StorageCore core, Map map)
        {
            Building_CaravanTeleporter result = null;
            foreach (CompStorageNode node in core.Network.Members)
                if (node.parent is Building_CaravanTeleporter terminal && terminal.CanWork &&
                    terminal.Map == map && terminal.Network == core.Network &&
                    (result == null || terminal.thingIDNumber < result.thingIDNumber)) result = terminal;
            return result;
        }

        private static void Open(Building_StorageCore core, Map map, PlanetTile? destination = null)
        {
            map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            if (!core.Spawned || core.Faction != Faction.OfPlayer || !core.CanWork || core.Network.Core != core)
            { Dialog_StorageCaravan.Reject("MS_Caravan_Unavailable"); return; }
            Building_CaravanTeleporter teleporter = FindTeleporter(core, map);
            if (teleporter == null)
            { Dialog_StorageCaravan.Reject("MS_Caravan_NoTeleporter"); return; }
            if (!map.Tile.LayerDef.canFormCaravans)
            { Dialog_StorageCaravan.Reject("MS_Caravan_LayerUnavailable"); return; }
            var dialog = new Dialog_StorageCaravan(teleporter);
            Find.WindowStack.Add(dialog);
            if (destination.HasValue)
            {
                var planner = Find.WorldRoutePlanner;
                planner.Start(dialog);
                planner.TryAddWaypoint(destination.Value);
            }
        }
    }
}
