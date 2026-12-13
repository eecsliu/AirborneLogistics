using System;
using System.Linq;

namespace AirborneLogistics
{
    internal sealed class AircraftResupplyZone
    {
        private readonly FactionHQ faction;
        private readonly Func<Aircraft, bool> canService;

        internal AircraftResupplyZone(Aircraft aircraft, FactionHQ faction, float radius, Func<Aircraft, bool> canService)
        {
            Aircraft = aircraft;
            this.faction = faction;
            this.canService = canService;
            Zone = new ResupplyZone($"moving zone ({aircraft.unitName})", GetCenter, radius);
        }

        internal Aircraft Aircraft { get; }
        internal ResupplyZone Zone { get; }
        internal bool IsValid => CanAttach(Aircraft, faction);

        internal static bool CanAttach(Aircraft aircraft, FactionHQ faction) =>
            aircraft != null && faction != null && aircraft.NetworkHQ == faction &&
            aircraft.IsServer && aircraft.networked && !aircraft.disabled && !aircraft.HasEjected() && aircraft.Player == null &&
            aircraft.pilots != null && aircraft.pilots.Any(pilot =>
                pilot != null && !pilot.playerControlled && !pilot.dead && !pilot.ejected);

        private GlobalPosition? GetCenter() =>
            IsValid && Aircraft.radarAlt > 10f && canService(Aircraft) ? Aircraft.GlobalPosition() : null;
    }
}
