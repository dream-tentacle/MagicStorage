using System;
using System.Collections.Generic;
using System.Linq;
using MagicStorage;
using Verse;

internal static class StorageWithdrawalTests
{
    private static int assertions;
    private static void Equal<T>(T expected, T actual, string label)
    { assertions++; if (!Equals(expected, actual)) throw new Exception(label + ": " + expected + " != " + actual); }
    private sealed class Fixture
    {
        internal readonly Map Map = new Map();
        internal readonly Building_StorageCore Core = new Building_StorageCore();
        internal readonly Building_StorageUnit Unit = new Building_StorageUnit();
        internal StorageNetwork Net => Core.Network;
        internal Fixture()
        {
            Map.component = new MapComponent_StorageNetworks(Map);
            Core.Map = Unit.Map = Map; Core.Spawned = Unit.Spawned = true;
            Core.node = new CompStorageNode { parent = Core }; Unit.node = new CompStorageNode { parent = Unit };
            var component = Map.GetComponent<MapComponent_StorageNetworks>();
            component.Register(Core.node); component.Register(Unit.node); component.EnsureCurrent();
        }
        internal Thing Add(ThingDef def, int count, string variant = null)
        { var item = new Thing { def = def, stackCount = count, variant = variant }; Unit.Inventory.Contents.TryAdd(item, false); return item; }
        internal StorageRecoveryBatch Pending()
        {
            var children = new List<IThingHolder>(); Map.GetComponent<MapComponent_StorageNetworks>().GetChildHolders(children);
            return children.OfType<StorageRecoveryBatch>().Last();
        }
    }
    public static int Run()
    {
        Grouping(); MealTradeGrouping(); ReservationsAndPartial(); Revalidation(); PendingAndFlags(); LongCounts();
        TradeQuantityEditing(); MinifiedPresentation(); FilterGrouping(); FailedGrouping(); InvalidInventoryItems(); ShelfWithdrawal();
        return assertions;
    }

    private static void ShelfWithdrawal()
    {
        var f = new Fixture();
        var shelf = new Building_StorageSupplyShelf { Map = f.Map, Spawned = true,
            Position = new IntVec3(1, 0), Faction = f.Core.Faction };
        shelf.node = new CompStorageNode { parent = shelf };
        var manager = f.Map.GetComponent<MapComponent_StorageNetworks>();
        manager.Register(shelf.node);
        manager.EnsureCurrent();
        f.Map.haulDestinationManager.SlotParents[shelf.Position] = shelf;
        var def = new ThingDef();
        f.Add(def, 6);
        var stock = new Thing { Map = f.Map, Spawned = true, Position = shelf.Position, def = def, stackCount = 5 };
        f.Map.Ground.Add(stock);
        f.Map.reservationManager.Reserved.Add(stock);
        var row = StorageWithdrawal.Snapshot(f.Net).Single();
        Equal(11L, row.Total, "reserved shelf stock included in total");
        Equal(6L, row.Available, "reserved shelf stock excluded from withdrawal");
        f.Map.reservationManager.Reserved.Remove(stock);
        row = StorageWithdrawal.Snapshot(f.Net).Single();
        row.SetRequested(8);
        var result = StorageWithdrawal.Execute(f.Core, f.Net, new[] { row }, false);
        Equal(8L, result.Withdrawn, "unit stock used before shelf stock");
        Equal(3, shelf.GetSlotGroup().HeldThings.Single().stackCount, "partial stack stays at shelf");
        row = StorageWithdrawal.Snapshot(f.Net).Single();
        row.SetRequested(3);
        f.Map.DropBudget = 0;
        result = StorageWithdrawal.Execute(f.Core, f.Net, new[] { row }, false);
        Equal(0, shelf.GetSlotGroup().HeldThingsCount, "whole stack leaves shelf");
        Equal(3L, result.Pending, "whole stack held until release");
        Equal(true, f.Pending().Contents.Contains(stock), "delivery holds original whole stack");
        f.Map.DropBudget = 100;
        f.Pending().TryRelease(f.Map, 8);
        Equal(11, f.Map.Ground.Where(t => t.Position == f.Core.Position).Sum(t => t.stackCount), "all goods land at core");
    }

    private static void InvalidInventoryItems()
    {
        var f = new Fixture();
        var def = new ThingDef { defName = "CorpseValidation", stackLimit = 1 };
        var healthy = new Corpse { def = def, InnerPawn = new Pawn { def = new ThingDef() } };
        var invalid = new Thing[]
        {
            new Corpse { def = def },
            new Corpse { def = def, InnerPawn = new Pawn { def = null } },
            new Corpse { def = def, InnerPawn = new Pawn { def = new ThingDef(), kindDef = null } },
            new Thing { def = def }
        };
        f.Unit.Inventory.Contents.TryAdd(healthy, false);
        foreach (var item in invalid) f.Unit.Inventory.Contents.TryAdd(item, false);
        invalid[3].def = null;
        Thing ordinary = f.Add(new ThingDef(), 7);
        Equal(false, StoredFilterGuard.IsUsable(null), "null item is unusable");
        Equal(false, StoredFilterGuard.IsUsable(new Thing { def = null }), "missing item definition is unusable");
        Equal(true, StoredFilterGuard.IsUsable(healthy), "healthy corpse remains usable");
        foreach (var item in invalid) Equal(false, StoredFilterGuard.IsUsable(item), "invalid inventory structure rejected");
        int warnings = Log.Warnings.Count;
        var rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(2, rows.Count, "only healthy corpse and ordinary goods become list rows");
        Equal(true, rows.Any(row => row.Representative == healthy), "healthy corpse remains visible");
        Equal(7L, rows.Single(row => row.Representative == ordinary).Total, "ordinary count preserved");
        Equal(warnings + invalid.Length, Log.Warnings.Count, "invalid items identified once");
        StorageWithdrawal.Snapshot(f.Net);
        Equal(warnings + invalid.Length, Log.Warnings.Count, "reopening does not flood warnings");
        foreach (var item in invalid)
            Equal(true, f.Unit.Inventory.Contents.Contains(item) && !item.Destroyed, "invalid item is retained");
    }
    private static void FailedGrouping()
    {
        var f = new Fixture();
        var def = new ThingDef { defName = "BrokenGrouping", modContentPack = new ModContentPack { PackageId = "test.grouping" } };
        Thing bad = f.Add(def, 7);
        f.Add(def, 11); f.Add(def, 13);
        int errors = Log.Errors.Count;
        RimWorld.TransferableUtility.GroupingOverride = (a, b) =>
        {
            if (a == bad || b == bad) throw new NullReferenceException("test grouping failure");
            return true;
        };
        try
        {
            var rows = StorageWithdrawal.Snapshot(f.Net);
            Equal(2, rows.Count, "bad comparison does not block other grouping");
            Equal(31L, rows.Sum(row => row.Total), "failed grouping preserves every item");
            Equal(7L, rows.Single(row => row.Stacks.Contains(bad)).Total, "failing item stays separate");
            StorageWithdrawal.Snapshot(f.Net);
            Equal(errors + 1, Log.Errors.Count, "repeated refresh does not flood diagnostics");
            string diagnostic = Log.Errors.Last();
            Equal(true, diagnostic.Contains("BrokenGrouping") && diagnostic.Contains("test.grouping") &&
                diagnostic.Contains("Verse.Thing") && diagnostic.Contains("thingID=" + bad.thingIDNumber), "diagnostic identifies compared items");
            foreach (var row in rows) row.SetRequested(row.Available);
            Equal(31L, StorageWithdrawal.Execute(f.Core, f.Net, rows, false).Withdrawn, "failed grouping does not prevent withdrawal");
        }
        finally { RimWorld.TransferableUtility.GroupingOverride = null; }

        var filtered = new Fixture(); filtered.Add(def, 2); filtered.Add(def, 3);
        var separated = StorageWithdrawal.Snapshot(filtered.Net, (a, b) => { throw new InvalidOperationException("filter failure"); });
        Equal(2, separated.Count, "custom grouping callback failure also keeps separate rows");
        Equal(5L, separated.Sum(row => row.Total), "custom grouping failure preserves counts");
    }

    private static void Grouping()
    {
        var f = new Fixture(); var def = new ThingDef();
        f.Add(def, 20); f.Add(def, 30); f.Add(def, 5, "other material");
        var bookDef = new ThingDef { stackLimit = 1, tradeNeverStack = true }; var book1 = f.Add(bookDef, 1); var book2 = f.Add(bookDef, 1);
        var rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(4, rows.Count, "materials grouped, stateful objects separate");
        Equal(50L, rows.Single(r => r.Stacks.Count == 2).Total, "summed material stacks");
        Equal(false, rows.Single(r => r.Representative == book1).Stacks.Contains(book2), "book identities distinct");
        var stateful = new ThingWithComps { def = def, stackCount = 3 };
        stateful.AllComps.Add(new ThingComp()); f.Unit.Inventory.Contents.TryAdd(stateful, false);
        Equal(4, StorageWithdrawal.Snapshot(f.Net).Count, "components do not override native display grouping");
        var bookRow = rows.Single(r => r.Representative == book1); bookRow.SetRequested(1);
        var result = StorageWithdrawal.Execute(f.Core, f.Net, new[] { bookRow }, false);
        Equal(1L, result.Withdrawn, "book withdrawn"); Equal(book1, f.Map.Ground[0], "real book identity preserved");
        Equal(true, f.Unit.Inventory.Contents.Contains(book2), "other book remains");
    }

    private static void FilterGrouping()
    {
        var f = new Fixture(); var def = new ThingDef();
        Thing first = f.Add(def, 10); f.Add(def, 20); f.Add(def, 30);
        Equal(1, StorageWithdrawal.Snapshot(f.Net).Count, "ordinary grouping remains unchanged");
        var rows = StorageWithdrawal.Snapshot(f.Net, (left, right) => (left == first) == (right == first));
        Equal(2, rows.Count, "different custom-filter outcomes cannot share a row");
        var selected = rows.Single(row => row.Stacks.Contains(first));
        Equal(10L, selected.Total, "filtered row counts only its matching stack");
        Equal(50L, rows.Single(row => !row.Stacks.Contains(first)).Total, "other matching stacks still combine");
        selected.SetRequested(5);
        Equal(5L, StorageWithdrawal.Execute(f.Core, f.Net, new[] { selected }, false).Withdrawn, "filtered row withdraws correctly");
        Equal(55L, f.Net.GetTotalCount(def), "filtered withdrawal conserves other stock");
    }

    private static void MealTradeGrouping()
    {
        var f = new Fixture(); var mealDef = new ThingDef { stackLimit = 10 };
        for (int i = 0; i < 4; i++)
        {
            var meal = new ThingWithComps { def = mealDef, stackCount = 10 };
            meal.AllComps.Add(new ThingComp());
            f.Unit.Inventory.Contents.TryAdd(meal, false);
        }
        RimWorld.TransferableUtility.Calls = 0;
        var rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(1, rows.Count, "four full meal stacks display as one row");
        Equal(40L, rows[0].Total, "meal row totals forty");
        Equal(4, f.Unit.Inventory.UsedSlots, "display grouping leaves physical slots unchanged");
        Equal(true, RimWorld.TransferableUtility.Calls > 0, "grouping delegates to native predicate");
        Equal(RimWorld.TransferAsOneMode.Normal, RimWorld.TransferableUtility.LastMode, "same mode as active trade rows");
        rows[0].SetRequested(25);
        var result = StorageWithdrawal.Execute(f.Core, f.Net, rows, false);
        Equal(25L, result.Withdrawn, "withdrawal spans grouped physical stacks");
        Equal(15L, f.Net.GetTotalCount(mealDef), "remaining meals conserved");
        Equal(2, f.Unit.Inventory.UsedSlots, "remaining physical stacks occupy two slots");
        Equal(15L, StorageWithdrawal.Snapshot(f.Net)[0].Total, "remaining grouped row updated");

        var weapons = new Fixture(); var weaponDef = new ThingDef { stackLimit = 1, IsWeapon = true };
        weapons.Add(weaponDef, 1, "same quality"); weapons.Add(weaponDef, 1, "same quality");
        weapons.Add(weaponDef, 1, "different quality");
        rows = StorageWithdrawal.Snapshot(weapons.Net);
        Equal(2, rows.Count, "native-compatible equipment can share display row despite stack limit one");
        Equal(2L, rows.Single(row => row.Stacks.Count == 2).Total, "equipment count is combined only for matching native group");
    }
    private static void ReservationsAndPartial()
    {
        var f = new Fixture(); var def = new ThingDef(); var item = f.Add(def, 50);
        object eater = new object(); f.Net.ReserveOutgoing(eater, item, 17);
        var rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(33L, rows[0].Available, "food claim excluded");
        rows[0].SetRequested(999); Equal(33L, rows[0].Requested, "request clamped");
        var result = StorageWithdrawal.Execute(f.Core, f.Net, rows, false);
        Equal(33L, result.Withdrawn, "unreserved portion withdrawn");
        Equal(17L, f.Net.GetTotalCount(def), "reserved remainder remains indexed");
        f.Net.ReleaseOutgoing(eater);
        var delivery = new object(); var incoming = new Thing { def = def, stackCount = 5 };
        f.Net.ReserveIncoming(delivery, incoming, 5);
        Equal(0L, StorageWithdrawal.Snapshot(f.Net)[0].Available, "incoming merge target protected");
        f.Net.ReleaseIncoming(delivery);
        rows = StorageWithdrawal.Snapshot(f.Net); rows[0].SetRequested(17);
        f.Net.ReserveOutgoing(eater, item, 10);
        result = StorageWithdrawal.Execute(f.Core, f.Net, rows, false);
        Equal(7L, result.Withdrawn, "new claim rechecked at commit");
        Equal(10L, result.Requested - result.Withdrawn, "unfulfilled request counted");
    }
    private static void Revalidation()
    {
        var f = new Fixture(); var def = new ThingDef(); f.Add(def, 10);
        var old = f.Net; var rows = StorageWithdrawal.Snapshot(old); rows[0].SetRequested(10);
        f.Map.GetComponent<MapComponent_StorageNetworks>().MarkDirty();
        f.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
        Equal(0L, StorageWithdrawal.Execute(f.Core, old, rows, false).Withdrawn, "old topology refused");
        var second = new Building_StorageCore { Map = f.Map, Spawned = true };
        second.node = new CompStorageNode { parent = second };
        f.Map.GetComponent<MapComponent_StorageNetworks>().Register(second.node);
        f.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
        rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(10L, rows[0].Total, "multiple cores still readable");
        Equal(0L, rows[0].Available, "multiple cores no withdrawals");
        rows[0].Requested = 10;
        Equal(0L, StorageWithdrawal.Execute(f.Core, f.Net, rows, false).Withdrawn, "invalid network rejects commit");
    }
    private static void PendingAndFlags()
    {
        var f = new Fixture(); var def = new ThingDef(); f.Add(def, 40);
        var rows = StorageWithdrawal.Snapshot(f.Net); rows[0].SetRequested(40);
        f.Map.DropBudget = 12;
        var result = StorageWithdrawal.Execute(f.Core, f.Net, rows, true);
        Equal(40L, result.Withdrawn, "confirmed withdrawal leaves units");
        Equal(28L, result.Pending, "partial drop remainder retained");
        Equal(true, f.Map.Ground[0].forbidden, "placed split forbidden");
        Equal(28L, f.Pending().PendingCount, "pending real objects owned by map holder");
        f.Map.DropBudget = 100; f.Pending().TryRelease(f.Map, 8);
        Equal(0L, f.Pending().PendingCount, "retry drains pending");
        Equal(40, f.Map.Ground.Sum(t => t.stackCount), "retry neither loses nor duplicates");

        var blocked = new Fixture(); var original = new Thing { def = def, stackCount = 1, forbidden = false };
        blocked.Map.Ground.Add(original); blocked.Add(def, 2);
        rows = StorageWithdrawal.Snapshot(blocked.Net); rows[0].SetRequested(2);
        result = StorageWithdrawal.Execute(blocked.Core, blocked.Net, rows, true);
        Equal(false, original.forbidden, "unrelated ground flag unchanged");
        Equal(2L, result.Pending, "incompatible destination rejected by validator");
        blocked.Map.Ground.Clear(); blocked.Pending().TryRelease(blocked.Map, 8);
        Equal(true, blocked.Map.Ground[0].forbidden, "retry retains forbid choice");
    }
    private static void TradeQuantityEditing()
    {
        var row = new StorageItemRow { Available = 40 };
        row.EditRequested("-25");
        Equal(25L, row.Requested, "trade selling sign maps to withdrawal");
        Equal("-25", row.Buffer, "negative quantity remains visible");
        row.EditRequested("-99"); Equal(40L, row.Requested, "input capped at availability");
        row.EditRequested("-"); Equal(0L, row.Requested, "unfinished sign never retains stale withdrawal");
        Equal("-", row.Buffer, "partial negative input supported");
        row.EditRequested("-10"); row.EditRequested(""); Equal(0L, row.Requested, "clearing input clears request");
        row.EditRequested("25"); Equal(0L, row.Requested, "buy direction unavailable");
        row.EditRequested("-10"); row.EditRequested("garbage"); Equal(10L, row.Requested, "invalid text ignored");
        row.Available = 4294967294L; row.EditRequested("-4294967294");
        Equal(4294967294L, row.Requested, "quantities retain precision above int limit");
        row.EditRequested(long.MinValue.ToString()); Equal(row.Available, row.Requested, "minimum long cannot overflow negation");
    }

    private static void MinifiedPresentation()
    {
        var f = new Fixture(); var inside = new Thing { def = new ThingDef { category = ThingCategory.Building }, variant = "inner building" };
        var outer = new MinifiedThing { def = new ThingDef { stackLimit = 1 }, InnerThing = inside };
        f.Unit.Inventory.Contents.TryAdd(outer, false);
        var rows = StorageWithdrawal.Snapshot(f.Net);
        Equal(inside, rows[0].DisplayThing, "presentation uses inner building");
        Equal(outer, rows[0].Representative, "ownership still tracks actual package");
        rows[0].SetRequested(1);
        var result = StorageWithdrawal.Execute(f.Core, f.Net, rows, false);
        Equal(1L, result.Withdrawn, "package withdrawn once");
        Equal(outer, f.Map.Ground[0], "ground receives package, not detached inner building");
        Equal(inside, ((MinifiedThing)f.Map.Ground[0]).InnerThing, "contained building retained");
    }

    private static void LongCounts()
    {
        var f = new Fixture(); var def = new ThingDef { stackLimit = int.MaxValue };
        // One slot per holder avoids vanilla's unrelated int multiplication in capacity checks.
        f.Unit.SlotCapacity = 1;
        f.Add(def, int.MaxValue);
        var second = new Building_StorageUnit { Map = f.Map, Spawned = true, SlotCapacity = 1 };
        second.node = new CompStorageNode { parent = second };
        f.Map.GetComponent<MapComponent_StorageNetworks>().Register(second.node);
        f.Map.GetComponent<MapComponent_StorageNetworks>().EnsureCurrent();
        second.Inventory.Contents.TryAdd(new Thing { def = def, stackCount = int.MaxValue }, false);
        var row = StorageWithdrawal.Snapshot(f.Net)[0];
        Equal(4294967294L, row.Total, "totals exceed int range");
        row.SetRequested(long.MaxValue); Equal(row.Total, row.Requested, "long quantity clamp");
        row.SetRequested(-10); Equal(0L, row.Requested, "negative quantity clamp");
    }
}
