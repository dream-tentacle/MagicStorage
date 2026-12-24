using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace MagicStorage
{
    internal sealed class Dialog_UpdateNotice : Window
    {
        private static readonly Color Accent = new Color(.95f, .80f, .35f);
        private static readonly Color Caption = new Color(.67f, .70f, .73f);
        private readonly List<UpdateNoticeDef> history;
        private UpdateNoticeDef selected;
        private bool showHistory;
        private Vector2 scroll, historyScroll;

        public override Vector2 InitialSize => new Vector2(Mathf.Min(900f, UI.screenWidth), Mathf.Min(640f, UI.screenHeight));

        private Dialog_UpdateNotice(List<UpdateNoticeDef> history, UpdateNoticeDef initial, bool showHistory)
        {
            this.history = history;
            selected = initial;
            this.showHistory = showHistory;
            forcePause = true;
            absorbInputAroundWindow = true;
            doCloseX = true;
            closeOnAccept = true;
        }

        internal static void Open(List<UpdateNoticeDef> notices, bool showHistory = false)
        {
            if (notices.NullOrEmpty()) return;
            // Automatic notices open on the installed release. History is available on demand.
            var history = showHistory ? notices : UpdateNoticeUtility.AllNotices();
            Find.WindowStack.Add(new Dialog_UpdateNotice(history, notices[0], showHistory));
        }

        public override void DoWindowContents(Rect rect)
        {
            GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor;
            bool oldWrap = Text.WordWrap;
            Color oldColor = GUI.color;
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.WordWrap = true;
            try
            {
                Text.Font = GameFont.Medium;
                string title = UpdateNoticeUtility.OwnMod?.Name ?? "Magic Storage";
                float titleHeight = Text.CalcHeight(title, rect.width - 30f);
                Widgets.Label(new Rect(0f, 0f, rect.width - 30f, titleHeight), title);
                Text.Font = GameFont.Small;
                GUI.color = Caption;
                float subtitleHeight = Text.CalcHeight("MS_UpdateNotice_Title".Translate(), rect.width);
                Widgets.Label(new Rect(0f, titleHeight + 2f, rect.width, subtitleHeight), "MS_UpdateNotice_Title".Translate());
                GUI.color = Color.white;

                float top = titleHeight + subtitleHeight + 14f;
                float height = rect.height - top - 52f;
                if (height > 64f)
                {
                    float sidebar = showHistory ? Mathf.Min(186f, rect.width * .28f) : 0f;
                    if (showHistory) DrawHistory(new Rect(0f, top, sidebar, height));
                    float left = showHistory ? sidebar + 12f : 0f;
                    DrawRelease(new Rect(left, top, rect.width - left, height));
                }

                bool offerHistory = !showHistory && history.Count > 1;
                float buttonWidth = Mathf.Min(160f, (rect.width - 12f) / 2f);
                float x = (rect.width - buttonWidth) / 2f;
                if (offerHistory)
                {
                    x = rect.width / 2f + 6f;
                    if (Widgets.ButtonText(new Rect(x - buttonWidth - 12f, rect.height - 36f, buttonWidth, 36f),
                        "MS_UpdateNotice_History".Translate()))
                    {
                        showHistory = true;
                        scroll = Vector2.zero;
                    }
                }
                if (Widgets.ButtonText(new Rect(x, rect.height - 36f, buttonWidth, 36f),
                    "MS_UpdateNotice_Confirm".Translate())) Close();
            }
            finally
            {
                Text.Font = oldFont;
                Text.Anchor = oldAnchor;
                Text.WordWrap = oldWrap;
                GUI.color = oldColor;
            }
        }

        private void DrawHistory(Rect rect)
        {
            Widgets.DrawMenuSection(rect);
            Rect inner = rect.ContractedBy(8f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(inner.x + 8f, inner.y, inner.width - 8f, 30f), "MS_UpdateNotice_History".Translate());
            Widgets.DrawLineHorizontal(inner.x, inner.y + 34f, inner.width);
            const float rowHeight = 36f;
            var viewport = new Rect(inner.x, inner.y + 42f, inner.width, inner.height - 42f);
            var view = new Rect(0f, 0f, Mathf.Max(1f, viewport.width - 18f),
                Mathf.Max(viewport.height, history.Count * rowHeight));
            Widgets.BeginScrollView(viewport, ref historyScroll, view);
            try
            {
                for (int i = 0; i < history.Count; i++)
                {
                    UpdateNoticeDef notice = history[i];
                    var row = new Rect(0f, i * rowHeight, view.width, rowHeight - 2f);
                    if (selected == notice)
                    {
                        Widgets.DrawHighlightSelected(row);
                        Widgets.DrawBoxSolid(new Rect(0f, row.y + 4f, 3f, row.height - 8f), Accent);
                    }
                    else Widgets.DrawHighlightIfMouseover(row);
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(10f, row.y, row.width - 10f, row.height), notice.version);
                    if (row.width >= 136f && UpdateNoticeUtility.VersionsMatch(notice.version, UpdateNoticeUtility.CurrentVersion))
                    {
                        GUI.color = Accent;
                        Text.Anchor = TextAnchor.MiddleRight;
                        Widgets.Label(new Rect(row.xMax - 72f, row.y, 66f, row.height), "MS_UpdateNotice_Current".Translate());
                        GUI.color = Color.white;
                    }
                    if (Widgets.ButtonInvisible(row) && selected != notice)
                    {
                        selected = notice;
                        scroll = Vector2.zero;
                    }
                }
            }
            finally
            {
                Widgets.EndScrollView();
                Text.Anchor = TextAnchor.UpperLeft;
            }
        }

        private void DrawRelease(Rect rect)
        {
            Widgets.DrawMenuSection(rect);
            Rect inner = rect.ContractedBy(16f);
            Text.Font = GameFont.Medium;
            string title = "MS_UpdateNotice_Version".Translate(selected.version);
            float height = Text.CalcHeight(title, inner.width);
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, height), title);
            Widgets.DrawLineHorizontal(inner.x, inner.y + height + 6f, inner.width);
            Text.Font = GameFont.Small;
            var viewport = new Rect(inner.x, inner.y + height + 20f, inner.width, inner.height - height - 20f);
            if (viewport.height <= 0f) return;
            float width = Mathf.Max(1f, viewport.width - 20f);
            var view = new Rect(0f, 0f, width, Mathf.Max(viewport.height, DrawSections(width, false)));
            Widgets.BeginScrollView(viewport, ref scroll, view);
            try { DrawSections(width, true); }
            finally { Widgets.EndScrollView(); }
        }

        // Measure only the selected version, using the same layout for translated text.
        private float DrawSections(float width, bool draw)
        {
            float y = 0f;
            if (selected.sections.NullOrEmpty())
            {
                DrawEntries(selected.entries, ref y, width, draw);
                return y;
            }
            foreach (UpdateNoticeSection section in selected.sections)
            {
                if (section == null || section.entries.NullOrEmpty()) continue;
                if (y > 0f) y += 16f;
                if (!section.heading.NullOrEmpty())
                {
                    DrawText("<b>" + section.heading + "</b>", 0f, ref y, width, draw);
                    y += 6f;
                }
                DrawEntries(section.entries, ref y, width, draw);
            }
            return y;
        }

        private static void DrawEntries(List<string> entries, ref float y, float width, bool draw)
        {
            if (entries.NullOrEmpty()) return;
            const float indent = 18f;
            bool first = true;
            foreach (string entry in entries)
            {
                if (entry.NullOrEmpty()) continue;
                if (!first) y += 10f;
                if (draw) Widgets.Label(new Rect(0f, y, indent, Text.LineHeight), "•");
                DrawText(entry, indent, ref y, Mathf.Max(1f, width - indent), draw);
                first = false;
            }
        }

        private static void DrawText(string text, float x, ref float y, float width, bool draw)
        {
            float height = Text.CalcHeight(text, width);
            if (draw) Widgets.Label(new Rect(x, y, width, height), text);
            y += height;
        }
    }
}
