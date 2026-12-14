using System;
using HarmonyLib;

namespace MagicStorage
{
    internal interface IStorageCompatibility
    {
        string TargetTypeName { get; }
        void Apply(Harmony harmony);
    }

    internal static class CompatibilityDetection
    {
        internal static bool IsLoaded(string typeName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!assembly.IsDynamic && assembly.GetType(typeName, false) != null)
                    return true;
            }
            return false;
        }
    }
}
