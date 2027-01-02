using System.Collections.Generic;
using System.Globalization;
using Astra.Bridge;
using Astra.Repo.Shared;
using Astra.Sdk;
using BepInEx.Configuration;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// She carries scrap to the ship for you, one piece at a time, at a walk that a heavy piece slows:
    /// to the piece, out of the facility through its door, up into the ship, and puts it down there, where
    /// it counts as if you had brought it (<see cref="Haul"/>). At the Company she carries it the other
    /// way: out of the ship onto its counter, which buys it (<see cref="Company"/>). And she brings you a
    /// piece of the crew's equipment from the ship, wherever you are. What she carries is the game's real
    /// item (hidden on an anchor at her hand) and, in her hand, its look (<see cref="Look"/>).
    /// <para>
    /// A dangerous creature near her that she sees (<see cref="FrameContext.Alarm"/>): she sets it down where she
    /// is, keeps by you, and goes back for it once the creature is gone. She drops it where she is, and the job
    /// ends, when the ship starts to leave (it is lost, as yours would be; in the ship's room she puts it
    /// down there), when you die, when someone else joins, when her acting in the game is switched off,
    /// when she is not drawn, and when you tell her to stop.
    /// </para>
    /// </summary>
    sealed class Carry
    {
        public enum What { FromYou, Nearest, AllNear }

        /// <summary>Where the pieces go: into the ship (from the moon), onto the Company's counter (out of
        /// the ship), or to you (out of the ship).</summary>
        public enum To { Ship, Counter, You }

        /// <summary>This close to you she sets down what she brought you, metres.</summary>
        const float HandOver = 1.6f;

        /// <summary>Her walk to a piece, metres a second (yours is about 4.6).</summary>
        const float Pace = 3.5f;
        /// <summary>Her walk with a piece of weight 1 (nothing), metres a second; a heavy piece slows it as
        /// it slows you (the game's weight: 1.5 is 52 lb). Her carry clip keeps up to about this.</summary>
        const float LoadedPace = 2.2f;
        /// <summary>Reaching down for a piece (the pack's <c>lc_pick_up</c>): it leaves the floor this long
        /// in, and she walks on at the end, seconds.</summary>
        const float TakeAt = 0.6f, PickFor = 1.1f;
        /// <summary>This near you (and on your side of the facility's doors) she takes what you give her
        /// out of your hands, before it reaches the floor, metres.</summary>
        const float TakeWithin = 3.5f;
        /// <summary>Not drawn for this long: the job ends, seconds.</summary>
        const float UndrawnFor = 1.5f;
        /// <summary>One leg of the way (to a door, to the piece, to the ship) takes at most this long,
        /// seconds: more is a way she cannot walk.</summary>
        const float LegFor = 150f;
        public const string Bone = "rightHand";
        /// <summary>Her other hand: with both near each other (the carry clip's hold) what she carries sits
        /// between them.</summary>
        const string Left = "leftHand";
        /// <summary>Her hands this far apart or nearer hold it between them; further (her arms at her
        /// sides), it hangs from her right hand at her side (OneHand), metres.</summary>
        const float BothHandsWithin = 0.55f;

        /// <summary>DoorIn: through the facility's door to the piece; DoorOut: through it with the piece.</summary>
        enum Leg { DoorIn, ToPiece, Picking, DoorOut, Deliver }

        readonly GameIntegration astra;
        readonly ConfigEntry<string> grip, gripTurn, between;
        readonly List<Component> queue = new List<Component>();
        readonly List<Vector3> corners = new List<Vector3>();
        readonly Walker walker = new Walker();
        readonly Feet feet = new Feet();
        readonly List<Mesh> baked = new List<Mesh>();

        Component piece;
        // The next piece is the one you give her from your hands (from_me).
        bool fromHands;
        readonly WorkPause pause = new WorkPause();
        /// <summary>What she set down herself when a creature came near: hers to take again wherever it lies.</summary>
        Component setDown;
        /// <summary>...and she stood in the ship's room: it is where it goes.</summary>
        bool setDownAboard;
        To to;
        bool holding;
        Leg leg;
        Vector3 goal;
        Vector3 walkingTo;
        bool walking;
        /// <summary>The mesh has no way to where she walks now (<see cref="Unseen"/>), and the log said so
        /// for this leg.</summary>
        bool blind, toldNoWay;
        Doors.Way door;
        bool herInside, toldPiece;
        Vector3 herAt;
        float legSince, drawnAt, pickSince;
        /// <summary>Up into the ship's room in a puff (<see cref="Aboard"/>): when she appears there; -1 = none.
        /// Her nearest yet to the ship's spot, and since when (no headway: the puff).</summary>
        float bestLeft = float.MaxValue, bestAt;
        // Her puff up into the ship's room is under way (Aboard): delivered once she is out of it.
        bool aboarding;
        bool toldPlan;
        Leg lastLeg;
        int carried, carriedValue;
        Transform anchor;
        HeldItem look;
        /// <summary>The middle of the look's meshes in its own frame (unscaled), its scale, and half its
        /// size as it is drawn (scaled).</summary>
        Vector3 lookCentre, lookScale = Vector3.one, lookHalf;
        // The "hand:" line (every second while she holds something): what the hand costs and shows.
        readonly System.Diagnostics.Stopwatch handWatch = new System.Diagnostics.Stopwatch();
        float handLineAt, handFrameSum, handStepMax, handFarthest;
        int handFrames, handToggles, handNoBone, handBoth;
        bool handWasShown;

        /// <summary>The job ended: why (the spec's <c>work_ended</c> reason) and how many pieces she put where they go.</summary>
        public event System.Action<string, int> Ended;

        public Carry(GameIntegration astra, ConfigFile config)
        {
            this.astra = astra;
            grip = config.Bind("Hand", "OneHand", "0,0,0",
                "In one hand what she carries hangs at her side, its middle half its width out from her right hand and its top at her hand. This moves it from there, in metres in her body's frame (x: her right, y: up, z: her facing).");
            gripTurn = config.Bind("Hand", "GripTurn", "0,0,0",
                "How what she carries is turned, in degrees (x,y,z Euler angles, Unity's order), in her body's frame: at 0,0,0 its own axes are her body's.");
            between = config.Bind("Hand", "Between", "0,0,0.06",
                "Where the middle of what she carries in both hands sits from the middle of her wrists, in metres in her body's frame (x: her right, y: up, z: her facing).");
            astra.UseBones(Bone, Left);
        }

        /// <summary>A job is on (a piece is hers to carry). Its piece may be gone from the game (a gift box
        /// opened, the round over): the next frame ends the job (<see cref="Watch"/>).</summary>
        public bool Active => !ReferenceEquals(piece, null);

        /// <summary>Where the pieces of the job go.</summary>
        public To Going => to;

        /// <summary>A piece is in her hands now (the pack's <c>carrying</c>).</summary>
        public bool Holding => holding;

        /// <summary>Pieces put where they go so far, and what they are worth.</summary>
        public int Carried => carried;
        public int CarriedValue => carriedValue;

        // ---- starting ---------------------------------------------------------------------------------

        public enum Refusal { None, Busy, NothingThere, NotLanded, Full, Broken }

        /// <summary>Start the job; the pieces she will carry, and what they are worth.</summary>
        public Refusal Start(What what, Vector3 herPosition, out int count, out int value)
        {
            count = 0;
            value = 0;
            if (Active) return Refusal.Busy;
            if (!Haul.Works) return Refusal.Broken;
            if (LethalWorld.Now != LethalWorld.Phase.Landed || LethalWorld.AtCompany) return Refusal.NotLanded;
            var you = LethalPlayer.Body;
            if (you == null) return Refusal.NothingThere;
            queue.Clear();
            fromHands = false;
            if (what == What.FromYou)
            {
                // In the ship's room what you hold is in the ship already: drop it yourself.
                if (LethalPlayer.InShip) return Refusal.NothingThere;
                var item = Haul.YouDrop();
                if (item == null) return Refusal.NothingThere;
                // You are in the middle of picking something up: the game drops it when that ends.
                if (Haul.Held(item)) return Refusal.Busy;
                if (Haul.InShip(item)) return Refusal.NothingThere;
                queue.Add(item);
                fromHands = true;
            }
            else
            {
                bool inside = LethalPlayer.Inside;
                var found = new List<Scrap.Piece>();
                foreach (var p in Scrap.All)
                    if (Scrap.Lying(p) && Scrap.Near(p, you.position, inside) && !OnlyFromYourHands(p.Body)) found.Add(p);
                found.Sort((a, b) => (a.Position - you.position).sqrMagnitude.CompareTo((b.Position - you.position).sqrMagnitude));
                if (what == What.Nearest && found.Count > 1) found.RemoveRange(1, found.Count - 1);
                foreach (var p in found) queue.Add(p.Body);
                if (queue.Count == 0) return Refusal.NothingThere;
            }
            return Begin(To.Ship, herPosition, out count, out value);
        }

        /// <summary>Sell at the Company: she takes <paramref name="pieces"/> out of the ship one at a
        /// time and puts them on its counter, where the Company buys them as it buys yours.</summary>
        public Refusal Sell(List<Scrap.Piece> pieces, Vector3 herPosition, out int count, out int value)
        {
            count = 0;
            value = 0;
            if (Active) return Refusal.Busy;
            if (!Haul.Works || !Company.Works) return Refusal.Broken;
            if (LethalWorld.Now != LethalWorld.Phase.Landed || !LethalWorld.AtCompany || Company.Desk == null) return Refusal.NotLanded;
            if (Company.Full) return Refusal.Full;
            queue.Clear();
            foreach (var p in pieces)
                if (p.Body != null && !Haul.Held(p.Body) && Haul.InShip(p.Body)) queue.Add(p.Body);
            if (queue.Count == 0) return Refusal.NothingThere;
            return Begin(To.Counter, herPosition, out count, out value);
        }

        /// <summary>Bring <paramref name="item"/> (equipment in the ship) to you: she sets it down at your feet.</summary>
        public Refusal Bring(Component item, Vector3 herPosition)
        {
            if (Active) return Refusal.Busy;
            if (!Haul.Works) return Refusal.Broken;
            if (LethalWorld.Now != LethalWorld.Phase.Landed) return Refusal.NotLanded;
            if (item == null || LethalPlayer.Body == null || Haul.Held(item) || !Haul.InShip(item)) return Refusal.NothingThere;
            queue.Clear();
            queue.Add(item);
            return Begin(To.You, herPosition, out _, out _);
        }

        Refusal Begin(To where, Vector3 herPosition, out int count, out int value)
        {
            value = 0;
            foreach (var c in queue) value += Scrap.ValueOf(c);
            count = queue.Count;
            to = where;
            pause.Reset();
            setDown = null;
            carried = carriedValue = 0;
            herAt = herPosition;
            // Her own side of the facility's doors, not yours: she may not have come through with you.
            herInside = Doors.Inside(herPosition) ?? LethalPlayer.Inside;
            var you = LethalPlayer.Body;
            if (you != null)
                PluginLog.Info($"carry: she starts {Vector3.Distance(you.position, herPosition):0} m from you, {(herInside ? "inside" : "outside")} (you {(LethalPlayer.Inside ? "inside" : "outside")})");
            drawnAt = Time.time;
            Next();
            return Refusal.None;
        }

        /// <summary>The piece is not hers to take any more: you hold it, or it is already where she would
        /// take it (in the ship; for the counter and for you, out of the ship).</summary>
        bool Gone(Component c) => Haul.Held(c) || Scrap.Stolen(c)
            || (to == To.Ship ? Haul.InShip(c) : !Haul.InShip(c) && !ReferenceEquals(c, setDown));

        /// <summary>The apparatus and a beehive she takes only from your hands: picked up off the floor,
        /// the game's own events of them (the facility's lights going out, the bees) would be skipped.</summary>
        static bool OnlyFromYourHands(Component item)
        {
            if (item == null) return true;
            if (item.GetType().Name == "LungProp") return true;
            return Scrap.NameOf(item) == "hive";
        }

        /// <summary>On to the next piece of the queue still lying free, or the job is done.</summary>
        void Next()
        {
            piece = null;
            holding = false;
            while (queue.Count > 0)
            {
                int best = 0;
                float bestD = float.MaxValue;
                for (int i = 0; i < queue.Count; i++)
                {
                    var c = queue[i];
                    if (c == null) continue;
                    float d = (c.transform.position - herAt).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = i; }
                }
                var next = queue[best];
                queue.RemoveAt(best);
                if (next == null || Gone(next)) continue;
                piece = next;
                walking = false;
                legSince = Time.time;
                // A piece on the other side of the facility's doors (the next one of all_near, after she
                // took the last one out): through the door that leads nearest to it first.
                if (TakeFromHands(next)) return;
                leg = Scrap.InFactory(next) != herInside && Doors.Best(herAt, herInside, next.transform.position, out door)
                    ? Leg.DoorIn : Leg.ToPiece;
                return;
            }
            End("done");
        }

        /// <summary>The piece you just gave her, when she is near you: she takes it out of your hands at
        /// once, before it reaches the floor. Left to the game's drop, it fell first and she walked
        /// to it and bent down for it, which read as "she does not take it from me".</summary>
        bool TakeFromHands(Component next)
        {
            bool given = fromHands;
            fromHands = false;
            var you = LethalPlayer.Body;
            if (!given || you == null || Scrap.InFactory(next) != herInside) return false;
            float d = Vector3.Distance(you.position, herAt);
            if (d > TakeWithin) return false;
            leg = Leg.Picking;
            pickSince = Time.time - TakeAt; // taken this frame: no bending down to the floor
            PluginLog.Info($"carry: she takes it out of your hands, {d:0.0} m from you");
            return true;
        }

        // ---- every frame she is drawn (her brain) -------------------------------------------------------

        /// <summary>One frame of the job; true while it moves her.</summary>
        public bool Step(FrameContext f)
        {
            if (!Active) return false;
            if (piece == null)
            {
                Abort("failed");
                return false;
            }
            drawnAt = Time.time;
            var her = f.Her;
            // Not drawn (hidden with the key): her default step puts her somewhere first.
            if (!her.Placed) return false;
            herAt = her.Position;
            // Out of her puff into the ship she is there: that piece is delivered first.
            switch (pause.Step(f.Alarm != null && !aboarding, carried, Time.time))
            {
                case WorkPause.Turn.PutDown:
                    SetDown();
                    return false;
                case WorkPause.Turn.Aside:
                    legSince = Time.time;
                    return false;
                case WorkPause.Turn.Resume:
                    Again();
                    if (!Active) return false;
                    break;
            }
            // You picked it up yourself, or it is where she would take it already: on to the next one.
            if (!holding && Gone(piece))
            {
                Next();
                return Active;
            }
            if (leg != lastLeg)
            {
                lastLeg = leg;
                legSince = Time.time;
                toldNoWay = false;
                toldPiece = false;
                toldPlan = false;
                aboarding = false;
                bestLeft = float.MaxValue;
                bestAt = Time.time;
            }
            float speed = holding ? LoadedPace / Mathf.Max(1f, Scrap.WeightOf(piece)) : Pace;
            switch (leg)
            {
                case Leg.DoorIn:
                    if (Walk(f, door.Door, speed))
                    {
                        Cross(f);
                        leg = Leg.ToPiece;
                    }
                    break;
                case Leg.ToPiece:
                    // Given from your hands, it falls first (the game's drop): where it lies is known once it
                    // lands. Planned at once, a carry went for a spot
                    // by the ship while you stood inside the facility.
                    if (Haul.Falling(piece) && Time.time - legSince < 2f)
                    {
                        feet.Place(f, her.Position, her.Facing);
                        break;
                    }
                    if (!toldPiece)
                    {
                        toldPiece = true;
                        var at = piece.transform.position;
                        PluginLog.Info($"carry: the piece lies at {Fmt(at)}, {Vector3.Distance(at, her.Position):0.0} m from her (under '{(piece.transform.parent != null ? piece.transform.parent.name : "-")}', {(Haul.Falling(piece) ? "still falling" : "landed")})");
                    }
                    if (Walk(f, piece.transform.position, Pace))
                    {
                        leg = Leg.Picking;
                        pickSince = Time.time;
                        f.Cues.Trigger("pick_up");
                    }
                    break;
                case Leg.Picking:
                    f.Hold(piece.transform.position);
                    float t = Time.time - pickSince;
                    if (!holding && t >= TakeAt) PickUp();
                    if (holding && t >= PickFor) Route();
                    break;
                case Leg.DoorOut:
                    if (Walk(f, door.Door, speed))
                    {
                        Cross(f);
                        Route();
                    }
                    break;
                case Leg.Deliver:
                    if (to == To.You)
                    {
                        // You move: she follows you, through the door when you went through it.
                        var you = LethalPlayer.Body;
                        if (you == null) break;
                        if (LethalPlayer.Inside != herInside)
                        {
                            Route();
                            break;
                        }
                        goal = you.position;
                        if ((herAt - goal).sqrMagnitude <= HandOver * HandOver)
                        {
                            Deliver();
                            break;
                        }
                    }
                    if (to == To.Ship && Aboard(f))
                    {
                        if (!aboarding) Deliver();
                        break;
                    }
                    if (Walk(f, goal, speed)) Deliver();
                    break;
            }
            if (holding) Hold(f);
            return true;
        }

        /// <summary>A creature near: her hands are free and the job waits.</summary>
        void SetDown()
        {
            PluginLog.Info(holding ? $"Astra set down '{piece.name}': a creature is near" : "carry: it waits: a creature is near");
            if (holding)
            {
                setDown = piece;
                setDownAboard = Haul.InShipRoom(herAt);
                Haul.Drop(piece, herAt, herInside);
                LetGo();
            }
            walking = false;
            walker.Clear();
            pause.Down();
        }

        /// <summary>It is gone: on with the same piece, or the nearest of the rest, from where she is now (with
        /// you she may have gone through the facility's doors meanwhile).</summary>
        void Again()
        {
            PluginLog.Info("carry: it goes on");
            herInside = Doors.Inside(herAt) ?? LethalPlayer.Inside;
            if (to == To.Ship && setDownAboard && ReferenceEquals(piece, setDown) && Haul.InShip(piece))
            {
                // She was in the ship's room when she set it down: it is delivered.
                carried++;
                carriedValue += Scrap.ValueOf(piece);
            }
            else queue.Add(piece);
            lastLeg = Leg.Picking; // whatever the leg, it starts over
            Next();
        }

        /// <summary>
        /// The last leg into the ship's room, when walking will not get her there: she stands under the room
        /// (within its footprint, more than a metre below its floor: the ground under the landed ship), or has
        /// made no headway toward its spot for <see cref="AboardHeldUp"/> within <see cref="AboardNear"/> of it.
        /// She goes up into it in a puff, as the follower boards (without it she stood under the
        /// ship with the piece until you came by). True while it moves her; delivered once she is there.
        /// </summary>
        bool Aboard(FrameContext f)
        {
            var her = f.Her;
            if (aboarding)
            {
                // Her puff put her in the room (Puffs, before this frame): delivered now.
                aboarding = false;
                herAt = her.Position;
                f.Params.Set("speed", 0f);
                return true;
            }
            var room = LethalWorld.ShipRoom;
            if (room == null || Haul.InShipRoom(her.Position)) return false;
            float left = Vector3.Distance(her.Position, goal);
            if (left < bestLeft - 0.3f)
            {
                bestLeft = left;
                bestAt = Time.time;
            }
            var bb = room.bounds;
            bool under = her.Position.x > bb.min.x && her.Position.x < bb.max.x && her.Position.z > bb.min.z && her.Position.z < bb.max.z
                         && her.Position.y < bb.min.y - 1f;
            bool heldUp = Flat(goal - her.Position) <= AboardNear && Time.time - bestAt > AboardHeldUp;
            if (!under && !heldUp) return false;
            PluginLog.Info($"carry: she {(under ? $"stands under the ship (y {her.Position.y:0.0}, its room's floor y {bb.min.y:0.0})" : $"gets no nearer the ship's spot ({Time.time - bestAt:0.0} s, {bestLeft:0.0} m short at best)")}: up into it at {Fmt(goal)} in a puff");
            Puffs.Start(f, feet, goal, goal - her.Position, "carry: up into the ship");
            aboarding = true;
            return true;
        }

        /// <summary>No headway toward the ship's spot for this long, this near it (flat): the puff. Seconds, metres.</summary>
        const float AboardHeldUp = 3f, AboardNear = 12f;

        static float Flat(Vector3 v) => new Vector3(v.x, 0, v.z).magnitude;

        /// <summary>Through the facility's door: she comes out on its other side, as you do, in her puff.</summary>
        void Cross(FrameContext f)
        {
            Puffs.Start(f, feet, door.Beyond, door.Beyond - door.Door, $"carry: through the facility's door ({leg})");
            herAt = door.Beyond;
            herInside = !herInside;
            walking = false;
        }

        void PickUp()
        {
            if (anchor == null)
            {
                var go = new GameObject("Astra's carry anchor");
                Object.DontDestroyOnLoad(go);
                anchor = go.transform;
            }
            anchor.position = herAt + Vector3.up;
            GameObject item = null;
            try { item = Look.Of(piece, baked); }
            catch (System.Exception e)
            {
                // Her hand stays empty; the piece is carried all the same.
                PluginLog.WarnOnce("look " + piece.name, $"no look of '{piece.name}' for her hand: {e.Message}");
            }
            if (item != null)
            {
                var box = Look.Box(item);
                lookCentre = box.center;
                lookScale = item.transform.localScale;
                lookHalf = Vector3.Scale(lookScale, box.extents);
                // Placed every frame from her bones (Hold): nothing until then.
                look = astra.HoldItem(item, Bone, Vector3.zero, Quaternion.identity);
                handWasShown = false;
                handLineAt = Time.unscaledTime + 1f;
            }
            Haul.PickUp(piece, anchor);
            holding = true;
        }

        /// <summary>Picked up, or through a door: on toward where it goes, through the facility's door
        /// first when that is on the other side of it.</summary>
        void Route()
        {
            walking = false;
            switch (to)
            {
                case To.Ship:
                    goal = ShipSpot(carried);
                    leg = herInside && Doors.Best(herAt, true, goal, out door) ? Leg.DoorOut : Leg.Deliver;
                    break;
                case To.Counter:
                    var from = LethalWorld.ShipFloor != null ? LethalWorld.ShipFloor.position : herAt;
                    if (!Company.Stand(from, out goal))
                    {
                        Abort("failed");
                        return;
                    }
                    leg = Leg.Deliver;
                    break;
                default:
                    var you = LethalPlayer.Body;
                    if (you == null)
                    {
                        Abort("failed");
                        return;
                    }
                    goal = you.position;
                    leg = LethalPlayer.Inside != herInside && Doors.Best(herAt, herInside, goal, out door) ? Leg.DoorOut : Leg.Deliver;
                    break;
            }
        }

        /// <summary>She is there: down in the ship, at your feet, or onto the counter (full, or the desk
        /// would not take it: she drops it and the job ends).</summary>
        void Deliver()
        {
            var p = piece;
            if (to == To.Ship) Haul.PutInShip(p, goal);
            else if (to == To.You) Haul.Drop(p, Vector3.Lerp(herAt, goal, 0.6f), herInside);
            else if (Company.Full || !Company.Place(p))
            {
                Abort("failed");
                return;
            }
            carried++;
            carriedValue += Scrap.ValueOf(p);
            PluginLog.Info(to == To.Ship ? $"Astra put '{p.name}' in the ship ({carried} so far)"
                : to == To.You ? $"Astra brought you '{p.name}'"
                : $"Astra put '{p.name}' on the Company's counter ({carried} so far)");
            LetGo();
            Next();
        }

        /// <summary>Where in the ship's room the <paramref name="n"/>th piece goes: a small grid about the
        /// room's middle, on its floor, so the pieces do not pile on one spot.</summary>
        static Vector3 ShipSpot(int n)
        {
            var room = LethalWorld.ShipRoom;
            Vector3 c = room != null ? room.bounds.center : (LethalWorld.ShipFloor != null ? LethalWorld.ShipFloor.position : Vector3.zero);
            c += new Vector3((n % 4 - 1.5f) * 0.6f, 0, ((n / 4) % 3 - 1) * 0.6f);
            if (Physics.Raycast(c + Vector3.up, Vector3.down, out var hit, 6f, ~0, QueryTriggerInteraction.Ignore)) c = hit.point;
            return c;
        }

        /// <summary>The real item at her hand (it is hidden; what is seen there is its look).</summary>
        void Hold(FrameContext f)
        {
            if (anchor == null) return;
            handWatch.Restart();
            try { HoldStep(f); }
            finally { handWatch.Stop(); }
            if (look != null) HandLine(f);
        }

        void HoldStep(FrameContext f)
        {
            if (astra.TryBone(Bone, out var pos, out var rot))
            {
                anchor.position = pos;
                anchor.rotation = rot;
            }
            else
            {
                anchor.position = f.Her.Position + Vector3.up + f.Her.Facing * 0.3f;
                anchor.rotation = Quaternion.LookRotation(f.Her.Facing.sqrMagnitude > 0.01f ? f.Her.Facing : Vector3.forward);
            }
            if (look == null) return;
            // Turned with her body, upright, and placed by its MIDDLE (not its pivot, which may be at one
            // end: a bottle held by its pivot stood inside her hip, and her
            // own picture hid it from most sides). The grip is the hand bone's frame's, so it is worked out
            // from the same bones every frame.
            if (!astra.TryBone(Bone, out var rp, out var rr))
            {
                handNoBone++;
                return;
            }
            var ahead = f.Her.Facing;
            ahead.y = 0;
            var body = Quaternion.LookRotation(ahead.sqrMagnitude > 1e-4f ? ahead.normalized : Vector3.forward, Vector3.up);
            var turn = body * Quaternion.Euler(Vector(gripTurn.Value, Vector3.zero));
            Vector3 middle;
            if (astra.TryBone(Left, out var lp, out _) && (rp - lp).sqrMagnitude <= BothHandsWithin * BothHandsWithin)
            {
                // Both hands close together (the carry clip): between them.
                middle = (rp + lp) * 0.5f + body * Vector(between.Value, Vector3.zero);
                handBoth++;
            }
            else
            {
                // One hand, her arm at her side: it hangs there, clear of her leg — half its width out to
                // her right, its top at her hand.
                var side = new Vector3(lookHalf.x + 0.03f, -Mathf.Max(0f, lookHalf.y - 0.04f), 0.02f);
                middle = rp + body * (side + Vector(grip.Value, Vector3.zero));
            }
            handFarthest = Mathf.Max(handFarthest, Vector3.Distance(middle, rp));
            var at = middle - turn * Vector3.Scale(lookScale, lookCentre);
            var inv = Quaternion.Inverse(rr);
            look.GripPosition = inv * (at - rp);
            look.GripRotation = inv * turn;
        }

        /// <summary>
        /// Every second while she holds something, for the log: the game's frame time, what this hand
        /// step costs (the foundation's own placing of the look is a SetPositionAndRotation a picture),
        /// how often the look was hidden and shown, how many frames had no bone to hold it at, and the
        /// look's renderers (their layer, whether a camera drew them, their bounds). For when
        /// her hand's item flickers or she lags.
        /// </summary>
        void HandLine(FrameContext f)
        {
            handFrames++;
            handFrameSum += Time.unscaledDeltaTime;
            float step = (float)handWatch.Elapsed.TotalMilliseconds;
            if (step > handStepMax) handStepMax = step;
            if (look.Shown != handWasShown) { handToggles++; handWasShown = look.Shown; }
            if (Time.unscaledTime < handLineAt) return;
            handLineAt = Time.unscaledTime + 1f;
            var go = look.Item;
            int renderers = 0, drawn = 0;
            Bounds all = default;
            string layer = "-";
            if (go != null)
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderers == 0) { all = r.bounds; layer = $"{r.gameObject.layer} ({LayerMask.LayerToName(r.gameObject.layer)})"; }
                    else all.Encapsulate(r.bounds);
                    renderers++;
                    if (r.isVisible) drawn++;
                }
            float d = go != null ? Vector3.Distance(all.center, f.Her.Position) : 0f;
            PluginLog.Info($"hand: game frame {1000f * handFrameSum / Mathf.Max(1, handFrames):0.0} ms over {handFrames}, hand step max {handStepMax:0.###} ms; "
                + $"look '{(go != null ? go.name : "-")}' shown {look.Shown}, hidden/shown {handToggles}×, no bone {handNoBone} frame(s), both hands {handBoth}; "
                + $"{renderers} renderer(s) on layer {layer}, {drawn} drawn by a camera, bounds {all.center} size {all.size} ({d:0.00} m from her feet), its middle up to {handFarthest:0.00} m from her hand");
            handFrames = handToggles = handNoBone = handBoth = 0;
            handFrameSum = handStepMax = handFarthest = 0f;
        }

        /// <summary>The path's ends may be 3 m off the mesh: a piece on a shelf, a spot on the ship's
        /// floor (which may not be on the moon's mesh).</summary>
        static readonly NavPath.Options Way = WayOptions();

        static NavPath.Options WayOptions()
        {
            var o = NavPath.Options.Default;
            o.Snap = 3f;
            return o;
        }

        /// <summary>One frame along the way to <paramref name="to"/> (the moon's or the facility's
        /// NavMesh, <see cref="NavPath"/>); true when she is there. Where the mesh has no way (the ship's
        /// floor may be off it), the straight line.</summary>
        bool Walk(FrameContext f, Vector3 to, float speed)
        {
            var her = f.Her;
            if (!walking || (walkingTo - to).sqrMagnitude > 1f)
            {
                walkingTo = to;
                walking = true;
                blind = !Plan(her.Position, to);
                if (blind)
                {
                    walker.Clear();
                    // Once per leg, with where she and the goal are and the mesh's own reason (which agent,
                    // how far off it the ends are): once per moon hid the second one.
                    if (!toldNoWay)
                    {
                        toldNoWay = true;
                        PluginLog.Warn($"no NavMesh way on {LethalWorld.Moon} ({leg}, she is {(herInside ? "inside" : "outside")}, you {(LethalPlayer.Inside ? "inside" : LethalPlayer.InShip ? "in the ship" : "outside")}) from {Fmt(her.Position)} to {Fmt(to)}: she goes where you do not see her. {NavPath.Explain(her.Position, to, Way)}; nearest mesh to her {Nearest(her.Position)}, to the goal {Nearest(to)}");
                    }
                    Survey();
                }
                else
                {
                    walker.Set(corners);
                    if (this.to == To.Ship && leg == Leg.Deliver && !toldPlan && corners.Count > 0)
                    {
                        toldPlan = true;
                        PluginLog.Info($"carry: to the ship's spot {Fmt(to)} from {Fmt(her.Position)}: {corners.Count} corners, last {Fmt(corners[corners.Count - 1])}");
                    }
                }
            }
            if (blind) return Unseen(f, to, speed);
            if (!feet.Step(f, walker, speed, roundBodies: !holding)) return false;
            walking = false;
            return true;
        }

        /// <summary>The way from <paramref name="from"/> to <paramref name="to"/> into <see cref="corners"/>:
        /// by the ship's open side when one end is in its room (<see cref="Boarding"/>), else the mesh's.</summary>
        bool Plan(Vector3 from, Vector3 to)
        {
            bool found = Boarding.Plan(from, to, corners, out bool aboard);
            if (aboard) return found;
            return Ways.Find(from, to, corners, Way);
        }

        /// <summary>This near the goal (flat), with no more than <see cref="ReachUp"/> between the heights,
        /// she is there without a way, metres.</summary>
        const float Reach = 1.2f, ReachUp = 2.5f;
        /// <summary>No farther than this, with a clear line, she walks straight to the goal, metres.</summary>
        const float LastMetres = 6f;

        /// <summary>
        /// One frame with no way on the mesh: never through a wall. Near the goal with a clear line she walks
        /// to it; where you see her she walks on while the line ahead is clear, else waits turned to it; out of
        /// your sight she comes out at a spot by the goal that you do not see either (and walks the rest), or
        /// at the goal itself when you do not see it. True once she is there.
        /// </summary>
        bool Unseen(FrameContext f, Vector3 to, float speed)
        {
            var her = f.Her;
            var flat = to - her.Position;
            flat.y = 0;
            float d = flat.magnitude;
            if (d <= Reach && Mathf.Abs(to.y - her.Position.y) <= ReachUp) return true;
            var dir = d > 1e-3f ? flat / d : her.Facing;
            if (d <= LastMetres && Sight.Clear(her.Position, to))
            {
                feet.StepTo(f, to, speed);
                return false;
            }
            if (Sight.Seen(her.Position))
            {
                var next = her.Position + dir * Mathf.Min(d, speed * f.DeltaTime);
                if (Sight.Clear(her.Position, her.Position + dir) && f.GroundBelow(next + Vector3.up * Walker.MaxStepUp, Walker.MaxStepUp + 1f, out _))
                    feet.StepTo(f, to, speed);
                else feet.Place(f, her.Position, dir);
                return false;
            }
            if (Sight.HiddenSpotNear(to, out var spot))
            {
                PluginLog.Info($"carry: out of your sight she comes out at {Fmt(spot)}, {Vector3.Distance(spot, to):0.0} m from the goal ({leg})");
                Puffs.Start(f, feet, spot, to - spot, $"carry: no way on the mesh, out by the goal ({leg})");
                herAt = spot;
                return false;
            }
            if (!Sight.Seen(to))
            {
                PluginLog.Info($"carry: out of your sight she comes out at the goal {Fmt(to)} ({leg})");
                Puffs.Start(f, feet, to, dir, $"carry: no way on the mesh, out at the goal ({leg})");
                herAt = to;
                // There once her puff has put her there (the next step finds her within reach): nothing goes
                // on from where she vanished.
                return false;
            }
            feet.Place(f, her.Position, dir);
            return false;
        }

        /// <summary>The nearest point of any mesh within 100 m, for a log: how far, and how far above or below.</summary>
        static string Nearest(Vector3 p)
        {
            for (int i = 0; i < UnityEngine.AI.NavMesh.GetSettingsCount(); i++)
            {
                var filter = new UnityEngine.AI.NavMeshQueryFilter
                {
                    agentTypeID = UnityEngine.AI.NavMesh.GetSettingsByIndex(i).agentTypeID,
                    areaMask = UnityEngine.AI.NavMesh.AllAreas,
                };
                if (UnityEngine.AI.NavMesh.SamplePosition(p, out var hit, 100f, filter))
                    return $"{Vector3.Distance(p, hit.position):0.0} m (dy {hit.position.y - p.y:0.0})";
            }
            return "none within 100 m";
        }

        /// <summary>Once per moon, for the log: where the mesh is (how much of it lies on each side of the
        /// facility's doors), and its way from the ship to every door out on the moon.</summary>
        public static void Survey()
        {
            var moon = LethalWorld.Moon;
            if (moon == surveyed) return;
            surveyed = moon;
            var tri = UnityEngine.AI.NavMesh.CalculateTriangulation();
            var doors = Doors.Points();
            int n = tri.vertices.Length, step = Mathf.Max(1, n / 2000), inside = 0, outside = 0;
            float low = float.MaxValue, high = float.MinValue;
            for (int v = 0; v < n; v += step)
            {
                var p = tri.vertices[v];
                low = Mathf.Min(low, p.y);
                high = Mathf.Max(high, p.y);
                float best = float.MaxValue;
                bool side = false;
                foreach (var d in doors)
                {
                    float dd = (d.at - p).sqrMagnitude;
                    if (dd < best) { best = dd; side = d.inside; }
                }
                if (side) inside++;
                else outside++;
            }
            string doorYs = string.Join(", ", doors.ConvertAll(d => $"{(d.inside ? "in" : "out")} y {d.at.y:0}"));
            PluginLog.Info($"nav survey on {moon}: {UnityEngine.AI.NavMesh.GetSettingsCount()} agent type(s); mesh {n} vertices, y {low:0} to {high:0}; sampled by the nearest door: {inside} inside, {outside} outside; doors: {doorYs}");
            // The facility and the moon are two meshes far apart, joined only by the doors' teleport: a job
            // goes by legs (to a door point, through, on from the other point), so only each side's own ways
            // matter. Out on the moon, for every door: where its point lands on the mesh, and the way between
            // it and the ship both ways (a part way says where it stops: an island of mesh).
            var ship = ShipSpot(0);
            PluginLog.Info($"nav survey on {moon}: the ship's spot {Fmt(ship)} lands {Landing(ship, out var shipOn)}");
            foreach (var (door, id) in Doors.OutsideDoors())
            {
                string name = id == 0 ? "main entrance" : "fire exit " + id;
                string below = Physics.Raycast(door + Vector3.up * 0.5f, Vector3.down, out var floor, 20f, ~0, QueryTriggerInteraction.Ignore)
                    ? $"the floor under it {door.y - floor.point.y:0.0} m down ('{floor.collider.name}', layer {floor.collider.gameObject.layer}) lands {Landing(floor.point, out _)}"
                    : "no floor under it within 20 m";
                PluginLog.Info($"nav survey on {moon}: {name} at {Fmt(door)}, {Vector3.Distance(ship, door):0} m from the ship: its point lands {Landing(door, out var doorOn)}; {below}");
                PluginLog.Info($"nav survey on {moon}: {name} → ship: {Between(doorOn, shipOn)}; ship → {name}: {Between(shipOn, doorOn)}");
            }
            // Inside, for every door: the floor under its point and the mesh on that floor, beside where the
            // mesh's nearest point lands (a grating over a lower floor: the nearest is the one under it).
            foreach (var (way, id) in Doors.Each(true))
            {
                var at = way.Door;
                string name = id == 0 ? "main entrance" : "fire exit " + id;
                string floor = Floors.Under(at, 2.5f, out var under)
                    ? $"its floor {at.y - under.point.y:0.0} m down ('{under.collider.name}', layer {under.collider.gameObject.layer} {LayerMask.LayerToName(under.collider.gameObject.layer)})"
                    : "no floor of hers under it within 2.5 m";
                if (Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out var any, 20f, ~0, QueryTriggerInteraction.Ignore) && (!Floors.Under(at, 2.5f, out var mine) || mine.collider != any.collider))
                    floor += $" (the first thing under it, any layer: '{any.collider.name}', layer {any.collider.gameObject.layer} {LayerMask.LayerToName(any.collider.gameObject.layer)}, {at.y - any.point.y:0.0} m down)";
                string mesh = Ways.AtFloor(at, out var onFloor, out float floorY)
                    ? $"the floor's mesh at {Fmt(onFloor)}, {Vector3.Distance(at, onFloor):0.0} m"
                    : $"no mesh on that floor (y {floorY:0.0}) within 2.5 m";
                PluginLog.Info($"nav survey on {moon}: inside, {name} at {Fmt(at)}: {floor}; {mesh}; its point lands {Landing(at, out _)}");
            }
        }

        static string Fmt(Vector3 p) => $"({p.x:0.0}, {p.y:0.0}, {p.z:0.0})";

        /// <summary>Where <paramref name="p"/> lands on the mesh (within Way's snap, else the nearest within 10 m), for a log.</summary>
        static string Landing(Vector3 p, out Vector3? on)
        {
            on = null;
            var filter = new UnityEngine.AI.NavMeshQueryFilter { agentTypeID = UnityEngine.AI.NavMesh.GetSettingsByIndex(0).agentTypeID, areaMask = UnityEngine.AI.NavMesh.AllAreas };
            if (UnityEngine.AI.NavMesh.SamplePosition(p, out var hit, 10f, filter))
            {
                on = hit.position;
                float d = Vector3.Distance(p, hit.position);
                return $"{(d <= Way.Snap ? "on" : "OFF (beyond the snap)")} {Fmt(hit.position)}, {d:0.0} m, dy {hit.position.y - p.y:0.0}";
            }
            return "nowhere: no mesh within 10 m";
        }

        /// <summary>The mesh's way from one landing to another, for a log: whole, or where a part way stops.</summary>
        static string Between(Vector3? from, Vector3? to)
        {
            if (from == null || to == null) return "no landing";
            var filter = new UnityEngine.AI.NavMeshQueryFilter { agentTypeID = UnityEngine.AI.NavMesh.GetSettingsByIndex(0).agentTypeID, areaMask = UnityEngine.AI.NavMesh.AllAreas };
            var path = new UnityEngine.AI.NavMeshPath();
            if (!UnityEngine.AI.NavMesh.CalculatePath(from.Value, to.Value, filter, path)) return "no path";
            var c = path.corners;
            if (c.Length == 0) return path.status + ", no corners";
            var end = c[c.Length - 1];
            float len = 0;
            for (int k = 1; k < c.Length; k++) len += Vector3.Distance(c[k - 1], c[k]);
            return path.status == UnityEngine.AI.NavMeshPathStatus.PathComplete
                ? $"whole, {len:0} m, {c.Length} corners"
                : $"{path.status}: stops at {Fmt(end)} after {len:0} m, {Vector3.Distance(end, to.Value):0} m short, {Vector3.Distance(end, from.Value):0} m from its start";
        }

        static string surveyed;

        // ---- every frame (Link) ---------------------------------------------------------------------------

        /// <summary>The rules that end the job, checked every frame whether she is drawn or not.</summary>
        public void Watch(bool acts)
        {
            if (!Active) return;
            if (piece == null) { Abort("failed"); return; }
            if (LethalWorld.Now != LethalWorld.Phase.Landed)
            {
                // The ship leaves: what is in its room stays, the rest is lost (yours too). Taken out of
                // it to sell, a piece still in the room goes back down there (Abort's drop does that).
                if (to == To.Ship && holding && Haul.InShipRoom(herAt)) PutDownInShip();
                Abort("failed");
                return;
            }
            if (!LethalWorld.InGame || LethalPlayer.Dead || !LethalWorld.Alone || !acts) { Abort("stopped"); return; }
            if (Time.time - drawnAt > UndrawnFor) { Abort("stopped"); return; }
            if (Time.time - legSince > LegFor) { Abort("too_far"); return; }
        }

        void PutDownInShip()
        {
            Haul.PutInShip(piece, herAt);
            carried++;
            carriedValue += Scrap.ValueOf(piece);
            LetGo();
        }

        /// <summary>Stop now: she drops what she holds where she is. <paramref name="tell"/>: say it with
        /// <see cref="Ended"/> (not when you asked: the stops tool's result says it).</summary>
        public void Abort(string why, bool tell = true)
        {
            aboarding = false;
            if (!Active) return;
            if (holding && piece != null) Haul.Drop(piece, herAt, herInside);
            LetGo();
            End(why, tell);
        }

        void LetGo()
        {
            holding = false;
            if (look != null)
            {
                var go = look.Item;
                look.Release();
                look = null;
                if (go != null) Object.Destroy(go);
            }
            foreach (var m in baked)
                if (m != null) Object.Destroy(m);
            baked.Clear();
        }

        void End(string why, bool tell = true)
        {
            // The piece may be gone with her hand still showing it (destroyed while she held it).
            LetGo();
            piece = setDown = null;
            pause.Reset();
            queue.Clear();
            walking = false;
            walker.Clear();
            if (tell) Ended?.Invoke(why, carried);
        }

        /// <summary>"x,y,z" in the invariant culture, else <paramref name="otherwise"/>.</summary>
        static Vector3 Vector(string text, Vector3 otherwise)
        {
            var parts = (text ?? "").Split(',');
            if (parts.Length != 3) return otherwise;
            var v = new float[3];
            for (int i = 0; i < 3; i++)
                if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || float.IsNaN(v[i]) || float.IsInfinity(v[i]))
                    return otherwise;
            return new Vector3(v[0], v[1], v[2]);
        }
    }
}
