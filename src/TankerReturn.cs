using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace AirborneLogistics
{
    internal sealed class TankerReturn : IDisposable
    {
        private const string PatchId = "dev.airborne-logistics.probe.tanker-return";
        internal const float AirborneClearance = 150f;
        private readonly ConfigEntry<float> returnFuelPercent;
        private readonly ManualLogSource log;
        private static TankerReturn? activeReturn;
        private Harmony? harmony;
        private bool patchFailed;
        private bool enabled;
        private Pilot? pilot;
        private float nextFuelCheck;
        private float nextParkedCheck;
        private bool waitingForRunway;
        private bool waitingForFuel;
        private Phase phase;

        private enum Phase
        {
            OnStation,
            Landing,
            Parked,
            Departing
        }

        internal TankerReturn(ConfigFile config, ManualLogSource log, string section)
        {
            this.log = log;
            returnFuelPercent = config.Bind(section, "ReturnFuelPercent", 30f, new ConfigDescription(
                "Start the fixed-wing tanker's return for servicing at this fuel percentage. Set to 0 to disable.",
                new AcceptableValueRange<float>(0f, 95f)));
        }

        internal bool InProgress => phase != Phase.OnStation;
        internal bool IsParked => phase == Phase.Parked;
        internal string? Status => phase switch
        {
            Phase.Landing => "Returning to base",
            Phase.Parked => waitingForFuel ? "Waiting for fuel" :
                waitingForRunway ? "Waiting for a clear departure" : "Ground servicing",
            Phase.Departing => "Taking off",
            _ => null
        };

        internal void Update(Aircraft aircraft, FactionHQ faction, LogisticsOrbitState? orbit,
            Func<Aircraft, Airbase, bool> canApproachBase, Func<Aircraft, Airbase, bool> canDepartForOrbit, bool orbitBlocked)
        {
            enabled = true;
            if (!aircraft.LocalSim || !AircraftResupplyZone.CanAttach(aircraft, faction))
                return;

            switch (phase)
            {
                case Phase.OnStation:
                    CheckReturn(aircraft, faction, orbit, canApproachBase, orbitBlocked);
                    break;
                case Phase.Landing:
                    if (pilot != null && pilot.currentState == pilot.AICombatState && aircraft.radarAlt > AirborneClearance)
                    {
                        log.LogWarning("The tanker aborted its approach. Return for servicing will be retried.");
                        ResetCycle();
                        nextFuelCheck = Time.time + 15f;
                    }
                    break;
                case Phase.Parked:
                    if (pilot != null && pilot.currentState == pilot.parkedState && Time.time >= nextParkedCheck)
                    {
                        nextParkedCheck = Time.time + 10f;
                        ServiceAndDepart(aircraft, faction, pilot, canDepartForOrbit);
                    }
                    break;
                case Phase.Departing:
                    if (pilot != null && pilot.AICombatState != null && pilot.currentState == pilot.AICombatState &&
                        aircraft.radarAlt > LogisticsAircraftSpawner.StockTakeoffHandoffAltitude)
                    {
                        ResetCycle();
                        nextFuelCheck = Time.time + 15f;
                        log.LogInfo("Tanker has taken off after ground servicing.");
                    }
                    break;
            }
        }

        private void CheckReturn(Aircraft aircraft, FactionHQ faction, LogisticsOrbitState? orbit,
            Func<Aircraft, Airbase, bool> canApproachBase, bool orbitBlocked)
        {
            if (patchFailed || (!orbitBlocked && returnFuelPercent.Value <= 0) || aircraft.radarAlt <= AirborneClearance ||
                Time.time < nextFuelCheck)
                return;

            nextFuelCheck = Time.time + 2f;
            float fuel = aircraft.GetFuelLevel();
            if ((!orbitBlocked && !(fuel * 100f <= returnFuelPercent.Value)) || aircraft.autopilot is not AutopilotPlane ||
                aircraft.GetAircraftParameters() is not AircraftParameters parameters)
                return;

            var candidate = aircraft.pilots.FirstOrDefault(member => member != null && !member.playerControlled &&
                !member.dead && !member.ejected && (orbit != null && member.currentState == orbit ||
                member.AICombatState != null && member.currentState == member.AICombatState));
            if (candidate == null)
                return;

            // Match the stock landing state's runway query, including its weight-adjusted landing speed.
            var query = new RunwayQuery
            {
                RunwayType = RunwayQueryType.Landing,
                MinSize = parameters.verticalLanding ? aircraft.definition.length : parameters.takeoffDistance,
                LandingSpeed = parameters.verticalLanding ? 0f : parameters.landingSpeed *
                    Mathf.Sqrt(aircraft.GetMass() / aircraft.definition.aircraftInfo.maxWeight),
                TailHook = aircraft.weaponManager.HasTailHook()
            };
            var airbase = faction.GetNearestAirbase(aircraft.transform.position, query);
            if (!CanDepart(airbase, faction, parameters) || !airbase.RequestLanding(aircraft, query).HasValue ||
                !canApproachBase(aircraft, airbase))
            {
                if (!waitingForRunway)
                    log.LogWarning("Tanker needs to return and is waiting for a SAM-clear approach to a suitable friendly base.");
                waitingForRunway = true;
                nextFuelCheck = Time.time + 10f;
                return;
            }

            if (!EnsureParkingPatch())
                return;

            pilot = candidate;
            phase = Phase.Landing;
            activeReturn = this;
            candidate.AILandingState ??= new AIPilotLandingState();
            log.LogInfo(orbitBlocked
                ? "Tanker returning to base because no SAM-clear orbit is available."
                : $"Tanker returning for servicing at {fuel:P0} fuel. Moving resupply suspended.");
            candidate.SwitchState(candidate.AILandingState);
        }

        private void ServiceAndDepart(Aircraft aircraft, FactionHQ faction, Pilot returningPilot,
            Func<Aircraft, Airbase, bool> canDepartForOrbit)
        {
            if (!aircraft.IsLanded() || !(aircraft.speed < 1f))
                return;

            if (!TryGetFriendlyBase(aircraft, faction, out var airbase))
            {
                if (!waitingForRunway)
                    log.LogWarning("Tanker is holding on the ground for access to a friendly airbase.");
                waitingForRunway = true;
                return;
            }

            float target = aircraft.fuelLevel;
            float before = aircraft.GetFuelLevel();
            if (before + 0.01f < target)
                aircraft.Refuel(null);

            float after = aircraft.GetFuelLevel();
            if (!(after + 0.01f >= target))
            {
                if (!waitingForFuel)
                    log.LogWarning($"Tanker is holding at base. Refuel reached {after:P0} of the {target:P0} fuel target.");
                waitingForFuel = true;
                return;
            }

            if (aircraft.GetAircraftParameters() is not AircraftParameters parameters ||
                !CanDepart(airbase, faction, parameters) || !canDepartForOrbit(aircraft, airbase))
            {
                if (!waitingForRunway)
                    log.LogWarning("Tanker is holding at base for a suitable takeoff runway and SAM-clear departure.");
                waitingForRunway = true;
                return;
            }

            if (NativeRearm.TrySend(aircraft, -2, null, out string result, automatic: true))
                log.LogInfo($"Tanker ground service. {result}");

            returningPilot.flightInfo.HasTakenOff = false;
            returningPilot.AITaxiState = new AIPilotTaxiState();
            phase = Phase.Departing;
            log.LogInfo($"Tanker ground service complete at {after:P0} fuel. Taxiing for takeoff.");
            returningPilot.SwitchState(returningPilot.AITaxiState);
        }

        private static bool TryGetFriendlyBase(Aircraft aircraft, FactionHQ faction, [NotNullWhen(true)] out Airbase? airbase) =>
            faction.AnyNearAirbase(aircraft.transform.position, out airbase) &&
            airbase != null && !airbase.disabled && airbase.CurrentHQ == faction;

        private static bool CanDepart([NotNullWhen(true)] Airbase? airbase,
            FactionHQ faction, AircraftParameters parameters) =>
            airbase != null && !airbase.disabled && airbase.CurrentHQ == faction &&
            airbase.IsSuitable(new RunwayQuery
            {
                RunwayType = RunwayQueryType.Takeoff,
                MinSize = parameters.takeoffDistance
            });

        private bool EnsureParkingPatch()
        {
            if (harmony != null)
                return true;

            try
            {
                var patch = new Harmony(PatchId);
                patch.Patch(AccessTools.Method(typeof(AIPilotTaxiState), "Disembark"),
                    prefix: new HarmonyMethod(typeof(TankerReturn), nameof(BeforeDisembark)));
                harmony = patch;
                return true;
            }
            catch (Exception error)
            {
                patchFailed = true;
                log.LogWarning($"Could not enable tanker ground servicing. {error}");
                return false;
            }
        }

        private static bool BeforeDisembark(AIPilotTaxiState __instance) =>
            activeReturn?.TryPark(__instance) != true;

        private bool TryPark(AIPilotTaxiState taxi)
        {
            if (!enabled || phase != Phase.Landing || pilot == null || pilot.AITaxiState != taxi ||
                pilot.currentState != taxi || pilot.parkedState == null)
                return false;

            var aircraft = pilot.aircraft;
            if (aircraft == null || !aircraft.LocalSim || !AircraftResupplyZone.CanAttach(aircraft, aircraft.NetworkHQ) ||
                !aircraft.IsLanded() || !(aircraft.speed < 1f) ||
                !TryGetFriendlyBase(aircraft, aircraft.NetworkHQ, out var airbase))
                return false;

            // The stock taxi state normally dismounts the pilot once stopped.
            var inputs = aircraft.GetInputs();
            inputs.brake = 1f;
            inputs.throttle = 0f;
            // A no-exit landing can reach taxi with a landing reservation still registered.
            foreach (var runway in airbase.runways)
                runway?.DeregisterLanding(aircraft);

            phase = Phase.Parked;
            nextParkedCheck = Time.time;
            waitingForRunway = false;
            pilot.SwitchState(pilot.parkedState);
            return true;
        }

        internal void Suspend() => enabled = false;

        internal void Reset()
        {
            Suspend();
            ResetCycle();
            nextFuelCheck = 0f;
        }

        private void ResetCycle()
        {
            if (activeReturn == this)
                activeReturn = null;
            phase = Phase.OnStation;
            pilot = null;
            waitingForRunway = false;
            waitingForFuel = false;
        }

        public void Dispose()
        {
            Reset();
            harmony?.UnpatchSelf();
        }
    }
}
