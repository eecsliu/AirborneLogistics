# Airborne Logistics 0.6.12

Airborne resupply prototype for **Nuclear Option 0.34.6**, Steam build
**26327221**, using **BepInEx 5 x64 Mono** on the listen host. Stationary and
aircraft-attached zones are available in solo hosted missions. A configured AI
tanker can spawn when the mission starts. Manual controls are available for
the host and stock-remote replication test. In private co-op, the host manages
the AI tanker and services friendly players in its moving zone. Co-op moving
service is free and requests fuel, flares, and a full refill of eligible
weapons. Each aircraft must remain within the sphere for its own dwell time.
The host can see the moving zone on its maps. Stock clients use the tanker
aircraft as their visual reference.

The listen host hears `texaco_one_airborne.mp3` when the tanker passes 10 m
AGL after takeoff or spawns in the air. The tanker plays
`texaco_one_on_station.mp3` whenever it enters **On station**.
For manual installation, keep the `audio` folder beside the plugin DLL.
Set `TankerCalloutVolume` under `[Solo zones]` to adjust playback volume.
The default is `0.5`, with `0` for mute and `1` for full volume.

## Build and install

The 0.4.0 MVP archive includes that release's prebuilt DLL and
`AirborneLogistics.MVP.cfg`. Build from source for 0.6.12. With BepInEx
installed, replace your existing Airborne Logistics DLL, or copy the built DLL
into the game's `BepInEx/plugins` directory for a fresh install.
For a fresh setup, copy the sample into `BepInEx/config` as
`dev.airborne-logistics.probe.cfg`. Keep your existing config if you already
have settings you want to use.

From the repository root, run:

```sh
scripts/bootstrap-dotnet.sh
scripts/build.sh
```

The build script bootstraps BepInEx 5.4.23.5 Windows x64 and verifies its
SHA256. For a fresh deployment with BepInEx already installed, run
`scripts/deploy.sh /path/to/game` (or set `NUCLEAR_OPTION_DIR` for the build
script's game lookup). Start the game once to create
`BepInEx/config/dev.airborne-logistics.probe.cfg`. Set `Enabled = true` under
`[Probe]` and restart the host. Diagnostic shortcuts reload target and station
selection from the file during the session.

This diagnostic is gated by startup configuration and an active server. It is
intended to run on the host only; remote clients should remain stock and should
not install the plugin. Use a private session with consenting testers.

## Ground Control RTS

Install [Ground Control RTS 1.0.0.5](https://github.com/simonsimme/Ground-Controll-RTS/releases/tag/1.0.0.5)
alongside Airborne Logistics. Extract the full `GroundControlRts` folder
into `BepInEx/plugins` so the bundled missions stay beside its DLL.

With both plugins loaded, the default Airborne Logistics diagnostics use
**Left Ctrl + Insert** (inspect), **Left Ctrl + Page Up** (refuel), and
**Left Ctrl + Page Down** (rearm). Custom diagnostic bindings still apply.
Ground Control keeps **F8** for entering and leaving commander mode.

While commander mode is active, tactical-map right-clicks go to Ground
Control. Use **Left Shift + F11** on the expanded tactical map to reposition
the logistics orbit. The spawned tanker is reserved for Airborne Logistics
and is excluded from Ground Control's Air Command tasking.

## Solo stationary zones

1. Set `Enabled = true` under both `[Probe]` and `[Solo zones]`, then
   restart the game. Start a private multiplayer mission without other players.
2. Once airborne, use some fuel and conventional ammunition. Press **F9** to
   place a stationary sphere centered on your current position. Stay inside by
   turning back toward the center or flying slowly enough to keep within range.
   Both maps show the horizontal boundary ring. The cockpit minimap marks its
   center with a mint-colored plus, and the tactical map labels it RESUPPLY. The flight
   check also accounts for altitude.
3. After **10 continuous seconds** inside the **2 km** sphere, the zone starts
   servicing at **2-second** intervals. Fuel comes up to the aircraft's preset
   target. Each interval can refill guns and add one missile. `ChargeForAmmo`
   applies to zone ammunition. Fuel and flares remain free.
4. Fly out and confirm that servicing stops. On reentry, the full dwell starts
   over. Press **F9** again to remove the temporary zone. A mission restart
   also removes it.

The probe logs zoning and servicing events in `BepInEx/LogOutput.log`. The
placement message includes the map key and global coordinates. To keep zones
between missions, set `MapPath` to that key and `Centers` to one or more
`x,y,z` triples separated by `|`. The configured radius, dwell, and interval
are shared by all zones. Restart to load fixed centers. The first eligible
aircraft sets the friendly faction for the mission.
`ShowMapMarkers` and `ShowMinimapMarkers` control their respective overlays.
The expanded tactical map also shows the spawned tanker’s status, including its
return to base or replacement countdown when the moving zone is unavailable.

## Solo aircraft-attached zones

1. Host a private solo mission containing a friendly AI-controlled Tarantula,
   Darkreach, or another friendly aircraft. Place an AI aircraft through the
   mission editor if the mission does not already have one.
2. Open the expanded tactical map, select that aircraft's icon, and press
   **F10**. Select exactly one aircraft. The zone follows its live position
   while airborne and uses the same radius, timing, and prices as a stationary
   zone.
3. Select the same aircraft and press **F10** again to detach. Selecting a
   different aircraft and pressing **F10** moves the attachment to that aircraft.
   Destruction, despawn, and mission restart remove the attachment. Landing
   suspends servicing until the aircraft takes off.

This test uses the aircraft's existing AI flight behavior. The marker is local
to the host. `ToggleAircraftZone` changes the attachment shortcut under
`[Solo zones]`.

### Reposition the tanker during a mission

With `OrbitEnabled = true` and the tanker airborne under orbit guidance, open
the expanded tactical map, select the tanker, and **right-click** the new
orbit center. Select the tanker by itself. The tanker flies to the new
station at an altitude calculated from the terrain. Resupply pauses while it
joins the new orbit and resumes on station.
The map reports when the requested orbit is too close to the edge or the route
is blocked. This also works for the host in private co-op.

You can also point at the new orbit center and press **Left Shift + F11**.
Change `RepositionTanker` under `[Solo zones]` to use another shortcut.
The request applies to the current tanker. A replacement uses the configured
placement.

### Choose a fixed orbit location

In `[Solo zones]`, set `SpawnMapPath` to the map key shown after pressing F9
and set `SpawnPosition` to an airborne `x,y,z` orbit center with at least
200 m ground clearance. `SpawnAirframe` accepts `Darkreach` or `Tarantula`.

With `AutoSpawnAtMissionStart = true`, restart and join a faction in your
private hosted mission. The mod spawns one friendly AI aircraft once the
mission and faction are ready. It uses the stock prefab, full fuel, and empty
external hardpoints. Its zone appears once the native pilot is ready.
**F11** spawns the initial tanker manually or reattaches its zone when the
tanker is still available. After a loss, the mod waits five minutes of mission
time, then launches one replacement when the solo mission and faction are ready.
F11 respects the same cooldown. A new mission clears the previous timer.

Initial and replacement tankers spawn in the air by default.
`SpawnHeadingDegrees` controls the air-start heading. With
`LaunchFromAirfield = true`, the mod tries friendly land airfields in order of distance to the
orbit center. It checks runway length, an available hangar compatible with
the selected aircraft, faction aircraft supply, and a SAM-clear departure.
The launch uses one airframe from faction supply and follows stock AI taxi
and takeoff. With `ProvisionInitialAirframe = true` (default), the mod
supplies one airframe for the initial AI launch when faction stock is empty.
It credits and consumes the airframe during that launch once a suitable
airfield and route are available. Replacements use existing faction stock.
With orbit enabled, logistics guidance takes over at the stock fixed-wing
handoff above 75 m AGL. The tanker then climbs to its assigned orbit
before starting moving resupply. If no field is ready, automatic launch
retries after 30 seconds.

With `AllowAirfieldOrbitFallback = true` (default) and orbit mode enabled,
the tanker can use a tighter orbit directly above an eligible launch airfield
when the planned orbit or its departure leg is unavailable. The local orbit
must clear the map edge and can operate within enemy ground SAM range. The
tanker also uses normal stock approach and departure at that same field even
if it is within SAM range. Set the option to `false` to hold the tanker on the
ground until the planned orbit and departure are available.

When `SpawnAirframe = Darkreach`, a ground launch tries the Tarantula if the
Darkreach is unavailable or cannot use a safe route and eligible field. The
Tarantula uses its own orbit geometry, runway and hangar compatibility, and
faction supply. The mod prefers the Darkreach again on the next replacement.
Set `SpawnAirframe = Tarantula` to launch the Tarantula directly.

Set `OrbitEnabled = true` to have the spawned aircraft take a clockwise
orbit around the spawn coordinates, at the configured spawn altitude. The
default `OrbitRadiusMeters` is 6000. The mod may widen it for a gentler turn.
This mode uses the game's fixed-wing autopilot, including its terrain checks.
It applies only to logistics aircraft spawned by the mod that expose the stock plane
autopilot. The attached zone follows the aircraft. Keep `OrbitEnabled = false`
to use the aircraft's normal AI tasking.

### Pick a site for the current mission

Set `SpawnPlacement = MissionRelative` under `[Solo zones]`. When spawning
the tanker, the mod estimates the front as the midpoint between the centers of
the active airfields on each side. It picks the cleared orbit closest to that
point. With no opposing airfields, it uses the host aircraft position when
available. The full orbit keeps 8 km from the map edge and
`ThreatBufferMeters` (default 15000) from opposing airbases when possible.
If that extra spacing rules out every candidate, the search can place the
orbit closer to an opposing airfield while keeping the field outside the orbit
and preserving the SAM and map-edge margins. Automatic launch retries after
30 seconds when no candidate clears those checks.
`OrbitTerrainClearanceMeters` defaults to 1200 above
the highest sampled terrain in the orbit area.

If there is no active friendly airbase or no candidate meets the margin, the
log records the reason. Use `SpawnPlacement = Fixed` for a mission-specific
position when needed.

The Darkreach remains a regular aircraft for enemy AI and can come under fire.
Orbit mode keeps it on its route and uses the game's plane autopilot. It has no
custom defensive maneuvers. The log records incoming missile warnings seen by
the game's aircraft warning system.

### Ground SAM avoidance

Both placement modes check the full planned orbit area against active enemy
ground launchers. The mod uses each launcher’s native targeting range,
including launchers that the friendly faction has yet to detect. The
`SamMarginMeters` setting adds 3000 m of separation by default. Enemy
aircraft and ships are outside this calculation.

With `OrbitEnabled = true`, the mod rechecks the orbit and next flight leg
every two seconds. It looks for a clear relocation leg and suspends moving
service while the tanker relocates. It also searches for a nearby holding
orbit when the friendly-base search finds no route. If it finds no clear orbit,
it suspends service and can send the tanker back to a friendly base with a clear
approach. A tanker at base waits for a clear departure. The stock autopilot
still flies the turns and runway patterns. A SAM that appears inside the
route’s margin can expose the tanker before it completes the diversion.

### Tanker fuel and ground servicing

`ReturnFuelPercent` defaults to 30. At that fuel level, a spawned fixed-wing
tanker attempts to return to a friendly base with suitable runways. The moving
zone suspends as the tanker leaves its station. Stock AI flies the approach and
taxis off the runway. Once stopped at the base, the mod keeps the pilot aboard,
refills fuel to the preset target, and uses the native rearm event for eligible
ammunition and flares. Stock AI then taxis and takes off. Moving servicing
resumes after the aircraft climbs clear. A tanker without a suitable runway
continues to look for one. A tanker parked at base waits there if refueling
cannot meet the fuel target or a suitable takeoff runway is unavailable.
If the stock AI loses the aircraft during landing or departure, the replacement
cooldown applies.

Set `ReturnFuelPercent = 0` to disable this cycle. If you are verifying the
cycle, a higher value such as 95 brings the first return forward.

## Validation order

1. Solo host. Start a mission and join a faction. Confirm one tanker spawns
   automatically, including after restarting the same mission. Test dwell,
   exit and reentry, respawn, and ejection. Validate ammunition exclusions and
   paid rearm with a low balance.
2. Solo host. Watch the spawned tanker return at the configured fuel threshold.
   Confirm the moving zone disappears, then watch the same aircraft land, taxi,
   refuel, rearm, relaunch, and resume moving servicing. Check the fuel and
   service messages in the log.
3. Solo host. Confirm the zone disappears when a tanker is lost. Press F11
   during the cooldown and confirm no early spawn. After five minutes of
   mission time, confirm exactly one replacement launches. Restart the same
   mission during a cooldown and confirm the new mission's initial spawn.
4. Solo host. Place a ground SAM that covers the original orbit geometry and
   confirm the selected spawn and orbit clear its configured range plus margin.
   Move or activate a second SAM during flight and check the relocation or
   return in the host log. Include an opposing fighter and confirm it can still
   intercept the tanker.
5. Host and stock remote peer. Verify that both players receive usable fuel,
   conventional ammunition, and flares after independently completing dwell
   in the moving zone. Include depleted AGR-24 Kingpins and AAM-29 Scythes on
   the same aircraft. Verify both refill in one service interval. Compare
   both views and confirm that the stock rearm
   request clears when every weapon station is full. Verify exit and reentry,
   respawn, and disconnect. Co-op service does not charge for ammunition.

## Manual diagnostics

Establish behavior in an unmodified session before enabling the diagnostic:

1. Record the game version/build and BepInEx version/runtime on the host.
2. With no plugin action enabled, join with a stock remote peer and verify
   normal aircraft fuel, station rearming, and countermeasure behavior.
3. Record the aircraft, station/loadout, available fuel, and relevant player
   indices. Use the same aircraft and conditions in the diagnostic run.

The manual controls trigger one transfer at a time. In the `Probe` section,
`TargetPlayerIndex` selects the exact eligible player (`-1` means none) and
`RearmStationIndex` accepts `-2` for all eligible stations, `-1` for flares
only, or a station number for an isolated test. Shortcuts
default to `F6` to list players and take a target snapshot, `F7` to refuel,
and `F8` to rearm. Press these keys by themselves. If a key conflicts with
another binding, change it under `[Shortcuts]` and restart the game.
The host must have a local
player and share the same HQ as the target. Use a private session. Each action
requires an active server, and the configured startup gate must be enabled.

Fuel calls `Aircraft.Refuel` using the aircraft's current fill target. For an
isolated eligible station, free `Unit.RpcRearm` requests one empty missile
mount or one round per linked gun with available capacity. With `-2`, a free
press requests all missing eligible missile mounts and as many rounds as fit
across the linked guns. The rearm event also services flares. The game clears
the pending request when every weapon station is full. A depleted excluded
store or an unevenly depleted linked gun can keep the request pending.
`RearmStationIndex = -1` sends zero rounds for every weapon station to isolate
flares. The receiver is used as the source because the native rearm HUD reads
the source unit's name. Free rearm preserves an existing stock rearm request.
Paid rearm can satisfy the request by reaching full ammo.
For a controlled stock-client test, set `AllowPendingRearm = true` under
`[Probe]` to allow a free manual F8 transfer while a request is pending.
The native event may clear that request. Compare `stockRearmPending` in the
before and after snapshots, then set the option back to `false`.
Snapshots run on the server. The remote aircraft owner verifies that resources
are usable before enabling automatic servicing for remote aircraft.

Set `ChargeForAmmo = true` under `[Probe]` to buy missing ammunition on each
F8 press, up to the player's current allocation. Each press buys at most one
missile across the selected stations and tops up guns as far as funds and linked
gun capacity allow. The probe works through stations in list order, using the
game's per-round prices. It deducts the cost of ammunition observed after the
transfer. Paid rearm currently requires the host's locally simulated aircraft
so it can verify delivery. Fuel and flares stay free.

## Multiplayer validation

Use a host and at least one stock remote peer. Capture the following for each
run:

- Host and remote logs, including startup/plugin configuration and any errors.
- A short video or timestamped sequence showing the selected player, aircraft,
  station, hotkey press, and resulting fuel/loadout/countermeasure state.
- Whether the server was active, which peer initiated the action, and the
  exact player index configured on the host.
- A control run with the feature disabled, a non-eligible player selected, and
  the server inactive. Each should produce no diagnostic action.

For the enabled run, press `F6` and confirm the configured target
index against the player listing and target snapshot. Reload config with the
shortcut after changing the target or station index. Then press `F7`
for fuel or `F8` for rearm once. Verify that the action fires at most once,
that only the eligible player/aircraft/station receives the intended effect,
and that host and stock remote views converge. Check both local feedback and
the state after the remote peer has had time to update. Do not infer success
from a host-only visual change.

Run separate attempts for fuel, a conventional gun, a conventional missile, and
flares on both aircraft. For each attempt, begin below the relevant capacity.
Burn the restored fuel or fire the restored rounds, missiles, or flares, and
verify the count again after the next network update. Fully deplete linked guns
for the first run, then repeat with uneven depletion.

Use a damaged aircraft and compare part condition and loadout with the
baseline. Include depleted nuclear and cargo stations when available and confirm
their counts remain at the depleted values. Compare player allocation, score,
rank, sortie score, and the eventual RTB reward against a matched baseline.
Record the native action report separately from observed economy changes.

## Interpreting mismatches

- **Host changes, remote does not:** likely local-only state or a missing
  networked update; the multiplayer check has failed.
- **Remote changes, host does not:** likely stale or incorrectly read host
  state; capture both views and logs before retrying.
- **Neither changes:** first check startup configuration, active-server state,
  exact player index, eligibility, station filtering, and whether the one-shot
  key was registered. Preserve the logs; do not repeatedly trigger it.
- **Wrong target or repeated action:** failure of the index gate or one-shot
  behavior. Stop the run and capture the configuration and timeline.
- **Economy, damage, loadout, or excluded resources change:** report as a regression even if
  fuel or rearming succeeded.

## Lifecycle

Repeat the inspect and target checks following respawn, disconnect, ejection,
aircraft destruction, and same-map mission restart. Confirm stale targets are
rejected and any delayed snapshot from an invalid aircraft is discarded. After
testing, disable the probe and restart the host.
