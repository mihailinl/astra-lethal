using System.Collections.Generic;
using Astra.Repo.Shared;
using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// She leads you where you ask: out of the facility by its nearest door, to its main entrance or a fire
    /// exit (from inside, or from the moon to go in), or back to the ship. She walks ahead on the level's
    /// mesh and waits, turned to you, when you fall behind or out of her sight (<see cref="Lead"/>). To the
    /// ship from inside she takes you to the facility's door, goes through once you are by it, and waits
    /// for you a few steps on, on the other side.
    /// <para>
    /// It is done when you are there: by the door or through it, by the ship's open side or in the ship. It
    /// ends when you die or leave the game, when she is not drawn (stopped), when the ship begins to leave
    /// (failed), when the mesh has no way there (too_far), and when you tell her to stop or to do something
    /// else. A creature near her neither ends it nor makes it wait (she warns you as she goes): leading you away from one is what you may want most.
    /// </para>
    /// </summary>
    sealed class Guide
    {
        public enum Where { Exit, MainEntrance, FireExit, Ship }

        public enum Refusal { None, Busy, NotHere, NoWay }

        /// <summary>ToDoor: to the facility's door on the way to the ship; AtDoor: by it, waiting for you;
        /// Beyond: through it, waiting for you to come through; ToGoal: on to where you go.</summary>
        enum Leg { ToDoor, AtDoor, Beyond, ToGoal }

        /// <summary>You this near the goal (flat, and within <see cref="ThereUp"/> of its height): you are
        /// there, metres.</summary>
        const float There = 4f, ThereUp = 3f;
        /// <summary>You this near the ship's open side: you are at the ship, metres.</summary>
        const float AtShip = 6f;
        /// <summary>Through the door ahead of you, she waits this far along the way on, out of the spot
        /// where you come out, metres.</summary>
        const float WaitOn = 3f;
        /// <summary>You this far from her on her side of the doors (you ran off faster than she comes after
        /// you, were teleported), or on the other side not by her door: she comes up near you in her puff, out
        /// of your sight, metres (the follower puffs her from 25). She never runs past her run
        /// (<see cref="Lead.Capped"/>), so a puff, not a sprint, brings her back to someone who runs.</summary>
        const float RejoinOver = 20f;
        /// <summary>You went off the way (behind her, not ahead on it) this far from her: she stops waiting
        /// and comes after you along the mesh, and leads on from by you, metres. She waits from
        /// <see cref="Lead.WaitOver"/>; this is farther, so you may stop or turn back first. Under
        /// <see cref="RejoinOver"/> by more than you walk away while she gets up to speed, so walking on you
        /// are come up to, not puffed to.</summary>
        const float FetchOver = 12f;
        /// <summary>Coming after you, no nearer to you (by <see cref="ChaseCloser"/>) for this long: she comes
        /// up near you in her puff, seconds and metres. You ran on, or go round and round.</summary>
        const float ChaseFor = 10f, ChaseCloser = 1f;
        /// <summary>Coming after you, the way to you is asked again this often, or once you moved this far
        /// from where it led, seconds and metres.</summary>
        const float FetchEvery = 0.5f, FetchMoved = 3f;
        /// <summary>Not drawn for this long: it ends, seconds.</summary>
        const float UndrawnFor = 1.5f;

        static readonly NavPath.Options Way = WayOptions();

        readonly Walker walker = new Walker();
        readonly Feet feet = new Feet();
        readonly Lead lead = new Lead();
        readonly List<Vector3> corners = new List<Vector3>();

        Where where;
        Leg leg;
        bool active, startInside, herInside, walking, reached, noWay, toldWait, fetching;
        Vector3 goal, waitAt, walkingTo, herAt, fetchTo;
        float fetchAt;
        Doors.Way door;
        int doorId = -1;
        float drawnAt;
        /// <summary>The chase on now (you went off the way, or ahead on it), or null; when it began, from what
        /// gap, the nearest it came and when, and its gap now (for its line in the log).</summary>
        string chase;
        float chaseAt, chaseFrom, chaseBest, chaseBestAt, chaseGap;

        /// <summary>It ended: why (the spec's <c>work_ended</c> reason).</summary>
        public event System.Action<string> Ended;

        public bool Active => active;

        static NavPath.Options WayOptions()
        {
            var o = NavPath.Options.Default;
            o.Snap = 3f;
            return o;
        }

        // ---- starting ---------------------------------------------------------------------------------

        /// <summary>Start leading you to <paramref name="to"/>: how long your way there is, metres, and
        /// whether it goes through the facility's doors.</summary>
        public Refusal Start(Where to, Vector3 herPosition, out float metres, out bool throughDoor)
        {
            metres = 0f;
            throughDoor = false;
            if (active) return Refusal.Busy;
            if (LethalWorld.Now != LethalWorld.Phase.Landed || LethalWorld.AtCompany) return Refusal.NotHere;
            var you = LethalPlayer.Body;
            if (you == null) return Refusal.NotHere;
            var from = you.position;
            bool inside = LethalPlayer.Inside;
            doorId = -1;
            switch (to)
            {
                case Where.Ship:
                    if (LethalPlayer.InShip) return Refusal.NotHere;
                    if (Boarding.Door(out var outside, out _)) goal = outside;
                    else
                    {
                        // Its hangar door shut: the ground by it, under the ship.
                        var room = LethalWorld.ShipRoom;
                        if (room == null || !NavPath.Snap(room.bounds.center, 10f, out goal))
                        {
                            PluginLog.Info($"guide: no way to the ship: {Boarding.Why}");
                            return Refusal.NoWay;
                        }
                        PluginLog.Info($"guide: no open side of the ship ({Boarding.Why}): to the ground by it");
                    }
                    if (inside)
                    {
                        if (!Doors.Best(from, true, goal, out door)) return Refusal.NoWay;
                        if (!Length(from, door.Door, out float toDoor) || !Length(door.Beyond, goal, out float on)) return NoWay(from, goal);
                        metres = toDoor + on;
                        throughDoor = true;
                        leg = Leg.ToDoor;
                    }
                    else
                    {
                        if (!Length(from, goal, out metres)) return NoWay(from, goal);
                        leg = Leg.ToGoal;
                    }
                    break;
                default:
                    // Out of the facility: only from inside it. The main entrance or a fire exit: from
                    // either side (from the moon, to go in).
                    if (to == Where.Exit && !inside) return Refusal.NotHere;
                    var near = NearestDoor(from, inside, to, out door, out doorId, out metres);
                    if (near != Refusal.None) return near;
                    goal = door.Door;
                    leg = Leg.ToGoal;
                    break;
            }
            where = to;
            startInside = inside;
            herAt = herPosition;
            // Her own side of the facility's doors, not yours: she may not have come through with you.
            herInside = Doors.Inside(herPosition) ?? inside;
            walking = reached = noWay = toldWait = fetching = false;
            chase = null;
            walker.Clear();
            ResetLead();
            drawnAt = Time.time;
            active = true;
            PluginLog.Info($"guide: to {Word(to)}{(doorId >= 0 ? $" (door {doorId})" : "")} at {Fmt(goal)}, your way {metres:0} m{(throughDoor ? " through the facility's door" : "")}; she starts {Vector3.Distance(from, herPosition):0} m from you, {(herInside ? "inside" : "outside")} (you {(inside ? "inside" : "outside")}); your walk {LethalPlayer.Walk:0.0} units/s, her run {Gait.Top:0.0}");
            return Refusal.None;
        }

        /// <summary>The door on your side that <paramref name="to"/> names (any, the main entrance, a fire
        /// exit) nearest you by the mesh's way: <see cref="Refusal.NotHere"/> when there is no such door on
        /// your side, <see cref="Refusal.NoWay"/> when there is but the mesh has no way to it.</summary>
        Refusal NearestDoor(Vector3 from, bool inside, Where to, out Doors.Way way, out int id, out float metres)
        {
            way = default;
            id = -1;
            metres = float.MaxValue;
            Vector3? unreached = null;
            foreach (var (w, i) in Doors.Each(inside))
            {
                if (to == Where.MainEntrance && i != 0) continue;
                if (to == Where.FireExit && i == 0) continue;
                if (!Length(from, w.Door, out float d)) { unreached = unreached ?? w.Door; continue; }
                if (d >= metres) continue;
                metres = d;
                way = w;
                id = i;
            }
            if (id >= 0) return Refusal.None;
            metres = 0f;
            if (unreached is Vector3 at) return NoWay(from, at);
            PluginLog.Info($"guide: no {Word(to)} {(inside ? "inside" : "outside")} on {LethalWorld.Moon}");
            return Refusal.NotHere;
        }

        /// <summary>How long the mesh's way from <paramref name="a"/> to <paramref name="b"/> is.</summary>
        bool Length(Vector3 a, Vector3 b, out float metres)
        {
            metres = 0f;
            if (!Plan(a, b)) return false;
            metres = NavPath.Length(corners);
            return true;
        }

        Refusal NoWay(Vector3 from, Vector3 to)
        {
            PluginLog.Info($"guide: no mesh way on {LethalWorld.Moon} from {Fmt(from)} to {Fmt(to)}: {NavPath.Explain(from, to, Way)}");
            return Refusal.NoWay;
        }

        // ---- every frame she is drawn (her brain) -------------------------------------------------------

        /// <summary>One frame of leading you; true while it moves her.</summary>
        public bool Step(FrameContext f)
        {
            if (!active) return false;
            drawnAt = Time.time;
            var her = f.Her;
            // Not drawn (hidden with the key): her default step puts her somewhere first.
            if (!her.Placed || f.Player == null) return false;
            herAt = her.Position;
            var you = f.Player.Value.Feet;
            bool inside = LethalPlayer.Inside;
            if (Arrived(you, inside))
            {
                End("done");
                return false;
            }
            if (Away(you, inside))
            {
                Rejoin(f, you, inside, inside != herInside ? "on the other side of the facility's doors" : $"{Vector3.Distance(you, herAt):0} m from her");
                return true;
            }
            if (Fetch(f, you, inside)) return true;
            switch (leg)
            {
                case Leg.ToDoor:
                    if (Ahead(f, door.Door, you, inside))
                    {
                        leg = Leg.AtDoor;
                        PluginLog.Info("guide: she is by the facility's door and waits for you there");
                    }
                    break;
                case Leg.AtDoor:
                    Face(f, you);
                    if (Vector3.Distance(you, door.Door) <= There || inside != herInside) Cross(f);
                    break;
                case Leg.Beyond:
                    // A few steps on from where you come out; then turned to it, waiting for you.
                    if (!reached && Walk(f, waitAt, Lead.Capped(Lead.Pace))) reached = true;
                    if (reached) Face(f, door.Beyond);
                    // Out by another door, farther: on all the same, and she waits for you or comes up to you.
                    if (inside == herInside)
                    {
                        leg = Leg.ToGoal;
                        walking = reached = false;
                        ResetLead();
                        PluginLog.Info("guide: you came through; on to the ship");
                    }
                    break;
                default:
                    if (reached) Face(f, you);
                    else if (Ahead(f, goal, you, inside))
                    {
                        reached = true;
                        PluginLog.Info($"guide: she is there ({Word(where)}) and waits for you, {Vector3.Distance(you, herAt):0} m from her");
                    }
                    break;
            }
            return true;
        }

        /// <summary>
        /// You went off the way while she waited for you (behind her, not ahead on it, <see cref="FetchOver"/>
        /// or more from her, on her side of the facility's doors): she comes after you along the mesh at a
        /// jog, and once by you leads on. No way to you: she comes up near you in her puff. Without this she
        /// stood where she waited until you were far, then stood beside you. True while it moves her.
        /// </summary>
        bool Fetch(FrameContext f, Vector3 you, bool inside)
        {
            if (leg == Leg.Beyond || inside != herInside)
            {
                fetching = false;
                return false;
            }
            float gap = Vector3.Distance(you, herAt);
            if (!fetching)
            {
                if (gap <= FetchOver || youAhead) return false;
                fetching = true;
                walking = false;
                // By the facility's door she waited for you there: once by you, she leads you to it again.
                if (leg == Leg.AtDoor) leg = Leg.ToDoor;
                PluginLog.Info($"guide: you went off the way, {gap:0} m from her{Bearing(herAt)}: she comes after you");
                ChaseStart("you went off the way", gap);
            }
            if (gap <= Lead.Near)
            {
                ChaseEnd("by you", gap);
                fetching = walking = reached = false;
                ResetLead();
                PluginLog.Info($"guide: she is by you again ({gap:0.0} m): she leads on");
                return false;
            }
            if (ChaseStale(gap))
            {
                fetching = false;
                Rejoin(f, you, inside, $"{gap:0} m from her, no nearer for {ChaseFor:0} s");
                return true;
            }
            if (!walking || Time.time >= fetchAt || Flat(you - fetchTo) > FetchMoved)
            {
                fetchTo = you;
                fetchAt = Time.time + FetchEvery;
                if (!Plan(f.Her.Position, you))
                {
                    fetching = false;
                    Rejoin(f, you, inside, $"{gap:0} m from her with no way on the mesh to you");
                    return true;
                }
                walker.Set(corners);
                walkingTo = you;
                walking = true;
            }
            feet.Step(f, walker, Lead.Capped(Lead.CatchUpPace));
            return true;
        }

        // ---- a chase: she comes after you (off the way, or ahead on it) -----------------------------------

        void ChaseStart(string what, float gap)
        {
            // One chase at a time: the one on ends as this one begins, with its line.
            if (chase != null) ChaseEnd($"as it became: {what}", gap);
            chase = what;
            chaseAt = chaseBestAt = Time.time;
            chaseFrom = chaseBest = chaseGap = gap;
        }

        /// <summary>The chase on now, at <paramref name="gap"/>: true once it came no nearer (by
        /// <see cref="ChaseCloser"/>) for <see cref="ChaseFor"/>. By you counts as nearer: she cannot come
        /// closer than that.</summary>
        bool ChaseStale(float gap)
        {
            if (chase == null) return false;
            chaseGap = gap;
            if (gap <= Lead.Near || gap < chaseBest - ChaseCloser)
            {
                chaseBest = Mathf.Min(chaseBest, gap);
                chaseBestAt = Time.time;
            }
            return Time.time - chaseBestAt > ChaseFor;
        }

        /// <summary>The chase on now ended (<paramref name="how"/>): its line, how long and from what gap to what.</summary>
        void ChaseEnd(string how, float gap)
        {
            if (chase == null) return;
            PluginLog.Info($"chase: {chase}, {Time.time - chaseAt:0.0} s, gap {chaseFrom:0.0} -> {gap:0.0} m (nearest {Mathf.Min(chaseBest, gap):0.0}), ended {how}; your walk {LethalPlayer.Walk:0.0} units/s, her run {Gait.Top:0.0}");
            chase = null;
        }

        /// <summary>You are where she leads you.</summary>
        bool Arrived(Vector3 you, bool inside)
        {
            if (where == Where.Ship)
                return LethalPlayer.InShip || (!inside && Near(you, goal, AtShip));
            // Through the door already, or by it.
            return inside != startInside || Near(you, goal, There);
        }

        static bool Near(Vector3 a, Vector3 b, float flat) => Flat(a - b) <= flat && Mathf.Abs(a.y - b.y) <= ThereUp;

        /// <summary>You are elsewhere than she leads you from: on the other side of the facility's doors
        /// (not waiting by her door or through it), or far off on her side.</summary>
        bool Away(Vector3 you, bool inside)
        {
            // Waiting beyond the facility's door for you, and you went back away from it.
            if (leg == Leg.Beyond) return inside != herInside && Vector3.Distance(you, door.Door) > RejoinOver;
            if (inside != herInside) return leg != Leg.AtDoor;
            return Vector3.Distance(you, herAt) > RejoinOver;
        }

        /// <summary>She comes up near you out of your sight (behind you) in her puff, on the floor you stand
        /// on, and leads on from there. <paramref name="why"/>: for the log.</summary>
        void Rejoin(FrameContext f, Vector3 you, bool inside, string why)
        {
            ChaseEnd("in her puff", Vector3.Distance(you, herAt));
            var spot = you;
            if (!Sight.HiddenSpotNear(you, out spot))
            {
                var cam = Camera.main;
                var back = cam != null ? -cam.transform.forward : Vector3.back;
                back.y = 0;
                // The mesh on your floor, never a piece of it under a grating you stand on.
                if (!Ways.OnFloorNear(you + back.normalized * 2.5f, you.y, out spot)) spot = you;
            }
            PluginLog.Info($"guide: you are {why}: she comes up at {Fmt(spot)}, {Vector3.Distance(spot, you):0.0} m from you");
            Puffs.Start(f, feet, spot, you - spot, "guide: up near you");
            herAt = spot;
            herInside = inside;
            walking = reached = fetching = false;
            ResetLead();
            if (where == Where.Ship && inside)
            {
                if (Doors.Best(herAt, true, goal, out door)) leg = Leg.ToDoor;
                else noWay = true;
            }
            else leg = Leg.ToGoal;
        }

        /// <summary>Through the facility's door ahead of you: she comes out on its other side, as you do,
        /// and walks a few steps on toward the ship.</summary>
        void Cross(FrameContext f)
        {
            var dir = goal - door.Beyond;
            Puffs.Start(f, feet, door.Beyond, dir, "guide: through the facility's door ahead of you");
            herAt = door.Beyond;
            herInside = !herInside;
            waitAt = Plan(door.Beyond, goal) ? Along(corners, WaitOn) : door.Beyond;
            walking = reached = false;
            leg = Leg.Beyond;
            PluginLog.Info($"guide: she goes through the door ahead of you and waits at {Fmt(waitAt)}");
        }

        /// <summary>The point <paramref name="metres"/> along the way <paramref name="way"/>.</summary>
        static Vector3 Along(List<Vector3> way, float metres)
        {
            for (int i = 1; i < way.Count; i++)
            {
                float d = Vector3.Distance(way[i - 1], way[i]);
                if (d >= metres) return Vector3.Lerp(way[i - 1], way[i], d > 1e-4f ? metres / d : 0f);
                metres -= d;
            }
            return way.Count > 0 ? way[way.Count - 1] : Vector3.zero;
        }

        /// <summary>Where <paramref name="at"/> is from where you look, flat, for a log: ", 40° to your right".</summary>
        static string Bearing(Vector3 at)
        {
            var cam = Camera.main;
            if (cam == null) return "";
            var look = cam.transform.forward;
            var to = at - cam.transform.position;
            float deg = Vector2.SignedAngle(new Vector2(to.x, to.z), new Vector2(look.x, look.z));
            return Mathf.Abs(deg) < 5f ? ", straight ahead of you" : $", {Mathf.Abs(deg):0}° to your {(deg > 0 ? "right" : "left")}";
        }

        /// <summary>One frame ahead of you toward <paramref name="to"/>, at the pace <see cref="Lead"/>
        /// sets, or waiting turned to you; true when she is there. <paramref name="inside"/>: your side of
        /// the facility's doors, the side she comes up on in her puff.</summary>
        bool Ahead(FrameContext f, Vector3 to, Vector3 you, bool inside)
        {
            float gap = Vector3.Distance(you, herAt);
            bool ahead = YouAhead(you, to, gap);
            if (ahead && ChaseStale(gap))
            {
                Rejoin(f, you, inside, $"{gap:0} m from her, ahead of her on the way, no nearer for {ChaseFor:0} s");
                return false;
            }
            bool wasWaiting = lead.Waiting;
            float pace = lead.Step(gap, Sight.Clear(herAt, you), ahead);
            if (lead.Waiting != wasWaiting && (lead.Waiting || toldWait))
            {
                toldWait = lead.Waiting;
                PluginLog.Info(lead.Waiting ? $"guide: you are {gap:0} m behind her on the way{(Sight.Clear(herAt, you) ? "" : ", out of her sight")}: she waits for you{Bearing(herAt)}" : "guide: you caught up; she goes on");
            }
            if (pace <= 0f)
            {
                Face(f, you);
                return false;
            }
            return Walk(f, to, pace);
        }

        /// <summary>How often it measures the way you and she each have left, seconds.</summary>
        const float AheadEvery = 0.5f;
        /// <summary>You are ahead of her once your way to where she leads is this much shorter than hers, and
        /// stay ahead until it is within <see cref="AheadUntil"/> of hers (she does not flicker between the
        /// two), metres.</summary>
        const float AheadBy = 3f, AheadUntil = 0.5f;

        readonly List<Vector3> measure = new List<Vector3>();
        bool youAhead;
        float aheadAt;

        /// <summary>
        /// You have less of the way left to <paramref name="to"/> than she has: you ran on ahead, or know the
        /// way. Measured along the mesh, not in a straight line: a way round a rock or a fence can take you
        /// farther from the goal as the crow flies while you are ahead on it (in a straight line, she
        /// waited for you while you were ahead of her). In a straight line only when the mesh has no whole way
        /// for one of you.
        /// </summary>
        bool YouAhead(Vector3 you, Vector3 to, float gap)
        {
            if (Time.time < aheadAt) return youAhead;
            aheadAt = Time.time + AheadEvery;
            bool both = Ways.Measure(you, to, measure, Way);
            float yours = both ? NavPath.Length(measure) : 0f;
            both = both && Ways.Measure(herAt, to, measure, Way);
            float hers = both ? NavPath.Length(measure) : 0f;
            if (!both)
            {
                yours = Vector3.Distance(you, to);
                hers = Vector3.Distance(herAt, to);
            }
            bool was = youAhead;
            youAhead = youAhead ? yours < hers - AheadUntil : yours < hers - AheadBy;
            if (youAhead != was)
            {
                PluginLog.Info(youAhead
                    ? $"guide: you are ahead of her on the way, {yours:0} m to go against her {hers:0}{(both ? "" : " (in a straight line)")}: she goes after you"
                    : $"guide: she is ahead of you on the way again, {hers:0} m to go against your {yours:0}");
                if (youAhead) ChaseStart("you ahead on the way", gap);
                else ChaseEnd("ahead of you again", gap);
            }
            return youAhead;
        }

        /// <summary>Her lead starts over: she is somewhere new, or you are.</summary>
        void ResetLead()
        {
            if (youAhead) ChaseEnd("as her lead started over", chaseGap);
            lead.Reset();
            youAhead = false;
            aheadAt = 0f;
        }

        /// <summary>She stands, turned to <paramref name="at"/>.</summary>
        void Face(FrameContext f, Vector3 at)
        {
            feet.Place(f, f.Her.Position, at - f.Her.Position);
            f.Params.Set("speed", 0f);
        }

        /// <summary>One frame along the mesh's way to <paramref name="to"/>; true when she is there.</summary>
        bool Walk(FrameContext f, Vector3 to, float pace)
        {
            var her = f.Her;
            if (!walking || (walkingTo - to).sqrMagnitude > 1f)
            {
                walkingTo = to;
                walking = true;
                if (!Plan(her.Position, to))
                {
                    walker.Clear();
                    NoWay(her.Position, to);
                    noWay = true;
                    return false;
                }
                walker.Set(corners);
            }
            if (!feet.Step(f, walker, pace)) return false;
            walking = false;
            return true;
        }

        /// <summary>The way into <see cref="corners"/>: by the ship's open side when one end is in its room
        /// (<see cref="Boarding"/>), else the mesh's.</summary>
        bool Plan(Vector3 from, Vector3 to)
        {
            bool found = Boarding.Plan(from, to, corners, out bool aboard);
            if (aboard) return found;
            return Ways.Find(from, to, corners, Way);
        }

        // ---- every frame (Link) ---------------------------------------------------------------------------

        /// <summary>The rules that end it, checked every frame whether she is drawn or not.</summary>
        public void Watch(bool live)
        {
            if (!active) return;
            if (LethalWorld.Now != LethalWorld.Phase.Landed) { End("failed"); return; }
            if (!live || !LethalWorld.InGame || LethalPlayer.Dead) { End("stopped"); return; }
            if (Time.time - drawnAt > UndrawnFor) { End("stopped"); return; }
            if (noWay) End("too_far");
        }

        /// <summary>Stop now. <paramref name="tell"/>: say it with <see cref="Ended"/> (not when you asked:
        /// the tool's result says it).</summary>
        public void Abort(string why, bool tell = true)
        {
            if (active) End(why, tell);
        }

        void End(string why, bool tell = true)
        {
            ChaseEnd($"as leading you ended ({why})", chaseGap);
            active = false;
            walking = reached = noWay = fetching = false;
            walker.Clear();
            PluginLog.Info($"guide: ended ({why})");
            if (tell) Ended?.Invoke(why);
        }

        static string Word(Where w) => w == Where.Exit ? "the way out" : w == Where.MainEntrance ? "the main entrance" : w == Where.FireExit ? "a fire exit" : "the ship";

        static float Flat(Vector3 v) => new Vector3(v.x, 0, v.z).magnitude;

        static string Fmt(Vector3 p) => $"({p.x:0.0}, {p.y:0.0}, {p.z:0.0})";
    }
}
