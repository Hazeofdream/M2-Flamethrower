using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.Communications;
using EFT.InventoryLogic;
using Il2CppSystems.Effects;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Flamethrower.Client
{
    /// <summary>Tanks that were shot too often blow up on the back of whoever wears them.</summary>
    public static class Rupture
    {
        private const string Effect = "Gas_explosion";
        private const int FireballSize = 16;

        // Around the tank model, in its own space.
        private static readonly Bounds TankBox = new(new Vector3(0f, 0.02f, -0.16f), new Vector3(0.46f, 0.76f, 0.32f));

        // How many points of its way each bullet had when it was last looked at.
        private static Dictionary<IntPtr, int> _seen = new();
        private static Dictionary<IntPtr, int> _flying = new();
        private static readonly HashSet<IntPtr> Counted = new();

        private static readonly Dictionary<string, float> DamageTaken = new();

        /// <summary>Has to run after each tick of the game's ballistics, which may forget a bullet in the next one.</summary>
        internal static void CheckShots()
        {
            if (!FlameSettings.Current.Rupture.Enabled || Singleton<GameWorld>.Instance?.SharedBallisticsCalculator is not { } ballistics)
            {
                return;
            }

            int count = ballistics.ActiveShotsCount;
            if (count == 0 && _seen.Count == 0)
            {
                return;
            }

            _flying.Clear();
            for (int i = 0; i < count; i++)
            {
                Shot shot = ballistics.GetActiveShot(i);
                var way = shot.PositionHistory;
                int points = way.Count;
                _flying[shot.Pointer] = points;
                if (points < 2)
                {
                    Counted.Remove(shot.Pointer);
                }
                else if (!_seen.TryGetValue(shot.Pointer, out int before) || before != points)
                {
                    Check(shot, way[points - 2], way[points - 1]);
                }
            }

            Counted.RemoveWhere(shot => !_flying.ContainsKey(shot));
            (_seen, _flying) = (_flying, _seen);
        }

        internal static void Clear()
        {
            _seen.Clear();
            Counted.Clear();
            DamageTaken.Clear();
        }

        // Everyone simulates every bullet, so only the machine of whoever fired it counts it.
        private static void Check(Shot shot, Vector3 from, Vector3 to)
        {
            foreach (Player wearer in Singleton<GameWorld>.Instance.AllAlivePlayersList)
            {
                if (wearer == null || Geometry.GetDistance(from, to, wearer.Position, wearer.Position + Vector3.up * 1.8f) > 1f ||
                    FindTank(wearer) == null || !CrossesTank(wearer, from, to))
                {
                    continue;
                }

                Player shooter = shot.Player?.iPlayer as Player;
                if (shooter != null ? !IsControlledHere(shooter) : Plugin.Network is { IsHost: false })
                {
                    return;
                }

                // What is left of a bullet after it went through something is a new one.
                Shot first = shot;
                while (first.Parent != null)
                {
                    first = first.Parent;
                }

                if (Counted.Add(first.Pointer))
                {
                    if (!IsControlledHere(wearer))
                    {
                        Plugin.Network?.SendTankHit(wearer, shooter, shot.Damage);
                    }

                    OnHit(wearer, shooter, shot.Damage);
                }

                return;
            }
        }

        private static bool CrossesTank(Player wearer, Vector3 from, Vector3 to)
        {
            WornTank.Locate(wearer, out Vector3 position, out Quaternion rotation);
            Quaternion inverse = Quaternion.Inverse(rotation);
            Vector3 start = inverse * (from - position), way = inverse * (to - position) - start;
            return TankBox.Contains(start) ||
                   TankBox.IntersectRay(new Ray(start, way), out float distance) && distance >= 0f && distance <= way.magnitude;
        }

        /// <summary>A bullet went through someone's tanks. Whoever controls them keeps count.</summary>
        public static void OnHit(Player wearer, Player shooter, float damage)
        {
            if (wearer == null || !IsControlledHere(wearer) || !wearer.HealthController.IsAlive ||
                FindTank(wearer) is not { } tank || FuelTank.GetFuel(tank) <= 0f)
            {
                return;
            }

            string id = tank.Id.ToString();
            DamageTaken[id] = DamageTaken.GetValueOrDefault(id) + damage;
            if (DamageTaken[id] >= FlameSettings.Current.Rupture.DamageToPuncture)
            {
                Begin(wearer, shooter, false);
            }
        }

        /// <summary>For testing: as if your tanks were shot, no matter how much fuel they hold.</summary>
        internal static void Simulate()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive || FindTank(player) == null)
            {
                NotificationManager.DisplayWarningNotification("You need to wear a flamethrower with tanks to rupture them");
                return;
            }

            Begin(player, null, !Plugin.SimulationHurts.Value);
        }

        private static void Begin(Player wearer, Player shooter, bool sparesWearer)
        {
            DamageTaken.Remove(FindTank(wearer).Id.ToString());
            WornTank.Locate(wearer, out Vector3 position, out Quaternion rotation);
            Vector3 center = position + rotation * TankBox.center, chest = wearer.PlayerBones.Ribcage.position;
            if (Physics.Linecast(chest, center, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore))
            {
                center = chest;
            }

            Plugin.Network?.SendRupture(wearer, shooter, center, sparesWearer);
            Explode(wearer, shooter, center, sparesWearer);
        }

        /// <summary>Runs on every machine, and each deals the damage to those it controls.</summary>
        public static void Explode(Player wearer, Player shooter, Vector3 center, bool sparesWearer)
        {
            if (wearer == null)
            {
                return;
            }

            // The hideout uses no fuel.
            bool isInHideout = wearer.As<HideoutPlayer>() != null;
            if (!isInHideout && FindTank(wearer) is { } tank)
            {
                FuelTank.SetFuel(tank, 0f);
            }

            float radius = FlameSettings.Current.Rupture.Radius;
            if (!Plugin.IsHeadless)
            {
                Show(shooter != null && !shooter.IsAI ? shooter : wearer, center, radius);
            }

            if (isInHideout)
            {
                return;
            }

            if (Plugin.Network is null or { IsHost: true })
            {
                Singleton<GlobalEventDispatcher>.Instance?.PlaySound(wearer.Cast<IPlayer>(), center,
                    FlameSettings.Current.Flames.BotHearingRange * 2f, AISoundType.gun);
            }

            // Deaths change the game's own list.
            foreach (Player player in Singleton<GameWorld>.Instance.AllAlivePlayersList.ToArray())
            {
                if (player == null || !player.HealthController.IsAlive || sparesWearer && player.Pointer == wearer.Pointer)
                {
                    continue;
                }

                var body = new Body(player);
                float strength = 1f - body.GetDistance(center, center) / radius;
                if (strength > 0f && (player.Pointer == wearer.Pointer || IsInSight(center, body)))
                {
                    Burning.OnExploded(shooter, player, FlameSettings.Current.Rupture.Damage * strength);
                }
            }
        }

        private static void Show(Player owner, Vector3 center, float radius)
        {
            if (Singleton<Effects>.Instantiated)
            {
                Singleton<Effects>.Instance.EmitGrenade(Effect, center, Vector3.up);
            }

            for (int i = 0; i < FireballSize; i++)
            {
                FlameParticles.EmitBall(center + Random.insideUnitSphere * 0.7f, Random.insideUnitSphere * 14f, Random.Range(0.5f, 1f));
            }

            FlameStream.Ring(owner, center, radius);
        }

        private static bool IsInSight(Vector3 center, Body body) =>
            !Physics.Linecast(center, body.Pelvis, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore) ||
            !Physics.Linecast(center, body.Head, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore);

        // Other people's players and bots have no health to change here.
        private static bool IsControlledHere(Player player) => player.ActiveHealthController != null;

        /// <summary>In the hands or on the sling, both keep them on the back.</summary>
        private static Item FindTank(Player player)
        {
            if (player.HandsController?.Item is { } held && held.IsFlamethrower())
            {
                return FuelTank.Find(held);
            }

            InventoryEquipment equipment = player.InventoryController.Inventory.Equipment;
            return Find(EquipmentSlot.FirstPrimaryWeapon) ?? Find(EquipmentSlot.SecondPrimaryWeapon);

            Item Find(EquipmentSlot slot) =>
                equipment.GetSlot(slot).ContainedItem is { } item && item.IsFlamethrower() ? FuelTank.Find(item) : null;
        }
    }
}
