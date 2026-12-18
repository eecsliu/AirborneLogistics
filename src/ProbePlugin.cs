using System;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace AirborneLogistics
{
    [BepInPlugin(PluginId, "Airborne Logistics Probe", "0.6.13")]
    [BepInDependency(GroundControlId, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class ProbePlugin : BaseUnityPlugin
    {
        private const string PluginId = "dev.airborne-logistics.probe";
        private const string GroundControlId = "com.groundcontrol.rts";
        private const string TestedBuild = "0.35";
        private ConfigEntry<bool> enabledAtStartup = null!;
        private ConfigEntry<int> playerIndex = null!;
        private ConfigEntry<int> stationIndex = null!;
        private ConfigEntry<bool> chargeForAmmo = null!;
        private ConfigEntry<bool> allowPendingRearm = null!;
        private ConfigEntry<KeyboardShortcut> inspectKey = null!;
        private ConfigEntry<KeyboardShortcut> fuelKey = null!;
        private ConfigEntry<KeyboardShortcut> rearmKey = null!;
        private SoloZones? soloZones;
        private Func<bool>? commanderModeActive;
        private bool groundControlLoaded;
        private Harmony? groundControlHarmony;
        private static SoloZones? groundControlZones;
        private bool armed;

        private void Awake()
        {
            enabledAtStartup = Config.Bind("Probe", "Enabled", false, "Enable the local diagnostic hotkeys at startup in a private test session.");
            playerIndex = Config.Bind("Probe", "TargetPlayerIndex", -1, "Current server player index. Use the inspect shortcut to list players.");
            stationIndex = Config.Bind("Probe", "RearmStationIndex", -2,
                "Use -2 for a free refill of all eligible stations, -1 for flares only, or a station index from the snapshot.");
            chargeForAmmo = Config.Bind("Probe", "ChargeForAmmo", false,
                "Buy eligible ammunition at stock prices. Each press buys at most one missile and tops up guns.");
            allowPendingRearm = Config.Bind("Probe", "AllowPendingRearm", false,
                "Allow one free manual F8 transfer while a stock rearm request is pending. The native event may clear the request.");
            inspectKey = Config.Bind("Shortcuts", "Inspect", new KeyboardShortcut(KeyCode.F6), "List players and inspect the selected aircraft.");
            fuelKey = Config.Bind("Shortcuts", "Refuel", new KeyboardShortcut(KeyCode.F7), "Refuel the selected aircraft.");
            rearmKey = Config.Bind("Shortcuts", "Rearm", new KeyboardShortcut(KeyCode.F8), "Rearm the selected aircraft.");
            armed = enabledAtStartup.Value && Application.version == TestedBuild;
            if (enabledAtStartup.Value && !armed)
                Logger.LogWarning($"Probe disabled for game version {Application.version}. This build targets {TestedBuild}.");
            else if (armed)
            {
                if (Chainloader.PluginInfos.TryGetValue(GroundControlId, out var groundControl) &&
                    groundControl.Instance is BaseUnityPlugin commander && commander)
                {
                    groundControlLoaded = true;
                    var getter = commander.GetType()
                        .GetProperty("IsCommanderModeActive", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetGetMethod(nonPublic: true);
                    if (getter != null && getter.ReturnType == typeof(bool))
                        commanderModeActive = (Func<bool>)getter.CreateDelegate(typeof(Func<bool>), commander);
                    else
                    {
                        commanderModeActive = () => true;
                        Logger.LogWarning("Ground Control commander state is unavailable. Logistics map right-click is disabled.");
                    }
                }
                soloZones = new SoloZones(Config, Logger);
                if (groundControlLoaded)
                    ProtectTankerFromAirCommand(groundControl!.Instance.GetType().Assembly);
                Logger.LogInfo($"Probe ready for private listen-host missions. Inspect: {DiagnosticShortcut(inspectKey.Value, KeyCode.F6, KeyCode.Insert)}. Refuel: {DiagnosticShortcut(fuelKey.Value, KeyCode.F7, KeyCode.PageUp)}. Rearm: {DiagnosticShortcut(rearmKey.Value, KeyCode.F8, KeyCode.PageDown)}.");
            }
        }

        private void ProtectTankerFromAirCommand(Assembly assembly)
        {
            var service = assembly.GetType("GroundControlRts.CommanderAirCommandService");
            var eligibility = service?.GetMethod("IsTaskableAircraft", BindingFlags.Static | BindingFlags.NonPublic,
                binder: null, types: new[] { typeof(Aircraft) }, modifiers: null);
            if (eligibility == null || eligibility.ReturnType != typeof(bool))
            {
                Logger.LogWarning("Ground Control Air Command eligibility hook is unavailable.");
                return;
            }

            try
            {
                groundControlHarmony = new Harmony(PluginId);
                groundControlHarmony.Patch(eligibility,
                    postfix: new HarmonyMethod(typeof(ProbePlugin), nameof(ExcludeLogisticsTanker)));
                groundControlZones = soloZones;
            }
            catch (Exception error)
            {
                Logger.LogWarning($"Ground Control Air Command eligibility hook could not be installed. {error}");
            }
        }

        private static void ExcludeLogisticsTanker(Aircraft __0, ref bool __result)
        {
            if (__result && groundControlZones?.OwnsTanker(__0) == true)
                __result = false;
        }

        private KeyboardShortcut DiagnosticShortcut(KeyboardShortcut configured, KeyCode defaultKey, KeyCode alternateKey)
        {
            return groundControlLoaded && configured.MainKey == defaultKey && !configured.Modifiers.Any()
                ? new KeyboardShortcut(alternateKey, KeyCode.LeftControl)
                : configured;
        }

        private void OnDestroy()
        {
            groundControlZones = null;
            groundControlHarmony?.UnpatchSelf();
            soloZones?.Dispose();
        }

        private void Update()
        {
            if (!armed)
                return;

            try
            {
                soloZones?.Tick(enabledAtStartup.Value, chargeForAmmo.Value, commanderModeActive?.Invoke() == true);
            }
            catch (Exception error)
            {
                soloZones?.Dispose();
                soloZones = null;
                groundControlZones = null;
                Logger.LogError($"Automatic zone servicing stopped for this session. {error}");
            }

            bool inspect = DiagnosticShortcut(inspectKey.Value, KeyCode.F6, KeyCode.Insert).IsDown();
            bool fuel = DiagnosticShortcut(fuelKey.Value, KeyCode.F7, KeyCode.PageUp).IsDown();
            bool rearm = DiagnosticShortcut(rearmKey.Value, KeyCode.F8, KeyCode.PageDown).IsDown();
            if (!inspect && !fuel && !rearm)
                return;

            try
            {
                RunProbe(inspect, fuel, rearm);
            }
            catch (Exception error)
            {
                Logger.LogError($"Probe stopped with an error. Inspect aircraft state before retrying. {error}");
            }
        }

        private void RunProbe(bool inspect, bool fuel, bool rearm)
        {
            var network = NetworkManagerNuclearOption.IsLoaded ? NetworkManagerNuclearOption.i : null;
            if (network == null || network.Server == null || !network.Server.Active || !MissionManager.IsRunning ||
                !GameManager.GetLocalPlayer(out Player host) || host == null || !host.IsServer)
            {
                Logger.LogWarning("Probe requires a running listen-host mission.");
                return;
            }

            Config.Reload();
            if (!enabledAtStartup.Value)
                return;

            var players = UnitRegistry.playerLookup.Values
                .Where(player => player != null && player.IsServer)
                .Append(host)
                .Distinct()
                .ToArray();
            if (inspect)
            {
                foreach (var player in players)
                    Logger.LogInfo($"Player {player.PlayerIndex}, host={player == host}, aircraft={Describe(player.Aircraft)}");
            }

            var targets = players.Where(player => player.PlayerIndex == playerIndex.Value).ToArray();
            if (targets.Length != 1 || playerIndex.Value < 0)
            {
                Logger.LogWarning("Set TargetPlayerIndex to one current player from the inspect roster.");
                return;
            }

            var target = targets[0];
            var aircraft = target.Aircraft;
            if (inspect)
            {
                if (aircraft != null)
                {
                    LogSnapshot("Inspect", target, aircraft);
                    var rejection = AircraftRejection(host, target, aircraft);
                    if (rejection != null)
                        Logger.LogInfo($"Player {target.PlayerIndex} ineligible: {rejection}");
                }
                return;
            }

            if (fuel && rearm)
            {
                Logger.LogWarning("Trigger only one resource operation at a time.");
                return;
            }

            if (!IsOccupiedFriendlyAircraft(host, target, aircraft))
            {
                Logger.LogWarning($"Player {target.PlayerIndex} ineligible: {AircraftRejection(host, target, aircraft)}");
                return;
            }

            LogSnapshot("Before", target, aircraft);
            if (fuel)
            {
                aircraft.Refuel(null);
                Logger.LogInfo($"Sent native refuel for player {target.PlayerIndex} using their existing fuel target.");
            }
            else
            {
                if (!NativeRearm.TrySend(aircraft, stationIndex.Value, chargeForAmmo.Value ? target : null, out string result,
                        allowPendingRearm: allowPendingRearm.Value))
                {
                    Logger.LogWarning(result);
                    return;
                }

                Logger.LogInfo(result);
            }

            LogSnapshot("Immediately after", target, aircraft);
            StartCoroutine(LogAfterReplication(network, host, target, aircraft));
        }

        internal static bool IsOccupiedFriendlyAircraft(Player host, Player target, [NotNullWhen(true)] Aircraft? aircraft) =>
            aircraft != null && AircraftRejection(host, target, aircraft) == null;

        private static string? AircraftRejection(Player host, Player target, Aircraft? aircraft)
        {
            if (aircraft == null) return "No aircraft assigned.";
            if (aircraft.disabled) return "Aircraft is disabled.";
            if (!aircraft.IsServer || !aircraft.networked) return "Aircraft is not networked on the server.";
            if (aircraft.Player != target) return "Aircraft player does not match the target.";
            if (target.PilotDismounted != null) return "Target still has a dismounted pilot.";
            if (target.AircraftSpawnPending) return "Target aircraft spawn is pending.";
            if (host.HQ == null || aircraft.NetworkHQ != host.HQ) return "Aircraft HQ does not match the host's HQ.";
            if (aircraft.pilots == null || !aircraft.pilots.Any(pilot =>
                    pilot != null && pilot.player == target && !pilot.ejected && !pilot.dead))
                return "No live, seated pilot matches the target.";

            return null;
        }

        private IEnumerator LogAfterReplication(NetworkManagerNuclearOption network, Player host, Player target, Aircraft aircraft)
        {
            var mission = MissionManager.CurrentMission;
            yield return new WaitForSecondsRealtime(2f);

            if (network != null && network.Server != null && network.Server.Active && MissionManager.IsRunning &&
                ReferenceEquals(mission, MissionManager.CurrentMission) && target != null && aircraft != null &&
                !aircraft.disabled && target.Aircraft == aircraft &&
                (target == host || UnitRegistry.playerLookup.Values.Contains(target)))
            {
                LogSnapshot("Two seconds after", target, aircraft);
            }
        }

        private void LogSnapshot(string stage, Player player, Aircraft aircraft)
        {
            string flares = aircraft.countermeasureManager == null
                ? "unavailable"
                : aircraft.countermeasureManager.GetFlareAmmoProportion().ToString("P1");
            Logger.LogInfo($"{stage} | player={player.PlayerIndex} aircraft={Describe(aircraft)} " +
                $"localSim={aircraft.LocalSim} radarAltitude={aircraft.radarAlt:F0} m " +
                $"fuel={aircraft.GetFuelLevel():P1} fuelTarget={aircraft.fuelLevel:P1} flares={flares} " +
                $"stockRearmPending={aircraft.HasRequestedRearm} " +
                $"allocation={player.Allocation} score={player.PlayerScore} rank={player.PlayerRank} sortieScore={aircraft.sortieScore}");

            var stations = aircraft.weaponStations;
            if (stations == null)
                return;

            for (int index = 0; index < stations.Count; index++)
            {
                var station = stations[index];
                if (!NativeRearm.IsReadable(station))
                {
                    Logger.LogInfo($"  Station {index}: unavailable");
                    continue;
                }

                Logger.LogInfo($"  Station {index}: {station.WeaponInfo?.weaponName ?? "unknown"} " +
                    $"{station.GetAmmoTotal()}/{station.FullAmmo} eligible={NativeRearm.IsEligible(station)}");
            }
        }

        private static string Describe(Aircraft aircraft) =>
            aircraft == null ? "none" : $"{aircraft.unitName} (instance {aircraft.GetInstanceID()})";
    }
}
