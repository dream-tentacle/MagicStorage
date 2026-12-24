using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace MagicStorage
{
    // Independent trade-style UI. Only vanilla data rules and generic widgets are reused.
    [StaticConstructorOnStartup]
    public sealed class Dialog_StorageInventory : Window
    {
        private static readonly Texture2D DirectionArrow = ContentFinder<Texture2D>.Get("UI/Widgets/TradeArrow");
        private static readonly ConditionalWeakTable<Building_StorageCore, Dictionary<object, StorageInventoryFilterMode>> FilterModesByCore =
            new ConditionalWeakTable<Building_StorageCore, Dictionary<object, StorageInventoryFilterMode>>();
        private readonly Building_StorageCore core;
        private readonly QuickSearchWidget search = new QuickSearchWidget();
        private StorageNetwork network;
        private long revision = -1;
        private readonly List<Thing> invalidStored = new List<Thing>();
        private readonly HashSet<Thing> groupingFailures = new HashSet<Thing>(new StorageInventory.StackIdentity());
        private List<StorageItemRow> rows = new List<StorageItemRow>();
        private List<StorageInventoryEntry> entries = new List<StorageInventoryEntry>();
        private List<StorageInventoryEntry> visible = new List<StorageInventoryEntry>();
        private TransferableSorterDef primary = TransferableSorterDefOf.Category;
        private TransferableSorterDef secondary = TransferableSorterDefOf.MarketValue;
        private readonly StorageItemFilterPanel filters;
        private Vector2 scroll;
        private bool forbid;
        private string feedback = "";
        private float installColumnWidth;
        private const float RowHeight = 30f;
        private const float QuantityWidth = 240f;
        private const float InstallButtonWidth = 50f;
        public override Vector2 InitialSize => new Vector2(Math.Min(1340f, UI.screenWidth), UI.screenHeight);
        public override QuickSearchWidget CommonSearchWidget => search;

        public Dialog_StorageInventory(Building_StorageCore core)
        {
            this.core = core;
            filters = new StorageItemFilterPanel(core.Map, search, ApplyFilter, () => Refresh(true));
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            soundAppear = SoundDefOf.CommsWindow_Open;
            soundClose = SoundDefOf.CommsWindow_Close;
        }

        public override void PostOpen()
        {
            base.PostOpen();
            if (FilterModesByCore.TryGetValue(core, out var modes)) filters.RestoreModes(modes);
            Refresh();
        }

        public override void PostClose()
        {
            filters.SaveModes(FilterModesByCore.GetOrCreateValue(core));
            base.PostClose();
        }

        public override void Notify_CommonSearchChanged() { ApplyFilter(); }

        protected override Rect QuickSearchWidgetRect(Rect winRect, Rect inRect)
        {
            return new Rect(inRect.x + 8f, inRect.y + 8f, StorageItemFilterPanel.Width(inRect.width) - 56f, 24f);
        }

        private void Refresh(bool preserveSelections = false)
        {
            var selectedStacks = new Dictionary<Thing, long>();
            if (preserveSelections && network != null)
                foreach (var row in rows)
                {
                    long remaining = row.Requested;
                    foreach (Thing item in row.Stacks)
                    {
                        long count = Math.Min(remaining, StorageMaterialSources.Available(network, item));
                        selectedStacks[item] = count;
                        remaining -= count;
                    }
                }
            if (core.Spawned) core.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            network = core.Network;
            revision = network?.Revision ?? -1;
            invalidStored.Clear();
            groupingFailures.Clear();
            rows = StorageWithdrawal.Snapshot(network, (left, right) =>
                filters.CanGroup(left, right), invalidStored, groupingFailures);
            if (preserveSelections)
                foreach (var row in rows)
                    row.SetRequested(row.Stacks.Sum(item => selectedStacks.TryGetValue(item, out long count) ? count : 0L));
            entries = rows.Select(row => new StorageInventoryEntry(row)).ToList();
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            visible = entries.Where(entry => search.filter.Matches(entry.Label) &&
                filters.Allows(entry.Row.Representative))
                .OrderBy(entry => entry, primary.Comparer)
                .ThenBy(entry => entry, secondary.Comparer)
                .ThenBy(entry => TransferableUIUtility.DefaultListOrderPriority(entry.ThingDef))
                .ThenBy(entry => entry.ThingDef.label)
                .ThenBy(entry => entry.AnyThing.TryGetQuality(out var quality) ? (int)quality : -1)
                .ThenBy(entry => entry.AnyThing.HitPoints).ToList();
            installColumnWidth = visible.Any(entry => CanInstallFromUnit(entry.Row)) ? InstallButtonWidth : 0f;
            search.noResultsMatched = visible.Count == 0;
            scroll = Vector2.zero;
        }

        private void ChooseSorter(bool first)
        {
            var options = new List<FloatMenuOption>();
            foreach (var def in DefDatabase<TransferableSorterDef>.AllDefsListForReading)
            {
                var selected = def;
                options.Add(new FloatMenuOption(def.LabelCap, () =>
                {
                    if (first) primary = selected; else secondary = selected;
                    ApplyFilter();
                }));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        public override void DoWindowContents(Rect rect)
        {
            if (!core.Spawned || core.Destroyed || core.Faction != Faction.OfPlayer) { Close(); return; }
            if (network != core.Network || revision != (core.Network?.Revision ?? -1))
            { Refresh(); feedback = "MS_UI_Refreshed".Translate(); }
            GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor;
            bool oldWrap = Text.WordWrap;
            Color oldColor = GUI.color;
            try
            {
                Text.Font = GameFont.Small;
                float sidebarWidth = StorageItemFilterPanel.Width(rect.width);
                filters.Draw(new Rect(0f, 0f, sidebarWidth, rect.height));
                Rect inventory = new Rect(sidebarWidth + 16f, 0f, rect.width - sidebarWidth - 16f, rect.height);
                Widgets.BeginGroup(inventory);
                try
                {
                    Rect local = inventory.AtZero();
                    DrawHeader(local);
                    DrawList(new Rect(0f, 88f, local.width, Math.Max(0f, local.height - 218f)));
                    DrawFooter(local);
                }
                finally { Widgets.EndGroup(); }
            }
            finally { Text.Font = oldFont; Text.Anchor = oldAnchor; Text.WordWrap = oldWrap; GUI.color = oldColor; }
        }

        private void DrawHeader(Rect rect)
        {
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(0, 0, 60, 27), "SortBy".Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonText(new Rect(70, 0, 130, 27), primary.LabelCap.ToString().Truncate(128))) ChooseSorter(true);
            if (Widgets.ButtonText(new Rect(210, 0, 130, 27), secondary.LabelCap.ToString().Truncate(128))) ChooseSorter(false);
            float modWidth = Math.Min(190f, Math.Max(110f, rect.width - 560f));
            var modRect = new Rect(350f, 0f, modWidth, 27f);
            filters.DrawSourceButton(modRect, entries.Select(entry => entry.Row.Representative));
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.UpperRight;
            float titleX = modRect.xMax + 10f;
            float titleWidth = Math.Max(0f, rect.width - titleX);
            Widgets.Label(new Rect(titleX, 0, titleWidth, 30), "MS_UI_Title".Translate().ToString().Truncate(titleWidth));
            Text.Font = GameFont.Small;
            float capacityX = 0f;
            int issueCount = invalidStored.Count + groupingFailures.Count;
            if (issueCount > 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                var issues = new Rect(0, 29, Math.Min(200f, rect.width * 0.36f), 27);
                string caption = "MS_Issues_Open".Translate(issueCount);
                if (Widgets.ButtonText(issues, "<color=#FFB080>" + caption + "</color>"))
                    Find.WindowStack.Add(new Dialog_StorageIssues(core, network, invalidStored, groupingFailures,
                        forbid, OnIssuesHandled));
                capacityX = issues.xMax + 8f;
            }
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(new Rect(capacityX, 29, rect.width - capacityX, 27), "MS_UI_Capacity".Translate(network?.UnitCount ?? 0, network?.UsedSlots ?? 0, network?.SlotCapacity ?? 0));
            float selectedX = rect.width - 16f - 175f;
            float quantityX = selectedX - QuantityWidth - installColumnWidth;
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(80, 59, Math.Max(0, quantityX - 175 - 80), 26), "MS_UI_Item".Translate());
            Widgets.Label(new Rect(quantityX - 175, 59, 75, 26), "MS_UI_Total".Translate());
            Widgets.Label(new Rect(quantityX - 100, 59, 100, 26), "MS_UI_Available".Translate());
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(new Rect(quantityX, 59, QuantityWidth, 26), "MS_UI_NegativeWithdraw".Translate());
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(new Rect(selectedX, 59, 95, 26), "MS_UI_SelectedColumn".Translate());
            Widgets.Label(new Rect(selectedX + 100, 59, 75, 26), "MS_UI_Remaining".Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            Widgets.DrawLineHorizontal(0, 86, rect.width - 16);
        }

        private void OnIssuesHandled(string result)
        {
            if (!core.Spawned || core.Faction != Faction.OfPlayer) return;
            Refresh(true);
            feedback = result;
        }

        private void DrawList(Rect viewport)
        {
            Rect content = new Rect(0, 0, viewport.width - 16, 6 + visible.Count * RowHeight);
            Widgets.BeginScrollView(viewport, ref scroll, content);
            try
            {
                int first = Math.Max(0, (int)((scroll.y - 6) / RowHeight));
                int last = Math.Min(visible.Count, (int)((scroll.y + viewport.height) / RowHeight) + 1);
                for (int i = first; i < last; i++) DrawRow(new Rect(0, 6 + i * RowHeight, content.width, RowHeight), visible[i], i);
                if (visible.Count == 0) Widgets.Label(new Rect(12, 12, content.width - 24, 40), "MS_UI_Empty".Translate());
            }
            finally { Widgets.EndScrollView(); }
        }

        private void DrawRow(Rect rect, StorageInventoryEntry entry, int index)
        {
            if ((index & 1) == 1) Widgets.DrawLightHighlight(rect);
            Widgets.BeginGroup(rect);
            try
            {
                StorageItemRow row = entry.Row;
                float selectedX = rect.width - 175f;
                float quantityX = selectedX - QuantityWidth - installColumnWidth;
                float infoWidth = quantityX - 175f;
                Rect info = new Rect(0, 0, infoWidth, RowHeight);
                Widgets.DrawHighlightIfMouseover(info);
                Widgets.ThingIcon(new Rect(0, 0, 27, 27), entry.AnyThing);
                Widgets.InfoCardButton(40, 0, entry.AnyThing);
                Text.Anchor = TextAnchor.MiddleLeft;
                Text.WordWrap = false;
                Widgets.Label(new Rect(80, 0, Math.Max(0, infoWidth - 80), RowHeight), entry.LabelCap);
                Text.WordWrap = true;
                TooltipHandler.TipRegion(info, new TipSignal(entry.Description, row.Representative.thingIDNumber));
                DrawCount(new Rect(infoWidth, 0, 75, RowHeight), row.Total, "MS_UI_TotalTip".Translate(), false);
                DrawCount(new Rect(infoWidth + 75, 0, 100, RowHeight), row.Available, "MS_UI_AvailableTip".Translate(), false);
                DrawQuantity(new Rect(quantityX, 0, QuantityWidth, RowHeight), row);
                DrawCount(new Rect(selectedX, 0, 100, RowHeight), row.Requested, "MS_UI_SelectedTip".Translate(), true);
                DrawCount(new Rect(rect.width - 75, 0, 75, RowHeight), row.Total - row.Requested, "MS_UI_RemainingTip".Translate(), true);
            }
            finally { Text.Anchor = TextAnchor.UpperLeft; Widgets.EndGroup(); }
        }

        private static void DrawCount(Rect rect, long count, string tip, bool right)
        {
            Widgets.DrawHighlightIfMouseover(rect);
            Text.Anchor = right ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            Rect label = rect; label.xMin += 5; label.xMax -= 5;
            Widgets.Label(label, count.ToString());
            TooltipHandler.TipRegion(rect, tip + "\n" + count);
            Text.Anchor = TextAnchor.UpperLeft;
        }

        private void DrawQuantity(Rect rect, StorageItemRow row)
        {
            Rect amount = new Rect(rect.center.x - 45, rect.center.y - 12.5f, 90, 25).Rounded();
            bool interactive = core.CanWork && row.Available > 0;
            if (interactive)
            {
                Rect field = amount.ContractedBy(2); field.xMin += 16; field.xMax -= 15;
                GUI.SetNextControlName("MS_Withdraw_" + row.Representative.thingIDNumber);
                string next = Widgets.TextField(field, row.Buffer);
                if (next != row.Buffer) row.EditRequested(next);
            }
            else
            {
                GUI.color = row.Requested == 0 ? new Color(0.5f, 0.5f, 0.5f) : Color.white;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(amount, (-row.Requested).ToString());
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
            }
            int step = GenUI.CurrentAdjustmentMultiplier();
            bool single = row.Available == 1;
            if (interactive && row.Requested > 0)
            {
                Rect left = new Rect(amount.x - (single ? 60 : 30), rect.y, single ? 60 : 30, rect.height);
                StorageQuantityDrag.ButtonText(left, "<", row.Representative.thingIDNumber,
                    () => { row.SetRequested(row.Requested - step); SoundDefOf.Tick_High.PlayOneShotOnCamera(); });
                if (!single) StorageQuantityDrag.ButtonText(new Rect(amount.x - 60, rect.y, 30, rect.height), "<<", row.Representative.thingIDNumber,
                    () => { row.SetRequested(0); SoundDefOf.Tick_High.PlayOneShotOnCamera(); });
            }
            if (interactive && row.Requested < row.Available)
            {
                StorageQuantityDrag.ButtonText(new Rect(amount.xMax, rect.y, single ? 60 : 30, rect.height), ">", row.Representative.thingIDNumber,
                    () => { row.SetRequested(row.Requested + Math.Min(step, row.Available - row.Requested)); SoundDefOf.Tick_Low.PlayOneShotOnCamera(); });
                if (!single) StorageQuantityDrag.ButtonText(new Rect(amount.xMax + 30, rect.y, 30, rect.height), ">>", row.Representative.thingIDNumber,
                    () => { row.SetRequested(row.Available); SoundDefOf.Tick_Low.PlayOneShotOnCamera(); });
            }
            if (row.Requested != 0)
                GUI.DrawTexture(new Rect(amount.center.x - DirectionArrow.width / 2f, amount.center.y - DirectionArrow.height / 2f,
                    DirectionArrow.width, DirectionArrow.height), DirectionArrow);
            TooltipHandler.TipRegion(rect, "MS_UI_QuantityTip".Translate());
            if (CanInstallFromUnit(row))
            {
                Rect install = new Rect(amount.xMax + 64f, rect.y + 2f, InstallButtonWidth, rect.height - 4f);
                if (Widgets.ButtonText(install, "CommandInstall".Translate(), active: interactive)) BeginInstall(row);
            }
        }

        private static bool CanInstallFromUnit(StorageItemRow row) =>
            !row.Representative.Spawned && Designator_InstallFromStorage.CanInstall(row.Representative);

        private void BeginInstall(StorageItemRow row)
        {
            Thing item = row.Stacks.FirstOrDefault(stack =>
                Designator_InstallFromStorage.CanInstall(stack) && network.AvailableToWithdraw(stack) > 0);
            if (!(item is MinifiedThing minified))
            {
                feedback = "MS_UI_InstallUnavailable".Translate();
                SoundDefOf.ClickReject.PlayOneShotOnCamera();
                return;
            }

            var designator = new Designator_InstallFromStorage(core, network, minified);
            Close();
            Find.DesignatorManager.Select(designator);
        }

        private void DrawFooter(Rect rect)
        {
            long selected = rows.Sum(row => row.Requested);
            float y = rect.height - 126;
            Widgets.Label(new Rect(0, y, rect.width - 295, 26), "MS_UI_Selected".Translate(rows.Count(row => row.Requested > 0), selected));
            Widgets.CheckboxLabeled(new Rect(rect.width - 285, y, 285, 26), "MS_UI_Forbid".Translate(), ref forbid);
            TooltipHandler.TipRegion(new Rect(rect.width - 285, y, 285, 26), "MS_UI_ForbidTip".Translate());
            string status = !core.CanWork ? StorageNetwork.StatusLabel(network) : feedback.Length > 0 ? feedback : "MS_UI_Hint".Translate().ToString();
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(0, y + 28, rect.width, 37), status);
            Text.Font = GameFont.Small;
            float buttonWidth = Math.Min(160f, (rect.width - 30f) / 4f);
            float buttonStart = (rect.width - buttonWidth * 4f - 30f) / 2f;
            Rect accept = new Rect(buttonStart + buttonWidth + 10f, rect.height - 55, buttonWidth, 40);
            if (Widgets.ButtonText(new Rect(buttonStart, accept.y, buttonWidth, 40), "ResetButton".Translate()))
            {
                foreach (var row in rows) row.SetRequested(0);
                feedback = ""; ApplyFilter(); GUI.FocusControl(null); SoundDefOf.Tick_Low.PlayOneShotOnCamera();
            }
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && core.CanWork;
            bool confirm;
            try { confirm = Widgets.ButtonText(accept, "MS_UI_Withdraw".Translate()); }
            finally { GUI.enabled = enabled; }
            if (confirm)
            {
                if (selected == 0) Close();
                else
                {
                    var result = StorageWithdrawal.Execute(core, network, rows, forbid);
                    if (result.Withdrawn > result.Pending) core.GetComp<CompStorageGuide>()?.Complete(5);
                    string message = "MS_UI_Result".Translate(result.Withdrawn - result.Pending, result.Pending, result.Requested - result.Withdrawn);
                    if (result.Withdrawn == result.Requested)
                    {
                        if (result.Pending > 0) Messages.Message(message, core, MessageTypeDefOf.NeutralEvent, false);
                        SoundDefOf.ExecuteTrade.PlayOneShotOnCamera();
                        Close(false);
                    }
                    else { Refresh(); feedback = message; SoundDefOf.ClickReject.PlayOneShotOnCamera(); }
                }
                Event.current.Use();
            }
            if (Widgets.ButtonText(new Rect(accept.xMax + 10f, accept.y, buttonWidth, 40), "CancelButton".Translate()))
            { Close(); Event.current.Use(); }
            GUI.enabled = enabled && core.CanWork && visible.Count > 0;
            try
            {
                if (Widgets.ButtonText(new Rect(accept.xMax + buttonWidth + 20f, accept.y, buttonWidth, 40),
                    "MS_UI_SelectAllCurrent".Translate()))
                {
                    foreach (var entry in visible) entry.Row.SetRequested(entry.Row.Available);
                    GUI.FocusControl(null);
                    SoundDefOf.Tick_Low.PlayOneShotOnCamera();
                }
            }
            finally { GUI.enabled = enabled; }
        }
    }
}
