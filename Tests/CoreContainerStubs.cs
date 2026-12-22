// UI boundaries only; the core building and its holder implementation are production code.
namespace UnityEngine { public class Texture2D { } }
namespace Verse
{
    public static class DebugSettings { public static bool godMode; }
    public static class ContentFinder<T> where T : new()
    { public static T Get(string path, bool reportFailure = true) => new T(); }
    public interface IThingHolderTickable { bool ShouldTickContents { get; } }
    public partial class Gizmo
    {
        public float Order { get; set; }
        public bool disabled;
        public bool Disabled { get => disabled; set => disabled = value; }
        public bool alsoClickIfOtherInGroupClicked = true;
        public string disabledReason;
        public void Disable(string reason = null) { disabled = true; disabledReason = reason; }
    }
    public partial class Command_Action : Gizmo
    {
        public string defaultLabel, defaultDesc;
        public object icon;
        public object hotKey;
        public int groupKey;
        public System.Action action;
    }
    public sealed class Command_Toggle : Gizmo
    {
        public string defaultLabel, defaultDesc;
        public object icon;
        public System.Func<bool> isActive;
        public System.Action toggleAction;
    }
    public partial class WindowStack
    {
        public readonly System.Collections.Generic.List<object> Windows = new System.Collections.Generic.List<object>();
        public void Add(object window) { Windows.Add(window); }
    }
    public partial class ThingDef { public object uiIcon; }
}
namespace MagicStorage
{
    internal static class StorageBuildMaterialPatches
    {
        internal static void Install(MagicStorageSettings settings) { }
    }
    public sealed partial class Building_StorageCore
    {
        private Verse.Command_Action ResizeCommand() => new Verse.Command_Action();
    }
    public static class StorageKeyBindingDefOf
    {
        public static readonly object MS_ViewItems = new object();
        public static readonly object MS_ProductionOrders = new object();
        public static readonly object MS_ShelfCopyPreset = new object();
        public static readonly object MS_ShelfPastePreset = new object();
        public static readonly object MS_ShelfLocalPresets = new object();
    }
    public sealed class CompStorageGuide : Verse.ThingComp { internal void Complete(int step) { } }
#if WORKBENCH_UNLOCK_TESTS
    public sealed class GameComponent_StorageGuideNotice : Verse.GameComponent
    {
        internal bool VehicleNoticeSent => false;
        internal void Notify_VehicleBuilt(Verse.Map map, Verse.IntVec3 position) { }
    }
#endif
    public sealed class Dialog_StorageGuide { public Dialog_StorageGuide(Building_StorageCore core = null) { } }
    public class Dialog_CosmicCrafting { public Dialog_CosmicCrafting(Building_StorageCore core, Building_CosmicWorkbench sourceWorkbench = null) { } }
    public class Dialog_StorageInventory { public Dialog_StorageInventory(Building_StorageCore core) { } }
}
