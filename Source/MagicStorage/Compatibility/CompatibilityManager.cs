using System;
using HarmonyLib;
using Verse;

namespace MagicStorage
{
    [StaticConstructorOnStartup]
    internal static class CompatibilityManager
    {
        private static readonly IStorageCompatibility[] modules =
        { new BetterArchitectCompatibility(), new ShowBuildableMaterialCountCompatibility(), new IsekaiForgeCompatibility(),
          new CombatExtendedCompatibility(),
          new FortifiedCompatibility(), new MendAndRecycleCompatibility(), new MonolynCompatibility(), new NivarianCannonCompatibility(), new NivarianBillCompatibility(), new DynamicTradeInterfaceCompatibility(), new CeleTechTradeCompatibility(), new TraderShipsCompatibility(), new GravshipHoverTradeCompatibility(), new RatkinRadioCompatibility(), new RavenGiftCompatibility(), new LogicalFloorsCompatibility(), new VehicleFrameworkCompatibility(), new QualityBuilderCompatibility(), new RimWikiCompatibility() };

        static CompatibilityManager()
        {
            var harmony = new Harmony("mjcg.magicstorage.compatibility");
            foreach (var module in modules)
            {
                try
                {
                    if (CompatibilityDetection.IsLoaded(module.TargetTypeName))
                        module.Apply(harmony);
                }
                catch (Exception exception)
                { Log.Error("[MagicStorage] Failed to apply compatibility for " + module.TargetTypeName + ": " + exception); }
            }
        }
    }
}
