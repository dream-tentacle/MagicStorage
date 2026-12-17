using System.Reflection;
using HarmonyLib;
using Verse;

namespace MagicStorage
{
    internal sealed class BetterArchitectCompatibility : IStorageCompatibility
    {
        public string TargetTypeName => "BetterArchitect.ArchitectCategoryTab_DesignationTabOnGUI_Patch";
        private static FieldInfo skipMenu, selected, material;

        public void Apply(Harmony harmony)
        {
            var tab = AccessTools.TypeByName(TargetTypeName);
            if (tab == null) return;
            StorageBuildMaterialPatches.PatchMaterialQuery(harmony, tab, "PopulateMaterials");
            StorageBuildMaterialPatches.PatchMaterialQuery(harmony, tab, "GetStuffFrom");

            var input = tab.Assembly.GetType("BetterArchitect.Designator_Build_ProcessInput_Transpiler");
            if (input == null) return;
            var skip = AccessTools.Field(input, "shouldSkipFloatMenu");
            var selection = AccessTools.Field(tab, "selectedMaterial");
            if (skip?.IsStatic != true || skip.FieldType != typeof(bool) || selection?.IsStatic != true) return;
            var def = AccessTools.Field(selection.FieldType, "def");
            if (def == null || def.IsStatic || def.FieldType != typeof(ThingDef)) return;
            selected = selection;
            material = def;
            skipMenu = skip;
        }

        // Let Better Architect's own ProcessInput transpiler commit its chosen material.
        internal static bool HasSelectedMaterial(ThingDef building) =>
            skipMenu != null && (bool)skipMenu.GetValue(null) && selected.GetValue(null) is object choice &&
            material.GetValue(choice) is ThingDef stuff && stuff.IsStuff && stuff.stuffProps.CanMake(building);
    }
}
