using Astra.Sdk;
using BepInEx;
using UnityEngine;

namespace AstraLethal
{
    /// <summary>
    /// Astra for Lethal Company: she comes along on the job.
    /// <list type="bullet">
    /// <item>she accompanies YOUR employee and is composited into the camera you look through (the
    /// game's active camera: yours, or the spectator's), pixelated with the rest of the game;</item>
    /// <item>she is sized to your employee's standing height, walks the game's own walls and floors
    /// (its colliders-and-rooms mask), and follows you in and out of the facility;</item>
    /// <item>raw facts for her animation set every frame — how frightened you are, whether you are
    /// inside the facility or in the ship, crouching, on a ladder, under water. What they look like is
    /// the set's business (a pack can make her scared, quiet, or curious);</item>
    /// <item>with Astra Link (when Astra started the game with it, and only what you switched on), her AI
    /// may ask her to wait, come or follow; read the round for you (the clock, the quota, the loot and
    /// the creatures near you, what to sell for the quota); and, when you ask in a game you host alone,
    /// press the ship's buttons for you — the hangar door, the teleporter — and work the facility's
    /// secure doors, turrets and mines with their terminal codes (<see cref="LethalLink"/>).</item>
    /// </list>
    /// Every game type (<c>StartOfRound</c>, <c>GameNetworkManager</c>, <c>PlayerControllerB</c>) is
    /// reached by NAME through <see cref="Astra.Sdk.GameType"/>: this plugin compiles against the
    /// Astra SDK, BepInEx and Unity only — never the game's own assemblies.
    /// </summary>
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency(AstraSdk.Guid, AstraSdk.Dependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        System.DateTime ConfigWritten()
        {
            try { return System.IO.File.GetLastWriteTimeUtc(Config.ConfigFilePath); }
            catch (System.Exception) { return default; }
        }

        static readonly GameType StartOfRoundType = GameType.Find("StartOfRound");
        static readonly Member<Camera> ActiveCamera = StartOfRoundType.Member<Camera>("activeCamera");
        static readonly Member<int> CollidersAndRoomMaskAndDefault =
            StartOfRoundType.Member<int>("collidersAndRoomMaskAndDefault");
        static readonly Member<float> FearLevel = StartOfRoundType.Member<float>("fearLevel");

        LethalLink lethalLink;
        BepInEx.Configuration.ConfigEntry<float> lookFloor;
        BepInEx.Configuration.ConfigEntry<bool> nightVisionLightsHer;
        System.DateTime configWritten;
        float nextConfigLook;

        void Awake()
        {
            var astra = AstraSdk.Register(MyPluginInfo.PLUGIN_GUID, "Lethal Company");
            astra.Defaults.MatchPlayerHeight = 0.95f;
            astra.Defaults.TeleportDistance = 25f;
            astra.UseCamera(() => ActiveCamera.Get(StartOfRoundType.Static<object>("Instance")));
            astra.UsePlayer(_ => LethalPlayer.Locate());
            // Its dark is darker than most games': at the engine's default floor she read as a lit
            // figure in a pitch-black corridor, and at a floor of 0.10 still as a figure you see clearly
            // where you see nothing else. Nearly none.
            // A stand setting for now: the engine bounds the floor itself (0.05, then
            // 0.01), and below 0.05 she must be lit nowhere black where the game has light.
            lookFloor = Config.Bind("Look", "Floor", 0.05f,
                "Her light's floor: how lit she stays where the game has no light at all. Lower = darker in the dark. Read again while the game runs when this file changes.");
            astra.UseLook(floor: lookFloor.Value);
            lookFloor.SettingChanged += (_, __) =>
            {
                astra.UseLook(floor: lookFloor.Value);
                Logger.LogInfo($"look: her light's floor is {lookFloor.Value:0.###} now");
            };
            configWritten = ConfigWritten();
            // The player's night vision lights the walls, not her.
            nightVisionLightsHer = Config.Bind("Look", "NightVisionLightsHer", false,
                "Whether your night vision (the light round you that shows the walls near you in the dark) lights her too. Read again while the game runs when this file changes.");
            astra.IgnoreLights(l => !nightVisionLightsHer.Value && LethalPlayer.IsNightVision(l));
            var orders = new Orders();
            var carry = new Carry(astra, Config);
            var guide = new Guide();
            astra.UseBrain(new LethalBrain(orders, carry, guide));
            // A creature near her that she sees: she warns you once and keeps by you until it is gone (the
            // foundation's rule, the same in every game).
            astra.UseMonsters(Threats.List);
            // The way across the moon and the building: the foundation's follower walks round fences and
            // walls on the game's NavMesh instead of straight at you (without it she walked
            // into a fence and through the air toward the ship).
            astra.UsePathHint(PathHints.NavMesh);
            // The facility's doors: a closed one is walked up to and opened as the game's creatures open it
            // (alone only); the NavMesh's way runs through a closed door, so without it she walked through them.
            astra.UseDoors(new DoorLocks());
            lethalLink = new LethalLink(astra, orders, carry, guide, Logger);
            astra.OnFrame(f =>
            {
                var round = StartOfRoundType.Static<object>("Instance");
                if (round != null)
                {
                    // The game's own walls-and-floors mask, once the round exists.
                    int mask = CollidersAndRoomMaskAndDefault.Get(round);
                    Sight.Walls = mask;
                    Floors.Mask = mask | Floors.Extra(LethalPlayer.Body, mask);
                    astra.Defaults.GroundMask = Floors.Mask;
                    f.Params.Set("fear", FearLevel.Get(round));
                }
                if (Time.unscaledTime >= nextConfigLook)
                {
                    // This file edited while the game runs (a tester comparing floors): read it again.
                    nextConfigLook = Time.unscaledTime + 2f;
                    var written = ConfigWritten();
                    if (written != configWritten)
                    {
                        configWritten = written;
                        try { Config.Reload(); }
                        catch (System.Exception e) { Logger.LogWarning($"reading {Config.ConfigFilePath} again failed: {e.Message}"); }
                    }
                }
                var p = LethalPlayer.Local;
                if (p == null) return;
                FogSurvey.Step(f);
                f.Params.Set("inside", LethalPlayer.IsInsideFactory.Get(p))
                    .Set("in_ship", LethalPlayer.IsInHangarShipRoom.Get(p))
                    .Set("crouching", LethalPlayer.IsCrouching.Get(p))
                    .Set("ladder", LethalPlayer.IsClimbingLadder.Get(p))
                    .Set("underwater", LethalPlayer.IsUnderwater.Get(p))
                    .Set("carrying", carry.Holding);
            });
            Logger.LogInfo("Astra is coming along on the job");
        }

        bool probed;

        void Update()
        {
            // Every name this plugin reads, looked up once in the first round, so a name this build of the
            // game lacks is in the log (not first met by a tool call in the middle of a job).
            if (probed || Lethal.Round == null) return;
            probed = true;
            Lethal.Probe();
            var missing = new System.Collections.Generic.List<string>(GameType.Missing);
            missing.AddRange(Lethal.MissingMethods);
            if (missing.Count > 0) Logger.LogWarning("names this Lethal Company build lacks (what needs them will not work): " + string.Join(", ", missing));
        }

        void OnApplicationQuit() => lethalLink?.Quit();
    }
}
