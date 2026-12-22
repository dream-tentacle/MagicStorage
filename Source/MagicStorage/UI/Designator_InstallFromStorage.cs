using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace MagicStorage
{
    internal sealed class Designator_InstallFromStorage : Designator_Place
    {
        private readonly Building_StorageCore core;
        private readonly StorageNetwork network;
        private readonly MinifiedThing item;
        private readonly Building building;
        private readonly Blueprint_Install placementBlueprint;

        internal Designator_InstallFromStorage(Building_StorageCore core, StorageNetwork network, MinifiedThing item)
        {
            this.core = core;
            this.network = network;
            this.item = item;
            building = (Building)item.InnerThing;
            // Used only for the vanilla obstruction check. No blueprint is placed on the map.
            placementBlueprint = new Blueprint_Install { def = building.def.installBlueprintDef };
        }

        internal static bool CanInstall(Thing item) =>
            item is MinifiedThing minified && minified.InnerThing is Building building && building.def.installBlueprintDef != null;

        public override string Label => "CommandInstall".Translate();
        public override BuildableDef PlacingDef => building.def;
        public override ThingStyleDef ThingStyleDefForPreview => building.StyleDef;
        public override ThingDef StuffDef => building.Stuff;
        public override DrawStyleCategoryDef DrawStyleCategory => null;

        public override bool CanRemainSelected() => core.Spawned && core.Map == Find.CurrentMap && core.Faction == Faction.OfPlayer;

        public override AcceptanceReport CanDesignateCell(IntVec3 cell)
        {
            if (!cell.InBounds(Map)) return false;
            if (!core.CanWork || core.Network != network || item.InnerThing != building || network.AvailableToWithdraw(item) == 0)
                return "MS_UI_InstallUnavailable".Translate();
            if (!InSupplyRange(cell)) return "MS_UI_InstallOutOfRange".Translate();

            AcceptanceReport report = GenConstruct.CanPlaceBlueprintAt(PlacingDef, cell, placingRot, Map,
                thingToIgnore: item, thing: building);
            if (!report.Accepted) return report;

            foreach (IntVec3 occupied in GenAdj.OccupiedRect(cell, placingRot, building.def.Size))
                foreach (Thing thing in occupied.GetThingList(Map))
                    if (GenConstruct.BlocksConstruction(placementBlueprint, thing)) return "SpaceAlreadyOccupied".Translate();

            return true;
        }

        private bool InSupplyRange(IntVec3 cell)
        {
            foreach (CompStorageNode node in network.Members)
                if (node.parent is Building_ConstructionSupplyUnit supplier && supplier.Map == Map && supplier.CanWork && ConstructionSupply.InRange(supplier, cell))
                    return true;
            return false;
        }

        protected override void DrawGhost(Color color)
        {
            Graphic graphic = building.Graphic.ExtractInnerGraphicFor(building);
            GhostDrawer.DrawGhostThing(UI.MouseCell(), placingRot, building.def, graphic, color,
                AltitudeLayer.Blueprint, building, drawPlaceWorkers: true, stuff: StuffDef);
        }

        public override void DesignateSingleCell(IntVec3 cell)
        {
            if (!TryInstall(cell))
            {
                Messages.Message("MS_UI_InstallFailed".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }

            FleckMaker.ThrowMetaPuffs(GenAdj.OccupiedRect(cell, placingRot, building.def.Size), Map);
            Find.DesignatorManager.Deselect();
            if (CanRemainSelected()) Find.WindowStack.Add(new Dialog_StorageInventory(core));
        }

        private bool TryInstall(IntVec3 cell)
        {
            Map map = Map;
            IntVec3 origin = core.Position;
            ThingOwner source = item.holdingOwner;
            var manager = map.GetComponent<MapComponent_StorageNetworks>();
            StorageRecoveryBatch staging = manager.CreateRecovery(origin);
            try
            {
                if (!network.TryTransferTo(item, 1, staging.Contents, merge: false).Complete || !staging.HasContents)
                    return false;
                return staging.Contents[0] is MinifiedThing minified && SpawnBuilding(minified, cell, map);
            }
            finally
            {
                try
                {
                    if (staging.HasContents && source?.Owner is Building_StorageUnit unit && unit.Spawned && unit.Map != null)
                        StorageTransfer.Move(staging.Contents, source, staging.Contents[0], 1, unit.Map, unit.Position, merge: false);
                }
                finally { manager.ReleaseRecovery(staging); }
            }
        }

        private bool SpawnBuilding(MinifiedThing minified, IntVec3 cell, Map map)
        {
            if (!(minified.InnerThing is Building installed)) return false;
            Faction previousFaction = installed.Faction;
            minified.InnerThing = null;
            try
            {
                if (installed.def.CanHaveFaction) installed.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.WipeExistingThings(cell, placingRot, installed.def, map, DestroyMode.Deconstruct);
                GenSpawn.Spawn(installed, cell, map, placingRot);
            }
            catch (Exception exception)
            {
                Log.Error("[MagicStorage] Failed to install a stored building: " + exception);
            }
            finally
            {
                if (installed.Spawned || installed.Destroyed) minified.Destroy();
                else
                {
                    if (installed.Faction != previousFaction) installed.SetFactionDirect(previousFaction);
                    minified.InnerThing = installed;
                }
            }
            return installed.Spawned;
        }
    }
}
