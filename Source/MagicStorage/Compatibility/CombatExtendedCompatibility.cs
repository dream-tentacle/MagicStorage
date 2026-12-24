using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MagicStorage
{
    // CE keeps the magazine on the turret's gun. Resolve the optional API once
    // so that neither build needs a reference to CombatExtended.dll.
    internal sealed class CombatExtendedCompatibility : IStorageCompatibility
    {
        private static CombatExtendedCompatibility active;
        private Type turretType, ammoThingType;
        private PropertyInfo compAmmo, autoReloadable, lowMagazine, useAmmo, selectedAmmo, currentAmmo;
        private PropertyInfo magSize, curMagCount, cookingOff;
        private FieldInfo reloading, owner, ammoCount, oneAtATime;
        private MethodInfo loadAmmo;
        private bool reportedFailure;

        public string TargetTypeName => "CombatExtended.Building_TurretGunCE";

        public void Apply(Harmony harmony)
        {
            turretType = AccessTools.TypeByName(TargetTypeName);
            var assembly = turretType.Assembly;
            Type user = assembly.GetType("CombatExtended.CompAmmoUser", true);
            Type props = assembly.GetType("CombatExtended.CompProperties_AmmoUser", true);
            Type ammoDef = assembly.GetType("CombatExtended.AmmoDef", true);
            ammoThingType = assembly.GetType("CombatExtended.AmmoThing", true);
            compAmmo = Property(turretType, "CompAmmo", user);
            autoReloadable = Property(turretType, "AutoReloadableNow", typeof(bool));
            lowMagazine = Property(turretType, "AutoReloadableMagazine", typeof(bool));
            reloading = Field(turretType, "isReloading", typeof(bool));
            owner = Field(user, "turret", typeof(Building_Turret));
            useAmmo = Property(user, "UseAmmo", typeof(bool));
            selectedAmmo = Property(user, "SelectedAmmo", ammoDef);
            currentAmmo = Property(user, "CurrentAmmo", ammoDef);
            curMagCount = Property(user, "CurMagCount", typeof(int));
            magSize = Property(user, "MagSize", typeof(int));
            ammoCount = Field(ammoDef, "ammoCount", typeof(int));
            oneAtATime = Field(props, "reloadOneAtATime", typeof(bool));
            cookingOff = Property(ammoThingType, "IsCookingOff", typeof(bool));
            loadAmmo = user.GetMethod("LoadAmmo", new[] { typeof(Thing), typeof(bool) });
            if (loadAmmo == null || loadAmmo.IsStatic || loadAmmo.ReturnType != typeof(void))
                throw new MissingMethodException(user.FullName, "LoadAmmo");
            active = this;
        }

        private static PropertyInfo Property(Type type, string name, Type expected)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property?.PropertyType != expected || !property.CanRead)
                throw new MissingMemberException(type.FullName, name);
            return property;
        }

        private static FieldInfo Field(Type type, string name, Type expected)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field?.FieldType != expected) throw new MissingFieldException(type.FullName, name);
            return field;
        }

        internal static void AddTurrets(Building_FuelSupplier supplier, List<Thing> targets)
        {
            if (active == null) return;
            // Dual-purpose buildings are already in the vanilla refuelable group.
            foreach (Thing target in supplier.Map.listerThings.ThingsInGroup(ThingRequestGroup.AttackTarget))
                if (target is Building_Turret turret && active.turretType.IsInstanceOfType(turret) &&
                    supplier.InSupplyRange(turret) && turret.GetComp<CompRefuelable>() == null)
                    targets.Add(turret);
        }

        internal static void Supply(Building_FuelSupplier supplier, StorageNetwork network,
            Building_Turret turret, bool immediate)
        {
            if (active == null || !active.turretType.IsInstanceOfType(turret)) return;
            try { active.Reload(supplier, network, turret, immediate); }
            catch (Exception exception)
            {
                if (active.reportedFailure) return;
                active.reportedFailure = true;
                Log.Error("[MagicStorage] CE turret supply failed for " + turret.def.defName + ": " + exception);
            }
        }

        private bool Available(Building_FuelSupplier supplier, StorageNetwork network, Building_Turret turret,
            bool requireLowAmmo)
        {
            if (!supplier.CanWork || supplier.Network != network || !supplier.InSupplyRange(turret) ||
                (bool)reloading.GetValue(turret)) return false;
            // CE's low-magazine predicate already includes AutoReloadableNow.
            var condition = requireLowAmmo ? lowMagazine : autoReloadable;
            if (!(bool)condition.GetValue(turret)) return false;
            Map map = supplier.Map;
            return !turret.Position.Fogged(map) && !turret.IsForbidden(Faction.OfPlayer) && !turret.IsBurning() &&
                !map.reservationManager.IsReserved(turret) && !map.physicalInteractionReservationManager.IsReserved(turret) &&
                map.designationManager.DesignationOn(turret, DesignationDefOf.Deconstruct) == null &&
                map.designationManager.DesignationOn(turret, DesignationDefOf.Flick) == null &&
                turret.GetComp<CompFlickable>()?.SwitchIsOn != false && turret.AttackVerb?.Bursting != true;
        }

        private int Needed(ThingComp magazine, ThingDef selected)
        {
            if (!(bool)useAmmo.GetValue(magazine) || selectedAmmo.GetValue(magazine) != selected) return 0;
            int loaded = (int)curMagCount.GetValue(magazine);
            // CE unloads the previous rounds as a separate job when switching types.
            if (loaded < 0 || (loaded > 0 && currentAmmo.GetValue(magazine) != selected)) return 0;
            return (int)magSize.GetValue(magazine) - loaded;
        }

        private bool Usable(Thing item, ThingDef selected) =>
            item != null && !item.Destroyed && item.def == selected && ammoThingType.IsInstanceOfType(item) &&
            !(bool)cookingOff.GetValue(item) && item.TryGetComp<CompApparelReloadable>() == null;

        private void Reload(Building_FuelSupplier supplier, StorageNetwork network, Building_Turret turret, bool immediate)
        {
            if (!Available(supplier, network, turret, requireLowAmmo: !immediate)) return;
            var magazine = compAmmo.GetValue(turret) as ThingComp;
            if (magazine == null || owner.GetValue(magazine) != turret) return;
            var selected = selectedAmmo.GetValue(magazine) as ThingDef;
            // Only ordinary rounds have a one-to-one relationship with magazine capacity.
            if (selected == null || (int)ammoCount.GetValue(selected) != 1 || network.GetTotalCount(selected) <= 0) return;
            int remaining = Needed(magazine, selected);
            if (remaining <= 0) return;

            using (var transfer = new StorageMaterialTransaction(supplier.Map, supplier.Position))
            {
                foreach (Thing stack in network.EnumerateStacksForTransfer(selected))
                {
                    if (!Usable(stack, selected)) continue;
                    int count = Math.Min(remaining, network.AvailableToWithdraw(stack));
                    if (count <= 0) continue;
                    if (!transfer.AddShared(stack, count, network, supplier)) return;
                    remaining -= count;
                    if (remaining == 0) break;
                }
                if (!transfer.TryStage()) return;
                // Check the threshold only at the start. A magazine can span several stacks.
                foreach (var request in transfer.Requests)
                {
                    if (!Available(supplier, network, turret, requireLowAmmo: false) || compAmmo.GetValue(turret) != magazine ||
                        owner.GetValue(magazine) != turret || Needed(magazine, selected) < request.Count ||
                        !Usable(request.Received, selected) || request.Received.stackCount != request.Count) return;
                    int before = (int)curMagCount.GetValue(magazine);
                    if (!transfer.Deliver(request, item => LoadStack(magazine, item)) ||
                        request.DeliveredCount != request.Count ||
                        (int)curMagCount.GetValue(magazine) != before + request.Count) return;
                }
            }
        }

        // CE consumes the physical rounds. A single-loader leaves the remainder in the
        // staged stack, so require progress on both sides before submitting another round.
        private bool LoadStack(ThingComp magazine, Thing item)
        {
            var args = new object[] { item, false };
            bool single = (bool)oneAtATime.GetValue(magazine.props);
            int left = item.stackCount;
            int loaded = (int)curMagCount.GetValue(magazine);
            while (left > 0)
            {
                loadAmmo.Invoke(magazine, args);
                if (item.Destroyed) return true;
                left--;
                loaded++;
                if (!single || item.stackCount != left || (int)curMagCount.GetValue(magazine) != loaded ||
                    Needed(magazine, item.def) < left) return false;
            }
            return false;
        }
    }
}
