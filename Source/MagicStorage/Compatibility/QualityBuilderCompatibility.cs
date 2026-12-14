using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal sealed class QualityBuilderCompatibility : IStorageCompatibility
    {
        public string TargetTypeName => "QualityBuilder.QualityBuilder";

        private static Func<Thing, ThingComp> getComp;
        private static Action<Thing, QualityCategory?, bool> setSkilled;
        private static PropertyInfo minimumQuality;
        private static PropertyInfo skilled;
        private static PropertyInfo rebuildAttempts;

        public void Apply(Harmony harmony)
        {
            var api = AccessTools.TypeByName(TargetTypeName);
            var getter = AccessTools.Method(api, "getCompQualityBuilder", new[] { typeof(Thing) });
            var setter = AccessTools.Method(api, "setSkilled", new[] { typeof(Thing), typeof(QualityCategory?), typeof(bool) });
            if (getter == null || setter == null) throw new MissingMethodException("QualityBuilder construction API");
            var comp = getter.ReturnType;
            minimumQuality = comp.GetProperty("desiredMinQuality");
            skilled = comp.GetProperty("isSkilled");
            // Older releases have no rebuild limit or counter.
            rebuildAttempts = comp.GetProperty("qualityRebuildAttempts");
            if (minimumQuality?.PropertyType != typeof(QualityCategory) || skilled?.PropertyType != typeof(bool) ||
                (rebuildAttempts != null && (rebuildAttempts.PropertyType != typeof(int) || !rebuildAttempts.CanWrite)))
                throw new MissingMemberException("QualityBuilder construction settings");

            getComp = (Func<Thing, ThingComp>)getter.CreateDelegate(typeof(Func<Thing, ThingComp>));
            setSkilled = (Action<Thing, QualityCategory?, bool>)setter.CreateDelegate(typeof(Action<Thing, QualityCategory?, bool>));
            harmony.Patch(AccessTools.Method(typeof(ConstructionSite), nameof(ConstructionSite.MakeFrame)),
                prefix: new HarmonyMethod(typeof(QualityBuilderCompatibility), nameof(Capture)),
                postfix: new HarmonyMethod(typeof(QualityBuilderCompatibility), nameof(Restore)));
        }

        private struct Settings
        {
            public QualityCategory Quality;
            public bool Skilled;
            public int Attempts;
        }

        private static void Capture(Blueprint_Build blueprint, out Settings? __state)
        {
            var comp = blueprint == null ? null : getComp(blueprint);
            __state = comp == null ? (Settings?)null : new Settings
            {
                Quality = (QualityCategory)minimumQuality.GetValue(comp),
                Skilled = (bool)skilled.GetValue(comp),
                Attempts = (int?)rebuildAttempts?.GetValue(comp) ?? 0
            };
        }

        private static void Restore(Frame __result, Settings? __state)
        {
            if (!__state.HasValue || __result == null) return;
            var comp = getComp(__result);
            if (comp == null) return;
            var settings = __state.Value;
            setSkilled(__result, settings.Quality, settings.Skilled);
            rebuildAttempts?.SetValue(comp, settings.Attempts);
        }
    }
}
