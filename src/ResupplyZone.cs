using System;
using System.Globalization;

namespace AirborneLogistics
{
    internal sealed class ResupplyZone
    {
        private readonly Func<GlobalPosition?> center;

        internal ResupplyZone(string name, Func<GlobalPosition?> center, float radius)
        {
            Name = name;
            this.center = center;
            Radius = radius;
        }

        internal string Name { get; }
        internal float Radius { get; }
        internal GlobalPosition? Center => center();

        internal bool Contains(GlobalPosition position) =>
            Center is GlobalPosition location && (position - location).sqrMagnitude <= Radius * Radius;

        internal static bool TryParseCenter(string text, out GlobalPosition position)
        {
            position = default;
            var coordinates = text.Split(',');
            if (coordinates.Length != 3 || !TryCoordinate(coordinates[0], out float x) ||
                !TryCoordinate(coordinates[1], out float y) || !TryCoordinate(coordinates[2], out float z))
                return false;

            position = new GlobalPosition(x, y, z);
            return true;
        }

        private static bool TryCoordinate(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
