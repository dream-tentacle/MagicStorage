using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace MagicStorage
{
    internal enum StorageIssueRisk { Empty, Pawn, Package, Unknown }

    // Both actions target an exact object and its original owner, never a def/count request.
    internal sealed class StorageIssueCleanup
    {
        internal readonly Thing Item;
        internal readonly Building_StorageUnit Unit;
        internal readonly StorageIssueRisk Risk;
        internal readonly int Count;
        internal readonly bool WithdrawOnly;
        internal readonly string BlockedKey;
        private readonly StorageNetwork network;
        private readonly Building_StorageCore core;
        private readonly StorageThingOwner owner;
        private readonly ThingDef definition;
        private readonly int id;
        private readonly Thing inner;

        internal static IEnumerable<StorageIssueCleanup> Preview(Building_StorageCore core, StorageNetwork network,
            IEnumerable<Thing> items, ISet<Thing> groupingFailures)
        {
            // Check for ID collisions with healthy stacks too. Scan each affected unit once.
            foreach (var group in items.Concat(groupingFailures).GroupBy(item => item.holdingOwner as StorageThingOwner))
            {
                var seen = new HashSet<int>();
                var duplicates = new HashSet<int>();
                if (group.Key != null)
                    foreach (Thing other in group.Key)
                        if (other != null && !seen.Add(other.thingIDNumber)) duplicates.Add(other.thingIDNumber);
                foreach (var item in group)
                    yield return new StorageIssueCleanup(core, network, item, duplicates.Contains(item.thingIDNumber),
                        groupingFailures.Contains(item));
            }
        }

        private StorageIssueCleanup(Building_StorageCore core, StorageNetwork network, Thing item, bool duplicate,
            bool withdrawOnly)
        {
            this.core = core;
            this.network = network;
            Item = item;
            id = item.thingIDNumber;
            definition = item.def;
            Count = item.stackCount;
            WithdrawOnly = withdrawOnly;
            owner = item.holdingOwner as StorageThingOwner;
            Unit = owner?.Owner as Building_StorageUnit;
            Risk = Inspect(item, out inner);
            BlockedKey = duplicate ? "MS_Issues_Duplicate" : CheckAvailability();
        }

        private static StorageIssueRisk Inspect(Thing item, out Thing inner)
        {
            inner = null;
            try
            {
                var contents = item is Corpse corpse ? corpse.GetDirectlyHeldThings() :
                    (item as MinifiedThing)?.GetDirectlyHeldThings();
                if (contents == null) return StorageIssueRisk.Unknown;
                if (contents.Count == 0) return StorageIssueRisk.Empty;
                inner = contents[0];
                if (inner == null || contents.Count != 1) return StorageIssueRisk.Unknown;
                return item is Corpse ? StorageIssueRisk.Pawn : StorageIssueRisk.Package;
            }
            catch (Exception) { return StorageIssueRisk.Unknown; }
        }

        private string CheckAvailability()
        {
            if (!core.CanWork || core.Faction != Faction.OfPlayer || core.Network != network ||
                network.Core != core || network.Transferring || Unit == null || !Unit.Spawned ||
                Unit.Faction != core.Faction || Unit.Network != network || !network.ContainsNode(Unit))
                return "MS_Issues_Unavailable";
            if (Item.Spawned || Item.holdingOwner != owner || Unit.Inventory.Contents != owner ||
                Item.thingIDNumber != id || Item.def != definition || Item.stackCount != Count)
                return "MS_Issues_Changed";
            try { return network.HasStackReservation(Item) ? "MS_Issues_Reserved" : null; }
            catch (Exception) { return "MS_Issues_Unavailable"; }
        }

        // ThingOwner.Remove uses LastIndexOf, and Thing equality can match a different instance
        // with the same ID and def. Do not attempt removal when the saved ID is ambiguous.
        private int FindUniqueSlot(out bool hasMissingDef)
        {
            hasMissingDef = false;
            int index = -1;
            for (int i = 0; i < owner.Count; i++)
            {
                Thing other = owner[i];
                if (other == null) continue;
                if (other.def == null) hasMissingDef = true;
                if (other.thingIDNumber != id) continue;
                if (index >= 0 || !ReferenceEquals(other, Item)) return -1;
                index = i;
            }
            return index;
        }

        private bool StillAvailable() =>
            BlockedKey == null && CheckAvailability() == null &&
            Inspect(Item, out var currentInner) == Risk && ReferenceEquals(inner, currentInner);

        private static bool CanPlaceAt(IntVec3 cell, Map map)
        {
            // A merge could consume the original or change the forbidden flag of a different stack.
            return cell.Standable(map) && cell.GetItemCount(map) == 0 &&
                !(map.haulDestinationManager.SlotGroupParentAt(cell) is Building_StorageSupplyShelf);
        }

        // A null result means the original stack actually spawned. Otherwise return the reason to show.
        internal string TryWithdraw(bool forbid)
        {
            if (!StillAvailable()) return "MS_Issues_KeepChanged";
            if (Item is Corpse && (Risk != StorageIssueRisk.Pawn || !(inner is Pawn pawn) ||
                pawn.def == null || pawn.kindDef == null || pawn.health?.hediffSet?.hediffs == null))
                return "MS_Issues_KeepCorpse";
            if (!StorageWithdrawal.CheckDisplayItem(Item) || definition.category != ThingCategory.Item ||
                definition.destroyOnDrop || Count > definition.stackLimit ||
                (Item is MinifiedThing && Risk != StorageIssueRisk.Package))
                return "MS_Issues_KeepInvalid";
            int slot = FindUniqueSlot(out bool hasMissingDef);
            if (slot < 0) return "MS_Issues_KeepChanged";
            Map map = core.Map;
            IntVec3 position = Item.Position;
            Rot4 rotation = Item.Rotation;
            string failure = "MS_Issues_KeepInvalid";
            try
            {
                // GenSpawn normally detaches the thing only after a spot has been found.
                // If a sibling has no def, avoid ThingOwner.Remove's unsafe equality search.
                if (hasMissingDef) owner.RemoveMalformedAt(slot, Item);
                if (!GenPlace.TryPlaceThing(Item, core.Position, map, ThingPlaceMode.Near,
                    extraValidator: cell => CanPlaceAt(cell, map)))
                    failure = "MS_Issues_KeepNoSpace";
                if (Item.Spawned && Item.Map == map) Item.SetForbidden(forbid, false);
            }
            catch (Exception error)
            {
                Log.WarningOnce("[MagicStorage] Failed to place stored thingID=" + id + ", def=" +
                    definition.defName + "\n" + error, ("MagicStorage.IssueWithdrawal|" + id).GetHashCode());
            }
            // A failed SpawnSetup can leave an unspawned thing outside its owner even when
            // TryPlaceThing returned true. Never pass it to the ordinary automatic retry queue.
            if (Item.Spawned && Item.Map == map && Item.holdingOwner == map.spawnedThings) return null;
            if (Item.Spawned || Item.Destroyed || (Item.holdingOwner != null && Item.holdingOwner != owner))
                return "MS_Issues_KeepChanged";
            if (Item.holdingOwner == null)
            {
                Item.Position = position;
                Item.Rotation = rotation;
                try { owner.RestoreUnplacedAt(slot, Item); }
                catch (Exception error)
                {
                    Log.ErrorOnce("[MagicStorage] Error restoring unplaced thingID=" + id + "\n" + error,
                        ("MagicStorage.IssueRestore|" + id).GetHashCode());
                    if (Item.holdingOwner != owner) return "MS_Issues_KeepChanged";
                }
            }
            return failure;
        }

        internal bool TryRemove()
        {
            if (WithdrawOnly || !StillAvailable() || StorageWithdrawal.CheckDisplayItem(Item)) return false;
            int slot = FindUniqueSlot(out bool hasMissingDef);
            if (slot < 0) return false;
            try
            {
                // Only empty shells can safely run the vanilla destruction callbacks.
                // For corrupt contents detach the exact outer stack without destroying world pawns.
                if (hasMissingDef) owner.RemoveMalformedAt(slot, Item);
                else if (Risk == StorageIssueRisk.Empty && !Item.Destroyed && definition.destroyable)
                    Item.Destroy(DestroyMode.Vanish);
                else owner.Remove(Item);
            }
            catch (Exception error)
            {
                Log.WarningOnce("[MagicStorage] Error during inventory cleanup for thingID=" + id +
                    ", def=" + definition?.defName + "\n" + error, ("MagicStorage.Cleanup|" + id).GetHashCode());
                if (owner.InnerListForReading.Exists(other => ReferenceEquals(other, Item))) return false;
            }
            return Item.holdingOwner == null && !Item.Spawned;
        }
    }

    public sealed partial class StorageThingOwner
    {
        // Vanilla Remove and RemoveAt both invoke Thing.Equals on the list. A missing def
        // can throw there after holdingOwner has already been cleared. Mirror Remove by slot.
        internal void RemoveMalformedAt(int slot, Thing expected)
        {
            if (expected.holdingOwner != this || !ReferenceEquals(InnerListForReading[slot], expected)) return;
            InnerListForReading.RemoveAt(slot);
            expected.holdingOwner = null;
            NotifyRemoved(expected);
        }

        // Restore the same physical stack without merging or comparing against malformed siblings.
        internal void RestoreUnplacedAt(int slot, Thing item)
        {
            if (item.Spawned || item.Destroyed || item.holdingOwner != null) return;
            // Remove can throw after clearing holdingOwner but before removing the list entry.
            if (!InnerListForReading.Exists(other => ReferenceEquals(other, item)))
                InnerListForReading.Insert(Math.Min(slot, Count), item);
            item.holdingOwner = this;
            NotifyAdded(item);
        }
    }
}
