using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MagicStorage
{
    public sealed class Building_StorageConnector : Building, IStorageConnector
    {
        private string channel;
        public string Channel => channel;
        private GameComponent_StorageNetworks Topology => Current.Game.GetComponent<GameComponent_StorageNetworks>();

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref channel, "storageChannel");
        }

        public override void SetFaction(Faction newFaction, Pawn recruiter = null)
        {
            base.SetFaction(newFaction, recruiter);
            if (Spawned) Map.GetComponent<MapComponent_StorageNetworks>().NotifyFactionChanged(this);
        }

        private void SetChannel(string value)
        {
            if (!Spawned || Faction != Faction.OfPlayer) return;
            string next = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (next == channel) return;
            string previous = channel;
            channel = next;
            Map.GetComponent<MapComponent_StorageNetworks>().ChangeChannel(GetComp<CompStorageNode>(), previous);
        }

        public override string GetInspectString()
        {
            string status = string.IsNullOrEmpty(channel) ? "MS_Channel_Offline".Translate().ToString() :
                "MS_Channel_Status".Translate(channel, Topology.PeerCount(this, channel)).ToString();
            return (base.GetInspectString() + "\n" + status).Trim();
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var gizmo in base.GetGizmos()) yield return gizmo;
            if (!Spawned || Faction != Faction.OfPlayer) yield break;
            yield return new Command_Action
            {
                defaultLabel = "MS_Channel_Select".Translate(),
                defaultDesc = "MS_Channel_Desc".Translate(),
                icon = TexButton.Rename,
                groupable = false,
                action = ChooseChannel
            };
        }

        private void ChooseChannel()
        {
            if (!Spawned || Faction != Faction.OfPlayer) return;
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("MS_Channel_Enter".Translate(), () =>
                    Find.WindowStack.Add(new Dialog_CraftingGroupName(channel, SetChannel, "MS_Channel_Enter")))
            };
            if (!string.IsNullOrEmpty(channel))
                options.Add(new FloatMenuOption("MS_Channel_Disconnect".Translate(), () => SetChannel(null)));
            foreach (var name in Topology.ChannelNames(this))
            {
                if (name == channel) continue;
                string selected = name;
                options.Add(new FloatMenuOption("MS_Channel_Join".Translate(name, Topology.PeerCount(this, name)),
                    () => SetChannel(selected)));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }
}
