using HarmonyLib;

namespace MagicStorage
{
    internal sealed class ShowBuildableMaterialCountCompatibility : IStorageCompatibility
    {
        public string TargetTypeName => "ShowBuildableMaterialCount.Buildables";

        public void Apply(Harmony harmony)
        {
            var type = AccessTools.TypeByName(TargetTypeName);
            if (type != null)
                StorageBuildMaterialPatches.PatchMaterialQuery(harmony, type, "doBuildable");
        }
    }
}
