using System;
using System.Collections.Generic;
using UnityEngine;

namespace AirborneLogistics
{
    internal static class SamThreats
    {
        internal static List<MissionPlacement.SamEnvelope> Read(FactionHQ faction)
        {
            var threats = new List<MissionPlacement.SamEnvelope>();
            foreach (var unit in UnitRegistry.allUnits)
            {
                if (unit == null || unit.disabled || unit is Aircraft || unit is Ship || unit.weaponStations == null)
                    continue;

                var owner = unit.NetworkHQ;
                if (owner == null || owner == faction || owner.faction == null ||
                    string.Equals(owner.faction.factionName, "Neutral", StringComparison.OrdinalIgnoreCase))
                    continue;

                float range = 0f;
                foreach (var station in unit.weaponStations)
                {
                    var info = station?.WeaponInfo;
                    if (info == null || !info.missile || !(info.effectiveness.antiAir > 0))
                        continue;

                    float maxRange = info.targetRequirements.maxRange;
                    if (float.IsFinite(maxRange))
                        range = Mathf.Max(range, maxRange);
                }

                if (range > 0)
                    threats.Add(new MissionPlacement.SamEnvelope(unit.GlobalPosition(), range));
            }
            return threats;
        }
    }
}
