using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MagicStorage
{
    internal sealed class Dialog_OutpostExchange : Window
    {
        // Both supported outpost versions expose these wrappers for the original trade row controls.
        private static readonly Type widgets = AccessTools.TypeByName("DreamsOutposts.ExchangeTransferableUiOriginal");
        private static readonly Action<Transferable, Rect> drawInfo = (Action<Transferable, Rect>)
            Delegate.CreateDelegate(typeof(Action<Transferable, Rect>), AccessTools.Method(widgets, "DrawTransferableInfo"));
        private static readonly Action<Rect, Transferable, int, int, int> adjust = (Action<Rect, Transferable, int, int, int>)
            Delegate.CreateDelegate(typeof(Action<Rect, Transferable, int, int, int>), AccessTools.Method(widgets, "DrawCountAdjust"));

        private sealed class ExchangeRow : Tradeable
        {
            internal readonly StorageTransportRow Stock;
            internal ExchangeRow(StorageTransportRow stock)
            {
                Stock = stock;
                foreach (Thing thing in stock.NetworkStacks) AddThing(thing, Transactor.Colony);
                foreach (Thing thing in stock.SupplyStacks) AddThing(thing, Transactor.Trader);
                ForceTo((int)Math.Max(-int.MaxValue, Math.Min(int.MaxValue, -stock.Change)));
            }

            public override bool IsCurrency => false;
            public override bool Interactive => true;
            public override bool TraderWillTrade => true;
            public override TransferablePositiveCountDirection PositiveCountDirection => TransferablePositiveCountDirection.Source;
            public override int CountHeldBy(Transactor side) =>
                (int)Math.Min(int.MaxValue, side == Transactor.Colony ? Stock.Available : Stock.SupplyCount);
            public override AcceptanceReport UnderflowReport() => new AcceptanceReport("MS_Outpost_NoNetworkStock".Translate());
            public override AcceptanceReport OverflowReport() => new AcceptanceReport("MS_Outpost_NoSiteStock".Translate());
        }

        private readonly Building_OutpostAccess device;
        private readonly StorageNetwork network;
        private readonly WorldObject site;
        private readonly ThingOwner inventory;
        private readonly Action notifySite;
        private readonly StorageItemFilterPanel filters;
        private readonly QuickSearchWidget search = new QuickSearchWidget();
        private List<ExchangeRow> rows = new List<ExchangeRow>();
        private List<ExchangeRow> visible = new List<ExchangeRow>();
        private Vector2 scroll;
        private bool finished;

        internal Dialog_OutpostExchange(Building_OutpostAccess device, WorldObject site)
        {
            this.device = device;
            this.site = site;
            network = device.Network;
            inventory = ((IThingHolder)site).GetDirectlyHeldThings();
            notifySite = (Action)Delegate.CreateDelegate(typeof(Action), site, AccessTools.Method(site.GetType(), "RequestUpdate"));
            filters = new StorageItemFilterPanel(device.Map, search, Filter, Rebuild);
            forcePause = true;
            absorbInputAroundWindow = true;
            doCloseX = true;
            soundAppear = SoundDefOf.CommsWindow_Open;
            soundClose = SoundDefOf.CommsWindow_Close;
        }

        public override Vector2 InitialSize => new Vector2(Math.Min(1300, UI.screenWidth), UI.screenHeight);
        public override void PostOpen() { base.PostOpen(); Rebuild(); }
        public override void PostClose() { DragSliderManager.ForceStop(); base.PostClose(); }
        public override void Notify_CommonSearchChanged() => Filter();
        public override QuickSearchWidget CommonSearchWidget => search;
        protected override Rect QuickSearchWidgetRect(Rect window, Rect inner) =>
            new Rect(inner.x + StorageItemFilterPanel.Width(inner.width) + 12, inner.y + 40, 220, 24);

        private void Rebuild()
        {
            var stocks = StorageTransportExchange.SnapshotContents(inventory.OfType<Thing>()
                .Where(item => item.def.category == ThingCategory.Item), network, filters.CanGroup);
            StorageTransportExchange.RestoreSelections(rows.Select(row => row.Stock), stocks, network);
            rows = stocks.OrderBy(stock => TransferableUIUtility.DefaultListOrderPriority(stock.ThingDef))
                .ThenBy(stock => stock.Label).Select(stock => new ExchangeRow(stock)).ToList();
            Filter();
        }

        private void Filter()
        {
            visible = rows.Where(row => filters.Allows(row.Stock.Representative) && search.filter.Matches(row.Label)).ToList();
            search.noResultsMatched = visible.Count == 0;
            scroll = Vector2.zero;
        }

        public override void DoWindowContents(Rect rect)
        {
            float side = StorageItemFilterPanel.Width(rect.width);
            filters.Draw(new Rect(0, 0, side, rect.height), rows.Select(row => row.Stock.Representative));
            float x = side + 12;
            float width = rect.width - x;
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(x, 0, width, 36), "MS_Outpost_Title".Translate(site.Label));
            Text.Font = GameFont.Small;
            float listWidth = width - 16;
            float count = Math.Min(110, listWidth * 0.15f);
            float controls = Math.Min(240, listWidth * 0.35f);
            float item = listWidth - count * 2 - controls;
            Widgets.Label(new Rect(x, 78, item, 32), "MS_UI_Item".Translate());
            // Vanilla centers a 90px numeric field between two 60px arrow groups.
            const float arrowGroupWidth = 60f;
            float fieldLeft = Mathf.Round(item + count + controls / 2f - 45f);
            var headerAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(new Rect(x + item, 78, count, 32), "MS_Outpost_Network".Translate());
            Widgets.Label(new Rect(x + fieldLeft - arrowGroupWidth, 78, arrowGroupWidth, 32), "MS_Outpost_Receive".Translate());
            Widgets.Label(new Rect(x + fieldLeft + 90f, 78, arrowGroupWidth, 32), "MS_Outpost_Send".Translate());
            Widgets.Label(new Rect(x + listWidth - count, 78, count, 32), "MS_Outpost_Stock".Translate());
            Text.Anchor = headerAnchor;
            const float buttonWidth = 160f, buttonHeight = 40f, buttonGap = 10f;
            float buttonY = rect.height - 55f;
            Rect viewport = new Rect(x, 110, width, buttonY - 110f - buttonGap);
            Widgets.BeginScrollView(viewport, ref scroll, new Rect(0, 0, listWidth, visible.Count * 32f));
            try
            {
                int first = Math.Max(0, (int)(scroll.y / 32));
                int last = Math.Min(visible.Count, (int)((scroll.y + viewport.height) / 32) + 1);
                for (int i = first; i < last; i++)
                {
                    DrawRow(new Rect(0, i * 32f, listWidth, 32), visible[i], i, item, count, controls);
                }
            }
            finally { Widgets.EndScrollView(); }
            float buttonX = x + (width - 2f * buttonWidth - buttonGap) / 2f;
            Rect confirm = new Rect(buttonX, buttonY, buttonWidth, buttonHeight);
            Rect cancel = new Rect(confirm.xMax + buttonGap, buttonY, buttonWidth, buttonHeight);
            if (Widgets.ButtonText(confirm, "Confirm".Translate())) Confirm();
            if (Widgets.ButtonText(cancel, "CancelButton".Translate())) Close();
        }

        private static void DrawRow(Rect rect, ExchangeRow row, int index, float item, float count, float controls)
        {
            if ((index & 1) == 1) Widgets.DrawLightHighlight(rect);
            // DrawTransferableInfo places its icon and label at the current GUI group's origin.
            Widgets.BeginGroup(rect);
            var previousAnchor = Text.Anchor;
            try
            {
                Rect info = new Rect(0, 0, item, rect.height);
                Rect networkCount = new Rect(info.xMax, 0, count, rect.height);
                Rect adjustment = new Rect(networkCount.xMax, 0, controls, rect.height);
                Rect outpostCount = new Rect(adjustment.xMax, 0, count, rect.height);
                drawInfo(row, info);
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(networkCount, row.Stock.Available.ToString());
                Widgets.Label(outpostCount, row.Stock.SupplyCount.ToString());
                Text.Anchor = TextAnchor.UpperLeft;
                adjust(adjustment, row, index, row.GetMinimumToTransfer(), row.GetMaximumToTransfer());
                row.Stock.SetChange(-(long)row.CountToTransfer);
            }
            finally
            {
                Text.Anchor = previousAnchor;
                Widgets.EndGroup();
            }
        }

        private void Confirm()
        {
            if (finished) return;
            finished = true;
            string message;
            if (!device.Ready()) message = StorageNetwork.StatusLabel(device.Network);
            else if (device.Network != network || site.Destroyed || site.Faction != Faction.OfPlayer ||
                ((IThingHolder)site).GetDirectlyHeldThings() != inventory) message = "MS_Outpost_Changed".Translate();
            else
            {
                try
                {
                    var failure = OutpostExchange.Transfer(network, inventory, rows.Select(row => row.Stock).ToList());
                    switch (failure)
                    {
                        case StorageFailure.None: message = null; break;
                        case StorageFailure.InsufficientCapacity: message = "MS_Outpost_Full".Translate(); break;
                        case StorageFailure.FilterRejected: message = "MS_Outpost_Rejected".Translate(); break;
                        case StorageFailure.NetworkUnavailable: message = StorageNetwork.StatusLabel(network); break;
                        default: message = "MS_Outpost_Changed".Translate(); break;
                    }
                }
                finally { notifySite(); }
            }
            Close();
            if (message != null) Find.WindowStack.Add(new Dialog_MessageBox(message));
        }

    }
}
