using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal sealed class StorageItemRow
    {
        internal readonly List<Thing> Stacks = new List<Thing>();
        internal Thing Representative => Stacks[0];
        internal Thing DisplayThing => Representative.GetInnerIfMinified();
        internal long Total, Available, Requested;
        internal string Buffer = "0";

        internal void Recount(StorageNetwork network)
        {
            Total = Available = 0;
            foreach (Thing item in Stacks)
            {
                if (item.Destroyed) continue;
                Total += item.stackCount;
                Available += StorageMaterialSources.Available(network, item);
            }
        }

        internal void SetRequested(long value)
        { Requested = Math.Max(0, Math.Min(value, Available)); Buffer = (-Requested).ToString(CultureInfo.InvariantCulture); }

        // Negative quantities follow trade's sell direction. Keep long counts exact.
        internal void EditRequested(string text)
        {
            if (text == "" || text == "-") { Buffer = text; Requested = 0; return; }
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
                SetRequested(value == long.MinValue ? long.MaxValue : value < 0 ? -value : 0);
        }
    }

    internal struct StorageWithdrawalResult
    {
        internal long Requested, Withdrawn, Pending;
    }

    // The window keeps references to real stacks, never just def/count orders.
    internal static class StorageWithdrawal
    {
        internal static List<StorageItemRow> Snapshot(StorageNetwork network, Func<Thing, Thing, bool> canGroup = null,
            List<Thing> invalidStored = null, ISet<Thing> groupingFailures = null)
        {
            var result = new List<StorageItemRow>();
            if (network == null) return result;
            var stacks = new List<Thing>();
            network.GetAllStacks(stacks);
            if (invalidStored != null && stacks.Count < network.UsedSlots)
                network.GetUnindexedItems(invalidStored);
            StorageMaterialSources.GetShelfStacks(network, def => true, stacks, includeReserved: true);
            var byDef = new Dictionary<ThingDef, List<StorageItemRow>>();
            foreach (Thing item in stacks)
            {
                if (!CheckDisplayItem(item))
                {
                    // Shelf stock is on the map and must never enter the unit cleanup list.
                    if (item?.holdingOwner?.Owner is Building_StorageUnit) invalidStored?.Add(item);
                    continue;
                }
                if (!byDef.TryGetValue(item.def, out var candidates))
                    byDef.Add(item.def, candidates = new List<StorageItemRow>());
                StorageItemRow row = null;
                // Match the active trade window's grouping, including food kinds, quality,
                // minified items and mod-provided CanStackWith rules. Physical stack limits
                // do not limit a display row. No trade session or trade UI is constructed.
                foreach (var candidate in candidates)
                    if (CanGroupSafely(item, candidate.Representative, TransferAsOneMode.Normal, canGroup, groupingFailures))
                    { row = candidate; break; }
                if (row == null) { row = new StorageItemRow(); candidates.Add(row); result.Add(row); }
                row.Stacks.Add(item);
            }
            foreach (var row in result) row.Recount(network);
            return result;
        }

        internal static bool CheckDisplayItem(Thing item)
        {
            // The inventory and caravan widgets both unwrap packages, even for a single stack.
            try
            {
                return StoredFilterGuard.CheckInventoryItem(item) && item.stackCount > 0 &&
                    (!(item is MinifiedThing packed) || StoredFilterGuard.CheckInventoryItem(packed.InnerThing, packed));
            }
            catch (Exception exception)
            {
                // A missing container can make the vanilla content getter itself fail.
                string identity = GroupingIdentity(item) + ", thingID=" + item?.thingIDNumber;
                Log.WarningOnce("[MagicStorage] Cannot read stored item contents. " + identity + "\n" + exception,
                    ("MagicStorage.InvalidContents|" + identity).GetHashCode());
                return false;
            }
        }

        internal static bool CanGroupSafely(Thing left, Thing right, TransferAsOneMode mode,
            Func<Thing, Thing, bool> canGroup, ISet<Thing> groupingFailures = null)
        {
            try
            {
                return TransferableUtility.TransferAsOne(left, right, mode) &&
                    (canGroup == null || canGroup(left, right));
            }
            catch (Exception exception)
            {
                // Grouping is only a display optimization. Keep both real stacks available
                // in separate rows if vanilla or a mod cannot compare them.
                // The exception cannot identify a culprit. Neither stack is eligible for deletion.
                if (groupingFailures != null)
                {
                    if (left?.holdingOwner?.Owner is Building_StorageUnit) groupingFailures.Add(left);
                    if (right?.holdingOwner?.Owner is Building_StorageUnit) groupingFailures.Add(right);
                }
                string leftInfo = GroupingIdentity(left);
                string rightInfo = GroupingIdentity(right);
                string key = "MagicStorage.InventoryGrouping:" + mode + ":" + leftInfo + ":" + rightInfo + ":" + exception.GetType().FullName;
                string message = "[MagicStorage] Inventory grouping failed (" + mode + "). Keeping these stacks separate.\n" +
                    "Left: " + leftInfo + ", thingID=" + left?.thingIDNumber + "\n" +
                    "Right: " + rightInfo + ", thingID=" + right?.thingIDNumber + "\n" + exception;
                if (mode == TransferAsOneMode.PodsOrCaravanPacking) Log.WarningOnce(message, key.GetHashCode());
                else Log.ErrorOnce(message, key.GetHashCode());
                return false;
            }
        }

        // Avoid labels, ToString and inner-item access: those may be the failing mod code.
        private static string GroupingIdentity(Thing item) =>
            "def=" + (item?.def?.defName ?? "<null>") +
            ", type=" + (item?.GetType().FullName ?? "<null>") +
            ", mod=" + (item?.def?.modContentPack?.PackageId ?? "<unknown>");

        internal static StorageWithdrawalResult Execute(Building_StorageCore core, StorageNetwork expected,
            IList<StorageItemRow> rows, bool forbid)
        {
            var result = new StorageWithdrawalResult();
            foreach (var row in rows) result.Requested += Math.Max(0, row.Requested);
            if (result.Requested == 0 || core == null || !core.CanWork || core.Network != expected) return result;
            StorageRecoveryBatch batch = core.Map.GetComponent<MapComponent_StorageNetworks>().CreateRecovery(core.Position);
            batch.ConfigureWithdrawal(forbid);
            object claim = new object();
            foreach (var row in rows)
            {
                long remaining = Math.Max(0, row.Requested);
                foreach (Thing item in row.Stacks)
                {
                    if (remaining == 0 || !core.CanWork || core.Network != expected) break;
                    int amount = (int)Math.Min(remaining, StorageMaterialSources.Available(expected, item));
                    if (amount <= 0) continue;
                    int transferred;
                    if (item.Spawned)
                        transferred = TakeFromShelf(item, amount, batch.Contents);
                    else
                    {
                        int reserved = expected.ReserveOutgoing(claim, item, amount);
                        if (reserved <= 0) continue;
                        transferred = expected.TryWithdrawReserved(claim, item, reserved, batch.Contents, out _).Transferred;
                    }
                    result.Withdrawn += transferred;
                    remaining -= transferred;
                }
            }
            core.Map.GetComponent<MapComponent_StorageNetworks>().ReleaseRecovery(batch);
            result.Pending = batch.PendingCount;
            return result;
        }

        private static int TakeFromShelf(Thing item, int count, ThingOwner destination)
        {
            Map map = item.Map;
            IntVec3 cell = item.Position;
            using (var transfer = new StorageMaterialTransaction(map, cell))
            {
                if (!transfer.Add(item, count) || !transfer.TryStage()) return 0;
                var request = transfer.Requests[0];
                transfer.Deliver(request, part => StorageTransfer.Move(part.holdingOwner, destination,
                    part, count, map, cell, merge: false) == count);
                return request.DeliveredCount;
            }
        }
    }
}
