using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AirborneLogistics
{
    internal static class MissionPlacement
    {
        private const float MapEdgeMargin = 8000f;

        internal static Vector2? CurrentMapSize()
        {
            var settings = UnityEngine.Object.FindObjectOfType<MapSettings>();
            return settings != null && settings.MapSize.x > 0f && settings.MapSize.y > 0f ? settings.MapSize : null;
        }

        internal static bool TryChooseArchipelagoH14(string? mapPath, float radius, float altitudeAboveTerrain,
            IReadOnlyList<SamEnvelope> sams, float samMargin, out GlobalPosition position)
        {
            position = default;
            if (mapPath != "Terrain_naval" && mapPath != "IgnusArchipelago" && mapPath != "Maps/IgnusArchipelago")
                return false;

            var settings = UnityEngine.Object.FindObjectOfType<MapSettings>();
            const int column = 14;
            const int row = 'H' - 'A';
            const float gridSize = 10000f;
            if (settings == null || settings.GridSizeX <= column || settings.GridSizeY <= row)
                return false;

            var center = new GlobalPosition((column + 0.5f) * gridSize - settings.OffsetX, 0f,
                settings.OffsetY - (row + 0.5f) * gridSize);
            if (!IsInsideMap(center, radius, settings.MapSize) || !IsOrbitClear(center, radius, sams, samMargin))
                return false;

            position = WithOrbitAltitude(center, radius, altitudeAboveTerrain);
            return true;
        }

        internal readonly struct SamEnvelope
        {
            internal SamEnvelope(GlobalPosition center, float radius)
            {
                Center = center;
                Radius = radius;
            }

            internal GlobalPosition Center { get; }
            internal float Radius { get; }
        }

        internal static bool TryChoose(FactionHQ faction, GlobalPosition? hostPosition, float orbitRadius,
            float threatBuffer, float altitudeAboveTerrain, out GlobalPosition position, out string description,
            IReadOnlyList<SamEnvelope>? sams = null, GlobalPosition? relocationOrigin = null, float samMargin = 0f)
        {
            position = default;
            var airbases = MissionManager.GetAllAirbase()
                .Where(entry => entry.Value != null && !entry.Value.disabled && entry.Value.center != null).ToArray();

            var friendly = airbases.Where(entry => entry.Value.CurrentHQ == faction)
                .Select(entry => (Site: entry.Value.center.GlobalPosition(), Name: entry.Key)).ToArray();
            var opposing = airbases.Where(entry => IsOpposing(faction, entry.Value.CurrentHQ))
                .Select(entry => entry.Value.center.GlobalPosition()).ToArray();
            sams ??= Array.Empty<SamEnvelope>();
            var mapSize = CurrentMapSize();

            bool preferred = TryChooseHorizontal(friendly, opposing, hostPosition, orbitRadius, threatBuffer,
                out var chosen, out var baseName, sams, relocationOrigin, samMargin, mapSize: mapSize);
            if (!preferred && (opposing.Length == 0 || threatBuffer <= 0f ||
                !TryChooseHorizontal(friendly, opposing, hostPosition, orbitRadius, 0f,
                    out chosen, out baseName, sams, relocationOrigin, samMargin, mapSize: mapSize)))
            {
                description = friendly.Length == 0
                    ? "The mission has no active friendly airbase to anchor the route."
                    : $"No sampled orbit cleared the map edge, {sams.Count} ground SAM range(s), and any relocation route.";
                return false;
            }

            position = WithOrbitAltitude(chosen, orbitRadius, altitudeAboveTerrain);
            string samClearance = sams.Count == 0
                ? "no opposing SAM envelopes"
                : FormattableString.Invariant($"{SamClearance(chosen, orbitRadius, sams) / 1000f:F1} km from the orbit edge to the nearest SAM envelope");
            var baseSite = friendly.First(entry => entry.Name == baseName).Site;
            description = FormattableString.Invariant(
                $"Friendly base {baseName}, orbit center {HorizontalDistance(chosen, baseSite) / 1000f:F1} km from the field, {samClearance}.");
            if (!preferred)
                description += " Using reduced spacing from opposing airfields; SAM and map-edge margins met.";
            return true;
        }

        internal static bool TryChooseHoldingOrbit(GlobalPosition origin, float orbitRadius, float altitudeAboveTerrain,
            IReadOnlyList<SamEnvelope> sams, float samMargin, out GlobalPosition position)
        {
            position = default;
            if (!TryChooseHorizontal(new[] { (origin, "") }, Array.Empty<GlobalPosition>(), origin, orbitRadius, 0f,
                    out var chosen, out _, sams, origin, samMargin, preferClosest: true, mapSize: CurrentMapSize()))
                return false;

            float altitude = Mathf.Max(origin.y, HighestTerrain(chosen, orbitRadius) + altitudeAboveTerrain);
            position = new GlobalPosition(chosen.x, altitude, chosen.z);
            return true;
        }

        internal static bool TryChooseHorizontal(
            IReadOnlyList<(GlobalPosition Site, string Name)> friendly, IReadOnlyList<GlobalPosition> threats,
            GlobalPosition? hostPosition, float orbitRadius, float threatBuffer,
            out GlobalPosition site, out string baseName, IReadOnlyList<SamEnvelope>? sams = null,
            GlobalPosition? relocationOrigin = null, float samMargin = 0f, bool preferClosest = false,
            Vector2? mapSize = null)
        {
            site = default;
            baseName = "";
            sams ??= Array.Empty<SamEnvelope>();
            if (friendly.Count == 0)
                return false;

            GlobalPosition? front = threats.Count > 0 && !preferClosest ? FrontReference(friendly, threats) : null;
            float bestScore = float.PositiveInfinity;
            float bestFieldDistance = float.PositiveInfinity;
            float requiredClearance = orbitRadius + threatBuffer;
            float spacing = Mathf.Max(2000f, orbitRadius * 0.75f);
            int steps = sams.Count > 0 ? 8 : 4;

            foreach (var airbase in friendly)
            {
                var away = threats.Count > 0 ? HorizontalDirection(airbase.Site - Nearest(airbase.Site, threats)) :
                    (sams.Count > 0 ? HorizontalDirection(airbase.Site - NearestSam(airbase.Site, sams)) : Vector3.forward);

                const int nearSteps = 6;
                for (int step = 0; step <= steps + nearSteps; step++)
                {
                    float distance = step <= nearSteps ? step * 1000f : 6000f + (step - nearSteps) * spacing;
                    int directions = step == 0 ? 1 : 8;
                    for (int direction = 0; direction < directions; direction++)
                    {
                        var offset = Quaternion.Euler(0f, direction * 45f, 0f) * away * distance;
                        var candidate = airbase.Site + offset;
                        float clearance = DistanceToNearest(candidate, threats);
                        float samClearance = SamClearance(candidate, orbitRadius, sams);
                        if (!IsInsideMap(candidate, orbitRadius, mapSize) ||
                            clearance < requiredClearance || samClearance <= samMargin ||
                            (relocationOrigin is GlobalPosition origin &&
                             !IsSegmentClear(origin, candidate, sams, samMargin, allowEscape: true)))
                            continue;

                        var reference = front ?? hostPosition;
                        float score = reference is GlobalPosition target ? HorizontalDistance(candidate, target) : distance;
                        if (score > bestScore || (score == bestScore && distance >= bestFieldDistance))
                            continue;

                        bestScore = score;
                        bestFieldDistance = distance;
                        site = candidate;
                        baseName = airbase.Name;
                    }
                }
            }

            return bestScore < float.PositiveInfinity;
        }

        internal static bool IsInsideMap(GlobalPosition center, float orbitRadius, Vector2? mapSize)
        {
            if (mapSize is not Vector2 size)
                return true;

            float margin = orbitRadius + MapEdgeMargin;
            return Math.Abs(center.x) + margin <= size.x * 0.5f &&
                Math.Abs(center.z) + margin <= size.y * 0.5f;
        }

        private static GlobalPosition FrontReference(IReadOnlyList<(GlobalPosition Site, string Name)> friendly,
            IReadOnlyList<GlobalPosition> opposing) => new GlobalPosition(
                0.5f * (friendly.Average(field => field.Site.x) + opposing.Average(field => field.x)),
                0f,
                0.5f * (friendly.Average(field => field.Site.z) + opposing.Average(field => field.z)));

        internal static bool IsOrbitClear(GlobalPosition center, float orbitRadius, IReadOnlyList<SamEnvelope> sams,
            float margin) => SamClearance(center, orbitRadius, sams) > margin;

        internal static bool IsSegmentClear(GlobalPosition from, GlobalPosition to, IReadOnlyList<SamEnvelope> sams,
            float margin, bool allowEscape = false)
        {
            var direction = new Vector2(to.x - from.x, to.z - from.z);
            float lengthSquared = direction.sqrMagnitude;
            foreach (var sam in sams)
            {
                float radius = sam.Radius + margin;
                float radiusSquared = radius * radius;
                var start = new Vector2(from.x - sam.Center.x, from.z - sam.Center.z);
                float outward = Vector2.Dot(start, direction);
                if (allowEscape && start.sqrMagnitude <= radiusSquared && outward >= 0f &&
                    (start + direction).sqrMagnitude > radiusSquared)
                    continue;

                float closest = lengthSquared > 0f ? Mathf.Clamp01(-outward / lengthSquared) : 0f;
                if ((start + closest * direction).sqrMagnitude <= radiusSquared)
                    return false;
            }

            return true;
        }

        private static float SamClearance(GlobalPosition center, float orbitRadius, IReadOnlyList<SamEnvelope> sams)
        {
            float clearance = float.PositiveInfinity;
            foreach (var sam in sams)
                clearance = Mathf.Min(clearance, HorizontalDistance(center, sam.Center) - sam.Radius - orbitRadius);
            return clearance;
        }

        private static GlobalPosition NearestSam(GlobalPosition from, IReadOnlyList<SamEnvelope> sams)
        {
            GlobalPosition nearest = sams[0].Center;
            float best = float.PositiveInfinity;
            foreach (var sam in sams)
            {
                float distance = HorizontalDistance(from, sam.Center) - sam.Radius;
                if (distance < best)
                {
                    best = distance;
                    nearest = sam.Center;
                }
            }

            return nearest;
        }

        private static bool IsOpposing(FactionHQ friendly, FactionHQ? other) =>
            other != null && other != friendly && other.faction != null &&
            !string.Equals(other.faction.factionName, "Neutral", StringComparison.OrdinalIgnoreCase);

        private static GlobalPosition Nearest(GlobalPosition from, IReadOnlyList<GlobalPosition> positions)
        {
            var nearest = positions[0];
            float best = HorizontalDistance(from, nearest);
            for (int index = 1; index < positions.Count; index++)
            {
                float distance = HorizontalDistance(from, positions[index]);
                if (distance < best)
                {
                    best = distance;
                    nearest = positions[index];
                }
            }
            return nearest;
        }

        private static float DistanceToNearest(GlobalPosition from, IReadOnlyList<GlobalPosition> positions) =>
            positions.Count == 0 ? float.PositiveInfinity : HorizontalDistance(from, Nearest(from, positions));

        private static float HorizontalDistance(GlobalPosition a, GlobalPosition b) =>
            new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static Vector3 HorizontalDirection(Vector3 direction)
        {
            direction.y = 0;
            return direction.sqrMagnitude > 1f ? direction.normalized : Vector3.forward;
        }

        internal static GlobalPosition WithOrbitAltitude(GlobalPosition center, float radius, float clearance) =>
            new GlobalPosition(center.x, HighestTerrain(center, radius) + clearance, center.z);

        private static float HighestTerrain(GlobalPosition center, float radius)
        {
            float height = ProbeTerrain(center);
            for (int band = 1; radius > 0 && band <= 2; band++)
            {
                for (int point = 0; point < 12; point++)
                {
                    var offset = Quaternion.Euler(0, point * 30f, 0) * Vector3.forward * (band * radius * 0.5f);
                    height = Mathf.Max(height, ProbeTerrain(center + offset));
                }
            }
            return height;
        }

        internal static float ProbeTerrain(GlobalPosition point)
        {
            var local = point.ToLocalPosition();
            var rayStart = new Vector3(local.x, Datum.LocalSeaY + 12000f, local.z);
            return Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, 12000f, PhysicsLayers.StaticsMask,
                    QueryTriggerInteraction.Ignore)
                ? Mathf.Max(0f, hit.point.GlobalY())
                : 0f;
        }
    }
}
