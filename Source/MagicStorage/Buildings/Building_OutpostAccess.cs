using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MagicStorage
{
    public sealed class Building_OutpostAccess : Building
    {
        private const int RingIntervalTicks = 54;
        private static ThingDef ringDef;
        internal StorageNetwork Network => GetComp<CompStorageNode>()?.Network;

        protected override void Tick()
        {
            base.Tick();
            if (!MagicStorageMod.Settings.ShowOutpostAccessRings || !this.IsHashIntervalTick(RingIntervalTicks) || !Spawned || Map != Find.CurrentMap ||
                !Find.CameraDriver.CurrentViewRect.Contains(Position) || Position.Fogged(Map) || !Ready()) return;

            if (ringDef == null) ringDef = DefDatabase<ThingDef>.GetNamed("MS_Mote_OutpostAccessRing");
            var ring = (MoteThrown)ThingMaker.MakeThing(ringDef);
            // Disk center is 24 pixels north of center on the 288px building texture.
            float diskOffset = def.graphicData.drawSize.y * (24f / 288f);
            ring.exactPosition = DrawPos + Vector3.forward * diskOffset;
            ring.Velocity = Vector3.forward * 0.3f;
            GenSpawn.Spawn(ring, Position, Map);
        }

        internal bool Ready()
        {
            if (!Spawned || Faction != Faction.OfPlayer) return false;
            Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            return Network?.CanWork == true;
        }

        public override void SetFaction(Faction faction, Pawn recruiter = null)
        {
            base.SetFaction(faction, recruiter);
            if (Spawned) Map.GetComponent<MapComponent_StorageNetworks>().NotifyFactionChanged(this);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var gizmo in base.GetGizmos()) yield return gizmo;
            if (!Spawned || Faction != Faction.OfPlayer) yield break;
            var command = new Command_Action
            {
                defaultLabel = "MS_Outpost_Open".Translate(),
                defaultDesc = "MS_Outpost_Description".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Gizmos/MagicStorage/TransferItems"),
                action = ChooseOutpost
            };
            if (!Ready()) command.Disable(StorageNetwork.StatusLabel(Network));
            yield return command;
        }

        private void ChooseOutpost()
        {
            if (!Ready()) return;
            var outpostType = AccessTools.TypeByName("DreamsOutposts.Outpost");
            var options = new List<FloatMenuOption>();
            foreach (var site in Find.WorldObjects.AllWorldObjects.Where(obj =>
                outpostType?.IsInstanceOfType(obj) == true && obj.Faction == Faction.OfPlayer &&
                (obj as IThingHolder)?.GetDirectlyHeldThings() != null).OrderBy(obj => obj.Label))
            {
                options.Add(new FloatMenuOption(site.Label, () =>
                {
                    if (Ready() && !site.Destroyed && site.Faction == Faction.OfPlayer)
                        Find.WindowStack.Add(new Dialog_OutpostExchange(this, site));
                }));
            }
            if (options.Count == 0) options.Add(new FloatMenuOption("MS_Outpost_None".Translate(), null));
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }
}
