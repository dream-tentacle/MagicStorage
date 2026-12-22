using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal static class IsekaiForgeSupply
    {
        internal static bool Active(Map map)
        {
            var manager = map?.GetComponent<MapComponent_StorageNetworks>();
            if (manager == null) return false;
            manager.EnsureCurrent();
            foreach (var network in manager.Networks)
                if (VanillaBillStorage.CanSupplyMap(network, map)) return true;
            return false;
        }

        internal static int Available(Map map, Thing item, StorageNetwork network)
        {
            var unit = item.holdingOwner?.Owner as Building_StorageUnit;
            if (unit == null || !unit.Spawned || unit.Map != map || unit.Network != network ||
                unit.Faction != Faction.OfPlayer || unit.IsForbidden(Faction.OfPlayer) || unit.Position.Fogged(map) ||
                item.Destroyed || item.Spawned || item.IsForbidden(Faction.OfPlayer) ||
                map.reservationManager.IsReservedByAnyoneOf(item, Faction.OfPlayer) ||
                map.physicalInteractionReservationManager.IsReserved(item)) return 0;
            return network.AvailableToWithdraw(item);
        }

        // The player selected a particular rune stack and rank. Never substitute a different stack.
        internal static bool SocketStored(Map map, Thing rune, Func<bool> apply, Action rollback)
        {
            if (!Active(map) || !(rune?.holdingOwner?.Owner is Building_StorageUnit unit)) return false;
            var network = unit.Network;
            if (!VanillaBillStorage.CanSupplyMap(network, map) || rune.stackCount <= 0 ||
                Available(map, rune, network) != rune.stackCount) return false;
            using (var batch = new StorageMaterialTransaction(map, unit.Position))
            {
                if (!batch.Add(rune, 1, network) || !batch.TryStage()) return false;
                bool committed = false;
                try
                {
                    if (!apply()) return false;
                    committed = batch.ConsumeAll();
                    return committed;
                }
                finally { if (!committed) rollback(); }
            }
        }

        private sealed class Sources
        {
            internal readonly List<Thing> Ground = new List<Thing>();
            internal readonly List<Thing> Stored = new List<Thing>();
            internal long LocalCount, StoredCount;

            internal Sources(Map map, ThingDef def)
            {
                foreach (var item in map.listerThings.ThingsOfDef(def))
                {
                    if (!StorageMaterialTransaction.GroundAvailable(map, item) ||
                        item.IsForbidden(Faction.OfPlayer) || !item.IsInValidStorage()) continue;
                    Ground.Add(item);
                    LocalCount += item.stackCount;
                }
                foreach (var network in map.GetComponent<MapComponent_StorageNetworks>().Networks)
                {
                    if (!VanillaBillStorage.CanSupplyMap(network, map)) continue;
                    int start = Stored.Count;
                    network.GetStacks(def, Stored);
                    for (int i = start; i < Stored.Count; i++)
                        StoredCount += Available(map, Stored[i], network);
                }
            }
        }

        internal static int Count(Map map, ThingDef def)
        {
            var sources = new Sources(map, def);
            return (int)Math.Min(int.MaxValue, sources.LocalCount + sources.StoredCount);
        }

        // Choose a source for the entire recipe before taking any individual ingredient.
        internal static bool Pay(Map map, Dictionary<ThingDef, int> costs)
        {
            if (costs.Count == 0) return true;
            bool localEnough = true, storedEnough = true;
            var plan = new List<KeyValuePair<Sources, int>>();
            foreach (var pair in costs)
            {
                var sources = new Sources(map, pair.Key);
                if (sources.LocalCount + sources.StoredCount < pair.Value) return false;
                localEnough &= sources.LocalCount >= pair.Value;
                storedEnough &= sources.StoredCount >= pair.Value;
                plan.Add(new KeyValuePair<Sources, int>(sources, pair.Value));
            }
            bool storedFirst = localEnough == storedEnough ? MagicStorageMod.Settings.PreferProductionNetwork : storedEnough;
            using (var batch = new StorageMaterialTransaction(map, IntVec3.Invalid))
            {
                foreach (var pair in plan)
                {
                    int left = pair.Value;
                    var sources = pair.Key;
                    if (!Take(storedFirst ? sources.Stored : sources.Ground, storedFirst) ||
                        !Take(storedFirst ? sources.Ground : sources.Stored, !storedFirst) || left != 0) return false;

                    bool Take(List<Thing> items, bool stored)
                    {
                        foreach (var item in items)
                        {
                            if (left == 0) break;
                            var network = stored ? (item.holdingOwner?.Owner as Building_StorageUnit)?.Network : null;
                            if (stored && network == null) continue;
                            int count = Math.Min(left, stored ? Available(map, item, network) : item.stackCount);
                            if (count <= 0) continue;
                            if (!batch.Add(item, count, network)) return false;
                            left -= count;
                        }
                        return true;
                    }
                }
                return batch.TryStage() && batch.ConsumeAll();
            }
        }
    }
}
