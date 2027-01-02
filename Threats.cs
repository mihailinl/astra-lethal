using System.Collections;
using System.Collections.Generic;
using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// The moon's living creatures (the round's <c>SpawnedEnemies</c>), by kind. The kinds the AI is
    /// told are exactly the enum of <c>astra/tools/threats_nearby.result.json</c>
    /// (<c>tools/check-link.py</c> checks it): a game name not listed is <c>other</c>.
    /// </summary>
    static class Threats
    {
        /// <summary>"Near": within this distance and on your side of the facility's doors, metres.</summary>
        public const float NearReach = 30f;

        static readonly Member<IList> SpawnedEnemies = Lethal.RoundManager.Member<IList>("SpawnedEnemies");
        static readonly Member<object> EnemyTypeOf = Lethal.EnemyAI.Member<object>("enemyType");
        static readonly Member<bool> IsEnemyDead = Lethal.EnemyAI.Member<bool>("isEnemyDead");
        static readonly Member<bool> IsOutside = Lethal.EnemyAI.Member<bool>("isOutside");
        static readonly Member<string> EnemyName = Lethal.EnemyType.Member<string>("enemyName");

        /// <summary>The game's <c>enemyName</c> (lower case, spaces dropped) → the word the AI is told.
        /// Data: a renamed or new creature is <c>other</c> until it is added here and to the schema.</summary>
        static readonly (string game, string kind)[] Kinds =
        {
            ("centipede", "snare_flea"),
            ("bunkerspider", "bunker_spider"),
            ("hoardingbug", "hoarding_bug"),
            ("flowerman", "bracken"),
            ("crawler", "thumper"),
            ("blob", "hygrodere"),
            ("girl", "ghost_girl"),
            ("puffer", "spore_lizard"),
            ("nutcracker", "nutcracker"),
            ("spring", "coil_head"),
            ("jester", "jester"),
            ("masked", "masked"),
            ("butlerbees", "mask_hornets"),
            ("butler", "butler"),
            ("claysurgeon", "barber"),
            ("maneater", "maneater"),
            ("earthleviathan", "earth_leviathan"),
            ("mouthdog", "eyeless_dog"),
            ("forestgiant", "forest_giant"),
            ("baboonhawk", "baboon_hawk"),
            ("radmech", "old_bird"),
            ("redlocustbees", "circuit_bees"),
            ("docilelocustbees", "roaming_locusts"),
            ("manticoil", "manticoil"),
            ("tulipsnake", "tulip_snake"),
            ("bushwolf", "kidnapper_fox"),
            ("giantkiwi", "sapsucker"),
        };

        /// <summary>Every word the AI may be told (the schema's enum).</summary>
        public static string[] Words
        {
            get
            {
                var w = new string[Kinds.Length + 1];
                for (int i = 0; i < Kinds.Length; i++) w[i] = Kinds[i].kind;
                w[Kinds.Length] = "other";
                return w;
            }
        }

        /// <summary>Creatures that never hurt an employee: never "danger", never a reason to drop loot.</summary>
        static bool Harmless(string kind) => kind == "manticoil" || kind == "roaming_locusts";

        public static string KindOf(object enemy)
        {
            var type = EnemyTypeOf.Get(enemy);
            string n = type != null ? (EnemyName.Get(type) ?? "") : "";
            n = n.Replace(" ", "").ToLowerInvariant();
            foreach (var (game, kind) in Kinds)
                if (n == game) return kind;
            // Said once per name, so a creature this table lacks (a new one, a mod's) shows in the log.
            PluginLog.WarnOnce("enemy " + n, $"a creature this plugin has no word for: '{n}' (told as 'other')");
            return "other";
        }

        /// <summary>What is near a point.</summary>
        public struct Around
        {
            public int Count;
            public string Nearest;
            public float NearestMetres;
            public Vector3 NearestPosition;
        }

        /// <summary>The dangerous creatures alive within <paramref name="reach"/> of
        /// <paramref name="from"/>, on the side of the facility's doors <paramref name="inside"/> says.</summary>
        public static Around Near(Vector3 from, bool inside, float reach = NearReach)
        {
            var a = new Around { Nearest = "other", NearestMetres = float.PositiveInfinity };
            var rounds = Lethal.Rounds;
            if (rounds == null) return a;
            foreach (var e in Lethal.Items(SpawnedEnemies.Get(rounds)))
            {
                var c = e as Component;
                if (c == null || IsEnemyDead.Get(e)) continue;
                if (IsOutside.Get(e) == inside) continue;
                string kind = KindOf(e);
                if (Harmless(kind)) continue;
                var pos = c.transform.position;
                float d = Vector3.Distance(pos, from);
                if (d > reach) continue;
                a.Count++;
                if (d < a.NearestMetres)
                {
                    a.NearestMetres = d;
                    a.Nearest = kind;
                    a.NearestPosition = pos;
                }
            }
            return a;
        }

        /// <summary>The kind only the one it haunts can see: she does not see it either, and never warns of it.</summary>
        const string Unseen = "ghost_girl";

        /// <summary>The living creatures that hurt an employee, for the foundation's rule of warning
        /// (<see cref="GameIntegration.UseMonsters"/>): it asks which of them she sees.</summary>
        public static void List(List<Monster> list)
        {
            var rounds = Lethal.Rounds;
            if (rounds == null) return;
            foreach (var e in Lethal.Items(SpawnedEnemies.Get(rounds)))
            {
                var c = e as Component;
                if (c == null || IsEnemyDead.Get(e)) continue;
                string kind = KindOf(e);
                if (Harmless(kind) || kind == Unseen) continue;
                list.Add(new Monster(c, c.transform.position + Vector3.up));
            }
        }

        public static void Probe()
        {
            var rounds = Lethal.Rounds;
            if (rounds != null) _ = SpawnedEnemies.Get(rounds);
            _ = EnemyTypeOf.Exists && IsEnemyDead.Exists && IsOutside.Exists && EnemyName.Exists;
        }
    }
}
