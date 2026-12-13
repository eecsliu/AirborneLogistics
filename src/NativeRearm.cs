using System;
using System.Linq;
using NuclearOption.Networking;

namespace AirborneLogistics
{
    internal static class NativeRearm
    {
        internal static bool TrySend(Aircraft aircraft, int stationIndex, Player? payer, out string result,
            bool automatic = false, bool allowPendingRearm = false, bool fullPayload = false)
        {
            var stations = aircraft.weaponStations;
            if (aircraft.countermeasureManager == null || stations == null ||
                stations.Count == 0 || stations.Any(station => !IsReadable(station)))
            {
                result = "Rearm skipped. The aircraft's station or countermeasure data is incomplete.";
                return false;
            }

            if (stationIndex < -2 || stationIndex >= stations.Count)
            {
                result = "Use -2 for all eligible stations, -1 for flares only, or an existing station index.";
                return false;
            }

            if (payer != null && !aircraft.LocalSim)
            {
                result = "Paid rearm requires locally simulated ammo counts to verify the delivery before charging.";
                return false;
            }

            if (stationIndex >= 0 && !IsEligible(stations[stationIndex]))
            {
                result = $"Station {stationIndex} is ineligible.";
                return false;
            }

            var quantities = new int[stations.Count];
            var startingAmmo = new int[stations.Count];
            var prices = new float[stations.Count];
            double remaining = payer == null ? 0 : payer.Allocation;
            bool missileSelected = false;
            if (!IsNonnegativeFinite(remaining))
                remaining = 0;

            // Spend in station order, with whole linked-gun increments and individual missile mounts.
            for (int index = 0; index < stations.Count; index++)
            {
                var station = stations[index];
                if (!(stationIndex == -2 || stationIndex == index) || !IsEligible(station))
                    continue;

                int increment = station.Weapons[0] is MountedMissile ? 1 : station.Weapons.Count;
                int steps = MissingIncrements(station);
                if (payer == null && (!automatic || fullPayload))
                {
                    quantities[index] = (stationIndex == -2 ? steps : Math.Min(steps, 1)) * increment;
                    continue;
                }

                float price = payer == null ? 0 : station.WeaponInfo.costPerRound;
                if (!IsNonnegativeFinite(price))
                    continue;

                bool missileStation = station.WeaponInfo.missile ||
                    IsUnclassifiedMount(station.WeaponInfo, station.Weapons[0]);
                if (missileStation)
                {
                    if (missileSelected || increment != 1)
                        continue;

                    steps = Math.Min(steps, 1);
                }

                double costPerIncrement = (double)price * increment;
                if (costPerIncrement > 0)
                    steps = (int)Math.Min(steps, Math.Floor(remaining / costPerIncrement));

                quantities[index] = steps * increment;
                missileSelected |= missileStation && steps > 0;
                startingAmmo[index] = station.GetAmmoTotal();
                prices[index] = price;
                remaining = Math.Max(0, remaining - steps * costPerIncrement);
            }

            if (stationIndex >= 0 && quantities[stationIndex] == 0)
            {
                result = $"Station {stationIndex} has no available or affordable rearm increment.";
                return false;
            }

            if (automatic && quantities.All(quantity => quantity == 0) &&
                (aircraft.GetComponentInChildren<FlareEjector>() == null ||
                 aircraft.countermeasureManager.GetFlareAmmoProportion() >= 1f))
            {
                result = "No eligible supplies needed or affordable.";
                return false;
            }

            // Vanilla clears the pending supply request if every station is full after the RPC.
            // Solo zones and paid servicing can fulfill that request when the local aircraft reaches full ammo.
            bool overridingPendingRearm = !automatic && payer == null && aircraft.HasRequestedRearm && allowPendingRearm;
            if (!automatic && payer == null && aircraft.HasRequestedRearm && !overridingPendingRearm &&
                (!aircraft.LocalSim || !Enumerable.Range(0, stations.Count).Any(index =>
                    LeavesDeficit(stations[index], quantities[index]))))
            {
                result = "Rearm skipped. A stock rearm request is pending and this transfer could clear it. " +
                    "Complete stock rearm or use a fresh aircraft, then inspect it before retrying.";
                return false;
            }

            // The stock aircraft HUD reads Rearmer.unitName. The receiver is an existing networked Unit.
            float charge = 0;
            try
            {
                aircraft.RpcRearm(new RearmEventArgs { Rearmer = aircraft, Stations = quantities });
            }
            finally
            {
                if (payer != null)
                {
                    double deliveredCost = 0;
                    for (int index = 0; index < stations.Count; index++)
                    {
                        if (quantities[index] == 0)
                            continue;

                        int delivered = stations[index].GetAmmoTotal() - startingAmmo[index];
                        deliveredCost += Math.Clamp(delivered, 0, quantities[index]) * (double)prices[index];
                    }

                    charge = (float)deliveredCost;
                    if (charge > 0)
                        payer.AddAllocation(-charge);
                }
            }

            var transfers = Enumerable.Range(0, quantities.Length)
                .Where(index => quantities[index] > 0)
                .Select(index => $"station {index} +{quantities[index]}");
            string transferSummary = string.Join(", ", transfers);
            result = transferSummary.Length == 0
                ? "Sent native rearm with zero rounds at all stations to test flare refill."
                : $"Sent native rearm requesting {transferSummary}. The native event also services flares.";
            if (payer != null)
                result += $" Ammunition charge: {charge:0.00####}. Remaining allocation: {payer.Allocation:0.00####}.";
            if (overridingPendingRearm)
                result += " Manual pending-stock-rearm override used.";
            return true;
        }

        internal static bool IsReadable(WeaponStation station) =>
            station?.Weapons != null && station.Weapons.Count > 0 && station.Weapons.All(weapon => weapon != null);

        internal static bool IsEligible(WeaponStation station) =>
            IsReadable(station) && !station.Cargo && IsConventional(station.WeaponInfo, station.Weapons[0]) &&
            station.Weapons.All(weapon => weapon.Rearmable && !(weapon is MountedCargo) &&
                IsConventional(weapon.info, weapon) && (weapon is MountedMissile) == (station.Weapons[0] is MountedMissile));

        private static bool IsConventional(WeaponInfo info, Weapon weapon) =>
            info != null && !info.nuclear && !info.cargo &&
            (info.gun || info.missile || info.bomb || IsUnclassifiedMount(info, weapon));

        // Some rockets (e.g. AGR-24) use native missile mounts without the missile flag.
        private static bool IsUnclassifiedMount(WeaponInfo info, Weapon weapon) =>
            weapon is MountedMissile && !info.gun && !info.missile && !info.bomb &&
            !info.troops && !info.sling && !info.jammer && !info.energy;

        private static bool LeavesDeficit(WeaponStation station, int quantity)
        {
            if (quantity == 0)
                return station.GetAmmoTotal() != station.FullAmmo;

            return station.GetAmmoTotal() + quantity < station.Weapons.Sum(weapon => weapon.GetFullAmmo());
        }

        private static bool IsNonnegativeFinite(double amount) =>
            amount >= 0 && !double.IsInfinity(amount);

        private static int MissingIncrements(WeaponStation station)
        {
            if (station.Weapons[0] is MountedMissile)
                return station.Weapons.Count(weapon => weapon.GetAmmoLoaded() == 0);

            // Native rearm splits the same quantity across linked barrels.
            return station.Weapons.Min(weapon => Math.Max(0, weapon.GetFullAmmo() - weapon.GetAmmoTotal()));
        }
    }
}
