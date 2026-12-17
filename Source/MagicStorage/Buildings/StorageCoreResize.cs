using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MagicStorage
{
    public sealed partial class Building_StorageCore
    {
        private Command_Action ResizeCommand()
        {
            var target = DefDatabase<ThingDef>.GetNamed(def.defName == "MS_StorageCore" ? "MS_StorageCoreLarge" : "MS_StorageCore");
            return new Command_Action
            {
                defaultLabel = "MS_CoreResize".Translate(),
                defaultDesc = "MS_CoreResizeDesc".Translate(target.LabelCap),
                icon = target.uiIcon,
                groupable = false,
                action = () => ChooseCorner(target)
            };
        }

        private void ChooseCorner(ThingDef target)
        {
            if (!Spawned || Map != Find.CurrentMap) return;
            var map = Map;
            var original = def;
            var origin = Position;
            var rotation = Rotation;
            var current = this.OccupiedRect();
            var relative = GenAdj.OccupiedRect(IntVec3.Zero, rotation, target.size);
            var choices = new List<FloatMenuOption>();
            bool grow = target.size.x > def.size.x;
            foreach (var corner in new[] { "NW", "NE", "SW", "SE" })
            {
                // Align the opposite edges when expanding, the selected edges when shrinking.
                int dx = (corner[1] == 'W') == grow ? current.maxX - relative.maxX : current.minX - relative.minX;
                int dz = (corner[0] == 'S') == grow ? current.maxZ - relative.maxZ : current.minZ - relative.minZ;
                var center = new IntVec3(dx, 0, dz);
                string Check() => !Spawned || Map != map || Find.CurrentMap != map || def != original ||
                    Position != origin || Rotation != rotation ? "MS_CoreResizeBusy".Translate().ToString() :
                    ResizeProblem(target, center);
                string problem = Check();
                string label = (grow ? "MS_CoreExpand" : "MS_CoreKeep").Translate(("MS_CoreCorner" + corner).Translate());
                void Confirm()
                {
                    string reason = Check();
                    if (reason != null) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); return; }
                    ResizeCore(target, center);
                }
                void Warn()
                {
                    string reason = Check();
                    if (reason != null) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); return; }
                    Find.WindowStack.Add(new Dialog_MessageBox("MS_CoreResizeWarning".Translate(),
                        buttonAText: "MS_CoreResizeConfirm".Translate(), buttonAAction: Confirm,
                        buttonBText: "Cancel".Translate(), title: "MS_CoreResizeTitle".Translate(),
                        buttonADestructive: true, cancelAction: () => { }));
                }
                choices.Add(new FloatMenuOption(problem == null ? label : label + " (" + problem + ")", Warn));
            }
            Find.WindowStack.Add(new FloatMenu(choices));
        }

        private string ResizeProblem(ThingDef target, IntVec3 center)
        {
            var map = Map;
            var node = GetComp<CompStorageNode>();
            if (Faction != Faction.OfPlayer || node == null || node.ChangingFootprint || Network?.Transferring == true ||
                map.designationManager.DesignationOn(this, DesignationDefOf.Deconstruct) != null ||
                map.designationManager.DesignationOn(this, DesignationDefOf.Uninstall) != null ||
                InstallBlueprintUtility.ExistingBlueprintFor(this) != null ||
                map.physicalInteractionReservationManager.IsReserved(this) ||
                map.reservationManager.IsReservedByAnyoneOf(this, Faction.OfPlayer) ||
                GenConstruct.GetAttachedBuildings(this).Count != 0)
                return "MS_CoreResizeBusy".Translate();

            if (target.thingClass != GetType() || target.comps.Count != AllComps.Count)
                return "MS_CoreResizeComps".Translate();
            for (int i = 0; i < AllComps.Count; i++)
                if (AllComps[i].GetType() != target.comps[i].compClass ||
                    AllComps[i].props.GetType() != target.comps[i].GetType())
                    return "MS_CoreResizeComps".Translate();

            var report = GenConstruct.CanPlaceBlueprintAt(target, center, Rotation, map, thingToIgnore: this);
            if (!report.Accepted) return string.IsNullOrEmpty(report.Reason) ? "SpaceAlreadyOccupied".Translate().ToString() : report.Reason;
            foreach (var cell in GenAdj.OccupiedRect(center, Rotation, target.size))
            {
                if (cell.Fogged(map) || (!target.CanOverlapZones && map.zoneManager.ZoneAt(cell) != null))
                    return "SpaceAlreadyOccupied".Translate();
                foreach (var other in cell.GetThingList(map))
                {
                    if (other == this || other.def.category == ThingCategory.Filth) continue;
                    if (other is Blueprint || other is Frame || GenSpawn.SpawningWipes(target, other.def) ||
                        (other is Building && other.def.IsEdifice())) return "SpaceAlreadyOccupied".Translate();
                }
            }
            return null;
        }

        private void ResizeCore(ThingDef target, IntVec3 center)
        {
            var map = Map;
            var manager = map.GetComponent<MapComponent_StorageNetworks>();
            var node = GetComp<CompStorageNode>();
            var original = def;
            var origin = Position;
            bool selected = Find.Selector.IsSelected(this);
            node.ChangingFootprint = true;
            try
            {
                // Bypass the core's ordinary unregister/cancel path. The same instance
                // stays in the crafting dispatcher, with its jobs, settings and batches.
                base.DeSpawn(DestroyMode.WillReplace);
                RegisterAt(map, target, center);
            }
            catch (Exception failure)
            {
                Log.Error("[MagicStorage] Core resize failed: " + failure);
                try
                {
                    if (Spawned && def != original) base.DeSpawn(DestroyMode.WillReplace);
                    if (!Spawned && !Destroyed) RegisterAt(map, original, origin);
                }
                catch (Exception rollback) { Log.Error("[MagicStorage] Core resize rollback failed: " + rollback); }
                Messages.Message("MS_CoreResizeFailed".Translate(), MessageTypeDefOf.RejectInput, false);
            }
            finally
            {
                node.ChangingFootprint = false;
                manager.RefreshCoreFootprint(node);
                if (!Spawned) map.GetComponent<MapComponent_CosmicCrafting>().Unregister(this);
                else if (selected && !Find.Selector.IsSelected(this)) Find.Selector.Select(this);
            }
        }

        private void RegisterAt(Map map, ThingDef target, IntVec3 center)
        {
            def = target;
            Position = center;
            for (int i = 0; i < AllComps.Count; i++) AllComps[i].props = target.comps[i];
            Notify_ColorChanged();
            // Placement was checked above. Avoid GenSpawn's destructive wipe pass.
            base.SpawnSetup(map, false);
            if (!Spawned || Map != map || Position != center) throw new InvalidOperationException("Core registration failed.");
        }
    }
}
