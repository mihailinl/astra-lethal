using Astra.Sdk;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// Lethal Company's local employee, as the Astra SDK sees a player. Reached by NAME
    /// (<see cref="Astra.Sdk.GameType"/>): this plugin never compiles against the game's own
    /// assemblies (verified against the installed game with <c>tools/check-game-members</c> in
    /// astra-bepinex).
    /// </summary>
    static class LethalPlayer
    {
        /// <summary>A standing employee's controller is 2.5 units tall; a crouch lerps it to 1.5.</summary>
        const float StandingHeight = 2.5f;

        static readonly GameType GameNetworkManagerType = Lethal.GameNetworkManager;
        static readonly GameType PlayerControllerBType = Lethal.PlayerControllerB;

        static readonly Member<object> LocalPlayerController =
            GameNetworkManagerType.Member<object>("localPlayerController");
        static readonly Member<bool> IsPlayerDead = PlayerControllerBType.Member<bool>("isPlayerDead");
        static readonly Member<bool> IsPlayerControlled = PlayerControllerBType.Member<bool>("isPlayerControlled");
        static readonly Member<CharacterController> ThisController =
            PlayerControllerBType.Member<CharacterController>("thisController");
        static readonly Member<Light> NightVision = PlayerControllerBType.Member<Light>("nightVision");

        /// <summary>The player's night vision: a dim light the game keeps on its own player inside the
        /// building, so the walls are faintly seen (SetNightVisionEnabled). Not a lamp of the world: it lit
        /// her brighter than the walls it is meant for.</summary>
        public static bool IsNightVision(Light light)
        {
            var p = Local;
            return p != null && light != null && ReferenceEquals(light, NightVision.Get(p));
        }

        /// <summary>Raw facts <see cref="AstraLethal.Plugin"/> reads every frame.</summary>
        public static readonly Member<bool> IsInsideFactory = PlayerControllerBType.Member<bool>("isInsideFactory");
        public static readonly Member<bool> IsInHangarShipRoom = PlayerControllerBType.Member<bool>("isInHangarShipRoom");
        public static readonly Member<bool> IsCrouching = PlayerControllerBType.Member<bool>("isCrouching");
        public static readonly Member<bool> IsClimbingLadder = PlayerControllerBType.Member<bool>("isClimbingLadder");
        public static readonly Member<bool> IsUnderwater = PlayerControllerBType.Member<bool>("isUnderwater");

        /// <summary>What Astra Link reads about you.</summary>
        static readonly Member<int> HealthPoints = PlayerControllerBType.Member<int>("health");
        static readonly Member<float> CarryWeight = PlayerControllerBType.Member<float>("carryWeight");
        static readonly Member<float> MovementSpeed = PlayerControllerBType.Member<float>("movementSpeed");
        static readonly Member<object> CurrentlyHeldObjectServer = PlayerControllerBType.Member<object>("currentlyHeldObjectServer");
        static readonly Member<bool> InTerminalMenu = PlayerControllerBType.Member<bool>("inTerminalMenu");
        static readonly Member<bool> QuickMenuOpen = PlayerControllerBType.Member<bool>("isTypingChat");

        /// <summary>YOUR employee (never another player's), or null in the menu, before spawning and
        /// while you are dead.</summary>
        public static object Local
        {
            get
            {
                var mgr = GameNetworkManagerType.Static<object>("Instance");
                return mgr != null ? LocalPlayerController.Get(mgr) : null;
            }
        }

        public static bool Dead => Local is object p && IsPlayerDead.Get(p);

        /// <summary>Inside the facility (the building under the moon), not outside or in the ship.</summary>
        public static bool Inside => Local is object p && IsInsideFactory.Get(p);

        /// <summary>In the ship's room.</summary>
        public static bool InShip => Local is object p && IsInHangarShipRoom.Get(p);

        /// <summary>Your health, 0..100 (an employee has 100).</summary>
        public static int Health => Local is object p ? Mathf.Clamp(HealthPoints.Get(p), 0, 100) : 0;

        /// <summary>What you carry, in the pounds the game shows (its weight 1 = 0 lb; 105 lb a unit
        /// above).</summary>
        public static int CarriedPounds => Local is object p ? Mathf.Max(0, Mathf.RoundToInt((CarryWeight.Get(p, 1f) - 1f) * 105f)) : 0;

        /// <summary>Your walk now, the game's units a second: its speed over what you carry (a run is up to
        /// 2.25 times that); 0 when unknown.</summary>
        public static float Walk => Local is object p ? MovementSpeed.Get(p, 0f) / Mathf.Max(1f, CarryWeight.Get(p, 1f)) : 0f;

        /// <summary>The item in your hands now (a <c>GrabbableObject</c>), or null.</summary>
        public static object Held => Local is object p ? CurrentlyHeldObjectServer.Get(p) : null;

        /// <summary>At the terminal or typing in the chat: not now a moment to talk over.</summary>
        public static bool Busy => Local is object p && (InTerminalMenu.Get(p) || QuickMenuOpen.Get(p));

        /// <summary>Where you stand and which way you face (null without an employee).</summary>
        public static Transform Body => Local as Component is Component c && c != null ? c.transform : null;

        public static PlayerInfo? Locate()
        {
            var p = Local;
            var root = p as Component;
            if (root == null || IsPlayerDead.Get(p) || !IsPlayerControlled.Get(p)) return null;
            var cc = ThisController.Get(p);
            if (cc == null)
                return new PlayerInfo { Feet = root.transform.position, Forward = root.transform.forward, Root = root.gameObject, Grounded = true };
            var b = cc.bounds;
            return new PlayerInfo
            {
                Feet = new Vector3(b.center.x, b.min.y, b.center.z),
                Forward = root.transform.forward,
                Root = root.gameObject,
                Grounded = cc.isGrounded && !IsClimbingLadder.Get(p),
                // Her size follows the employee's STANDING height only: a crouch never shrinks her.
                Height = !IsCrouching.Get(p) && cc.height > StandingHeight - 0.1f ? b.size.y : 0,
            };
        }
    }
}
