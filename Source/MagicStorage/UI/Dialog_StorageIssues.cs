using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace MagicStorage
{
    internal sealed class Dialog_StorageIssues : Window
    {
        private sealed class Row
        {
            internal readonly StorageIssueCleanup Candidate;
            internal readonly string Name, Reason, Details, Location;
            internal readonly bool Eligible;
            internal bool Selected;

            internal Row(StorageIssueCleanup candidate)
            {
                Candidate = candidate;
                Eligible = candidate.BlockedKey == null;
                Thing item = candidate.Item;
                Building_StorageUnit unit = candidate.Unit;
                // Never ask a damaged thing for its label, icon, stats or description.
                string defName = item.def?.defName ?? "?";
                Name = (item.def?.label ?? defName) + "  #" + item.thingIDNumber +
                    (candidate.Count == 1 ? "" : "  ×" + Math.Max(0, candidate.Count));
                Details = defName + "  ·  " + (item.def?.modContentPack?.Name ?? "?");
                Location = unit == null ? "?" : "MS_Issues_Location".Translate(unit.Map?.Parent?.Label ?? "?",
                    unit.thingIDNumber, unit.Position.x, unit.Position.z).ToString();
                string reason = candidate.WithdrawOnly ? "MS_Issues_Grouping" : candidate.Risk == StorageIssueRisk.Empty
                    ? (item is Corpse ? "MS_Issues_EmptyCorpse" : "MS_Issues_EmptyPackage")
                    : item is Corpse ? "MS_Issues_InvalidCorpse" :
                        item is MinifiedThing ? "MS_Issues_InvalidPackage" : "MS_Issues_InvalidItem";
                Reason = reason.Translate();
                if (!Eligible) Reason = candidate.BlockedKey.Translate() + " · " + Reason;
            }
        }

        private const float RowHeight = 62f;
        private readonly Building_StorageCore core;
        private readonly List<Row> rows;
        private readonly int eligibleCount;
        private readonly bool forbid;
        private readonly Action<string> onHandled;
        private Vector2 scroll;
        public override Vector2 InitialSize => new Vector2(Math.Min(UI.screenWidth, 880f), Math.Min(UI.screenHeight, 640f));

        internal Dialog_StorageIssues(Building_StorageCore core, StorageNetwork network, IEnumerable<Thing> items,
            ISet<Thing> groupingFailures, bool forbid, Action<string> onHandled)
        {
            this.core = core;
            this.forbid = forbid;
            this.onHandled = onHandled;
            rows = StorageIssueCleanup.Preview(core, network, items, groupingFailures).Select(candidate => new Row(candidate))
                .OrderByDescending(row => row.Eligible).ThenBy(row => row.Candidate.Risk)
                .ThenBy(row => row.Candidate.Item.def?.defName)
                .ThenBy(row => row.Candidate.Item.thingIDNumber).ToList();
            eligibleCount = rows.Count(row => row.Eligible);
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            doCloseX = true;
        }

        public override void DoWindowContents(Rect rect)
        {
            if (!core.Spawned || core.Faction != Faction.OfPlayer) { Close(); return; }
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0, 0, rect.width - 36, 34), "MS_Issues_Title".Translate());
            Text.Font = GameFont.Small;
            string hint = "MS_Issues_Hint".Translate();
            float hintHeight = Text.CalcHeight(hint, rect.width);
            Widgets.Label(new Rect(0, 40, rect.width, hintHeight), hint);
            float top = 54f + hintHeight;
            Rect view = new Rect(0, top, rect.width, Math.Max(1f, rect.height - top - 58f));
            Rect content = new Rect(0, 0, view.width - 18f, rows.Count * RowHeight);
            Widgets.BeginScrollView(view, ref scroll, content);
            try
            {
                int first = Math.Max(0, (int)(scroll.y / RowHeight));
                int end = Math.Min(rows.Count, (int)((scroll.y + view.height) / RowHeight) + 1);
                for (int i = first; i < end; i++)
                    DrawRow(new Rect(0, i * RowHeight, content.width, RowHeight), rows[i], i);
            }
            finally { Widgets.EndScrollView(); }

            int selected = rows.Count(row => row.Selected);
            int removable = rows.Count(row => row.Selected && !row.Candidate.WithdrawOnly);
            bool all = selected == eligibleCount && selected > 0;
            float y = rect.height - 40f;
            float width = (rect.width - 36f) / 4f;
            if (Widgets.ButtonText(new Rect(0, y, width, 40),
                (all ? "MS_Issues_ClearSelection" : "MS_Issues_SelectAll").Translate(), active: eligibleCount > 0))
                foreach (Row row in rows) row.Selected = !all && row.Eligible;
            var withdraw = new Rect(width + 12f, y, width, 40);
            TooltipHandler.TipRegion(withdraw, "MS_Issues_WithdrawTip".Translate());
            if (Widgets.ButtonText(withdraw, "MS_Issues_Withdraw".Translate(selected), active: selected > 0))
                WithdrawSelected();
            if (Widgets.ButtonText(new Rect(rect.width - width * 2f - 12f, y, width, 40),
                "MS_Issues_Remove".Translate(removable), active: removable > 0))
                ConfirmRemoval();
            if (Widgets.ButtonText(new Rect(rect.width - width, y, width, 40), "MS_UI_Close".Translate())) Close();
        }

        private static void DrawRow(Rect rect, Row row, int index)
        {
            if ((index & 1) == 0) Widgets.DrawLightHighlight(rect);
            if (row.Eligible) Widgets.DrawHighlightIfMouseover(rect);
            float left = rect.width * 0.54f;
            float right = rect.width - left - 44f;
            Widgets.Label(new Rect(8, rect.y + 5, left - 16, 26), row.Name.Truncate(left - 16));
            Widgets.Label(new Rect(left, rect.y + 5, right, 26), row.Reason.Truncate(right));
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(8, rect.y + 33, left - 16, 24), row.Details.Truncate(left - 16));
            Widgets.Label(new Rect(left, rect.y + 33, right, 24), row.Location.Truncate(right));
            Text.Font = GameFont.Small;
            Widgets.CheckboxLabeled(rect.ContractedBy(6f), "", ref row.Selected, disabled: !row.Eligible);
            TooltipHandler.TipRegion(rect, row.Name + "\n" + row.Details + "\n" + row.Reason + "\n" + row.Location);
        }

        private void WithdrawSelected()
        {
            if (core.Spawned) core.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
            int withdrawn = 0;
            var skipped = new List<string>();
            foreach (var row in rows)
            {
                if (!row.Selected || !row.Eligible) continue;
                string reason = row.Candidate.TryWithdraw(forbid);
                if (reason == null) withdrawn++;
                else skipped.Add(reason);
            }
            string result = "MS_Issues_WithdrawResult".Translate(withdrawn, skipped.Count);
            if (withdrawn > 0)
            {
                Close();
                onHandled(result);
            }
            if (skipped.Count > 0)
            {
                var lines = new List<string> { result, "" };
                foreach (var group in skipped.GroupBy(reason => reason))
                    lines.Add("• " + group.Key.Translate(group.Count()));
                Find.WindowStack.Add(new Dialog_MessageBox(string.Join("\n", lines), title: "MS_Issues_Title".Translate()));
            }
        }

        private void ConfirmRemoval()
        {
            var selected = rows.Where(row => row.Selected && row.Eligible && !row.Candidate.WithdrawOnly)
                .Select(row => row.Candidate).ToList();
            if (selected.Count == 0) return;
            long total = selected.Sum(candidate => (long)Math.Max(0, candidate.Count));
            var lines = new List<string> { "MS_Issues_Confirm".Translate(selected.Count, total), "" };
            foreach (var group in selected.GroupBy(candidate => candidate.Risk))
            {
                string key = group.Key == StorageIssueRisk.Empty ? "MS_Issues_RiskEmpty" :
                    group.Key == StorageIssueRisk.Pawn ? "MS_Issues_RiskPawn" :
                    group.Key == StorageIssueRisk.Package ? "MS_Issues_RiskPackage" : "MS_Issues_RiskUnknown";
                lines.Add("• " + key.Translate(group.Count()));
            }
            lines.Add("");
            lines.Add("MS_Issues_RiskWarning".Translate());
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(string.Join("\n", lines), () =>
            {
                if (core.Spawned) core.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
                int removed = 0;
                foreach (var candidate in selected)
                    if (candidate.TryRemove()) removed++;
                Close();
                onHandled("MS_Issues_Result".Translate(removed, selected.Count - removed));
            }, destructive: true, title: "MS_Issues_Title".Translate()));
        }
    }
}
