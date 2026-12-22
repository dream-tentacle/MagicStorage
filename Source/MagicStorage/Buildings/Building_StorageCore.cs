using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MagicStorage
{
    // No IHaulSource: supply shelves place real items outside the unit containers.
    public sealed partial class Building_StorageCore : Building, IStoreSettingsParent, IThingHolder, IThingHolderTickable, ISuspendableThingHolder
    {
        private StorageSettings settings;
        private StorageSettings fixedSettings;
        private CraftingOrderList crafting = new CraftingOrderList();
        private ThingOwner<Thing> directlyHeldThings;
        public CraftingOrderList Crafting => crafting;
        public bool ShouldTickContents => false;
        public bool IsContentsSuspended => true;
        // Vanilla selection enumerates this without a null check. Materials belong to
        // child batches, so expose a stable empty direct container for this building.
        public ThingOwner GetDirectlyHeldThings() => directlyHeldThings ??
            (directlyHeldThings = new ThingOwner<Thing>(this, false, LookMode.Deep) { dontTickContents = true });
        public void GetChildHolders(List<IThingHolder> children)
        { foreach (var order in Crafting.Orders) if (order.Batch != null) children.Add(order.Batch); }
        public StorageNetwork Network => GetComp<CompStorageNode>()?.Network;
        public bool CanWork => Spawned && Network != null && Network.CanWork;
        public bool StorageTabVisible => true;

        public StorageSettings Settings
        {
            get
            {
                if (settings == null)
                {
                    settings = new StorageSettings(this);
                    settings.filter.SetDisallowAll();
                }
                return settings;
            }
        }

        public StorageSettings GetStoreSettings() => Settings;
        public StorageSettings GetParentStoreSettings()
        {
            if (fixedSettings == null)
            {
                fixedSettings = new StorageSettings();
                fixedSettings.filter = ThingFilter.CreateOnlyEverStorableThingFilter();
            }
            return fixedSettings;
        }

        public void Notify_SettingsChanged()
        {
            // Existing inventory is retained; receivers use this shared filter.
            if (!Spawned) return;
            if (Network?.CanWork != true)
                Map.GetComponent<MapComponent_StorageNetworks>().NotifyReceiverSettingsChanged();
            else
                foreach (var map in Network.Maps)
                    map.GetComponent<MapComponent_StorageNetworks>().NotifyReceiverSettingsChanged();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref crafting, "cosmicCrafting");
            Scribe_Deep.Look(ref settings, "storageSettings", this);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (crafting == null) crafting = new CraftingOrderList();
                var initialized = Settings;
                initialized.owner = this;
                if (initialized.filter == null)
                {
                    initialized.filter = new ThingFilter(Notify_SettingsChanged);
                    initialized.filter.SetDisallowAll();
                }
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        { base.SpawnSetup(map, respawningAfterLoad); map.GetComponent<MapComponent_CosmicCrafting>().Register(this); }
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        { Map.GetComponent<MapComponent_CosmicCrafting>().Unregister(this); base.DeSpawn(mode); }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!Crafting.CancelAll(false))
            { Log.Error("[MagicStorage] Core destruction stopped because crafting items could not be released."); return; }
            base.Destroy(mode);
        }

        public override void SetFaction(Faction newFaction, Pawn recruiter = null)
        {
            base.SetFaction(newFaction, recruiter);
            if (Spawned) Map.GetComponent<MapComponent_StorageNetworks>().NotifyFactionChanged(this);
        }

        public override string GetInspectString()
        {
            string text = base.GetInspectString();
            if (Network != null && Network.Status != StorageNetworkStatus.Rebuilding)
                text += "\n" + "MS_NetworkCapacity".Translate(Network.UnitCount, Network.UsedSlots, Network.SlotCapacity);
            return (text + "\n" + "MS_ManualWithdrawalOnly".Translate()).Trim();
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo gizmo in base.GetGizmos()) yield return gizmo;
            if (Spawned && Faction == Faction.OfPlayer && (def.defName == "MS_StorageCore" || def.defName == "MS_StorageCoreLarge"))
                yield return ResizeCommand();
            if (Spawned && Faction == Faction.OfPlayer)
                yield return new Command_Action
                {
                    defaultLabel = "MS_Craft_Open".Translate(),
                    hotKey = StorageKeyBindingDefOf.MS_ProductionOrders,
                    defaultDesc = "MS_Craft_OpenDesc".Translate(),
                    icon = ContentFinder<UnityEngine.Texture2D>.Get("UI/Gizmos/MagicStorage/CraftingList"),
                    action = () => Find.WindowStack.Add(new Dialog_CosmicCrafting(this))
                };
            if (Spawned && Faction == Faction.OfPlayer)
                yield return new Command_Action
                {
                    defaultLabel = "MS_UI_Open".Translate(),
                    hotKey = StorageKeyBindingDefOf.MS_ViewItems,
                    defaultDesc = "MS_UI_OpenDesc".Translate(),
                    icon = ContentFinder<UnityEngine.Texture2D>.Get("UI/Gizmos/MagicStorage/Inventory"),
                    action = () => Find.WindowStack.Add(new Dialog_StorageInventory(this))
                };
            if (Spawned && Faction == Faction.OfPlayer)
                yield return new Command_Action
                {
                    Order = 10001f,
                    defaultLabel = "MS_FeedbackGizmoLabel".Translate(),
                    defaultDesc = "MS_FeedbackGizmoDesc".Translate(),
                    icon = ContentFinder<UnityEngine.Texture2D>.Get("UI/Gizmos/MagicStorage/Feedback"),
                    action = () => Find.WindowStack.Add(new Dialog_MessageBox(
                        "MS_FeedbackConfirmation".Translate(),
                        buttonAText: "Confirm".Translate(),
                        buttonAAction: Dialog_Feedback.Open,
                        buttonBText: "Cancel".Translate(),
                        title: "MS_FeedbackGizmoLabel".Translate(),
                        acceptAction: Dialog_Feedback.Open,
                        cancelAction: () => { }))
                };
            if (DebugSettings.godMode && Spawned && Faction == Faction.OfPlayer)
                yield return new Command_Action
                {
                    defaultLabel = "DEV: 吸收全图",
                    action = AbsorbMapItems
                };
        }

        private void AbsorbMapItems()
        {
            if (!DebugSettings.godMode || !Spawned || Faction != Faction.OfPlayer) return;
            Map map = Map;
            map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            StorageNetwork network = Network;
            if (network?.CanWork != true) return;
            // Intake despawns stacks and changes the map lister, so visit a snapshot.
            foreach (Thing item in new List<Thing>(map.listerThings.AllThings))
            {
                if (!item.Spawned || item.Map != map || item.IsForbidden(Faction.OfPlayer) ||
                    !Settings.AllowedToAccept(item)) continue;
                // Full slots can still leave merge space for a later item. Never stop
                // this scan because one transfer fails or only accepts part of a stack.
                StorageReception.Transfer(network, item, map, item.Position);
            }
        }
    }
}
