using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

namespace AirborneLogistics
{
    internal sealed class SoloZones : IDisposable
    {
        private const string Section = "Solo zones";
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<bool> showMapMarkers;
        private readonly ConfigEntry<bool> showMinimapMarkers;
        private readonly ConfigEntry<KeyboardShortcut> attachmentKey;
        private readonly ConfigEntry<KeyboardShortcut> toggleKey;
        private readonly ConfigEntry<KeyboardShortcut> repositionKey;
        private readonly ConfigEntry<float> radius;
        private readonly ConfigEntry<float> dwell;
        private readonly ConfigEntry<float> interval;
        private readonly string mapPath;
        private readonly List<ResupplyZone> fixedZones = new();
        private readonly ManualLogSource log;
        private readonly LogisticsAircraftSpawner aircraftSpawner;
        private ZoneMapMarkers? markers = new ZoneMapMarkers();
        private ResupplyZone? temporaryZone;
        private AircraftResupplyZone? attachedZone;
        private FactionHQ? faction;
        private Mission? activeMission;
        private string? repositionNotice;
        private float repositionNoticeUntil;
        private readonly Dictionary<Player, DwellState> tracking = new();
        private readonly List<Player> disconnectedPlayers = new();

        private sealed class DwellState
        {
            internal readonly Aircraft Aircraft;
            internal readonly ResupplyZone Zone;
            internal float NextTransfer;
            internal bool BeganService;

            internal DwellState(Aircraft aircraft, ResupplyZone zone, float nextTransfer)
            {
                Aircraft = aircraft;
                Zone = zone;
                NextTransfer = nextTransfer;
            }
        }

        internal SoloZones(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            aircraftSpawner = new LogisticsAircraftSpawner(config, log, Section);
            enabled = config.Bind(Section, "Enabled", false, "Enable automatic servicing in a private listen-host mission.");
            showMapMarkers = config.Bind(Section, "ShowMapMarkers", true, "Show zone centers and boundaries on the expanded tactical map.");
            showMinimapMarkers = config.Bind(Section, "ShowMinimapMarkers", true, "Show zone center markers on the cockpit minimap.");
            attachmentKey = config.Bind(Section, "ToggleAircraftZone", new KeyboardShortcut(KeyCode.F10),
                "Select one friendly AI aircraft on the expanded map and press this key to attach or remove a moving test zone.");
            toggleKey = config.Bind(Section, "ToggleTestZone", new KeyboardShortcut(KeyCode.F9),
                "Place a temporary zone around your airborne aircraft, or remove the existing test zone.");
            repositionKey = config.Bind(Section, "RepositionTanker", new KeyboardShortcut(KeyCode.F11, KeyCode.LeftShift),
                "Set the tanker orbit center under the cursor on the expanded tactical map.");
            radius = config.Bind(Section, "RadiusMeters", 2000f, new ConfigDescription("Sphere radius in meters.",
                new AcceptableValueRange<float>(1f, 100000f)));
            dwell = config.Bind(Section, "DwellSeconds", 10f, new ConfigDescription("Continuous time inside before the first transfer.",
                new AcceptableValueRange<float>(0f, 300f)));
            interval = config.Bind(Section, "IntervalSeconds", 2f, new ConfigDescription("Seconds between transfers.",
                new AcceptableValueRange<float>(0.25f, 60f)));
            mapPath = config.Bind(Section, "MapPath", "", "Map path printed in the log when placing a test zone.").Value.Trim();
            string centers = config.Bind(Section, "Centers", "", "Global x,y,z centers in meters, separated by |. Requires MapPath.").Value;
            LoadFixedZones(centers);
        }

        internal bool OwnsTanker(Aircraft aircraft) => aircraftSpawner.OwnsAircraft(aircraft);

        internal void Tick(bool probeEnabled, bool chargeForAmmo, bool commanderModeActive)
        {
            if (!probeEnabled || !enabled.Value)
            {
                ResetTracking("zones disabled");
                aircraftSpawner.Suspend();
                markers?.Hide();
                return;
            }

            bool toggle = toggleKey.Value.IsDown();
            bool attach = attachmentKey.Value.IsDown();
            bool reposition = DynamicMap.mapMaximized && repositionKey.Value.IsDown();
            bool spawn = !reposition && aircraftSpawner.IsRequested;
            var network = NetworkManagerNuclearOption.IsLoaded ? NetworkManagerNuclearOption.i : null;
            if (network == null || network.Server == null || !network.Server.Active || !MissionManager.IsRunning || MissionManager.CurrentMission == null)
            {
                ResetMission();
                if (toggle || attach || spawn)
                    log.LogWarning("Test zones require a running hosted mission.");
                return;
            }

            if (activeMission != MissionManager.CurrentMission)
            {
                ResetMission();
                activeMission = MissionManager.CurrentMission;
            }

            if (!GameManager.GetLocalPlayer(out Player host) || host == null || !host.IsServer)
            {
                ResetTracking("no local host player");
                aircraftSpawner.Suspend();
                markers?.Hide();
                return;
            }

            bool hasRemotePlayer = UnitRegistry.playerLookup.Values.Any(player =>
                player != null && player.IsServer && player != host);
            if (hasRemotePlayer)
            {
                if (toggle || attach || spawn)
                    log.LogWarning("Test zone shortcuts are available with only the host connected.");
                toggle = attach = spawn = false;
            }

            if (attachedZone != null && !attachedZone.IsValid)
                RemoveAircraftZone("aircraft unavailable");
            if (attach)
                ToggleAircraftZone(host.HQ);

            if (toggle && temporaryZone != null)
            {
                ResetTracking("test zone removed");
                temporaryZone = null;
                markers?.Hide();
                log.LogInfo("Stationary test zone removed.");
                return;
            }

            string? currentMap = network.MapKey?.Path;
            if (string.IsNullOrWhiteSpace(currentMap))
                currentMap = MissionManager.CurrentMission?.MapKey.Path;
            bool useFixedZones = fixedZones.Count > 0 && string.Equals(mapPath, currentMap, StringComparison.Ordinal);

            if (faction == null || host.HQ == faction)
            {
                var map = SceneSingleton<DynamicMap>.i;
                if (map != null && map.isActiveAndEnabled && DynamicMap.mapMaximized)
                {
                    bool rightClickOrder = !commanderModeActive && Input.GetMouseButtonDown(1) && map.selectedIcons.Count == 1 &&
                        map.selectedIcons[0] is UnitMapIcon icon && aircraftSpawner.OwnsAircraft(icon.unit);
                    if ((reposition || rightClickOrder) && map.TryGetCursorCoordinates(out var destination))
                        ShowRepositionResult(aircraftSpawner.Reposition(destination, host.HQ));
                    else if (reposition)
                        ShowRepositionResult("Point at a location on the tactical map");
                }

                var spawned = aircraftSpawner.Update(spawn, currentMap, host.HQ, host.Aircraft);
                if (spawned != null && spawned != attachedZone?.Aircraft)
                    AttachAircraftZone(spawned, host.HQ);
            }
            else
            {
                aircraftSpawner.Suspend();
                if (spawn)
                    log.LogWarning("Logistics spawning is limited to the faction already assigned to the solo zones.");
            }

            if (toggle)
            {
                var aircraft = host.Aircraft;
                if (!ProbePlugin.IsOccupiedFriendlyAircraft(host, host, aircraft) || !aircraft.LocalSim || aircraft.radarAlt <= 10f)
                {
                    log.LogWarning("Take off and climb above 10 m before placing the test zone.");
                    return;
                }

                var position = aircraft.GlobalPosition();
                temporaryZone = new ResupplyZone("test zone", () => position, radius.Value);
                log.LogInfo(FormattableString.Invariant(
                    $"Stationary test zone placed. MapPath = {currentMap ?? "(unavailable)"}, center = {position.x:R},{position.y:R},{position.z:R}, radius = {radius.Value} m."));
            }

            UpdateMarkers(host, useFixedZones, hasRemotePlayer);
            if (attachedZone == null && (hasRemotePlayer || (temporaryZone == null && !useFixedZones)))
            {
                ResetTracking("no active zone");
                return;
            }

            faction ??= host.HQ;
            var players = UnitRegistry.playerLookup.Values;
            disconnectedPlayers.Clear();
            foreach (var player in tracking.Keys)
            {
                if (player != host && (!player || !player.IsServer || !hasRemotePlayer || !players.Contains(player)))
                    disconnectedPlayers.Add(player);
            }
            foreach (var player in disconnectedPlayers)
                ResetPlayer(player, "player disconnected");

            TrackPlayer(host, host, useFixedZones, hasRemotePlayer, chargeForAmmo);
            if (hasRemotePlayer)
            {
                foreach (var player in players)
                {
                    if (player != null && player != host && player.IsServer)
                        TrackPlayer(host, player, useFixedZones, hasRemotePlayer, chargeForAmmo);
                }
            }
        }

        private void TrackPlayer(Player host, Player player, bool useFixedZones, bool coOp, bool chargeForAmmo)
        {
            var aircraft = player.Aircraft;
            if (!ProbePlugin.IsOccupiedFriendlyAircraft(host, player, aircraft) ||
                aircraft.NetworkHQ != faction || aircraft.radarAlt <= 10f || (!coOp && !aircraft.LocalSim))
            {
                ResetPlayer(player, "no eligible airborne aircraft");
                return;
            }

            var position = aircraft.GlobalPosition();
            tracking.TryGetValue(player, out var state);
            var movingZone = attachedZone?.Zone;
            var zone = state?.Zone;
            if (zone == null || (coOp && zone != movingZone) || !zone.Contains(position))
            {
                zone = !coOp && temporaryZone?.Contains(position) == true ? temporaryZone : null;
                if (zone == null && movingZone?.Contains(position) == true)
                    zone = movingZone;
                if (zone == null && !coOp && useFixedZones)
                    zone = fixedZones.Find(candidate => candidate.Contains(position));
            }

            if (zone == null)
            {
                ResetPlayer(player, "aircraft left the zone");
                return;
            }

            float now = Time.time;
            if (state == null || state.Zone != zone || state.Aircraft != aircraft)
            {
                ResetPlayer(player, "aircraft or zone changed");
                state = new DwellState(aircraft, zone, now + dwell.Value);
                tracking[player] = state;
                log.LogInfo($"Player {player.PlayerIndex} entered {zone.Name}. Servicing starts after {dwell.Value:0.##} continuous seconds.");
            }

            if (now < state.NextTransfer)
                return;

            if (!state.BeganService)
            {
                state.BeganService = true;
                log.LogInfo($"Player {player.PlayerIndex} completed dwell in {zone.Name}.");
            }

            state.NextTransfer = now + interval.Value;
            Service(player, aircraft, chargeForAmmo && !coOp, zone == movingZone);
        }

        private void ShowRepositionResult(string? rejection)
        {
            repositionNotice = rejection;
            repositionNoticeUntil = Time.unscaledTime + 4f;
            if (rejection != null)
                log.LogWarning($"Tanker reposition declined. {rejection}.");
        }

        private void ToggleAircraftZone(FactionHQ hq)
        {
            var map = SceneSingleton<DynamicMap>.i;
            if (map == null || !DynamicMap.mapMaximized || map.selectedIcons.Count != 1 ||
                map.selectedIcons[0] is not UnitMapIcon icon || icon.unit is not Aircraft aircraft ||
                !AircraftResupplyZone.CanAttach(aircraft, hq) || (faction != null && hq != faction))
            {
                log.LogWarning("Select one friendly AI-controlled aircraft on the expanded tactical map, then press the attachment key.");
                return;
            }

            if (attachedZone?.Aircraft == aircraft)
            {
                RemoveAircraftZone("detached by the host");
                return;
            }

            AttachAircraftZone(aircraft, hq);
        }

        private void AttachAircraftZone(Aircraft aircraft, FactionHQ hq)
        {
            if (attachedZone != null)
                RemoveAircraftZone("replaced by another aircraft");
            faction ??= hq;
            attachedZone = new AircraftResupplyZone(aircraft, hq, radius.Value, aircraftSpawner.IsAvailableForService);
            log.LogInfo($"Moving test zone attached to {aircraft.unitName}. The zone is available while the aircraft is airborne.");
        }

        private void RemoveAircraftZone(string reason)
        {
            ResetTracking(reason);
            attachedZone = null;
            log.LogInfo($"Moving test zone removed: {reason}.");
        }

        private void Service(Player player, Aircraft aircraft, bool chargeForAmmo, bool fullPayload)
        {
            float before = aircraft.GetFuelLevel();
            if (before + 0.01f <= aircraft.fuelLevel)
            {
                aircraft.Refuel(null);
                log.LogInfo($"Zone fuel for player {player.PlayerIndex}: {before:P1} to {aircraft.GetFuelLevel():P1}.");
            }

            if (NativeRearm.TrySend(aircraft, -2, chargeForAmmo ? player : null, out string result,
                    automatic: true, fullPayload: fullPayload))
                log.LogInfo($"Zone player {player.PlayerIndex}: {result} Stock rearm pending: {aircraft.HasRequestedRearm}.");
        }

        private void UpdateMarkers(Player host, bool useFixedZones, bool coOp)
        {
            if (faction != null && host.HQ != faction)
            {
                markers?.Hide();
                return;
            }

            try
            {
                string? status = Time.unscaledTime < repositionNoticeUntil && repositionNotice != null
                    ? repositionNotice : aircraftSpawner.MapStatus;
                markers?.Render(!coOp && useFixedZones ? fixedZones : null, coOp ? null : temporaryZone, attachedZone?.Zone,
                    showMapMarkers.Value, showMinimapMarkers.Value, status);
            }
            catch (Exception error)
            {
                markers?.Dispose();
                markers = null;
                log.LogWarning($"Zone map markers stopped for this session. {error}");
            }
        }

        private void LoadFixedZones(string centers)
        {
            if (string.IsNullOrWhiteSpace(centers))
                return;
            if (mapPath.Length == 0)
            {
                log.LogWarning("Fixed resupply zones require a MapPath.");
                return;
            }

            foreach (string text in centers.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!ResupplyZone.TryParseCenter(text, out var center))
                {
                    log.LogWarning($"Ignoring invalid resupply zone center '{text}'. Expected x,y,z in meters.");
                    continue;
                }

                fixedZones.Add(new ResupplyZone($"fixed zone {fixedZones.Count + 1}", () => center, radius.Value));
            }
        }

        private void ResetPlayer(Player player, string reason)
        {
            if (tracking.Remove(player, out var state))
                log.LogInfo($"Player {player.PlayerIndex} servicing reset in {state.Zone.Name}: {reason}.");
        }

        private void ResetTracking(string reason)
        {
            if (tracking.Count > 0)
                log.LogInfo($"Zone servicing reset: {reason}.");
            tracking.Clear();
        }

        private void ResetMission()
        {
            ResetTracking("mission changed");
            temporaryZone = null;
            attachedZone = null;
            repositionNotice = null;
            aircraftSpawner.Reset();
            faction = null;
            activeMission = null;
            markers?.Hide();
        }

        public void Dispose()
        {
            aircraftSpawner.Dispose();
            markers?.Dispose();
        }
    }
}
