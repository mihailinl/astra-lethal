using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// Walking ahead of someone who follows her: how fast she goes by how far behind they are, and when
    /// she stops and waits for them. Nothing of the game in it: what is near and what is in sight are
    /// asked by whoever leads. Paces are the game's units a second, and never past her run
    /// (<see cref="Capped"/>).
    /// </summary>
    sealed class Lead
    {
        /// <summary>Her pace with you close behind, metres a second: your walk is about 4.6, so you keep
        /// up without running.</summary>
        public const float Pace = 4f;
        /// <summary>Her pace with you ahead of her on the way (you know it, or ran on) and near, metres a
        /// second: your walk.</summary>
        public const float AheadPace = 4.6f;
        /// <summary>With you ahead and <see cref="CatchUpOver"/> or more from her, she goes after you this fast,
        /// metres a second: a jog — at most her run (<see cref="Capped"/>): at her size in this game that is
        /// about 6.1, over your walk, under your run.</summary>
        public const float CatchUpPace = 6.5f;
        /// <summary>You ahead this far from her: she goes after you at <see cref="CatchUpPace"/>, metres.</summary>
        const float CatchUpOver = 20f;
        /// <summary>You this far behind, or out of her sight while farther than <see cref="Near"/>: she
        /// stops and waits, turned to you, metres.</summary>
        public const float WaitOver = 9f;
        /// <summary>Waiting, she goes on once you are this near and in sight; this near she walks at her
        /// pace, farther she slows so you close up, metres.</summary>
        public const float Near = 4.5f;
        /// <summary>Slowing for you, her pace goes down to this share of <see cref="Pace"/>.</summary>
        const float SlowestShare = 0.6f;

        bool waiting;

        /// <summary><paramref name="pace"/>, never past her run: the foundation's <see cref="Gait.Top"/> (its
        /// run at her size, in the game's units a second). She walks no faster whoever asks; this says the pace
        /// she really goes at.</summary>
        public static float Capped(float pace) => Mathf.Min(pace, Gait.Top);

        /// <summary>She stands and waits for you.</summary>
        public bool Waiting => waiting;

        public void Reset() => waiting = false;

        /// <summary>
        /// Her pace this frame, metres a second; 0 while she waits for you. <paramref name="gap"/>: how far
        /// you are from her; <paramref name="seen"/>: nothing stands between you; <paramref name="ahead"/>:
        /// you have less of the way left to where she leads you than she has: she never waits then, she goes
        /// after you, the faster the farther you are.
        /// </summary>
        public float Step(float gap, bool seen, bool ahead)
        {
            if (ahead)
            {
                waiting = false;
                return Capped(Mathf.Lerp(AheadPace, CatchUpPace, Mathf.Clamp01((gap - Near) / (CatchUpOver - Near))));
            }
            if (waiting)
            {
                if (gap > Near || !seen) return 0f;
                waiting = false;
            }
            else if (gap > WaitOver || (gap > Near && !seen))
            {
                waiting = true;
                return 0f;
            }
            return Capped(gap <= Near ? Pace : Mathf.Lerp(Pace, Pace * SlowestShare, (gap - Near) / (WaitOver - Near)));
        }
    }
}
