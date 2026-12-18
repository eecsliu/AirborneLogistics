using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.SavedMission;
using UnityEngine;

namespace AirborneLogistics
{
    internal sealed class LogisticsAircraftSpawner : IDisposable
    {
        private const float ClearanceMeters = 200f;
        private const float ApproachAreaRadius = 5000f;
        internal const float StockTakeoffHandoffAltitude = 75f;
        private const float ReplacementCooldownSeconds = 300f;
        private const float ReplacementRetrySeconds = 30f;
        private readonly ManualLogSource log;
        private readonly ConfigEntry<string> mapPath;
        private readonly ConfigEntry<string> coordinates;
        private readonly ConfigEntry<Airframe> airframe;
        private readonly ConfigEntry<float> heading;
        private readonly ConfigEntry<KeyboardShortcut> spawnKey;
        private readonly ConfigEntry<bool> autoStart;
        private readonly ConfigEntry<bool> launchFromAirfield;
        private readonly ConfigEntry<bool> allowAirfieldOrbitFallback;
        private readonly ConfigEntry<bool> provisionInitialAirframe;
        private readonly ConfigEntry<bool> orbitEnabled;
        private readonly ConfigEntry<float> orbitRadius;
        private readonly ConfigEntry<PlacementMode> placement;
        private readonly ConfigEntry<float> threatBuffer;
        private readonly ConfigEntry<float> samMargin;
        private readonly ConfigEntry<float> altitudeAboveTerrain;
        private readonly TankerReturn tankerReturn;
        private readonly TankerAudio audio;
        private Aircraft? aircraft;
        private bool announcedAirborne;
        private bool wasOnStation;
        private GlobalPosition orbitCenter;
        private float activeOrbitRadius;
        private bool usingAirfieldOrbit;
        private Pilot? orbitPilot;
        private LogisticsOrbitState? orbit;
        private bool orbitUnavailable;
        private float attachBefore;
        private bool pending;
        private bool initialSpawnAttempted;
        private float nextInitialLaunchAttempt;
        private bool groundLaunchInProgress;
        private PilotBaseState? lastGroundLaunchState;
        private bool waitingForGroundLaunch;
        private bool waitingForOrbit;
        private bool spawnFaulted;
        private float? replacementAllowedAt;
        private float nextReplacementAttempt;
        private float nextThreatCheck;
        private float nextSamCheck;
        private bool orbitBlocked;
        private IReadOnlyList<MissionPlacement.SamEnvelope> samThreats = Array.Empty<MissionPlacement.SamEnvelope>();
        private Missile? lastIncoming;

        private enum Airframe
        {
            Darkreach,
            Tarantula
        }

        private enum PlacementMode
        {
            Fixed,
            MissionRelative
        }

        internal LogisticsAircraftSpawner(ConfigFile config, ManualLogSource log, string section)
        {
            this.log = log;
            tankerReturn = new TankerReturn(config, log, section);
            audio = new TankerAudio(config, log, section);
            spawnKey = config.Bind(section, "SpawnAircraftZone", new KeyboardShortcut(KeyCode.F11),
                "Spawn or reattach the logistics aircraft when available. Replacement has a five-minute cooldown.");
            autoStart = config.Bind(section, "AutoSpawnAtMissionStart", true,
                "Automatically launch a logistics aircraft when a solo hosted mission is ready.");
            launchFromAirfield = config.Bind(section, "LaunchFromAirfield", false,
                "Use a suitable friendly airfield and stock taxi and takeoff to reach the orbit.");
            allowAirfieldOrbitFallback = config.Bind(section, "AllowAirfieldOrbitFallback", true,
                "Use a safe orbit centered on the launch airfield when the planned orbit cannot be reached.");
            provisionInitialAirframe = config.Bind(section, "ProvisionInitialAirframe", true,
                "Reserve one AI airframe for the initial tanker launch if faction stock is empty.");
            mapPath = config.Bind(section, "SpawnMapPath", "", "Only spawn on this map. Use the map path logged by F9.");
            coordinates = config.Bind(section, "SpawnPosition", "", "Logistics air-start position as global x,y,z in meters.");
            airframe = config.Bind(section, "SpawnAirframe", Airframe.Darkreach, "Stock logistics aircraft type.");
            heading = config.Bind(section, "SpawnHeadingDegrees", 0f, "Air-start heading in degrees, clockwise from map north.");
            orbitEnabled = config.Bind(section, "OrbitEnabled", false,
                "Give the spawned aircraft a dedicated orbit around the spawn point when a stock plane autopilot is available.");
            orbitRadius = config.Bind(section, "OrbitRadiusMeters", 6000f, new ConfigDescription(
                "Requested orbit radius. The mod widens it if the aircraft's speed requires a gentler turn.",
                new AcceptableValueRange<float>(2000f, 30000f)));
            placement = config.Bind(section, "SpawnPlacement", PlacementMode.Fixed,
                "Fixed uses the explicit map and position. MissionRelative picks a site around friendly airbases.");
            threatBuffer = config.Bind(section, "ThreatBufferMeters", 15000f, new ConfigDescription(
                "Minimum horizontal margin from the planned orbit edge to opposing airbases.",
                new AcceptableValueRange<float>(2000f, 50000f)));
            samMargin = config.Bind(section, "SamMarginMeters", 3000f, new ConfigDescription(
                "Extra horizontal separation from ground SAM engagement ranges for the tanker.",
                new AcceptableValueRange<float>(1000f, 15000f)));
            altitudeAboveTerrain = config.Bind(section, "OrbitTerrainClearanceMeters", 1200f, new ConfigDescription(
                "Automatic air-start height over the highest sampled terrain in the planned orbit area.",
                new AcceptableValueRange<float>(250f, 4000f)));
        }

        internal bool IsRequested => spawnKey.Value.IsDown();

        internal bool OwnsAircraft(Unit unit) => aircraft != null && aircraft == unit;

        internal string? Reposition(GlobalPosition center, FactionHQ faction)
        {
            if (!orbitEnabled.Value || aircraft == null || !aircraft.LocalSim || aircraft.radarAlt <= 10f ||
                groundLaunchInProgress || tankerReturn.InProgress ||
                orbit == null || orbitPilot == null || orbitPilot.currentState != orbit || orbit.Failure != null ||
                !AircraftResupplyZone.CanAttach(aircraft, faction))
                return "An airborne tanker orbit is required";

            float radius = activeOrbitRadius;
            if (!MissionPlacement.IsInsideMap(center, radius, MissionPlacement.CurrentMapSize()))
                return "Requested orbit is too close to the map edge";

            var destination = MissionPlacement.WithOrbitAltitude(center, radius, altitudeAboveTerrain.Value);
            var position = aircraft.GlobalPosition();
            var offset = position - destination;
            var waypoint = new Vector2(offset.x, offset.z).sqrMagnitude > radius * radius
                ? destination : LogisticsOrbitState.GetWaypoint(destination, position, aircraft.transform.forward, radius);
            var threats = SamThreats.Read(faction);
            float margin = samMargin.Value;
            if (!MissionPlacement.IsOrbitClear(destination, radius, threats, margin) ||
                !MissionPlacement.IsSegmentClear(position, waypoint, threats, margin, allowEscape: true))
                return "Requested orbit or route is blocked";

            samThreats = threats;
            orbitCenter = destination;
            usingAirfieldOrbit = false;
            orbitBlocked = false;
            orbit.Redirect(destination);
            log.LogInfo(FormattableString.Invariant(
                $"Tanker redirected to orbit center {destination.x:R},{destination.y:R},{destination.z:R}."));
            return null;
        }

        internal bool IsAvailableForService(Aircraft candidate) =>
            candidate != aircraft || (!groundLaunchInProgress && !tankerReturn.InProgress && !orbitBlocked && orbit?.IsJoining != true);

        private bool IsOnStation => aircraft != null && aircraft.radarAlt > 10f &&
            IsAvailableForService(aircraft) && AircraftResupplyZone.CanAttach(aircraft, aircraft.NetworkHQ);

        internal string? MapStatus
        {
            get
            {
                if (replacementAllowedAt is float deadline)
                {
                    int seconds = Mathf.Max(0, Mathf.CeilToInt(deadline - Time.time));
                    return seconds > 0 ? $"Replacement in {seconds / 60:00}:{seconds % 60:00}" :
                        spawnFaulted ? "Replacement requires a mission restart" : "Waiting for a clear launch";
                }

                if (aircraft == null)
                    return waitingForOrbit ? "Waiting for a safe orbit" :
                        waitingForGroundLaunch ? "Waiting for an eligible airfield launch" : null;
                return tankerReturn.Status ?? (groundLaunchInProgress ? "Taxiing or taking off" : orbitBlocked ? "Waiting for a clear route" :
                    orbit?.IsJoining == true ? "Joining a clear orbit" :
                    IsOnStation ? "On station" : "Preparing for service");
            }
        }

        private static bool StartingUnitsReady => MissionManager.Objectives?.StartObjective?.Status == ObjectiveStatus.Complete;

        private bool MissionReady(string? currentMap, FactionHQ faction)
        {
            if (string.IsNullOrWhiteSpace(currentMap) || MissionManager.CurrentMission == null ||
                !StartingUnitsReady || faction == null || faction.faction == null ||
                string.Equals(faction.faction.factionName, "Neutral", StringComparison.OrdinalIgnoreCase) ||
                Spawner.i == null || !Spawner.i.IsServer || Encyclopedia.i?.aircraft?.Count is not > 0)
                return false;

            return placement.Value == PlacementMode.Fixed
                ? string.Equals(mapPath.Value.Trim(), currentMap, StringComparison.Ordinal) &&
                  ResupplyZone.TryParseCenter(coordinates.Value, out _)
                : faction.GetAirbases().Any(airbase => airbase != null && !airbase.disabled && airbase.center != null);
        }

        internal Aircraft? Update(bool manualRequest, string? currentMap, FactionHQ faction, Aircraft? hostAircraft)
        {
            float now = Time.time;
            if (aircraft is not null && (aircraft == null || aircraft.disabled || aircraft.HasEjected()))
            {
                string loss = tankerReturn.InProgress ? "Logistics aircraft lost during its return or relaunch" : "Logistics aircraft lost";
                ReleaseOrbit();
                tankerReturn.Reset();
                ResetSamTracking();
                groundLaunchInProgress = false;
                lastGroundLaunchState = null;
                aircraft = null;
                ResetAnnouncements();
                pending = false;
                lastIncoming = null;
                replacementAllowedAt = now + ReplacementCooldownSeconds;
                nextReplacementAttempt = replacementAllowedAt.Value;
                log.LogInfo($"{loss}. Replacement available in 5 minutes of mission time.");
            }

            bool requested = manualRequest;
            if (replacementAllowedAt is float allowedAt)
            {
                if (now < allowedAt)
                {
                    if (manualRequest)
                        log.LogInfo($"Logistics replacement on cooldown. {Mathf.CeilToInt(allowedAt - now)} s remaining.");
                    return null;
                }

                if (!manualRequest && !spawnFaulted && now >= nextReplacementAttempt && MissionReady(currentMap, faction))
                {
                    requested = true;
                    log.LogInfo("Logistics replacement cooldown complete. Launching a replacement.");
                }
            }
            else if (aircraft == null && !initialSpawnAttempted && !spawnFaulted &&
                now >= nextInitialLaunchAttempt && autoStart.Value && MissionReady(currentMap, faction))
            {
                requested = true;
                initialSpawnAttempted = true;
                log.LogInfo("Solo mission is ready. Spawning the configured logistics aircraft.");
            }

            if (requested)
            {
                if (aircraft == null)
                {
                    if (spawnFaulted)
                    {
                        log.LogWarning("Restart the mission before retrying the failed logistics spawn.");
                        return null;
                    }

                    try
                    {
                        if (replacementAllowedAt.HasValue)
                            nextReplacementAttempt = now + ReplacementRetrySeconds;

                        aircraft = Spawn(currentMap, faction, hostAircraft != null ? hostAircraft.GlobalPosition() : null);
                        if (aircraft != null)
                        {
                            initialSpawnAttempted = true;
                            replacementAllowedAt = null;
                        }
                        else if ((waitingForGroundLaunch || waitingForOrbit) && !replacementAllowedAt.HasValue)
                        {
                            initialSpawnAttempted = false;
                            nextInitialLaunchAttempt = now + ReplacementRetrySeconds;
                        }
                    }
                    catch (Exception error)
                    {
                        spawnFaulted = true;
                        pending = false;
                        log.LogError($"The native logistics spawn failed. {error}");
                        return null;
                    }
                }

                if (aircraft != null)
                {
                    pending = true;
                    attachBefore = now + 10f;
                }
            }

            if (aircraft != null)
            {
                if (now >= nextSamCheck)
                {
                    nextSamCheck = now + 2f;
                    samThreats = SamThreats.Read(faction);
                    if (orbit != null && orbitPilot != null && orbitPilot.currentState == orbit)
                        CheckOrbitSafety(faction, aircraft, orbit, activeOrbitRadius);
                }

                tankerReturn.Update(aircraft, faction, orbit, CanApproachBase, CanDepartForOrbit, orbitBlocked);
            }

            MaintainOrbit(faction);
            if (!orbitEnabled.Value && aircraft != null && aircraft.radarAlt > TankerReturn.AirborneClearance)
                groundLaunchInProgress = false;
            UpdateAnnouncements();
            CheckIncomingMissile();
            if (!pending)
                return null;

            if (aircraft != null && AircraftResupplyZone.CanAttach(aircraft, faction))
            {
                pending = false;
                return aircraft;
            }

            if (aircraft == null || aircraft.disabled || now >= attachBefore)
            {
                pending = false;
                log.LogWarning("The spawned logistics aircraft did not become available as a friendly AI aircraft.");
            }

            return null;
        }

        private Aircraft? Spawn(string? currentMap, FactionHQ faction, GlobalPosition? hostPosition)
        {
            waitingForGroundLaunch = false;
            waitingForOrbit = false;
            if (!StartingUnitsReady)
            {
                log.LogWarning("Wait for the mission's starting units before spawning the logistics aircraft.");
                return null;
            }

            if (faction == null || float.IsNaN(heading.Value) || float.IsInfinity(heading.Value))
            {
                log.LogWarning("Logistics spawn requires a friendly faction and a valid heading.");
                return null;
            }

            var spawner = Spawner.i;
            if (spawner == null || !spawner.IsServer)
                return null;

            var threats = SamThreats.Read(faction);
            Airframe preferred = airframe.Value;
            var spawned = TrySpawnAirframe(spawner, preferred, currentMap, faction, hostPosition, threats);
            if (spawned != null || preferred != Airframe.Darkreach || !launchFromAirfield.Value ||
                !(waitingForGroundLaunch || waitingForOrbit))
                return spawned;

            log.LogInfo("Darkreach launch unavailable. Checking Tarantula fallback.");
            bool darkreachWaitingForOrbit = waitingForOrbit;
            waitingForGroundLaunch = false;
            waitingForOrbit = false;
            spawned = TrySpawnAirframe(spawner, Airframe.Tarantula, currentMap, faction, hostPosition, threats);
            if (spawned != null)
                log.LogInfo("Tarantula launched as the logistics fallback.");
            else
                waitingForOrbit |= darkreachWaitingForOrbit;
            return spawned;
        }

        private Aircraft? TrySpawnAirframe(Spawner spawner, Airframe candidate, string? currentMap, FactionHQ faction,
            GlobalPosition? hostPosition, IReadOnlyList<MissionPlacement.SamEnvelope> threats)
        {
            var encyclopedia = Encyclopedia.i;
            string model = candidate.ToString();
            var matches = encyclopedia?.aircraft?.Where(item => item != null && MatchesModel(item, model)).ToArray();
            if (matches == null || matches.Length != 1)
            {
                waitingForGroundLaunch = launchFromAirfield.Value;
                log.LogWarning($"Could not resolve one stock {model} in the native aircraft catalogue.");
                return null;
            }

            var definition = matches[0];
            var parameters = definition.aircraftParameters;
            var prefab = definition.unitPrefab;
            var hardpoints = prefab == null ? null : prefab.GetComponent<Aircraft>()?.weaponManager?.hardpointSets;
            if (parameters == null || hardpoints == null || hardpoints.Length == 0 ||
                !(parameters.takeoffSpeed > 5f) || !(parameters.maxSpeed > parameters.takeoffSpeed))
            {
                waitingForGroundLaunch = launchFromAirfield.Value;
                log.LogWarning($"The {model} prefab failed launch validation " +
                    $"(takeoff speed: {parameters?.takeoffSpeed}, max speed: {parameters?.maxSpeed}, hardpoints: {hardpoints?.Length}).");
                return null;
            }

            var profile = OrbitProfile(parameters);
            float plannedRadius = orbitEnabled.Value ? profile.Radius : 0f;
            bool orbitReady = true;
            GlobalPosition position;
            if (placement.Value == PlacementMode.MissionRelative)
            {
                if (MissionPlacement.TryChooseArchipelagoH14(currentMap, plannedRadius, altitudeAboveTerrain.Value,
                    threats, samMargin.Value, out position))
                    log.LogInfo($"Mission-relative logistics {model} placement at the center of Ignus Archipelago grid H14.");
                else if (!MissionPlacement.TryChoose(faction, hostPosition, plannedRadius, threatBuffer.Value,
                        altitudeAboveTerrain.Value, out position, out string description, threats, samMargin: samMargin.Value))
                {
                    orbitReady = false;
                    log.LogWarning($"Planned {model} orbit unavailable. {description}");
                }
                else
                    log.LogInfo($"Mission-relative logistics {model} placement. {description}");
            }
            else if (string.IsNullOrWhiteSpace(mapPath.Value) ||
                !string.Equals(mapPath.Value.Trim(), currentMap, StringComparison.Ordinal) ||
                !ResupplyZone.TryParseCenter(coordinates.Value, out position))
            {
                log.LogWarning("Fixed logistics spawn requires a matching SpawnMapPath and valid SpawnPosition.");
                return null;
            }

            if (orbitReady && !MissionPlacement.IsInsideMap(position, plannedRadius, MissionPlacement.CurrentMapSize()))
            {
                orbitReady = false;
                log.LogWarning("The planned logistics orbit is too close to the map edge.");
            }

            if (orbitReady && !MissionPlacement.IsOrbitClear(position, plannedRadius, threats, samMargin.Value))
            {
                orbitReady = false;
                log.LogWarning("The planned logistics orbit overlaps a ground SAM engagement area.");
            }

            if (orbitReady && position.y - MissionPlacement.ProbeTerrain(position) < ClearanceMeters)
            {
                log.LogWarning($"Logistics spawn requires at least {ClearanceMeters} m of ground or water clearance.");
                return null;
            }

            bool canTryFallback = launchFromAirfield.Value && orbitEnabled.Value && allowAirfieldOrbitFallback.Value;
            if (!orbitReady && !canTryFallback)
            {
                waitingForOrbit = true;
                return null;
            }

            var loadout = new Loadout();
            for (int index = 0; index < hardpoints.Length; index++)
                loadout.mounts.Add(Loadout.Mount.Empty);

            Aircraft? spawned;
            bool localFallback = false;
            if (launchFromAirfield.Value)
            {
                spawned = orbitReady
                    ? TryGroundLaunch(faction, definition, loadout, position, position, plannedRadius, threats, out _)
                    : null;
                if (spawned == null && canTryFallback)
                {
                    float localRadius = Mathf.Max(2000f, profile.MinimumRadius);
                    spawned = TryGroundLaunch(faction, definition, loadout, null,
                        orbitReady ? position : hostPosition, localRadius, threats, out var localOrbit);
                    if (spawned != null)
                    {
                        position = localOrbit;
                        plannedRadius = localRadius;
                        localFallback = true;
                    }
                }
                if (spawned == null)
                {
                    waitingForOrbit = !orbitReady;
                    waitingForGroundLaunch = orbitReady;
                    return null;
                }
                groundLaunchInProgress = true;
            }
            else
            {
                var rotation = Quaternion.Euler(0f, heading.Value % 360f, 0f);
                float speed = Mathf.Min(parameters.maxSpeed, Mathf.Max(parameters.takeoffSpeed * 1.3f, parameters.cornerSpeed));
                spawned = spawner.SpawnAircraft(null, prefab, loadout, 1f, default, position, rotation,
                    rotation * Vector3.forward * speed, null, faction,
                    "AirborneLogistics_" + Guid.NewGuid().ToString("N").Substring(0, 8), 0.5f, 0.5f);
            }
            if (spawned == null)
                log.LogWarning($"The native spawn call did not return a {model}.");
            else
            {
                orbitCenter = position;
                activeOrbitRadius = plannedRadius;
                usingAirfieldOrbit = localFallback;
                samThreats = threats;
                nextSamCheck = Time.time;
                orbitBlocked = false;
                orbitUnavailable = false;
                lastIncoming = null;
                nextThreatCheck = Time.time;
                log.LogInfo(FormattableString.Invariant(
                    $"Logistics {model} assigned to orbit center {position.x:R},{position.y:R},{position.z:R} on {currentMap}."));
            }
            return spawned;
        }

        private Aircraft? TryGroundLaunch(FactionHQ faction, AircraftDefinition definition, Loadout loadout,
            GlobalPosition? destination, GlobalPosition? preferredSite, float radius,
            IReadOnlyList<MissionPlacement.SamEnvelope> threats, out GlobalPosition assignedOrbit)
        {
            assignedOrbit = default;
            int stock = faction.GetUnitSupply(definition);
            bool provision = stock == 0 && provisionInitialAirframe.Value && !replacementAllowedAt.HasValue;
            if (stock <= 0 && !provision)
            {
                log.LogInfo($"Logistics launch is waiting for a {definition.unitName} in faction airframe supply.");
                return null;
            }

            // Land hangars publish the spawned object synchronously. Deferred carrier slots use a separate stock flow.
            var deferredField = AccessTools.Field(typeof(Hangar), "waitForOpenBeforeSpawn");
            var spawnedField = AccessTools.Field(typeof(Hangar), "spawnedObject");
            if (deferredField == null || spawnedField == null)
                throw new InvalidOperationException("The stock hangar spawn fields are unavailable.");

            var takeoff = new RunwayQuery
            {
                RunwayType = RunwayQueryType.Takeoff,
                MinSize = definition.aircraftParameters.takeoffDistance
            };
            var reference = preferredSite ?? default;
            var mapSize = destination.HasValue ? null : MissionPlacement.CurrentMapSize();
            var fields = MissionManager.GetAllAirbase()
                .Where(entry => entry.Value != null && !entry.Value.disabled && entry.Value.IsServer &&
                    !entry.Value.AttachedAirbase && entry.Value.CurrentHQ == faction &&
                    entry.Value.center != null && entry.Value.IsSuitable(takeoff))
                .Select(entry => (Name: entry.Key, Base: entry.Value, Site: entry.Value.center.GlobalPosition()))
                .OrderBy(entry => new Vector2(entry.Site.x - reference.x, entry.Site.z - reference.z).sqrMagnitude);
            foreach (var field in fields)
            {
                var target = destination ?? field.Site;
                if (!MissionPlacement.IsInsideMap(target, radius, mapSize) ||
                    (destination.HasValue &&
                     (!MissionPlacement.IsOrbitClear(field.Site, ApproachAreaRadius, threats, samMargin.Value) ||
                      !MissionPlacement.IsSegmentClear(field.Site, target, threats, samMargin.Value))))
                    continue;

                foreach (var hangar in field.Base.hangars)
                {
                    if (hangar == null || deferredField.GetValue(hangar) is not false || !hangar.CanSpawnAircraft(definition))
                        continue;

                    if (!destination.HasValue)
                        target = MissionPlacement.WithOrbitAltitude(field.Site, radius, altitudeAboveTerrain.Value);

                    bool accepted;
                    if (provision)
                        faction.ModifyUnitSupply(definition, 1);
                    try
                    {
                        accepted = hangar.TrySpawnAircraft(null, definition, default, loadout, null, 1f).Allowed;
                    }
                    finally
                    {
                        // The synchronous stock AI launch consumes the credit. Remove it if the launch didn't.
                        if (provision && faction.GetUnitSupply(definition) > stock)
                            faction.ModifyUnitSupply(definition, -1);
                    }

                    if (!accepted)
                        continue;

                    if (spawnedField.GetValue(hangar) is not GameObject spawnedObject ||
                        spawnedObject.GetComponent<Aircraft>() is not Aircraft tanker)
                        throw new InvalidOperationException("The accepted stock hangar launch did not report its aircraft.");

                    if (provision)
                        log.LogInfo($"Provisioned one {definition.unitName} for the initial AI tanker launch.");
                    log.LogInfo($"Logistics {definition.unitName} spawned at {field.Name}. Stock AI will taxi and take off.");
                    if (!destination.HasValue)
                        log.LogInfo($"Using a {radius:F0} m fallback orbit above {field.Name}. Ground SAM avoidance is bypassed for this orbit.");
                    assignedOrbit = target;
                    return tanker;
                }
            }

            log.LogInfo($"Logistics launch is waiting for a friendly airfield with a suitable runway, available {definition.unitName} hangar, and SAM-clear departure.");
            return null;
        }

        private static bool MatchesModel(AircraftDefinition definition, string model) =>
            definition.unitName?.IndexOf(model, StringComparison.OrdinalIgnoreCase) >= 0 ||
            definition.aircraftParameters?.aircraftName?.IndexOf(model, StringComparison.OrdinalIgnoreCase) >= 0;

        private void MaintainOrbit(FactionHQ faction)
        {
            if (orbit?.Failure is Exception failure)
            {
                orbitUnavailable = true;
                log.LogWarning($"Logistics orbit released after a native autopilot error. {failure}");
            }

            if (!orbitEnabled.Value || orbitUnavailable || tankerReturn.InProgress || aircraft == null || !aircraft.LocalSim ||
                !AircraftResupplyZone.CanAttach(aircraft, faction))
            {
                ReleaseOrbit();
                return;
            }

            if (orbitPilot != null && orbitPilot.currentState == orbit)
                return;

            var pilot = aircraft.pilots.FirstOrDefault(candidate => candidate != null && !candidate.playerControlled &&
                !candidate.dead && !candidate.ejected && candidate.aircraft == aircraft && candidate.AICombatState != null);
            if (pilot == null)
                return;

            if (groundLaunchInProgress && pilot.currentState != lastGroundLaunchState)
            {
                lastGroundLaunchState = pilot.currentState;
                log.LogInfo($"Logistics departure AI: {pilot.GetCurrentState()}, altitude {aircraft.radarAlt:F0} m AGL, " +
                    $"speed {aircraft.speed:F0} m/s, fuel {aircraft.GetFuelLevel():P0}.");
            }

            // Stock fixed-wing takeoff releases the runway and hands off to combat AI above 75 m AGL.
            // Take over at that handoff so the unarmed tanker does not stay in stock combat tasking.
            if (aircraft.radarAlt <= StockTakeoffHandoffAltitude || pilot.currentState != pilot.AICombatState)
                return;

            if (aircraft.autopilot is not AutopilotPlane || aircraft.GetAircraftParameters() is not AircraftParameters parameters)
            {
                orbitUnavailable = true;
                log.LogWarning("This aircraft has no supported stock plane autopilot for a logistics orbit.");
                return;
            }

            float radius = activeOrbitRadius > 0f ? activeOrbitRadius : OrbitProfile(parameters).Radius;
            float speed = OrbitProfile(parameters).Speed;
            orbitPilot = pilot;
            orbit = new LogisticsOrbitState(orbitCenter, radius, speed);
            var position = aircraft.GlobalPosition();
            if (groundLaunchInProgress || Mathf.Abs(position.y - orbitCenter.y) > LogisticsOrbitState.JoinAltitudeTolerance ||
                new Vector2(position.x - orbitCenter.x, position.z - orbitCenter.z).sqrMagnitude > radius * radius)
                orbit.Redirect(orbitCenter);
            CheckOrbitSafety(faction, aircraft, orbit, radius);
            try
            {
                pilot.SwitchState(orbit);
                groundLaunchInProgress = false;
                lastGroundLaunchState = null;
                log.LogInfo($"Logistics orbit guidance active. Radius {radius:F0} m, target airspeed {speed:F0} m/s.");
            }
            catch (Exception error)
            {
                orbitUnavailable = true;
                ReleaseOrbit();
                log.LogWarning($"Could not enter the logistics orbit. {error}");
            }
        }

        private void CheckOrbitSafety(FactionHQ faction, Aircraft tanker, LogisticsOrbitState guidance, float radius)
        {
            if (usingAirfieldOrbit)
                return;

            var position = tanker.GlobalPosition();
            float margin = samMargin.Value;
            if (MissionPlacement.IsOrbitClear(orbitCenter, radius, samThreats, margin) &&
                MissionPlacement.IsSegmentClear(position, guidance.NextWaypoint(position, tanker.transform.forward),
                    samThreats, margin, allowEscape: guidance.IsJoining))
            {
                orbitBlocked = false;
                return;
            }

            if (TryFindClearOrbit(faction, position, radius, out var destination, out var description))
            {
                orbitCenter = destination;
                guidance.Redirect(destination);
                orbitBlocked = false;
                log.LogInfo($"Logistics aircraft relocating to avoid a ground SAM. {description}");
                return;
            }

            if (MissionPlacement.TryChooseHoldingOrbit(position, radius, altitudeAboveTerrain.Value, samThreats,
                    margin, out destination))
            {
                orbitCenter = destination;
                guidance.Redirect(destination);
                orbitBlocked = false;
                log.LogInfo("Logistics aircraft diverting to a SAM-clear holding orbit.");
                return;
            }

            if (!orbitBlocked)
                log.LogWarning("No SAM-clear tanker orbit or relocation leg found. Moving service suspended while seeking a safe route or return.");
            orbitBlocked = true;
        }

        private bool CanApproachBase(Aircraft tanker, Airbase airbase)
        {
            if (samThreats.Count == 0)
                return true;
            if (airbase.center == null)
                return false;

            var site = airbase.center.GlobalPosition();
            if (IsLocalOrbitAirfield(site))
                return true;

            return MissionPlacement.IsOrbitClear(site, ApproachAreaRadius, samThreats, samMargin.Value) &&
                MissionPlacement.IsSegmentClear(tanker.GlobalPosition(), site, samThreats, samMargin.Value, allowEscape: true);
        }

        private bool CanDepartForOrbit(Aircraft tanker, Airbase airbase)
        {
            if (samThreats.Count == 0)
                return true;
            if (airbase.center != null && IsLocalOrbitAirfield(airbase.center.GlobalPosition()))
                return true;

            if (!CanApproachBase(tanker, airbase))
                return false;
            if (!orbitEnabled.Value || tanker.GetAircraftParameters() is not AircraftParameters parameters)
                return true;

            var position = tanker.GlobalPosition();
            float radius = activeOrbitRadius > 0f ? activeOrbitRadius : OrbitProfile(parameters).Radius;
            if (MissionPlacement.IsOrbitClear(orbitCenter, radius, samThreats, samMargin.Value) &&
                MissionPlacement.IsSegmentClear(position, orbitCenter, samThreats, samMargin.Value))
                return true;

            if (!TryFindClearOrbit(tanker.NetworkHQ, position, radius, out var destination, out var description))
                return false;

            orbitCenter = destination;
            usingAirfieldOrbit = false;
            log.LogInfo($"Logistics aircraft will rejoin at a new SAM-clear orbit after takeoff. {description}");
            return true;
        }

        private bool IsLocalOrbitAirfield(GlobalPosition site) =>
            usingAirfieldOrbit && new Vector2(site.x - orbitCenter.x, site.z - orbitCenter.z).sqrMagnitude < 1f;

        private bool TryFindClearOrbit(FactionHQ faction, GlobalPosition origin, float radius,
            out GlobalPosition destination, out string description) =>
            MissionPlacement.TryChoose(faction, origin, radius, threatBuffer.Value, altitudeAboveTerrain.Value,
                out destination, out description, samThreats, origin, samMargin.Value);

        private void ResetSamTracking()
        {
            samThreats = Array.Empty<MissionPlacement.SamEnvelope>();
            nextSamCheck = 0f;
            orbitBlocked = false;
            usingAirfieldOrbit = false;
        }

        private (float Radius, float Speed, float MinimumRadius) OrbitProfile(AircraftParameters parameters)
        {
            float speed = Mathf.Min(parameters.maxSpeed,
                Mathf.Max(parameters.takeoffSpeed * 1.35f, parameters.landingSpeed * 1.45f));
            float minimumRadius = speed * speed / (9.81f * Mathf.Tan(18f * Mathf.Deg2Rad));
            return (Mathf.Max(orbitRadius.Value, minimumRadius), speed, minimumRadius);
        }

        private void CheckIncomingMissile()
        {
            if (aircraft == null || aircraft.disabled || Time.time < nextThreatCheck)
                return;

            nextThreatCheck = Time.time + 1f;
            var warnings = aircraft.GetMissileWarningSystem();
            if (warnings == null || !warnings.TryGetNearestIncoming(out var missile) || missile == null)
            {
                lastIncoming = null;
                return;
            }

            if (missile == lastIncoming)
                return;

            lastIncoming = missile;
            log.LogInfo($"Logistics aircraft {aircraft.unitName} reports an incoming {missile.unitName}. " +
                (orbitPilot != null && orbitPilot.currentState == orbit ? "Holding the logistics orbit." : "Using stock AI."));
        }

        private void ReleaseOrbit()
        {
            var departingOrbit = orbit;
            var pilot = orbitPilot;
            orbitPilot = null;
            orbit = null;

            if (departingOrbit != null && pilot != null && pilot.currentState == departingOrbit &&
                pilot.aircraft != null && pilot.aircraft.IsServer &&
                !pilot.aircraft.disabled && !pilot.aircraft.HasEjected() && pilot.aircraft.Player == null &&
                !pilot.playerControlled && !pilot.dead && !pilot.ejected)
                pilot.SwitchState(pilot.AICombatState);
        }

        private void UpdateAnnouncements()
        {
            if (tankerReturn.IsParked)
                announcedAirborne = false;
            else if (!announcedAirborne && aircraft != null && aircraft.radarAlt > 10f)
            {
                announcedAirborne = true;
                audio.Enqueue("texaco_one_airborne");
            }

            bool onStation = IsOnStation;
            if (onStation && !wasOnStation)
                audio.Enqueue("texaco_one_on_station");
            wasOnStation = onStation;
            audio.Update();
        }

        private void ResetAnnouncements()
        {
            announcedAirborne = false;
            wasOnStation = false;
            audio.Stop();
        }

        internal void Reset()
        {
            Suspend();
            ResetAnnouncements();
            tankerReturn.Reset();
            ResetSamTracking();
            aircraft = null;
            initialSpawnAttempted = false;
            nextInitialLaunchAttempt = 0f;
            waitingForGroundLaunch = false;
            waitingForOrbit = false;
            groundLaunchInProgress = false;
            lastGroundLaunchState = null;
            lastIncoming = null;
            pending = false;
            spawnFaulted = false;
            replacementAllowedAt = null;
            nextReplacementAttempt = 0f;
        }

        internal void Suspend()
        {
            audio.Stop();
            tankerReturn.Suspend();
            ReleaseOrbit();
        }

        public void Dispose()
        {
            Suspend();
            audio.Dispose();
            tankerReturn.Dispose();
        }
    }
}
