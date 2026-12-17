using UnityEngine;
using Verse;

namespace MagicStorage
{
    public sealed class CompProperties_StorageNode : CompProperties
    {
        public CompProperties_StorageNode() { compClass = typeof(CompStorageNode); }
        public override void DrawGhost(IntVec3 center, Rot4 rot, ThingDef thingDef, Color ghostCol,
            AltitudeLayer drawAltitude, Thing thing = null)
        { StorageNetworkDrawing.DrawGhost(thingDef, center, rot, ghostCol, thing); }
    }

    public sealed class CompStorageNode : ThingComp
    {
        public StorageNetwork Network { get; internal set; }
        internal bool ChangingFootprint;

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (!ChangingFootprint) parent.Map.GetComponent<MapComponent_StorageNetworks>().Register(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            if (!ChangingFootprint) map.GetComponent<MapComponent_StorageNetworks>().Unregister(this);
            base.PostDeSpawn(map, mode);
        }

        public override string CompInspectStringExtra()
        {
            return "MS_NetworkStatus".Translate(StorageNetwork.StatusLabel(Network));
        }
    }
}
