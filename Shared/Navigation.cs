// Copy of astra-repo 850ce2f (Shared/Navigation.cs): NavPath is the SDK's now, her walk the SDK's Gait, round a moving body by its BodyRound. Edit it there, not here.
// SPDX-License-Identifier: MIT
// Shared with other game integrations, a candidate for the Astra SDK. astra-repo is its only author:
// others copy it and send changes here. No game types here,
// only UnityEngine and the Astra SDK, and every limit is a parameter.
using System.Collections.Generic;
using Astra.Sdk;
using UnityEngine;
using UnityEngine.AI;

namespace Astra.Repo.Shared
{
    // NavPath moved into the Astra SDK (Astra.Sdk.NavPath, foundation path hint, astra-bepinex #20).

    /// <summary>
    /// Walks one point (a companion's feet, or anything that should follow a path at a pace) along a path of
    /// corners from <see cref="NavPath.Find"/>. Holds where it is on the path between frames.
    /// </summary>
    public sealed class Walker
    {
        readonly List<Vector3> path = new List<Vector3>();
        int corner;

        // Her way round a body the physics moves (a cart, a crate) on the leg to the next corner: the game's
        // NavMesh leaves such bodies out, so the path led into a cart and she walked through it. Asked every
        // BodyRound.CheckEvery seconds, and at once on a new path or a new leg; corners of the way round,
        // in ahead, are walked before the path's corner and dropped as she passes them.
        readonly BodyRound round = new BodyRound();
        readonly List<Vector3> ahead = new List<Vector3>();
        Vector3 aheadFrom;
        float roundIn;
        int roundAt = -1;
        int roundSaid;

        /// <summary>Where a walk says what it did about a body on its way (round it, no way round it free, or at
        /// it already), one line a body a walk; null: says nothing.</summary>
        public static System.Action<string> Note;

        /// <summary>A corner on the way is passed within this, metres: her gait turns in an arc and
        /// need not touch it.</summary>
        public const float PassWithin = 0.4f;

        // Her gait (the SDK's Gait: a person's speed-up, stop and turn), one for her whatever she walks
        // for: walking back to you after a job carries on the step she was in, not from standing. After a
        // frame no walker stepped her (the stock follower walked her, she stood, was placed at the cart's
        // handle), she sets off in the stride those frames left her in (Gait.Moving: standing, if she stood).
        static Gait gait;
        static int steppedAt = -10;

        /// <summary>The corners being walked (read-only use).</summary>
        public IReadOnlyList<Vector3> Path => path;

        public bool HasPath => path.Count > 0;

        /// <summary>The last corner was reached.</summary>
        public bool Done => corner >= path.Count;

        public Vector3 End => path.Count > 0 ? path[path.Count - 1] : Vector3.zero;

        /// <summary>A new path. The same walk asked again (its end moved under a metre: a walk up to you or
        /// a step of help asked anew every 0.75 s) keeps its way round a body: the side it goes round by, and
        /// its line said once; the way is asked again from the new path at once. <paramref name="stopShort"/>:
        /// the walk ends this far before the path's end, along it (never behind its start), so she slows into
        /// a stop there rather than into the end and is still walking when she gets that close.</summary>
        public void Set(List<Vector3> corners, float stopShort = 0)
        {
            bool had = path.Count > 0;
            var end = had ? path[path.Count - 1] : Vector3.zero;
            path.Clear();
            path.AddRange(corners);
            CutEnd(path, stopShort);
            bool same = had && path.Count > 0 && Flat(path[path.Count - 1] - end) < 1f;
            corner = path.Count > 1 ? 1 : path.Count;
            if (!same)
            {
                Unround();
                return;
            }
            ahead.Clear();
            roundIn = 0;
            roundAt = -1;
        }

        public void Clear()
        {
            path.Clear();
            corner = 0;
            Unround();
        }

        void Unround()
        {
            round.Reset();
            ahead.Clear();
            roundIn = 0;
            roundAt = -1;
            roundSaid = 0;
        }

        /// <summary>What is left of the path from <paramref name="at"/>, metres.</summary>
        public float Remaining(Vector3 at)
        {
            if (Done) return 0;
            float l = Flat(path[corner] - at);
            for (int i = corner + 1; i < path.Count; i++) l += Vector3.Distance(path[i - 1], path[i]);
            return l;
        }

        /// <summary>
        /// <paramref name="from"/> moved <paramref name="distance"/> metres along the path (corners passed on
        /// the way are spent), its height following the path; <paramref name="dir"/> is the way it went.
        /// </summary>
        public Vector3 Advance(Vector3 from, float distance, out Vector3 dir)
        {
            var p = from;
            dir = Vector3.zero;
            float left = distance;
            while (left > 0 && corner < path.Count)
            {
                var c = path[corner];
                var flat = new Vector3(c.x - p.x, 0, c.z - p.z);
                float d = flat.magnitude;
                if (d <= left)
                {
                    p = c;
                    left -= d;
                    corner++;
                    if (d > 0.001f) dir = flat / d;
                }
                else
                {
                    dir = flat / d;
                    p += dir * left;
                    p.y = Mathf.Lerp(p.y, c.y, left / d);
                    left = 0;
                }
            }
            return p;
        }

        /// <summary>
        /// For something the path does not move itself (a body pushed by forces): the corners
        /// <paramref name="at"/> came within <paramref name="reach"/> metres of are spent, and the next one
        /// is where to head (the end once all are spent).
        /// </summary>
        public Vector3 Aim(Vector3 at, float reach)
        {
            while (corner < path.Count - 1 && Flat(path[corner] - at) < reach) corner++;
            if (corner == path.Count - 1 && Flat(path[corner] - at) < reach) corner = path.Count;
            return path.Count == 0 ? at : path[Mathf.Min(corner, path.Count - 1)];
        }

        /// <summary>The point <paramref name="ahead"/> metres along the path from <paramref name="at"/>,
        /// without spending any corner (where to aim something that follows the walker).</summary>
        public Vector3 Peek(Vector3 at, float ahead)
        {
            int saved = corner;
            var p = Advance(at, ahead, out _);
            corner = saved;
            return p;
        }

        /// <summary>
        /// One frame of the companion walking the path at <paramref name="pace"/> metres a second, by her
        /// gait (<see cref="Gait"/>: she picks up speed, slows into a sharp turn and into a stop at the
        /// path's end, never a constant speed from her first step): her feet on the ground below the path
        /// (<see cref="FrameContext.GroundBelow"/>), turned her way at <paramref name="turnRate"/> radians a
        /// second, round a body the physics moves that stands on the leg ahead (<see cref="BodyRound"/>).
        /// <paramref name="roundBodies"/> false while she carries a body in front of her: the nearest body
        /// on her leg is then the one she carries, and she went round her own load. True once she is at
        /// the path's end.
        /// </summary>
        public bool Step(FrameContext f, float pace, float turnRate = 6f, bool roundBodies = true)
        {
            var her = f.Her;
            var at = her.Position;
            Continue(f);
            while (corner < path.Count - 1 && Passed(at, corner)) corner++;
            if (Done)
            {
                gait.Stop();
                return true;
            }
            var c = path[corner];
            bool last = corner == path.Count - 1;
            RoundAhead(f, at, c, roundBodies);
            Vector3 to, step;
            if (ahead.Count > 0)
            {
                to = ahead[0];
                step = gait.Walk(at, to, ahead.Count > 1 ? ahead[1] : c, pace, f.DeltaTime);
            }
            else
            {
                to = c;
                step = last ? gait.Walk(at, c, pace, f.DeltaTime, stopThere: true)
                    : gait.Walk(at, c, path[corner + 1], pace, f.DeltaTime);
            }
            float d = Flat(to - at);
            var p = at + step;
            if (d > 1e-3f) p.y = Mathf.Lerp(at.y, to.y, Mathf.Clamp01(step.magnitude / d));
            if (last && ahead.Count == 0 && Flat(c - p) <= Gait.ArrivedWithin && gait.Speed < 0.2f) corner = path.Count;
            Place(f, p, gait.Speed > 0.05f ? gait.Direction : new Vector3(to.x - p.x, 0, to.z - p.z), turnRate);
            return Done;
        }

        /// <summary>The way round a body on the leg from <paramref name="at"/> to the path's corner
        /// <paramref name="c"/>: corners of it she has passed dropped, the way asked again every
        /// <see cref="BodyRound.CheckEvery"/> seconds and at once on a new leg. Passing a corner of the way
        /// does not ask at once: asked from just short of it, the way began at that corner again, and she
        /// walked right up to it.</summary>
        void RoundAhead(FrameContext f, Vector3 at, Vector3 c, bool roundBodies)
        {
            if (!roundBodies)
            {
                if (ahead.Count > 0 || roundAt >= 0) Unround();
                return;
            }
            while (ahead.Count > 0 && PassedAhead(at))
            {
                aheadFrom = ahead[0];
                ahead.RemoveAt(0);
            }
            if ((roundIn -= f.DeltaTime) > 0 && corner == roundAt) return;
            roundIn = BodyRound.CheckEvery;
            roundAt = corner;
            aheadFrom = at;
            bool found = round.Way(f, at, c, ahead);
            if (!found) ahead.Clear();
            if (Note == null || round.Body == null) return;
            // Found, no way free, or neither: she is at the body already (a step aside is what helps there), or
            // the leg passes it after all.
            int kind = found ? 1 : round.NoWay ? 2 : 3;
            int said = round.Body.GetInstanceID() * 4 + kind;
            if (said == roundSaid) return;
            roundSaid = said;
            string name = round.Body.name;
            var b = round.Body.bounds.center;
            string where = $" (her ({at.x:0.00}, {at.z:0.00}), the leg's end ({c.x:0.00}, {c.z:0.00}), it at ({b.x:0.00}, {b.z:0.00}))";
            Note(kind == 1 ? $"walk: round '{name}' that moves on her way, {ahead.Count} corner(s) by her {(round.Side > 0 ? "left" : "right")}"
                : kind == 2 ? $"walk: no free way round '{name}' that moves on her way; straight on{where}"
                : $"walk: '{name}' that moves is on her way, but she is at it or the leg's end is at it, or the leg passes it; straight on{where}");
        }

        /// <summary>The first corner of the way round is behind her: within <see cref="PassWithin"/>, or gone
        /// past along the leg into it (within a metre).</summary>
        bool PassedAhead(Vector3 at)
        {
            var c = ahead[0];
            float d = Flat(c - at);
            if (d < PassWithin) return true;
            if (d > 1f) return false;
            return (at.x - c.x) * (c.x - aheadFrom.x) + (at.z - c.z) * (c.z - aheadFrom.z) > 0;
        }

        /// <summary>
        /// One frame of the companion walking straight to <paramref name="to"/> (near, nothing between) at
        /// <paramref name="pace"/> by her gait, slowing into a stop there. True once she stands there.
        /// </summary>
        public static bool StepTo(FrameContext f, Vector3 to, float pace, float turnRate = 6f)
        {
            var her = f.Her;
            var at = her.Position;
            Continue(f);
            var p = at + gait.Walk(at, to, pace, f.DeltaTime, stopThere: true);
            Place(f, p, gait.Speed > 0.05f ? gait.Direction : Vector3.zero, turnRate);
            return Flat(to - p) <= Gait.ArrivedWithin && gait.Speed < 0.2f;
        }

        static void Continue(FrameContext f)
        {
            int frame = Time.frameCount;
            // Frames no walker had: the stride they left her in, not a stand (she stopped dead from the stock
            // follower's walk and set off again from nothing).
            if (frame != steppedAt && frame != steppedAt + 1) gait = Gait.Moving(f);
            steppedAt = frame;
        }

        /// <summary>Corner <paramref name="i"/> is behind her: within <see cref="PassWithin"/>, or gone past
        /// along the leg into it (within a metre: her arc swung round it).</summary>
        bool Passed(Vector3 at, int i)
        {
            var c = path[i];
            float d = Flat(c - at);
            if (d < PassWithin) return true;
            if (i == 0 || d > 1f) return false;
            var prev = path[i - 1];
            return (at.x - c.x) * (c.x - prev.x) + (at.z - c.z) * (c.z - prev.z) > 0;
        }

        /// <summary>Put her at <paramref name="p"/> (on the ground under it), turned toward
        /// <paramref name="dir"/>.</summary>
        /// <summary>The highest step up she takes in one frame, metres.</summary>
        public const float MaxStepUp = 0.5f;

        public static void Place(FrameContext f, Vector3 p, Vector3 dir, float turnRate = 6f)
        {
            var her = f.Her;
            // A step up at most (stairs, a threshold), and down as far as it falls. From 1.2 m over her feet,
            // every frame, she climbed a shelving unit board by board to its top, 8 m up
            // (R.E.P.O.).
            // Never on a thing that moves (a body the physics moves): what she lifted from under her feet
            // lifted her with it. There, the level's mesh floor, if any.
            if (f.GroundBelow(p + Vector3.up * MaxStepUp, MaxStepUp + 2f, out var hit))
            {
                if (hit.rigidbody == null || hit.rigidbody.isKinematic) p = hit.point;
                else if (NavPath.Floor(p, 1.5f, out var floor)) p = floor;
            }
            her.Position = p;
            her.Airborne = false;
            dir.y = 0;
            if (dir.sqrMagnitude > 0.0001f) her.Facing = Vector3.RotateTowards(her.Facing, dir.normalized, turnRate * f.DeltaTime, 0f);
        }

        /// <summary>Takes <paramref name="by"/> metres off the end of <paramref name="corners"/>, along its legs: the
        /// last corner moved back along its leg, or dropped with the next one moved back. Never past the first
        /// corner (where the walk starts).</summary>
        public static void CutEnd(List<Vector3> corners, float by)
        {
            while (by > 0 && corners.Count > 1)
            {
                var a = corners[corners.Count - 2];
                var b = corners[corners.Count - 1];
                float d = Flat(b - a);
                if (d > by)
                {
                    corners[corners.Count - 1] = Vector3.Lerp(b, a, by / d);
                    return;
                }
                by -= d;
                corners.RemoveAt(corners.Count - 1);
            }
        }

        static float Flat(Vector3 v) => new Vector3(v.x, 0, v.z).magnitude;
    }
}
