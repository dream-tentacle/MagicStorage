using System;
using System.Collections.Generic;
using Verse;

namespace MagicStorage
{
    internal static class OutpostExchange
    {
        internal static StorageFailure Transfer(StorageNetwork network, ThingOwner inventory, IList<StorageTransportRow> rows)
        {
            var sent = Transfer(network, inventory, rows, true);
            return sent == StorageFailure.None ? Transfer(network, inventory, rows, false) : sent;
        }

        private static StorageFailure Transfer(StorageNetwork network, ThingOwner inventory, IList<StorageTransportRow> rows, bool sending)
        {
            foreach (var row in rows)
            {
                long remaining = sending ? row.Change : -row.Change;
                if (remaining <= 0) continue;
                foreach (Thing stack in sending ? row.NetworkStacks : row.SupplyStacks)
                {
                    int available = sending ? network.AvailableToWithdraw(stack) :
                        inventory.Contains(stack) ? stack.stackCount : 0;
                    int count = (int)Math.Min(remaining, available);
                    if (count <= 0) continue;
                    var result = sending ? network.TryTransferTo(stack, count, inventory) : network.TryStore(inventory, stack, count);
                    if (!result.Complete)
                    {
                        // Only an incoming capacity failure means the network is full.
                        return sending && result.Failure == StorageFailure.InsufficientCapacity
                            ? StorageFailure.InvalidSource : result.Failure;
                    }
                    remaining -= result.Transferred;
                    if (remaining == 0) break;
                }
                if (remaining > 0) return StorageFailure.InvalidSource;
            }
            return StorageFailure.None;
        }
    }
}
