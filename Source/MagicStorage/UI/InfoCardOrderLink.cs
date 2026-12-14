using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using AddStatus = MagicStorage.CraftingRecipeCatalog.AddStatus;
using Link = Verse.Dialog_InfoCard.Hyperlink;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class InfoCardOrderLink
    {
        // Negative indices never select a stat. Ordinary Def links use -1.
        private const int OrderIndex = -0x4D53;
        private static readonly ThingDef Core = DefDatabase<ThingDef>.GetNamed("MS_StorageCore");
        private static readonly FieldInfo Links = AccessTools.Field(typeof(StatDrawEntry), "hyperlinks");
        private static readonly FieldInfo CardDef = AccessTools.Field(typeof(Dialog_InfoCard), "def");
        private static readonly FieldInfo CardThing = AccessTools.Field(typeof(Dialog_InfoCard), "thing");
        private static readonly FieldInfo CardStuff = AccessTools.Field(typeof(Dialog_InfoCard), "stuff");
        private static OrderRow drawing;

        static InfoCardOrderLink()
        {
            var harmony = new Harmony("mjcg.magicstorage.infocard");
            harmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.HyperlinkWithIcon)),
                prefix: new HarmonyMethod(typeof(InfoCardOrderLink), nameof(DrawLink)));
            foreach (Type type in new[] { typeof(Def), typeof(Thing) })
                harmony.Patch(AccessTools.Method(typeof(StatsReportUtility), "DescriptionEntry", new[] { type }),
                    postfix: new HarmonyMethod(typeof(InfoCardOrderLink), nameof(AppendOrder)));
        }

        private static void AppendOrder(object __0, StatDrawEntry __result)
        {
            var thing = __0 as Thing;
            Def entry = thing?.def ?? (__0 as Def);
            if (__result == null || (!(entry is RecipeDef) && !(entry is ThingDef item && item.category == ThingCategory.Item))) return;
            // Wrap this report's links only. Never change a shared Def or Auto links' list.
            var original = (IEnumerable<Link>)Links.GetValue(__result);
            Links.SetValue(__result, WithOrder(original, entry, thing));
        }

        private static IEnumerable<Link> WithOrder(IEnumerable<Link> original, Def entry, Thing thing)
        {
            if (original != null)
                foreach (var link in original) yield return link;

            var card = Find.WindowStack.WindowOfType<Dialog_InfoCard>();
            if (card == null || Current.Game == null || (entry is ThingDef item && Find.HiddenItemsManager.Hidden(item))) yield break;
            var viewed = CardThing.GetValue(card) as Thing;
            if (viewed is MinifiedThing minified) viewed = minified.InnerThing;
            if (viewed != thing || (thing == null && CardDef.GetValue(card) != entry)) yield break;
            var stuff = thing == null ? CardStuff.GetValue(card) as ThingDef : thing.Stuff;
            var status = CraftingOrderLinks.Resolve(entry, stuff, out var recipe, out var table);
            if (status == AddStatus.Unsupported) yield break;
            var map = thing?.MapHeld ?? Find.CurrentMap;
            var previous = drawing;
            // DrawStatsWorker draws each link inside its foreach. Limit the marker to this one iteration.
            drawing = new OrderRow(card, map, entry, stuff, status, recipe, table);
            try { yield return new Link(Core, OrderIndex); }
            finally { drawing = previous; }
        }

        private static bool DrawLink(Rect __0, Link __1)
        {
            if (__1.selectedStatIndex != OrderIndex || __1.def != Core || drawing == null) return true;
            drawing.Draw(__0);
            return false;
        }

        private sealed class OrderRow
        {
            private readonly Dialog_InfoCard card;
            private readonly Map map;
            private readonly Def entry;
            private readonly ThingDef stuff;
            private readonly string label, suffix, tip;
            private readonly bool enabled;

            internal OrderRow(Dialog_InfoCard card, Map map, Def entry, ThingDef stuff, AddStatus status,
                RecipeDef recipe, ThingDef table)
            {
                this.card = card;
                this.map = map;
                this.entry = entry;
                this.stuff = stuff;
                label = "MS_WikiAddOrder".Translate();
                string reason;
                if (status == AddStatus.Material)
                {
                    reason = "Material";
                    tip = "MS_InfoOrder_MaterialTip".Translate(stuff.LabelCap);
                }
                else if (status == AddStatus.Unavailable || status == AddStatus.Research)
                {
                    var missing = status == AddStatus.Research
                        ? table.researchPrerequisites?.FirstOrDefault(p => !p.IsFinished)
                        : recipe.researchPrerequisite?.IsFinished == false ? recipe.researchPrerequisite
                        : recipe.researchPrerequisites?.FirstOrDefault(p => !p.IsFinished);
                    reason = missing == null ? "Unavailable" : "Research";
                    tip = missing == null ? "MS_InfoOrder_UnavailableTip".Translate()
                        : "MS_InfoOrder_ResearchTip".Translate(missing.LabelCap);
                }
                else if (status == AddStatus.Locked)
                {
                    reason = "Locked";
                    tip = "MS_InfoOrder_LockedTip".Translate(table.LabelCap);
                }
                else if (!CraftingOrderLinks.HasCore(map))
                {
                    reason = "NoCore";
                    tip = "MS_InfoOrder_NoCoreTip".Translate();
                }
                else
                {
                    enabled = true;
                    tip = "MS_InfoOrder_AddTip".Translate(CraftingRecipeCatalog.Label(recipe));
                    return;
                }
                suffix = "MS_InfoOrder_Blocked".Translate("", ("MS_InfoOrder_" + reason).Translate());
            }

            internal void Draw(Rect rect)
            {
                var color = GUI.color;
                var anchor = Text.Anchor;
                try
                {
                    GUI.color = enabled ? Widgets.NormalOptionColor : Color.gray;
                    float size = Math.Min(24f, rect.height);
                    Widgets.DefIcon(new Rect(rect.x, rect.y, size, size), Core);
                    var text = rect;
                    text.xMin += size + 6f;
                    Text.Anchor = TextAnchor.MiddleLeft;
                    // Preserve the reason when a UI mod narrows the description column.
                    float room = text.width - (enabled ? 0f : Text.CalcSize(suffix).x);
                    if (text.width > 0f)
                        Widgets.Label(text, room > 0f ? label.Truncate(room) + suffix : suffix.Truncate(text.width));
                }
                finally { Text.Anchor = anchor; GUI.color = color; }
                TooltipHandler.TipRegion(rect, tip);
                if (enabled && Widgets.ButtonInvisible(rect))
                    CraftingOrderLinks.Add(map, entry, stuff, () => card.Close());
            }
        }
    }
}
