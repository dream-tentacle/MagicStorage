using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using AddStatus = MagicStorage.CraftingRecipeCatalog.AddStatus;

namespace MagicStorage
{
    internal static class CraftingOrderLinks
    {
        private static ILookup<ThingDef, RecipeDef> recipesByProduct;

        internal static bool HasCore(Map map) => map != null &&
            map.GetComponent<MapComponent_StorageNetworks>().StorageCores.Any(IsPlayerCore);

        private static bool IsPlayerCore(Building_StorageCore core) =>
            core.Spawned && core.Faction == Faction.OfPlayer;

        internal static AddStatus Resolve(Def entry, ThingDef stuff, out RecipeDef recipe, out ThingDef table)
        {
            recipe = entry as RecipeDef;
            table = null;
            if (recipe != null) return CraftingRecipeCatalog.CheckAdd(recipe, out table);
            if (!(entry is ThingDef item)) return AddStatus.Unsupported;

            // Cache only the product index. Research and table unlocks can change during play.
            if (recipesByProduct == null)
                recipesByProduct = DefDatabase<RecipeDef>.AllDefsListForReading
                    .Where(r => !r.products.NullOrEmpty() && CraftingRecipeCatalog.Supports(r))
                    .OrderBy(r => r.defName, StringComparer.Ordinal)
                    .SelectMany(r => r.products.Select((product, index) => new { product.thingDef, recipe = r, index }))
                    .OrderBy(p => p.index != 0)
                    .ToLookup(p => p.thingDef, p => p.recipe);

            // Prefer a usable recipe, otherwise explain the closest matching alternative.
            var best = AddStatus.Unsupported;
            foreach (var candidate in recipesByProduct[item])
            {
                ThingDef source = null;
                var status = stuff != null && !AllowsStuff(candidate, stuff)
                    ? AddStatus.Material : CraftingRecipeCatalog.CheckAdd(candidate, out source);
                if (status <= best) continue;
                best = status;
                recipe = candidate;
                table = source;
                if (best == AddStatus.Ready) break;
            }
            return best;
        }

        private static bool AllowsStuff(RecipeDef recipe, ThingDef stuff)
        {
            if (!recipe.productHasIngredientStuff || recipe.ingredients.NullOrEmpty()) return false;
            var ingredient = recipe.ingredients[0];
            return ingredient.filter.Allows(stuff) &&
                (ingredient.IsFixedIngredient || recipe.fixedIngredientFilter.Allows(stuff));
        }

        internal static void Add(Map map, Def entry, ThingDef stuff, Action closeSource)
        {
            if (map == null || Resolve(entry, stuff, out var recipe, out _) != AddStatus.Ready) return;
            var cores = map.GetComponent<MapComponent_StorageNetworks>().StorageCores.Where(IsPlayerCore).ToList();
            if (cores.Count == 0) return;

            void AddOrder(Building_StorageCore core, string destination)
            {
                if (!IsPlayerCore(core) || core.Map != map || !CraftingRecipeCatalog.CanAdd(recipe)) return;
                var order = core.Crafting.Add(recipe);
                if (stuff != null && entry is ThingDef item)
                {
                    foreach (var material in GenStuff.AllowedStuffsFor(item))
                        if (recipe.ingredients[0].filter.Allows(material))
                            order.Ingredients.SetAllow(material, material == stuff);
                }
                closeSource();
                Find.WindowStack.Add(new Dialog_CosmicCrafting(core));
                RecipeOutputNotice.Warn(recipe);
                Messages.Message("MS_WikiOrderAdded".Translate(CraftingRecipeCatalog.Label(recipe), destination),
                    core, MessageTypeDefOf.PositiveEvent, false);
            }

            if (cores.Count == 1)
            {
                AddOrder(cores[0], cores[0].LabelShort);
                return;
            }

            var options = new List<FloatMenuOption>();
            foreach (var core in cores)
            {
                string label = "MS_WikiCoreAt".Translate(core.Position.x, core.Position.z);
                options.Add(new FloatMenuOption(label, () => AddOrder(core, label)));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }
}
