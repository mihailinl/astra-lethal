using System.Collections.Generic;
using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// The loot of the round as the game keeps it (every <c>GrabbableObject</c>): where it lies, what it
    /// is worth, whether it is already in the ship. Read by name, looked at twice a second at most: the
    /// tools and the context read the same snapshot.
    /// </summary>
    static class Scrap
    {
        /// <summary>"Near you": within this distance and on your side of the facility's doors, metres.</summary>
        public const float NearReach = 30f;
        /// <summary>The snapshot is taken again after this long, seconds.</summary>
        const float SnapshotEvery = 0.5f;

        static readonly Member<object> ItemProperties = Lethal.GrabbableObject.Member<object>("itemProperties");
        static readonly Member<int> ScrapValue = Lethal.GrabbableObject.Member<int>("scrapValue");
        static readonly Member<bool> IsInShipRoom = Lethal.GrabbableObject.Member<bool>("isInShipRoom");
        static readonly Member<bool> IsHeld = Lethal.GrabbableObject.Member<bool>("isHeld");
        static readonly Member<bool> IsHeldByEnemy = Lethal.GrabbableObject.Member<bool>("isHeldByEnemy");
        static readonly Member<bool> IsPocketed = Lethal.GrabbableObject.Member<bool>("isPocketed");
        static readonly Member<bool> Deactivated = Lethal.GrabbableObject.Member<bool>("deactivated");
        static readonly Member<bool> Grabbable = Lethal.GrabbableObject.Member<bool>("grabbable");
        static readonly Member<bool> IsInFactory = Lethal.GrabbableObject.Member<bool>("isInFactory");
        static readonly Member<bool> IsScrap = Lethal.Item.Member<bool>("isScrap");
        static readonly Member<float> Weight = Lethal.Item.Member<float>("weight");
        static readonly Member<bool> TwoHanded = Lethal.Item.Member<bool>("twoHanded");
        static readonly Member<string> ItemName = Lethal.Item.Member<string>("itemName");

        /// <summary>One item, as the snapshot saw it.</summary>
        public struct Piece
        {
            public Component Body;
            public Vector3 Position;
            public int Value;
            public float Weight;
            public bool TwoHanded;
            public bool IsScrap;
            public bool InShip;
            /// <summary>Lying free: not in anyone's hands or pocket, not a monster's, still active.</summary>
            public bool Loose;
            public bool InFactory;
            public string Name;
        }

        static readonly List<Piece> pieces = new List<Piece>();
        static float takenAt = -10;

        /// <summary>Every item of the round now (a snapshot at most <see cref="SnapshotEvery"/> old).</summary>
        public static List<Piece> All
        {
            get
            {
                if (Time.unscaledTime - takenAt >= SnapshotEvery) Take();
                return pieces;
            }
        }

        static void Take()
        {
            takenAt = Time.unscaledTime;
            pieces.Clear();
            foreach (var o in Lethal.All(Lethal.GrabbableObject))
            {
                var c = o as Component;
                if (c == null) continue;
                var props = ItemProperties.Get(c);
                if (props == null) continue;
                bool held = IsHeld.Get(c) || IsHeldByEnemy.Get(c) || IsPocketed.Get(c);
                pieces.Add(new Piece
                {
                    Body = c,
                    Position = c.transform.position,
                    Value = Mathf.Max(0, ScrapValue.Get(c)),
                    Weight = Weight.Get(props, 1f),
                    TwoHanded = TwoHanded.Get(props),
                    IsScrap = IsScrap.Get(props),
                    InShip = IsInShipRoom.Get(c),
                    Loose = !held && !Deactivated.Get(c) && Grabbable.Get(c, true),
                    InFactory = IsInFactory.Get(c, true),
                    Name = ItemName.Get(props) ?? "",
                });
            }
        }

        /// <summary>A loose piece of scrap on this moon, not yet in the ship.</summary>
        public static bool Lying(in Piece p) => p.IsScrap && p.Loose && !p.InShip && p.Value > 0;

        /// <summary>A creature has it (a hoarding bug took it): never hers to take.</summary>
        public static bool Stolen(Component item) => item != null && IsHeldByEnemy.Get(item);

        /// <summary>Within <see cref="NearReach"/> of <paramref name="from"/> and on the same side of the
        /// facility's doors (the facility is a building far under the moon's ground).</summary>
        public static bool Near(in Piece p, Vector3 from, bool inside) =>
            p.InFactory == inside && (p.Position - from).sqrMagnitude <= NearReach * NearReach;

        /// <summary>The scrap in the ship, worth anything, for the quota.</summary>
        public static bool InShipToSell(in Piece p) => p.IsScrap && p.InShip && p.Value > 0 && p.Body != null;

        /// <summary>The weight in pounds the game shows for this piece (weight 1 = 0 lb).</summary>
        public static int Pounds(in Piece p) => Mathf.Max(0, Mathf.RoundToInt((p.Weight - 1f) * 105f));

        /// <summary>The item lies in the facility (or is carried in it).</summary>
        public static bool InFactory(Component item) => item != null && IsInFactory.Get(item, true);

        /// <summary>An item's scrap value now (0 when it is worth nothing).</summary>
        public static int ValueOf(Component item) => item != null ? Mathf.Max(0, ScrapValue.Get(item)) : 0;

        /// <summary>An item's weight as the game counts it (1: nothing).</summary>
        public static float WeightOf(Component item) =>
            item != null && ItemProperties.Get(item) is object props ? Weight.Get(props, 1f) : 1f;

        /// <summary>An item's name, letters only, lower case ("hive", "goldbar").</summary>
        public static string NameOf(Component item)
        {
            var name = item != null && ItemProperties.Get(item) is object props ? ItemName.Get(props) ?? "" : "";
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char ch in name)
                if (char.IsLetter(ch)) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        public static void Probe() => _ = All;
    }
}
