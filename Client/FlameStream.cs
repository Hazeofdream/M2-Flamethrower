using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace Flamethrower.Client
{
    /// <summary>The burning fuel one player sprays: blobs that fly, bounce, and end in a ball of fire.</summary>
    public sealed class FlameStream
    {
        private const float BlobsPerSecond = 50f;
        private const float BlobSeconds = 1f / BlobsPerSecond;

        private const float Drag = 0.25f;
        private const float Gravity = 3f;
        private const float Spread = 0.012f;

        // What is left of a blob's speed after it hits something, away from the surface and along it.
        private const float Rebound = 0.35f;
        private const float Slide = 0.75f;

        // Off a body most of it splashes to the sides, and does not get far.
        private const float BodyRebound = 0.12f;
        private const float BodyScatter = 0.45f;
        private const float SplashRange = 2.5f;

        // Most of it flows around things with an edge this close by.
        private const float EdgeReach = 0.35f;
        private const float FlowShare = 0.85f;
        private const float FlowSpeed = 0.8f;
        private const float FlowSpread = 0.14f;
        private const float FlowRange = 0.85f;

        private const float ParticleSpacing = 0.45f;
        private const float JetLength = 9f;
        private const float StretchLength = 14f;
        private const float BodyRadius = 0.3f;
        private const float SolidBodyRadius = 0.27f;
        private const float BallRadius = 2.2f;

        // The wand is this long, and its end may be inside a wall.
        private const float WandLength = 0.9f;

        // The ring of fire from tanks that blow up.
        private const float RingSpeed = 15f;
        private const float RingDrop = 0.1f;
        private const float RingBlobsPerMetre = 8f;
        private const float GroundReach = 2.5f;

        private const float NoiseInterval = 1f;
        private const float RemoteTimeout = 3f;

        private static readonly Dictionary<IntPtr, FlameStream> Streams = new();
        private static readonly List<IntPtr> Finished = new();
        private static readonly List<FlameStream> Rings = new();

        private readonly Player _player;
        private readonly List<Blob> _blobs = new();
        private readonly FlameSounds.Loop _sound = new("wpn_flmthwr_mn_flame", 90);
        private readonly FlameLights _lights;

        private bool _isFiring;
        private float _debt;
        private float _nextNoise;
        private float _timeout = float.PositiveInfinity;

        private FlameStream(Player player)
        {
            _player = player;
            _lights = new FlameLights(player.IsYourPlayer ? 3 : 1);
        }

        private sealed class Blob
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public float Travelled;
            public float Limit;
            public float NextParticle;
            public int Bounces;
            public List<IntPtr> Touched;
            public IntPtr SplashedOn;

            /// <summary>Part of an explosion, which deals its damage at once.</summary>
            public bool IsRing;
        }

        internal static bool IsAnyActive => Streams.Count > 0;

        /// <summary>For your own, and on a headless host for everyone's.</summary>
        internal static void SetFiring(Player player, bool isFiring)
        {
            if (!Streams.TryGetValue(player.Pointer, out FlameStream stream))
            {
                if (!isFiring)
                {
                    return;
                }

                Streams[player.Pointer] = stream = new FlameStream(player);
            }

            stream.Set(isFiring);
        }

        /// <summary>Someone else started, is still at it, or stopped.</summary>
        public static void SetRemote(Player player, bool isFiring, float fuel)
        {
            if (player.HandsController?.Item is { } item && item.IsFlamethrower() && FuelTank.Find(item) is { } tank)
            {
                FuelTank.SetFuel(tank, fuel);
            }

            SetFiring(player, isFiring);
            if (Streams.TryGetValue(player.Pointer, out FlameStream stream))
            {
                stream._timeout = Time.time + RemoteTimeout;
            }
        }

        /// <summary>Fire that spreads in all directions and leaves the ground burning.</summary>
        internal static void Ring(Player owner, Vector3 center, float radius)
        {
            var ring = new FlameStream(owner);
            int count = Mathf.Clamp((int)(radius * RingBlobsPerMetre), 24, 96);
            for (int i = 0; i < count; i++)
            {
                Vector3 direction = Quaternion.AngleAxis(360f * i / count, Vector3.up) * Vector3.forward;
                ring._blobs.Add(new Blob
                {
                    Position = center,
                    Velocity = (direction + Vector3.down * RingDrop) * (RingSpeed * Random.Range(0.85f, 1.1f)),
                    Limit = radius * Random.Range(0.8f, 1f),
                    IsRing = true
                });
            }

            Rings.Add(ring);
        }

        internal static void UpdateAll()
        {
            foreach ((IntPtr key, FlameStream stream) in Streams)
            {
                stream.Update();
                if (!stream._isFiring && stream._blobs.Count == 0)
                {
                    Finished.Add(key);
                }
            }

            foreach (IntPtr key in Finished)
            {
                Streams[key]._lights.Destroy();
                Streams.Remove(key);
            }

            Finished.Clear();
            for (int i = Rings.Count - 1; i >= 0; i--)
            {
                Rings[i].Update();
                if (Rings[i]._blobs.Count == 0)
                {
                    Rings[i]._lights.Destroy();
                    Rings.RemoveAt(i);
                }
            }

            SurfaceFires.Update();
        }

        internal static void Clear()
        {
            foreach (FlameStream stream in Streams.Values)
            {
                stream._sound.Stop();
                stream._lights.Destroy();
            }

            foreach (FlameStream ring in Rings)
            {
                ring._lights.Destroy();
            }

            Streams.Clear();
            Rings.Clear();
            SurfaceFires.Clear();
            FlameParticles.Clear();
        }

        private void Set(bool isFiring)
        {
            if (_isFiring == isFiring)
            {
                return;
            }

            _isFiring = isFiring;
            _debt = 0f;
            if (Plugin.IsHeadless || TankRig.GetHeld(_player) is not { IsReady: true } held)
            {
                _sound.Stop();
                return;
            }

            FlameSounds.Play(isFiring ? "flame_front" : "flame_rear", held.Wand, 90);
            if (isFiring)
            {
                _sound.Start(held.Wand, 0.3f);
            }
            else
            {
                _sound.Stop();
            }
        }

        private void Update()
        {
            if (_isFiring && (_player == null || !_player.HealthController.IsAlive || Time.time > _timeout))
            {
                _isFiring = false;
                _sound.Stop();
            }

            if (_isFiring && Time.time >= _nextNoise && Plugin.Network is null or { IsHost: true })
            {
                _nextNoise = Time.time + NoiseInterval;
                Singleton<GlobalEventDispatcher>.Instance?.PlaySound(_player.Cast<IPlayer>(), _player.Transform.position,
                    FlameSettings.Current.Flames.BotHearingRange, AISoundType.gun);
            }

            if (Plugin.IsHeadless)
            {
                return;
            }

            float seconds = Mathf.Min(Time.deltaTime, 0.05f);
            for (int i = _blobs.Count - 1; i >= 0; i--)
            {
                if (!Fly(_blobs[i], seconds))
                {
                    _blobs.RemoveAt(i);
                }
            }

            HeldFlamethrower held = TankRig.GetHeld(_player);
            if (_isFiring && held is { IsReady: true })
            {
                Spray(held, seconds);
            }

            _lights.Update(_blobs.Count == 0 ? null : GetLightPoint);
        }

        private Vector3 GetLightPoint(float share) => _blobs[(int)(share * (_blobs.Count - 1))].Position;

        private void Spray(HeldFlamethrower held, float seconds)
        {
            Vector3 muzzle = held.Muzzle, direction = held.Direction;
            float range = FlameSettings.Current.Flames.Range;
            float speed = FlameSettings.Current.Flames.Speed;
            Vector3 back = muzzle - direction * WandLength;
            bool isBlocked = Physics.Raycast(back, direction, out RaycastHit hit, WandLength, FlameSurfaces.Mask,
                QueryTriggerInteraction.Ignore);

            FlameParticles.EmitPilot(muzzle, direction);
            for (_debt += seconds * BlobsPerSecond; _debt >= 1f; _debt -= 1f)
            {
                var blob = new Blob
                {
                    Position = muzzle,
                    Velocity = (direction + Random.insideUnitSphere * Spread).normalized * (speed * Random.Range(0.96f, 1.03f)),
                    Limit = range * Random.Range(0.88f, 1f)
                };
                if (isBlocked)
                {
                    HitSurface(blob, hit);
                }
                else if (FindBody(blob, back, muzzle, out Body body, out Vector3 point, out Vector3 normal))
                {
                    HitBodies(blob, back, point);
                    Splash(blob, body, point, normal);
                }

                // Spread over the frame, so the stream has no gaps.
                if (Fly(blob, seconds * Mathf.Clamp01((_debt - 1f) / Mathf.Max(seconds * BlobsPerSecond, 1f))))
                {
                    _blobs.Add(blob);
                }
            }
        }

        /// <returns>False once it has burnt out.</returns>
        private bool Fly(Blob blob, float seconds)
        {
            blob.Velocity = blob.Velocity * Mathf.Exp(-Drag * seconds) + Vector3.down * (Gravity * seconds);
            Vector3 from = blob.Position;
            float distance = blob.Velocity.magnitude * seconds;
            if (distance < 1e-4f)
            {
                return true;
            }

            bool isHit = Physics.Raycast(from, blob.Velocity, out RaycastHit hit, distance, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore);
            Vector3 to = isHit ? hit.point : from + blob.Velocity * seconds;
            Body body = default;
            Vector3 point = default, normal = default;
            bool isOnBody = !blob.IsRing && FindBody(blob, from, to, out body, out point, out normal);
            if (isOnBody)
            {
                to = point;
            }

            float moved = Vector3.Distance(from, to);
            Vector3 along = (to - from) / Mathf.Max(moved, 1e-4f);
            for (; blob.NextParticle <= blob.Travelled + moved; blob.NextParticle += ParticleSpacing * Random.Range(0.7f, 1.3f))
            {
                EmitParticle(blob, from + along * Mathf.Max(blob.NextParticle - blob.Travelled, 0f));
            }

            blob.Position = to;
            blob.Travelled += moved;
            HitBodies(blob, from, to);
            if (isOnBody)
            {
                Splash(blob, body, point, normal);
            }
            else if (isHit)
            {
                HitSurface(blob, hit);
            }

            if (blob.Travelled < blob.Limit && blob.Bounces <= FlameSettings.Current.Flames.Bounces)
            {
                return true;
            }

            if (blob.IsRing)
            {
                Land(blob);
            }
            else
            {
                BurstInto(blob);
            }

            return false;
        }

        private void Land(Blob blob)
        {
            FlameParticles.EmitBall(blob.Position, blob.Velocity, GetShare(blob));
            if (Physics.Raycast(blob.Position, Vector3.down, out RaycastHit ground, GroundReach, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore))
            {
                SurfaceFires.Ignite(_player, ground.point, ground.normal);
            }
        }

        private static float GetShare(Blob blob) => blob.IsRing
            ? Mathf.Lerp(0.3f, 0.7f, blob.Travelled / blob.Limit)
            : Mathf.Clamp01(blob.Travelled / FlameSettings.Current.Flames.Range);

        private static void EmitParticle(Blob blob, Vector3 position)
        {
            float share = GetShare(blob);
            if (blob.Bounces == 0 && blob.NextParticle < JetLength && !blob.IsRing)
            {
                FlameParticles.EmitJet(position, blob.Velocity, Mathf.Lerp(0.1f, 0.45f, blob.NextParticle / JetLength));
            }

            // Near the muzzle it is a jet of liquid, further on it billows.
            float stretch = blob.Bounces > 0 || blob.IsRing ? 0f : Mathf.Lerp(0.075f, 0f, blob.NextParticle / StretchLength);
            float size = Mathf.Lerp(0.2f, 1.7f, share) + blob.Bounces * 0.35f;
            FlameParticles.EmitFire(position, blob.Velocity * (blob.Bounces > 0 ? 0.35f : 0.55f) + Vector3.up * (0.6f * share),
                size * Random.Range(0.8f, 1.25f), Mathf.Lerp(0.16f, 0.42f, share) + blob.Bounces * 0.08f, share, stretch);
        }

        private void HitSurface(Blob blob, RaycastHit hit)
        {
            SurfaceFires.Ignite(_player, hit.point, hit.normal);
            if (Random.value > FlowShare || !FlowAround(blob, hit.point, hit.normal))
            {
                Bounce(blob, hit);
            }
        }

        /// <returns>False if there is no way past, as with a wall or the floor.</returns>
        private static bool FlowAround(Blob blob, Vector3 point, Vector3 normal)
        {
            const float back = 0.15f, clearance = 0.5f, maxDepth = 2.5f;
            float speed = blob.Velocity.magnitude;
            Vector3 along = blob.Velocity / Mathf.Max(speed, 1e-4f);
            float into = -Vector3.Dot(along, normal);
            Vector3 side = Vector3.ProjectOnPlane(Random.onUnitSphere, along).normalized;
            if (into <= 0f || side == Vector3.zero)
            {
                return false;
            }

            Vector3 front = point + normal * 0.04f;
            for (int i = 0; i < 4; i++, side = Quaternion.AngleAxis(90f, along) * side)
            {
                // How much further on a flat surface would be here: a slanted wall is not a gap.
                float depth = Mathf.Max(EdgeReach * Vector3.Dot(side, normal) / into, 0f);
                Vector3 start = point - along * back + side * EdgeReach;
                if (depth > maxDepth ||
                    Physics.Linecast(front, start, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore) ||
                    Physics.Raycast(start, along, back + depth + clearance, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                blob.Position = start;
                blob.Velocity = (along + side * Random.Range(0f, FlowSpread)) * (speed * FlowSpeed);
                blob.Limit = blob.Travelled + (blob.Limit - blob.Travelled) * FlowRange;
                return true;
            }

            return false;
        }

        private static void Bounce(Blob blob, RaycastHit hit)
        {
            // 1 from 42 degrees up, close to 0 when it only skims the surface.
            float directness = Mathf.Clamp01(-Vector3.Dot(blob.Velocity.normalized, hit.normal) * 1.5f);
            float rebound = FlameSettings.Current.Flames.ReboundRange * Random.Range(0.5f, 1f);
            Deflect(blob, hit.point, hit.normal, Rebound, 0.3f);
            float left = Mathf.Max(blob.Limit - blob.Travelled, 0f);
            blob.Limit = blob.Travelled + Mathf.Lerp(left, Mathf.Min(left, rebound), directness);
            blob.Touched?.Clear();
            blob.SplashedOn = IntPtr.Zero;
        }

        private static void Splash(Blob blob, Body body, Vector3 point, Vector3 normal)
        {
            Deflect(blob, point, normal, BodyRebound, BodyScatter);
            blob.Limit = Mathf.Min(blob.Limit, blob.Travelled + SplashRange * Random.Range(0.4f, 1f));
            blob.SplashedOn = body.Player.Pointer;
        }

        private static void Deflect(Blob blob, Vector3 point, Vector3 normal, float rebound, float scatter)
        {
            float into = Mathf.Max(-Vector3.Dot(blob.Velocity, normal), 0f);
            blob.Velocity = (blob.Velocity + normal * into) * Slide + normal * (into * rebound) +
                            Vector3.ProjectOnPlane(Random.insideUnitSphere, normal) * (into * scatter);
            blob.Position = point + normal * 0.04f;
            blob.Bounces++;
        }

        /// <summary>The first body in the way, and where the blob meets it.</summary>
        private bool FindBody(Blob blob, Vector3 from, Vector3 to, out Body body, out Vector3 point, out Vector3 normal)
        {
            body = default;
            point = normal = default;
            float nearest = float.PositiveInfinity;
            foreach (Body other in Bodies.All)
            {
                IntPtr id = other.Player.Pointer;
                if (id != blob.SplashedOn && (blob.Bounces > 0 || id != _player.Pointer) &&
                    other.Meets(from, to, SolidBodyRadius, out Vector3 at, out Vector3 away) && (at - from).sqrMagnitude < nearest)
                {
                    nearest = (at - from).sqrMagnitude;
                    (body, point, normal) = (other, at, away);
                }
            }

            return nearest < float.PositiveInfinity;
        }

        /// <summary>A lot of these at the same distance make the ball at the end of the stream.</summary>
        private void BurstInto(Blob blob)
        {
            FlameParticles.EmitBall(blob.Position, blob.Velocity, blob.Travelled >= blob.Limit ? GetShare(blob) : 0.3f);
            if (!_player.IsYourPlayer)
            {
                return;
            }

            foreach (Body body in Bodies.All)
            {
                if (CanBurn(blob, body) && blob.SplashedOn != body.Player.Pointer &&
                    body.GetDistance(blob.Position, blob.Position) < BallRadius &&
                    !Physics.Linecast(blob.Position, body.Pelvis, FlameSurfaces.Mask, QueryTriggerInteraction.Ignore))
                {
                    Burning.Touch(body.Player, BlobSeconds);
                }
            }
        }

        // Only whoever fires decides who gets hit, and tells the others.
        private void HitBodies(Blob blob, Vector3 from, Vector3 to)
        {
            if (blob.IsRing || !_player.IsYourPlayer)
            {
                return;
            }

            float radius = BodyRadius + 0.4f * GetShare(blob);
            foreach (Body body in Bodies.All)
            {
                if (CanBurn(blob, body) && blob.Touched?.Contains(body.Player.Pointer) != true && body.GetDistance(from, to) < radius)
                {
                    (blob.Touched ??= new List<IntPtr>()).Add(body.Player.Pointer);
                    Burning.Touch(body.Player, BlobSeconds);
                }
            }
        }

        private static bool CanBurn(Blob blob, Body body) =>
            !body.Player.IsYourPlayer || blob.Bounces > 0 && FlameSettings.Current.Flames.SelfDamage > 0f;
    }

    /// <summary>What flames bounce off.</summary>
    internal static class FlameSurfaces
    {
        public static int Mask => LayersMaskController.HighPolyWithTerrainNoGrassMask;
    }

    internal readonly struct Body
    {
        public readonly Player Player;
        public readonly Vector3 Feet;
        public readonly Vector3 Pelvis;
        public readonly Vector3 Head;

        public Body(Player player)
        {
            Player = player;
            PlayerBones bones = player.PlayerBones;
            Feet = (bones.LeftThigh2.position + bones.RightThigh2.position) / 2f;
            Feet += (Feet - bones.Pelvis.position) * 0.8f;
            Pelvis = bones.Pelvis.position;
            Head = bones.Head.position;
        }

        /// <summary>To the line between two points.</summary>
        public float GetDistance(Vector3 from, Vector3 to) =>
            Mathf.Min(Geometry.GetDistance(from, to, Feet, Pelvis), Geometry.GetDistance(from, to, Pelvis, Head));

        /// <summary>Where the way between two points runs into the body.</summary>
        public bool Meets(Vector3 from, Vector3 to, float radius, out Vector3 point, out Vector3 normal)
        {
            point = normal = default;
            if (GetDistance(from, to) >= radius)
            {
                return false;
            }

            // Narrows down the first point that is inside.
            float outside = 0f, inside = GetClosestShare(from, to);
            for (int i = 0; i < 8 && GetDistance(from, from) >= radius; i++)
            {
                float middle = (outside + inside) / 2f;
                Vector3 at = Vector3.Lerp(from, to, middle);
                if (GetDistance(at, at) < radius)
                {
                    inside = middle;
                }
                else
                {
                    outside = middle;
                }
            }

            point = Vector3.Lerp(from, to, outside);
            Vector3 low = Geometry.ClosestOnSegment(Feet, Pelvis, point), high = Geometry.ClosestOnSegment(Pelvis, Head, point);
            normal = point - ((low - point).sqrMagnitude < (high - point).sqrMagnitude ? low : high);
            normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : (from - to).normalized;
            return Vector3.Dot(to - from, normal) < 0f;
        }

        private float GetClosestShare(Vector3 from, Vector3 to)
        {
            float low = Geometry.GetDistance(from, to, Feet, Pelvis, out float lowShare);
            float high = Geometry.GetDistance(from, to, Pelvis, Head, out float highShare);
            return low < high ? lowShare : highShare;
        }
    }

    /// <summary>Where everyone is in this frame.</summary>
    internal static class Bodies
    {
        public static readonly List<Body> All = new();

        public static void Refresh()
        {
            All.Clear();
            if (Plugin.IsHeadless || !FlameStream.IsAnyActive && !SurfaceFires.IsAnyActive)
            {
                return;
            }

            foreach (Player player in Singleton<GameWorld>.Instance.AllAlivePlayersList)
            {
                if (player != null && player.HealthController.IsAlive)
                {
                    All.Add(new Body(player));
                }
            }
        }
    }

    /// <summary>Flames that stay behind on what the stream hit.</summary>
    internal static class SurfaceFires
    {
        private const float CellSize = 0.7f;
        private const int MaxFires = 120;
        private const float ParticlesPerSecond = 7f;
        private const float TouchDistance = 0.6f;
        private const float TouchInterval = 0.25f;

        // Standing in it hurts less than the stream does.
        private const float TouchStrength = 0.25f;

        private static readonly Dictionary<Vector3Int, Fire> Fires = new();
        private static readonly List<Vector3Int> Finished = new();
        private static float _nextTouch;

        private sealed class Fire
        {
            public Vector3 Position;
            public Vector3 Normal;
            public float Start;
            public float Until;
            public float Debt;
            public bool IsYours;
        }

        public static bool IsAnyActive => Fires.Count > 0;

        public static void Ignite(Player shooter, Vector3 position, Vector3 normal)
        {
            float seconds = FlameSettings.Current.Flames.SurfaceBurnSeconds;
            if (seconds <= 0f)
            {
                return;
            }

            Vector3Int cell = Vector3Int.FloorToInt(position / CellSize);
            if (!Fires.TryGetValue(cell, out Fire fire))
            {
                if (Fires.Count >= MaxFires)
                {
                    return;
                }

                Fires[cell] = fire = new Fire { Position = position, Normal = normal, Start = Time.time, Debt = Random.value };
            }

            fire.Until = Time.time + seconds * Random.Range(0.7f, 1.1f);
            fire.IsYours = shooter.IsYourPlayer;
        }

        public static void Update()
        {
            foreach ((Vector3Int cell, Fire fire) in Fires)
            {
                float left = fire.Until - Time.time;
                if (left <= 0f)
                {
                    Finished.Add(cell);
                    continue;
                }

                float strength = Mathf.Clamp01(left / 1.5f) * Mathf.Clamp01((Time.time - fire.Start) * 3f + 0.3f);
                for (fire.Debt += Time.deltaTime * ParticlesPerSecond; fire.Debt >= 1f; fire.Debt -= 1f)
                {
                    Vector3 position = fire.Position + fire.Normal * 0.12f +
                                       Vector3.ProjectOnPlane(Random.insideUnitSphere, fire.Normal) * (CellSize * 0.5f);
                    FlameParticles.EmitFire(position, fire.Normal * 0.25f + Vector3.up * Random.Range(0.6f, 1.3f),
                        Mathf.Lerp(0.3f, 0.95f, strength) * Random.Range(0.8f, 1.2f), Random.Range(0.45f, 0.75f), 0.6f);
                }
            }

            foreach (Vector3Int cell in Finished)
            {
                Fires.Remove(cell);
            }

            Finished.Clear();
            if (Fires.Count > 0 && Time.time >= _nextTouch)
            {
                _nextTouch = Time.time + TouchInterval;
                TouchBodies();
            }
        }

        public static void Clear() => Fires.Clear();

        private static void TouchBodies()
        {
            foreach (Body body in Bodies.All)
            {
                if (body.Player.IsYourPlayer && FlameSettings.Current.Flames.SelfDamage <= 0f)
                {
                    continue;
                }

                foreach (Fire fire in Fires.Values)
                {
                    if (fire.IsYours && body.GetDistance(fire.Position, fire.Position + Vector3.up * 0.3f) < TouchDistance)
                    {
                        Burning.Touch(body.Player, TouchInterval * TouchStrength);
                        break;
                    }
                }
            }
        }
    }

    /// <summary>A few lights that follow the stream.</summary>
    internal sealed class FlameLights
    {
        private static readonly Color Color = new(1f, 0.52f, 0.18f);

        private readonly Light[] _lights;
        private readonly int _count;

        public FlameLights(int count)
        {
            _count = count;
            _lights = new Light[count];
        }

        /// <param name="getPoint">From 0, the end of the stream, to 1, the muzzle. Null when there is no stream.</param>
        public void Update(Func<float, Vector3> getPoint)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_lights[i] == null)
                {
                    _lights[i] = Create();
                }

                Light light = _lights[i];
                light.enabled = Plugin.Lights.Value && getPoint != null;
                if (!light.enabled)
                {
                    continue;
                }

                float share = i * 0.42f;
                Vector3 point = getPoint(share) + Vector3.up * 0.4f;
                light.transform.position = light.intensity > 0f ? Vector3.Lerp(light.transform.position, point, Time.deltaTime * 12f) : point;
                light.intensity = Mathf.Lerp(2.6f, 1.2f, share) * (0.8f + 0.4f * Mathf.PerlinNoise(Time.time * 9f, i * 7.3f));
                light.range = Mathf.Lerp(16f, 9f, share);
            }
        }

        public void Destroy()
        {
            foreach (Light light in _lights)
            {
                if (light != null)
                {
                    Object.Destroy(light.gameObject);
                }
            }
        }

        private static Light Create()
        {
            var light = new GameObject("Flamethrower light").AddComponent<Light>();
            light.type = LightType.Point;
            light.color = Color;
            light.intensity = 0f;
            light.shadows = LightShadows.None;
            return light;
        }
    }
}
