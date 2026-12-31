using System;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Flamethrower.Client
{
    [BepInPlugin("com.hazeofdream.m2flamethrower", "M2 Flamethrower", "1.0.2")]
    [BepInDependency(FikaHeadless, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BasePlugin
    {
        /// <summary>Loads first when present, so both plugins know they are on a headless host.</summary>
        public const string FikaHeadless = "com.fika.headless";

        internal static new ManualLogSource Log;
        internal static ConfigEntry<float> Volume;
        internal static ConfigEntry<float> HudScale;
        internal static ConfigEntry<Vector2> HudOffset;
        internal static ConfigEntry<bool> Lights;
        internal static ConfigEntry<bool> Smoke;
        internal static ConfigEntry<bool> HideBackpack;
        internal static ConfigEntry<bool> SimulateRupture;
        internal static ConfigEntry<bool> SimulationHurts;

        /// <summary>Set by the Fika add-on. Without it every player and bot is your own.</summary>
        public static IFlameNetwork Network { get; set; }

        public static bool IsHeadless { get; private set; }

        public override void Load()
        {
            Log = base.Log;
            IsHeadless = IL2CPPChainloader.Instance.Plugins.ContainsKey(FikaHeadless);

            Volume = Config.Bind("Sound", "Volume", 0.8f,
                new ConfigDescription("Volume of the flamethrower.", new AcceptableValueRange<float>(0f, 1f)));
            HudScale = Config.Bind("HUD", "Size", 1f,
                new ConfigDescription("Size of the fuel and heat display.", new AcceptableValueRange<float>(0.5f, 2f)));
            HudOffset = Config.Bind("HUD", "Position", new Vector2(48f, 150f),
                "Distance of the fuel and heat display from the bottom-right corner.");
            Lights = Config.Bind("Flames", "Light", true, "Flames light up their surroundings.");
            Smoke = Config.Bind("Flames", "Smoke", true, "Flames give off smoke.");
            HideBackpack = Config.Bind("Tanks", "Hide backpack", true,
                "Hides the backpack of whoever has the tanks on their back, as both would be in the same place.");
            var advanced = new ConfigurationManagerAttributes { IsAdvanced = true };
            SimulateRupture = Config.Bind("Testing", "Rupture your tanks", false, new ConfigDescription(
                "Blows up the tanks you are wearing, as if they had been shot. Switches itself off again.", null, advanced));
            SimulationHurts = Config.Bind("Testing", "Simulated rupture hurts you", false, new ConfigDescription(
                "Off: you survive the explosion you start with the option above. Others nearby are hurt either way.", null, advanced));
            SimulateRupture.Value = false;

            FlameSettings.Load();
            Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log);
            AddComponent<FlameRunner>();
            if (IsHeadless)
            {
                return;
            }

            FlameSounds.Enable();

            // By then the game has posed every body and weapon for this frame.
            Application.add_onBeforeRender(new Action(FlameRunner.BeforeRender));
            Enable(new CommandPatch());
            Enable(new HoldPatch());
            Enable(new SlingPatch());
            Enable(new UnslingPatch());
            Enable(new PoserPatch());
            Enable(new ItemMenuPatch());
            Enable(new ItemValuePatch());
            Enable(new InscriptionPatch());
            Enable(new StatsPatch());
        }

        private static void Enable(ModulePatch patch)
        {
            try
            {
                patch.Enable();
            }
            catch (Exception ex)
            {
                Log.LogError($"{patch.GetType().Name} could not be applied: {ex}");
            }
        }
    }

    /// <summary>The settings window looks this up by its name.</summary>
    internal sealed class ConfigurationManagerAttributes
    {
        public bool? IsAdvanced;
    }

    public sealed class FlameRunner : MonoBehaviour
    {
        private static bool _isInRaid;

        public FlameRunner(IntPtr pointer) : base(pointer)
        {
        }

        // The game moves bullets in one of these two.
        private void FixedUpdate()
        {
            if (_isInRaid)
            {
                Run(Rupture.CheckShots);
            }
        }

        private void Update()
        {
            GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (world != null && world.MainPlayer != null)
            {
                _isInRaid = true;
                Run(Rupture.CheckShots);
                if (Plugin.IsHeadless)
                {
                    Burn();
                }
                else
                {
                    Run(Operator.Update);
                    Run(RefuelSound.UpdateAll);
                }
            }
            else if (_isInRaid)
            {
                _isInRaid = false;
                Run(FlameStream.Clear);
                Run(Burning.Clear);
                Run(Rupture.Clear);
                Run(ReleaseValve.Clear);
                Run(RefuelSound.Clear);
                Run(Operator.Reset);
            }

            Run(CheckTest);
        }

        public static void BeforeRender()
        {
            Run(TankRig.Pose);
            if (_isInRaid)
            {
                Burn();
                Run(Draw);
            }
        }

        private static void CheckTest()
        {
            if (!Plugin.IsHeadless && Plugin.SimulateRupture.Value)
            {
                Plugin.SimulateRupture.Value = false;
                Rupture.Simulate();
            }
        }

        private static void Burn()
        {
            Run(Bodies.Refresh);
            Run(FlameStream.UpdateAll);
            Run(Burning.Update);
        }

        private static void Draw()
        {
            if (Camera.main is { } camera && camera != null)
            {
                FlameParticles.Draw(camera);
            }
        }

        // One broken part must not take the others with it.
        private static void Run(Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError(ex);
            }
        }
    }

    /// <summary>Implemented by the Fika add-on.</summary>
    public interface IFlameNetwork
    {
        /// <summary>Whether the bots run on this machine.</summary>
        bool IsHost { get; }

        /// <summary>Tells everyone whether you are firing, and how much fuel is left.</summary>
        void SendStream(bool isFiring, float fuel);

        /// <summary>Tells everyone that you started refuelling, or stopped.</summary>
        void SendRefuel(bool isRefueling);

        /// <summary>Tells everyone that your flames touched someone, and for how many seconds.</summary>
        void SendBurn(Player victim, float seconds);

        /// <summary>Tells everyone that a bullet went through someone's tanks. The shooter may be null.</summary>
        void SendTankHit(Player wearer, Player shooter, float damage);

        /// <summary>Tells everyone that someone's tanks blew up. The shooter may be null.</summary>
        void SendRupture(Player wearer, Player shooter, Vector3 center, bool sparesWearer);
    }

    /// <summary>The server's config.json, so everyone in a raid plays by the same numbers.</summary>
    internal sealed class FlameSettings
    {
        public FlamesPart Flames { get; set; } = new();
        public FuelPart Fuel { get; set; } = new();
        public HeatPart Heat { get; set; } = new();
        public RupturePart Rupture { get; set; } = new();

        public static FlameSettings Current { get; private set; } = new();

        public static void Load()
        {
            try
            {
                string json = RequestHandler.GetJson("/flamethrower/config");
                Current = JsonSerializer.Deserialize<FlameSettings>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new FlameSettings();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not load the config from the server, is the server mod installed? Using defaults: {ex.Message}");
            }
        }

        internal sealed class FlamesPart
        {
            public float Range { get; set; } = 30f;
            public float Speed { get; set; } = 36f;
            public float DamagePerSecond { get; set; } = 900f;
            public float BurnDamagePerSecond { get; set; } = 16f;
            public float BurnSeconds { get; set; } = 5f;
            public int Bounces { get; set; } = 2;
            public float ReboundRange { get; set; } = 4f;
            public float SurfaceBurnSeconds { get; set; } = 4f;
            public float SelfDamage { get; set; } = 0.07f;
            public float BotHearingRange { get; set; } = 60f;
        }

        internal sealed class FuelPart
        {
            public float TankCapacity { get; set; } = 100f;
            public float UsedPerSecond { get; set; } = 4f;
            public float RefuelSeconds { get; set; } = 5f;
            public string[] FuelCans { get; set; } = { "5d1b36a186f7742523398433", "5d1b371186f774253763a656" };
        }

        internal sealed class HeatPart
        {
            public float SecondsToOverheat { get; set; } = 8f;
            public float SecondsToCool { get; set; } = 10f;
        }

        internal sealed class RupturePart
        {
            public bool Enabled { get; set; } = true;
            public float DamageToPuncture { get; set; } = 150f;
            public float Radius { get; set; } = 6f;
            public float Damage { get; set; } = 400f;
        }
    }
}
