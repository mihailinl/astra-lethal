using Astra.Repo.Shared;
using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// Her walk while this integration walks her itself (a carry, boarding the ship, walking up to you).
    /// Across, she walks by the shared <see cref="Walker"/>, which steps her by the SDK's <see cref="Gait"/>:
    /// she picks up speed, slows into a sharp turn and into a stop, one gait for her whatever she walks
    /// for. The walker puts her on the ground under each step at once, so a drop off a ledge was a cut
    /// and never <see cref="Her.Airborne"/> (she dropped off ledges with no fall). Here a drop
    /// of more than <see cref="FallOver"/> is a fall with gravity, airborne after <see cref="AirAfter"/> as
    /// the foundation's follower is, until she lands. A step up stays the walker's (at most
    /// <see cref="Walker.MaxStepUp"/> a frame). The foundation's footing helper (0.11.1) takes the height
    /// over: then this goes.
    /// </summary>
    sealed class Feet
    {
        const float Gravity = 9.81f;
        /// <summary>A drop this high or more is a fall, metres.</summary>
        const float FallOver = 0.4f;
        /// <summary>Falling this long she is airborne (the foundation's follower's own), seconds.</summary>
        const float AirAfter = 0.12f;
        /// <summary>How far down she looks for ground under a step, metres.</summary>
        const float LookDown = 30f;

        /// <summary>The walker's way is looked along this far for a closed door, metres.</summary>
        const float DoorLook = 5f;
        /// <summary>Before a door that is a wall to her this long, she goes through it in her puff, seconds (the
        /// foundation's follower is put near you as soon).</summary>
        const float WallPuffAfter = 2f;

        float fall, air;

        // The game's closed doors on her way (the foundation's door walk, by the game's hint).
        readonly DoorWay doors = new DoorWay { Note = PluginLog.Info };
        Vector3 wayEnd, was;
        int wasFrame = -10;
        float wallFor;
        // A fall told in the log not again before this time (one line per fall, not one per frame).
        float fellToldUntil;

        /// <summary>A fall is under way.</summary>
        public bool Falling => fall < 0f;

        /// <summary>She landed or was put somewhere: no fall under way.</summary>
        public void Reset()
        {
            fall = 0f;
            air = 0f;
        }

        /// <summary>Put her at <paramref name="p"/> at once, on the ground under it: her first placement, and the
        /// end of her puff (<see cref="Puffs"/>, which is how she is moved anywhere else). A door she stood
        /// before is behind her.</summary>
        public void Put(FrameContext f, Vector3 p, Vector3 dir)
        {
            if (f.GroundBelow(p + Vector3.up * Walker.MaxStepUp, Walker.MaxStepUp + LookDown, out var hit)) p.y = hit.point.y;
            Reset();
            doors.Reset();
            wallFor = 0f;
            f.Her.Position = p;
            f.Her.Airborne = false;
            f.Her.Cut();
            dir.y = 0;
            if (dir.sqrMagnitude > 0.0001f) f.Her.Facing = dir.normalized;
        }

        /// <summary>One frame of the walker's path at <paramref name="pace"/> metres a second, by her gait,
        /// round a body the physics moves on the way (the SDK's BodyRound); true once she is at its end, landed.
        /// <paramref name="roundBodies"/> false while she holds something: the nearest body on her way could
        /// then be her own load, and she would go round it.</summary>
        public bool Step(FrameContext f, Walker walker, float pace, bool roundBodies = true)
        {
            var her = f.Her;
            float? from = her.Placed ? her.Position.y : (float?)null;
            pace = Lead.Capped(pace);
            if (AtDoor(f, walker, pace)) return false;
            bool done = walker.Step(f, pace, roundBodies: roundBodies);
            Settle(f, her.Position, from);
            return done && !Falling;
        }

        /// <summary>
        /// A closed door on the walker's way ahead (<see cref="DoorWay"/>): true when it has her this frame — she
        /// walks up to the spot before it, stands there while the game opens it, or, before one that is a wall to
        /// her (a game with others, a door that did not open), goes through it in her puff. Never through it.
        /// </summary>
        bool AtDoor(FrameContext f, Walker walker, float pace)
        {
            var her = f.Her;
            var at = her.Position;
            if (f.Doors == null || walker.Done) return false;
            // Another way (a new job, a new goal): no door from the last one held.
            if (Flat(walker.End - wayEnd) > 1f)
            {
                wayEnd = walker.End;
                doors.Reset();
                wallFor = 0;
            }
            float speed = wasFrame == Time.frameCount - 1 && f.DeltaTime > 0 ? Flat(at - was) / f.DeltaTime : 0f;
            was = at;
            wasFrame = Time.frameCount;
            var step = doors.Step(f, at, speed, walker.Peek(at, DoorLook), out var aim);
            wallFor = step == DoorStep.Wall ? wallFor + f.DeltaTime : 0f;
            switch (step)
            {
                case DoorStep.ToDoor:
                    StepTo(f, aim, pace);
                    return true;
                case DoorStep.Stand:
                    Place(f, at, doors.Door is DoorOnWay d ? d.Through - at : her.Facing);
                    return true;
                case DoorStep.Wall:
                    if (wallFor > WallPuffAfter && doors.Door is DoorOnWay wall)
                    {
                        wallFor = 0;
                        Puffs.Start(f, this, wall.Through, wall.Through - at, $"'{wall.Name}' is a wall to her ({doors.WallBecause}), through it");
                        return true;
                    }
                    StepTo(f, aim, pace);
                    return true;
                default:
                    return false;
            }
        }

        static float Flat(Vector3 v) => new Vector3(v.x, 0, v.z).magnitude;

        /// <summary>One frame of a straight walk to <paramref name="to"/> (near, nothing between) at
        /// <paramref name="pace"/> by her gait, slowing into a stop there; true once she stands there.</summary>
        public bool StepTo(FrameContext f, Vector3 to, float pace)
        {
            var her = f.Her;
            float? from = her.Placed ? her.Position.y : (float?)null;
            bool there = Walker.StepTo(f, to, Lead.Capped(pace));
            Settle(f, her.Position, from);
            return there && !Falling;
        }

        /// <summary>Her at <paramref name="p"/> across without a step of her gait (she stands, turned toward
        /// <paramref name="dir"/>): on the ground under it or falling to it.</summary>
        public void Place(FrameContext f, Vector3 p, Vector3 dir, float turnRate = 6f)
        {
            var her = f.Her;
            Settle(f, p, her.Placed ? her.Position.y : (float?)null);
            dir.y = 0;
            if (dir.sqrMagnitude > 0.0001f) her.Facing = Vector3.RotateTowards(her.Facing, dir.normalized, turnRate * f.DeltaTime, 0f);
        }

        /// <summary>Her at <paramref name="p"/> across, her height from <paramref name="from"/> (where she
        /// was; none: not placed yet) onto the ground under it, falling when that is a drop.</summary>
        void Settle(FrameContext f, Vector3 p, float? from)
        {
            var her = f.Her;
            float y = p.y;
            // Never on a thing that moves (a body the physics moves): there, the mesh's floor, as the walker does.
            if (f.GroundBelow(p + Vector3.up * Walker.MaxStepUp, Walker.MaxStepUp + LookDown, out var hit))
            {
                float ground = hit.point.y;
                if ((hit.rigidbody != null && !hit.rigidbody.isKinematic) && NavPath.Floor(p, 1.5f, out var floor)) ground = floor.y;
                float top = from ?? ground;
                if (top - ground > FallOver && !Falling && Time.time >= fellToldUntil)
                {
                    // Where she drops and onto what: a way that led her under a floor (a grating) shows here.
                    fellToldUntil = Time.time + 2f;
                    int layer = hit.collider != null ? hit.collider.gameObject.layer : -1;
                    PluginLog.Info($"fell: from y {top:0.0} to {ground:0.0} at ({p.x:0.0}, {p.z:0.0}), onto '{(hit.collider != null ? hit.collider.name : "-")}' on layer {layer} ({(layer >= 0 ? LayerMask.LayerToName(layer) : "-")}); her step led to y {p.y:0.0}");
                }
                if (top - ground > FallOver || Falling)
                {
                    fall -= Gravity * f.DeltaTime;
                    y = top + fall * f.DeltaTime;
                    air += f.DeltaTime;
                    if (y <= ground)
                    {
                        y = ground;
                        Reset();
                    }
                }
                else
                {
                    y = ground;
                    Reset();
                }
            }
            else Reset();
            her.Position = new Vector3(p.x, y, p.z);
            her.Airborne = air > AirAfter;
        }
    }
}
