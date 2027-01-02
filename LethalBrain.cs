using System.Collections.Generic;
using Astra.Repo.Shared;
using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// How she goes about the job with you. Every ordinary frame is the foundation's follower (walking
    /// the moon and the facility, appearing beside you after a door of the facility or the ship's
    /// teleporter). This brain adds what Astra's AI asks through Astra Link (<see cref="Orders"/>): wait
    /// where she stands, walk up to you, follow again. While a creature alarms her
    /// (<see cref="FrameContext.Alarm"/>) she keeps by you, and what she carries waits.
    /// </summary>
    sealed class LethalBrain : IBrain
    {
        /// <summary>Walking up to you, she stops this close, metres.</summary>
        const float ArriveDistance = 1.6f;
        /// <summary>Her pace walking up to you, metres a second.</summary>
        const float WalkSpeed = 3f;
        /// <summary>You in the ship, she on the ground this near it: she comes up into it by its open side,
        /// metres.</summary>
        const float BoardFrom = 30f;

        readonly Orders orders;
        readonly Carry carry;
        readonly Guide guide;
        // Where the ship was last frame: it moves when it lands and when it leaves.
        Vector3 shipWas;
        Quaternion shipTurnWas = Quaternion.identity;
        bool shipKnown;
        // The ship carried her this frame.
        bool riding;
        // One run of the ship's motion (landing or leaving), for the log: since when, how far, how fast.
        float shipMovingSince = -1f, shipStillSince, shipTop, shipPath;
        LethalWorld.Phase shipMovedIn;
        // Up into the ship by its open side (Boarding).
        readonly List<Vector3> corners = new List<Vector3>();
        readonly Walker walker = new Walker();
        readonly Feet feet = new Feet();
        bool boarding;
        float replanAt;
        // Her place in the ship while it lands or leaves (Seat), in the ship's own frame, and the puff that
        // takes her there from too far.
        bool seated;
        Vector3 seatLocal, seatFacingLocal;
        float puffInAt = -1f, puffDoneAt = -1f;
        // A puff into the ship's room when she cannot walk up into it: where to (world), null for the seat's.
        Vector3? puffTo;
        // This boarding: since when, and the nearest she got to its end (no headway for a while: the puff).
        float boardSince, boardBest, boardBestAt;

        public LethalBrain(Orders orders, Carry carry, Guide guide)
        {
            this.orders = orders;
            this.carry = carry;
            this.guide = guide;
        }

        public void Step(FrameContext f)
        {
            orders.Check(LethalPlayer.Local);
            Ride(f);
            // Her puff (a job moved her more than a step at once): nothing else moves her until she is out.
            if (Puffs.Tick(f))
            {
                orders.HerPlaced = f.Her.Placed;
                orders.HerPosition = f.Her.Position;
                return;
            }
            if (PuffInto(f))
            {
                orders.HerPlaced = f.Her.Placed;
                orders.HerPosition = f.Her.Position;
                return;
            }
            FinishPuff(f, force: false);
            if (Seat(f))
            {
                orders.HerPlaced = f.Her.Placed;
                orders.HerPosition = f.Her.Position;
                return;
            }
            // Carrying for you, or leading you, is all she does while she does it.
            if (!carry.Step(f) && !guide.Step(f)) Decide(f);
            // Her speed on the ship's floor is her walk: the foundation measures it against her carrier.
            if (riding) f.Her.Airborne = false;
            orders.HerPlaced = f.Her.Placed;
            orders.HerPosition = f.Her.Position;
        }

        void Decide(FrameContext f)
        {
            var her = f.Her;
            if (f.Player == null || !her.Placed)
            {
                f.Default.Step(f);
                return;
            }
            var player = f.Player.Value;
            switch (orders.Current)
            {
                case Orders.Mode.Stay:
                    // Far from her (you went through a door of the facility, or were teleported): the place
                    // she waits in is another part of the world, and she comes along as usual.
                    if (Flat(player.Feet - her.Position) > f.Follow.TeleportDistance) orders.Follow();
                    else
                    {
                        f.Hold(player.Feet);
                        return;
                    }
                    break;
                case Orders.Mode.Come:
                    if (f.Wary())
                    {
                        if (orders.ComeExpired) orders.Arrived();
                        return;
                    }
                    if (orders.ComeExpired || WalkUp(f, player)) orders.Arrived();
                    return;
            }
            if (Board(f, player)) return;
            // A creature near: by you, turned to it, until it is gone.
            if (f.Wary()) return;
            f.Default.Step(f);
        }

        /// <summary>
        /// You are in the landed ship and she is on the ground near it: she walks up into it by its open side
        /// (<see cref="Boarding"/>), as the follower knows no floor off the moon's mesh (without this
        /// she paces the ground under the ship). True while it moves her.
        /// </summary>
        bool Board(FrameContext f, PlayerInfo player)
        {
            var her = f.Her;
            var room = LethalWorld.ShipRoom;
            if (!LethalPlayer.InShip || LethalWorld.Now != LethalWorld.Phase.Landed || room == null ||
                Haul.InShipRoom(her.Position) || Flat(room.bounds.center - her.Position) > BoardFrom)
            {
                if (LethalPlayer.InShip && room != null && !Haul.InShipRoom(her.Position))
                    Tell($"not now: {LethalWorld.Now}, {Flat(room.bounds.center - her.Position):0} m from the room (up to {BoardFrom:0})", her.Position);
                boarding = false;
                return false;
            }
            if (!boarding || Time.time >= replanAt)
            {
                replanAt = Time.time + 1f;
                if (!Boarding.Plan(her.Position, player.Feet, corners, out bool handled))
                {
                    Tell(handled ? Boarding.Why : $"you at {Fmt(player.Feet)} are not in the ship's room {Fmt(room.bounds.min)}..{Fmt(room.bounds.max)}", her.Position);
                    boarding = false;
                    return false;
                }
                if (!boarding)
                {
                    Tell($"she walks up into it: {corners.Count} corners, last {Fmt(corners[corners.Count - 1])}", her.Position);
                    boardSince = boardBestAt = Time.time;
                    boardBest = float.MaxValue;
                }
                walker.Set(corners);
                boarding = true;
            }
            // Arrived only IN the room: beside you on the flat she may stand metres under its floor, which
            // the follower takes for near (she under the ship, you in it).
            float left = Vector3.Distance(her.Position, corners[corners.Count - 1]);
            if (left < boardBest - 0.3f)
            {
                boardBest = left;
                boardBestAt = Time.time;
            }
            if (feet.Step(f, walker, WalkSpeed) || Time.time - boardBestAt > BoardHeldUp || UnderRoom(her.Position, room))
            {
                boarding = false;
                if (Haul.InShipRoom(her.Position)) return true;
                // Her steps got her nowhere up: beside you in a puff, as the follower does when held up.
                var spot = SpotBeside(f, player);
                Tell($"she cannot come up ({Time.time - boardSince:0.0} s, {boardBest:0.0} m short at best; {Under(f, her.Position)}; the room's floor y {room.bounds.min.y:0.0}): put beside you at {Fmt(spot)} in a puff", her.Position);
                f.Cues.Trigger("teleport_out");
                puffInAt = Time.time + 0.12f;
                puffTo = spot;
            }
            return true;
        }

        /// <summary>Boarding with no headway (0.3 m nearer its end) for this long, seconds: she is put in the room.</summary>
        const float BoardHeldUp = 3f;

        /// <summary>Under the ship's room: within its footprint, more than a metre below its floor. No walk
        /// gets her up from there.</summary>
        static bool UnderRoom(Vector3 p, Collider room)
        {
            var bb = room.bounds;
            return p.x > bb.min.x && p.x < bb.max.x && p.z > bb.min.z && p.z < bb.max.z && p.y < bb.min.y - 1f;
        }

        /// <summary>A place beside you in the ship's room: the SDK's spot near you, else at your side.</summary>
        static Vector3 SpotBeside(FrameContext f, PlayerInfo player)
        {
            if (f.TrySpotNear(player.Feet, player.Forward, 1.2f, out var spot) && Haul.InShipRoom(spot)) return spot;
            return player.Feet + Vector3.Cross(Vector3.up, Flat3(player.Forward)) * 0.9f;
        }

        /// <summary>For a log: what she stands on (the first thing of her ground below her).</summary>
        static string Under(FrameContext f, Vector3 p)
        {
            if (!f.Raycast(p + Vector3.up * 0.5f, Vector3.down, 6f, out var hit)) return "nothing of her ground under her within 6 m";
            int layer = hit.collider.gameObject.layer;
            return $"under her '{hit.collider.name}' on layer {layer} ({LayerMask.LayerToName(layer)}) at y {hit.point.y:0.0}";
        }

        /// <summary>The puff into the ship's room (Board): she vanishes where she is, appears there a moment
        /// later. True while it moves her (nothing else does this frame).</summary>
        bool PuffInto(FrameContext f)
        {
            if (!(puffTo is Vector3 to) || puffInAt < 0f) return false;
            if (Time.time < puffInAt)
            {
                f.Params.Set("speed", 0f);
                return true;
            }
            puffInAt = -1f;
            puffTo = null;
            f.Her.Position = to;
            f.Her.Airborne = false;
            f.Her.Cut();
            f.Params.Set("speed", 0f);
            f.Cues.Trigger("teleport_in");
            puffDoneAt = Time.time + 1f;
            return true;
        }

        string toldBoard = "";

        /// <summary>One log line per new boarding state (it is replanned every second).</summary>
        void Tell(string what, Vector3 her)
        {
            if (what == toldBoard) return;
            toldBoard = what;
            PluginLog.Info($"board: {what} (she is at {Fmt(her)})");
        }

        static string Fmt(Vector3 p) => $"({p.x:0.0}, {p.y:0.0}, {p.z:0.0})";

        /// <summary>
        /// One frame of walking up to you. True when she is there, or cannot walk on (a wall or a ledge in
        /// the way): she then follows as usual. Farther than the follower's start she walks with the
        /// follower, which comes to you anyway (and appears beside you from far away).
        /// </summary>
        bool WalkUp(FrameContext f, PlayerInfo player)
        {
            var her = f.Her;
            var to = player.Feet - her.Position;
            to.y = 0;
            float dist = to.magnitude;
            if (dist <= ArriveDistance) return true;
            if (dist > f.Follow.FollowStart)
            {
                f.Default.Step(f);
                return false;
            }
            var dir = to / dist;
            float step = Mathf.Min(dist - ArriveDistance + 0.05f, WalkSpeed * f.DeltaTime);
            if (f.Raycast(her.Position + Vector3.up * 0.5f, dir, step + 0.3f, out _) ||
                f.Raycast(her.Position + Vector3.up * 1.2f, dir, step + 0.3f, out _))
                return true;
            if (!f.GroundBelow(her.Position + dir * (step + 0.3f) + Vector3.up, 2.5f, out _)) return true;
            // By her gait, as every walk of hers: she sets off and slows into the stop beside you.
            return feet.StepTo(f, player.Feet - dir * ArriveDistance, WalkSpeed);
        }

        /// <summary>
        /// The ship lands or leaves with you in it: she stands in its room beside you and rides it, the
        /// follower off. On its moving floor the follower ran her on the spot and, held up, teleported her
        /// where she stood; a player rides it standing too. She stays where she is
        /// when already in the room near you, otherwise she is put beside you in a puff of smoke. True while
        /// she is seated (nothing else moves her this frame).
        /// </summary>
        bool Seat(FrameContext f)
        {
            var ship = LethalWorld.ShipFloor;
            var room = LethalWorld.ShipRoom;
            var phase = LethalWorld.Now;
            var her = f.Her;
            // Placed or not: when the ship leaves right after a carry she may be nowhere (out of your sight),
            // and the follower found no spot on the moving floor until it stopped.
            bool want = (phase == LethalWorld.Phase.Landing || phase == LethalWorld.Phase.Leaving)
                && LethalPlayer.InShip && f.Player != null && ship != null && room != null && !carry.Active;
            if (!want)
            {
                if (seated) PluginLog.Info($"ride: she stands up ({phase})");
                if (seated) FinishPuff(f, force: true);
                seated = false;
                return false;
            }
            var player = f.Player.Value;
            if (!seated)
            {
                seated = true;
                puffTo = null; // a puff into the room still in flight: the seat takes her from here
                Vector3 spot;
                bool stay = her.Placed && Haul.InShipRoom(her.Position) && Flat(player.Feet - her.Position) <= 6f;
                if (stay) spot = her.Position;
                else spot = SpotBeside(f, player);
                seatLocal = Quaternion.Inverse(ship.rotation) * (spot - ship.position);
                seatFacingLocal = Quaternion.Inverse(ship.rotation) * Flat3(player.Forward);
                if (!her.Placed)
                {
                    // Nowhere to vanish from: she appears beside you.
                    her.Placed = true;
                    puffInAt = Time.time;
                }
                else if (!stay)
                {
                    // Out in a puff where she is; the place beside you a moment later (the follower's lead).
                    f.Cues.Trigger("teleport_out");
                    puffInAt = Time.time + 0.12f;
                }
                PluginLog.Info($"ride: she {(stay ? "stays where she stands" : "is put beside you")} while the ship {(phase == LethalWorld.Phase.Landing ? "lands" : "leaves")} (she is at {Fmt(her.Position)}, you at {Fmt(player.Feet)})");
            }
            if (puffInAt >= 0f)
            {
                if (Time.time < puffInAt)
                {
                    // Still vanishing where she was: she rides the ship there for this moment.
                    f.Params.Set("speed", 0f);
                    her.Airborne = false;
                    return true;
                }
                puffInAt = -1f;
                f.Cues.Trigger("teleport_in");
                puffDoneAt = Time.time + 1f;
                her.Cut(); // into her seat at once
            }
            her.Position = ship.position + ship.rotation * seatLocal;
            var facing = ship.rotation * seatFacingLocal;
            facing.y = 0;
            if (facing.sqrMagnitude > 1e-4f) her.Facing = facing.normalized;
            her.Airborne = false;
            f.Params.Set("speed", 0f);
            return true;
        }

        /// <summary>Lets her arrival's smoke go a second after it (teleport_done), or at once when the ride ends.</summary>
        void FinishPuff(FrameContext f, bool force)
        {
            if (puffInAt >= 0f && force)
            {
                // The ride ended between the puff's two halves: she arrives where the frame puts her.
                puffInAt = -1f;
                f.Cues.Trigger("teleport_in");
                puffDoneAt = Time.time + 1f;
                return;
            }
            if (puffDoneAt >= 0f && Time.time >= puffDoneAt)
            {
                puffDoneAt = -1f;
                f.Cues.Trigger("teleport_done");
            }
        }

        static Vector3 Flat3(Vector3 v)
        {
            v.y = 0;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        /// <summary>The ship moves (landing, leaving) and the follower knows no moving floor: in the ship she
        /// moves with it, as you do (the game carries you on <c>elevatorTransform</c>).</summary>
        void Ride(FrameContext f)
        {
            var ship = LethalWorld.ShipFloor;
            var her = f.Her;
            riding = false;
            if (ship == null)
            {
                shipKnown = false;
                her.Carrier = null;
                return;
            }
            if (shipKnown) Measure(ship.position - shipWas, f.DeltaTime);
            if (shipKnown && her.Placed && (ship.position != shipWas || ship.rotation != shipTurnWas))
            {
                var local = Quaternion.Inverse(shipTurnWas) * (her.Position - shipWas);
                var now = ship.position + ship.rotation * local;
                var hull = LethalWorld.ShipHull;
                if (hull != null && hull.bounds.Contains(now + Vector3.up * 0.5f))
                {
                    her.Position = now;
                    her.Facing = ship.rotation * Quaternion.Inverse(shipTurnWas) * her.Facing;
                    riding = true;
                }
            }
            shipWas = ship.position;
            shipTurnWas = ship.rotation;
            shipKnown = true;
            // In the ship's room (where it took her) she stands on the ship: the foundation measures her motion
            // against it, so its landing is neither her speed nor a wind in her hair.
            var room = LethalWorld.ShipHull;
            her.Carrier = her.Placed && room != null && room.bounds.Contains(her.Position + Vector3.up * 0.5f) ? ship : null;
        }

        /// <summary>
        /// The ship's motion, for the log once a run of it ends (still for a second): how long it moved,
        /// how far, its top and mean speed. The engine needs these to carry her
        /// hair and clothes with a moving floor.
        /// </summary>
        void Measure(Vector3 moved, float dt)
        {
            float m = moved.magnitude;
            if (m > 1e-4f)
            {
                if (shipMovingSince < 0f)
                {
                    shipMovingSince = Time.time;
                    shipTop = shipPath = 0f;
                    shipMovedIn = LethalWorld.Now;
                }
                shipPath += m;
                if (dt > 0f) shipTop = Mathf.Max(shipTop, m / dt);
                shipStillSince = Time.time;
                return;
            }
            if (shipMovingSince < 0f || Time.time - shipStillSince < 1f) return;
            float took = shipStillSince - shipMovingSince;
            PluginLog.Info($"ship: it moved {took:0.0} s ({shipMovedIn}), {shipPath:0} m, top {shipTop:0.0} m/s, mean {(took > 0f ? shipPath / took : 0f):0.0} m/s");
            shipMovingSince = -1f;
        }

        static float Flat(Vector3 v) => new Vector3(v.x, 0, v.z).magnitude;
    }
}
