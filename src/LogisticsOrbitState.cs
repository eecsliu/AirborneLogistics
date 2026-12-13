using System;
using UnityEngine;

namespace AirborneLogistics
{
    internal sealed class LogisticsOrbitState : PilotBaseState
    {
        internal const float JoinAltitudeTolerance = 350f;
        private GlobalPosition center;
        private readonly float radius;
        private readonly float speed;
        private float cruiseThrottle = 0.65f;

        internal LogisticsOrbitState(GlobalPosition center, float radius, float speed)
        {
            this.center = center;
            this.radius = radius;
            this.speed = speed;
            stateDisplayName = "Logistics orbit";
        }

        internal Exception? Failure { get; private set; }
        internal bool IsJoining { get; private set; }

        internal void Redirect(GlobalPosition destination)
        {
            center = destination;
            IsJoining = true;
        }

        internal GlobalPosition NextWaypoint(GlobalPosition position, Vector3 forward) =>
            IsJoining && HorizontalDistanceSquared(position) > radius * radius
                ? center : GetWaypoint(center, position, forward, radius);

        private float HorizontalDistanceSquared(GlobalPosition position) =>
            new Vector2(position.x - center.x, position.z - center.z).sqrMagnitude;

        public override void EnterState(Pilot pilot) => Initialize(pilot);

        public override void FixedUpdateState(Pilot pilot)
        {
            if (Failure != null || pilot.playerControlled || aircraft.Player != null || aircraft.disabled ||
                !aircraft.IsServer || !aircraft.LocalSim)
                return;

            try
            {
                var position = aircraft.GlobalPosition();
                if (IsJoining && Mathf.Abs(position.y - center.y) <= JoinAltitudeTolerance &&
                    HorizontalDistanceSquared(position) <= radius * radius)
                    IsJoining = false;

                var waypoint = NextWaypoint(position, aircraft.transform.forward);
                var airVelocity = aircraft.rb.velocity - aircraft.GetWindVelocity();
                float error = speed - Vector3.Dot(airVelocity, aircraft.transform.forward);
                cruiseThrottle = Mathf.Clamp01(cruiseThrottle + error * 0.004f * Time.fixedDeltaTime);
                controlInputs.throttle = Mathf.Clamp01(cruiseThrottle + error * 0.015f);
                controlInputs.brake = 0f;

                // The stock autopilot still computes control inputs and handles terrain and exclusion zones.
                aircraft.autopilot.AutoAim(waypoint, aimVelocity: true, ignoreCollisions: false, runwayAlign: false,
                    effort: 1f, bankAllowed: 25f, followTerrain: false, altitudeHold: 0f, targetVelocity: Vector3.zero);
            }
            catch (Exception error)
            {
                Failure = error;
            }
        }

        internal static GlobalPosition GetWaypoint(GlobalPosition center, GlobalPosition position, Vector3 forward,
            float radius)
        {
            Vector3 radial = position - center;
            radial.y = 0f;
            float distance = radial.magnitude;
            if (distance < 1f)
            {
                forward.y = 0f;
                radial = forward.sqrMagnitude > 0.01f ? forward.normalized : Vector3.forward;
            }
            else
            {
                radial /= distance;
            }

            // Fly outward first if spawned near the center, then aim ahead around the ring.
            float lead = Mathf.Lerp(0f, 24f, Mathf.InverseLerp(radius * 0.6f, radius * 0.95f, distance));
            return center + Quaternion.Euler(0f, lead, 0f) * radial * radius;
        }

        public override void UpdateState(Pilot pilot) { }

        public override void LeaveState() { }
    }
}
