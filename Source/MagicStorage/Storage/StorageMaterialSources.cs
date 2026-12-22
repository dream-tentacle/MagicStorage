using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MagicStorage
{
    // Shared by production and gestation: shelves supplement stored inventory.
    internal static class StorageMaterialSources
    {
        internal static void GetShelfStacks(StorageNetwork network, Predicate<ThingDef> filter, List<Thing> result,
            bool includeReserved = false)
        {
            if (network?.CanWork != true) return;
            foreach (var shelf in network.SupplyShelves)
                if (UsableShelf(network, shelf))
                    foreach (var item in shelf.GetSlotGroup().HeldThings)
                        if (filter(item.def) && Available(network, item, includeReserved) > 0) result.Add(item);
        }

        private static bool UsableShelf(StorageNetwork network, Building_StorageSupplyShelf shelf) =>
            shelf.Spawned && shelf.Map != null && shelf.Network == network &&
            shelf.Faction == network.Core.Faction && !shelf.IsForbidden(network.Core.Faction) &&
            !shelf.IsBurning() && !shelf.Position.ContainsStaticFire(shelf.Map);

        // Kept as a single patch point for map layers that have separate slot grids.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static Building_StorageSupplyShelf ShelfAt(Thing thing) =>
            thing?.Spawned == true && thing.Map != null
                ? thing.Map.haulDestinationManager.SlotGroupParentAt(thing.Position) as Building_StorageSupplyShelf
                : null;

        internal static int Available(StorageNetwork network, Thing item)
            => Available(network, item, false);

        private static int Available(StorageNetwork network, Thing item, bool ignoreReservations)
        {
            if (network?.CanWork != true || item == null || item.Destroyed) return 0;
            if (!item.Spawned) return network.AvailableToWithdraw(item);
            if (item.Map == null || item.IsForbidden(network.Core.Faction) || item.IsBurning()) return 0;
            var shelf = ShelfAt(item);
            return shelf != null && shelf.Map == item.Map && UsableShelf(network, shelf) &&
                StorageMaterialTransaction.GroundAvailable(item.Map, item, !ignoreReservations) ? item.stackCount : 0;
        }
    }
}
