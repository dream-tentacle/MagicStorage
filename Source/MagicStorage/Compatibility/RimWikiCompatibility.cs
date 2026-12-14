using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace MagicStorage
{
    internal sealed class RimWikiCompatibility : IStorageCompatibility
    {
        public string TargetTypeName => "RimWiki.RimWikiApi";

        public void Apply(Harmony harmony)
        {
            var api = AccessTools.TypeByName(TargetTypeName);
            var context = api.Assembly.GetType("RimWiki.ProductionButtonContext");
            if (context == null) return; // Older RimWiki releases lack production buttons.
            AccessTools.Method(typeof(RimWikiCompatibility), nameof(Register))
                .MakeGenericMethod(context).Invoke(null, new object[] { api });
        }

        // RimWiki passes its context by value. Bind the struct getters once for GUI redraws.
        private delegate TValue Getter<TContext, TValue>(ref TContext context);

        private static void Register<TContext>(Type api)
        {
            Getter<TContext, TValue> Bind<TValue>(string name) =>
                (Getter<TContext, TValue>)typeof(TContext).GetProperty(name).GetMethod
                    .CreateDelegate(typeof(Getter<TContext, TValue>));

            var map = Bind<Map>("Map");
            var entry = Bind<Def>("Entry");
            var stuff = Bind<ThingDef>("Stuff");
            Func<TContext, string> label = context =>
            {
                var current = map(ref context);
                if (!CraftingOrderLinks.HasCore(current) ||
                    CraftingOrderLinks.Resolve(entry(ref context), stuff(ref context), out _, out _) != CraftingRecipeCatalog.AddStatus.Ready)
                    return null;
                return "MS_WikiAddOrder".Translate().ToString();
            };
            Action<TContext> click = context => CraftingOrderLinks.Add(
                map(ref context), entry(ref context), stuff(ref context), () =>
                    Find.WindowStack.Windows.FirstOrDefault(window =>
                        window.GetType().FullName == "RimWiki.MainTabWindow_RimWiki")?.Close());
            var register = api.GetMethod("RegisterProductionButton", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(string), label.GetType(), click.GetType() }, null);
            if (register == null) throw new MissingMethodException(api.FullName, "RegisterProductionButton");
            register.Invoke(null, new object[] { "mjcg.magicstorage.enqueue", label, click });
        }
    }
}
