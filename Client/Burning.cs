using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Flamethrower.Client
{
    /// <summary>Everyone who is on fire.</summary>
    public static class Burning
    {
        private const float SendInterval = 0.1f;
        private const float TickInterval = 0.5f;
        private const float ParticlesPerSecond = 26f;
        private const float VisibleDistance = 120f;

        private static readonly (EBodyPart Part, EBodyPartColliderType Collider, float Weight)[] Parts =
        {
            (EBodyPart.Chest, EBodyPartColliderType.RibcageUp, 0.3f),
            (EBodyPart.Stomach, EBodyPartColliderType.Pelvis, 0.22f),
            (EBodyPart.LeftArm, EBodyPartColliderType.LeftUpperArm, 0.1f),
            (EBodyPart.RightArm, EBodyPartColliderType.RightUpperArm, 0.1f),
            (EBodyPart.LeftLeg, EBodyPartColliderType.LeftThigh, 0.14f),
            (EBodyPart.RightLeg, EBodyPartColliderType.RightThigh, 0.14f)
        };

        private static readonly Dictionary<IntPtr, Victim> Victims = new();
        private static readonly Dictionary<IntPtr, (Player Player, float Seconds)> Touched = new();
        private static readonly List<IntPtr> Finished = new();
        private static float _nextSend;

        private sealed class Victim
        {
            public Player Player;
            public Player Shooter;
            public float Until;
            public float NextTick;
            public float Debt;
            public FlameSounds.Loop Sound;
        }

        /// <summary>Your flames touch someone. Adds up, and is dealt a few times a second.</summary>
        internal static void Touch(Player victim, float seconds)
        {
            Touched.TryGetValue(victim.Pointer, out (Player, float Seconds) touch);
            Touched[victim.Pointer] = (victim, touch.Seconds + seconds);
        }

        /// <summary>Runs on every machine. Only the one that controls the victim deals the damage.</summary>
        public static void OnTouched(Player shooter, Player victim, float seconds)
        {
            if (victim == null || !victim.HealthController.IsAlive)
            {
                return;
            }

            Victim burning = Ignite(shooter, victim);
            float damage = FlameSettings.Current.Flames.DamagePerSecond * seconds;
            if (shooter != null && shooter.Pointer != victim.Pointer)
            {
                // Half of a stream lands on the chest, the rest anywhere.
                damage /= 2f;
                Damage(burning, damage, 0);
            }

            Damage(burning, damage, PickPart());
        }

        /// <summary>Someone was next to tanks that blew up. The same goes as for flames.</summary>
        internal static void OnExploded(Player shooter, Player victim, float damage)
        {
            // Your own doing or not, it hurts all the same.
            Victim burning = Ignite(shooter != null && shooter.Pointer != victim.Pointer ? shooter : null, victim);
            for (int i = 0; i < Parts.Length; i++)
            {
                Damage(burning, damage * Parts[i].Weight, i);
            }
        }

        private static Victim Ignite(Player shooter, Player victim)
        {
            if (!Victims.TryGetValue(victim.Pointer, out Victim burning))
            {
                Victims[victim.Pointer] = burning = new Victim { Player = victim, NextTick = Time.time + TickInterval };
                if (!Plugin.IsHeadless)
                {
                    burning.Sound = new FlameSounds.Loop("wpn_flmthwr_st_flame", 35);
                    burning.Sound.Start(victim.PlayerBones.Pelvis.Original, 0.15f);
                }
            }

            burning.Shooter = shooter;
            burning.Until = Time.time + FlameSettings.Current.Flames.BurnSeconds;
            return burning;
        }

        internal static void Update()
        {
            if (Touched.Count > 0 && Time.time >= _nextSend)
            {
                _nextSend = Time.time + SendInterval;
                foreach ((Player victim, float seconds) in Touched.Values)
                {
                    if (victim != null && victim.HealthController.IsAlive)
                    {
                        Plugin.Network?.SendBurn(victim, seconds);
                        OnTouched(GamePlayerOwner.MyPlayer, victim, seconds);
                    }
                }

                Touched.Clear();
            }

            foreach ((IntPtr key, Victim victim) in Victims)
            {
                if (victim.Player == null || Time.time > victim.Until)
                {
                    Finished.Add(key);
                    continue;
                }

                if (Time.time >= victim.NextTick)
                {
                    victim.NextTick = Time.time + TickInterval;
                    Damage(victim, FlameSettings.Current.Flames.BurnDamagePerSecond * TickInterval, PickPart());
                }

                if (!Plugin.IsHeadless)
                {
                    Show(victim);
                }
            }

            foreach (IntPtr key in Finished)
            {
                Victims.Remove(key, out Victim victim);
                victim.Sound?.Stop();
            }

            Finished.Clear();
        }

        internal static void Clear()
        {
            foreach (Victim victim in Victims.Values)
            {
                victim.Sound?.Stop();
            }

            Victims.Clear();
            Touched.Clear();
        }

        private static void Show(Victim victim)
        {
            var body = new Body(victim.Player);
            Camera camera = Camera.main;
            if (camera != null && (camera.transform.position - body.Pelvis).sqrMagnitude > VisibleDistance * VisibleDistance)
            {
                return;
            }

            // Not in your own face.
            bool isFirstPerson = victim.Player.PointOfView == EPointOfView.FirstPerson;
            float strength = Mathf.Clamp01((victim.Until - Time.time) / 1.5f);
            for (victim.Debt += Time.deltaTime * ParticlesPerSecond; victim.Debt >= 1f; victim.Debt -= 1f)
            {
                Vector3 position = isFirstPerson || Random.value < 0.5f
                    ? Vector3.Lerp(body.Feet, body.Pelvis, Random.value)
                    : Vector3.Lerp(body.Pelvis, body.Head, Random.value);
                FlameParticles.EmitFire(position + Random.insideUnitSphere * 0.16f, Vector3.up * Random.Range(0.5f, 1.4f),
                    Mathf.Lerp(0.2f, 0.65f, strength) * Random.Range(0.7f, 1.3f) * (isFirstPerson ? 0.7f : 1f), Random.Range(0.3f, 0.6f), 0.5f);
            }
        }

        private static int PickPart()
        {
            float pick = Random.value;
            int index = 0;
            while (index < Parts.Length - 1 && (pick -= Parts[index].Weight) > 0f)
            {
                index++;
            }

            return index;
        }

        private static void Damage(Victim victim, float amount, int index)
        {
            var health = victim.Player.ActiveHealthController;
            if (health == null || !health.IsAlive || amount <= 0f)
            {
                return;
            }

            Player shooter = victim.Shooter;
            bool isOwnFire = shooter != null && shooter.Pointer == victim.Player.Pointer;
            Vector3 chest = victim.Player.PlayerBones.Ribcage.position;
            Vector3 direction = shooter != null && !isOwnFire ? (chest - shooter.PlayerBones.Ribcage.position).normalized : Vector3.down;
            Item weapon = shooter != null ? shooter.HandsController?.Item : null;
            var damage = new DamageInfo
            {
                DamageType = EDamageType.Blunt, // the game only credits a kill for the damage types enemies deal
                Damage = isOwnFire ? amount * FlameSettings.Current.Flames.SelfDamage : amount,
                BodyPartColliderType = Parts[index].Collider,
                MasterOrigin = shooter != null ? shooter.Transform.position : chest,
                HitPoint = chest,
                HitNormal = -direction,
                Direction = direction,
                Player = shooter != null ? Singleton<GameWorld>.Instance.GetAlivePlayerBridgeByRaidID(shooter.RaidId) : null,
                Weapon = weapon.IsFlamethrower() ? weapon : null
            };
            victim.Player.ApplyDamageInfo(damage, Parts[index].Part, Parts[index].Collider, 0f);
        }
    }
}
