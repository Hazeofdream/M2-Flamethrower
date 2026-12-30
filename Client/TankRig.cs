using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RootMotion.FinalIK;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Flamethrower.Client
{
    /// <summary>Keeps the tanks of every flamethrower on the back of whoever has it.</summary>
    internal static class TankRig
    {
        private const float RetrySeconds = 0.25f;

        private static readonly Dictionary<IntPtr, HeldFlamethrower> Held = new();
        private static readonly Dictionary<IntPtr, WornTank> Slung = new();
        private static readonly List<IntPtr> Gone = new();

        /// <summary>What a player has in their hands, or null when it is not a flamethrower.</summary>
        public static HeldFlamethrower GetHeld(Player player) =>
            player != null && Held.TryGetValue(player.Pointer, out HeldFlamethrower held) && held.Item != null ? held : null;

        /// <summary>On your sling or back. This also shows it on the character in the inventory.</summary>
        public static void AttachSlung(PlayerBody.SlotView view, PlayerBody body)
        {
            Transform model = view.Model.transform;
            var tank = WornTank.Create(model, body, body._isYourPlayer);
            if (tank == null)
            {
                return;
            }

            tank.Sling(model);
            Slung[view.Pointer] = tank;

            // The game does the same with your weapons, and undoes it.
            if (body._isYourPlayer)
            {
                foreach (Renderer renderer in view._renderers)
                {
                    renderer.enabled = false;
                }
            }
        }

        /// <summary>In the hands of a character in the menus, which is no player.</summary>
        public static void AttachPosed(MenuPlayerPoser poser, Transform weapon)
        {
            // The pool may hand out the same weapon again within a frame.
            ReleaseGone();
            if (Slung.Remove(poser.Pointer, out WornTank old))
            {
                old.Release();
            }

            PlayerBody body = poser.GetComponent<PlayerBody>();
            if (weapon != null && body != null && WornTank.Create(weapon, body, false) is { } tank)
            {
                tank.RearHand = poser._handPosers[1];
                Slung[poser.Pointer] = tank;
                tank.Pose();
            }
        }

        public static void DetachSlung(PlayerBody.SlotView view)
        {
            if (Slung.Remove(view.Pointer, out WornTank tank))
            {
                tank.Release();
            }
        }

        public static void Pose()
        {
            FindHeld();
            foreach (HeldFlamethrower held in Held.Values)
            {
                held.Pose();
            }

            ReleaseGone();
            foreach (WornTank tank in Slung.Values)
            {
                tank.Pose();
            }
        }

        private static void ReleaseGone()
        {
            foreach ((IntPtr wearer, WornTank tank) in Slung)
            {
                if (!tank.IsValid)
                {
                    Gone.Add(wearer);
                }
            }

            foreach (IntPtr wearer in Gone)
            {
                Slung.Remove(wearer, out WornTank tank);
                tank.Release();
            }

            Gone.Clear();
        }

        private static void FindHeld()
        {
            GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            foreach (HeldFlamethrower held in Held.Values)
            {
                held.IsSeen = false;
            }

            if (world != null)
            {
                foreach (Player player in world.AllAlivePlayersList)
                {
                    if (player != null)
                    {
                        Check(player);
                    }
                }
            }

            foreach ((IntPtr player, HeldFlamethrower held) in Held)
            {
                if (!held.IsSeen)
                {
                    Gone.Add(player);
                }
            }

            foreach (IntPtr player in Gone)
            {
                Held.Remove(player, out HeldFlamethrower held);
                held.Release();
            }

            Gone.Clear();
        }

        private static void Check(Player player)
        {
            Player.AbstractHandsController hands = player._handsController;
            IntPtr pointer = hands != null ? hands.Pointer : IntPtr.Zero;
            if (!Held.TryGetValue(player.Pointer, out HeldFlamethrower held) || held.Hands != pointer)
            {
                held?.Release();
                Item item = hands != null && hands.As<Player.FirearmController>() is { } firearm ? firearm.Item : null;
                Held[player.Pointer] = held = new HeldFlamethrower
                {
                    Player = player,
                    Hands = pointer,
                    Item = item.IsFlamethrower() ? item : null,
                    Since = Time.time
                };
            }

            held.IsSeen = true;
            if (held.Item == null || held.Tank is { IsValid: true } || Time.time < held.NextTry)
            {
                return;
            }

            // Someone may have taken the tanks off, or put on others.
            held.Tank?.Release();
            held.NextTry = Time.time + RetrySeconds;
            Transform weapon = hands.ControllerGameObject.transform;
            held.Wand = weapon.FindDeep("weapon");
            held.Tank = WornTank.Create(weapon, player.PlayerBody, false);
            held.Valve ??= ReleaseValve.Create(held.Item, held.Wand, held.Since);
        }
    }

    internal sealed class HeldFlamethrower
    {
        // The animations of the weapon move its own fireport.
        private static readonly Vector3 Nozzle = new(0.0045f, -0.911f, 0.007f);

        // From where a rifle is shouldered to the hip: right, up and forward.
        private static readonly Vector3 ToHip = new(0.03f, -0.24f, -0.19f);
        private const float HipSeconds = 0.25f;

        // Your own view shows only the front, up to the thick tube the hose is on.
        private const float PullBack = 0.07f;

        // Of the length of the arm, so the elbow stays bent.
        private const float Reach = 0.95f;

        public Player Player;
        public Item Item;
        public Transform Wand;
        public WornTank Tank;
        public ReleaseValve Valve;
        public IntPtr Hands;
        public float Since;
        public float NextTry;
        public bool IsSeen;

        private float _hipShare = 1f;
        private Vector3 _posed;

        /// <summary>The model is there, with tanks on it.</summary>
        public bool IsReady => Wand != null && Tank is { IsValid: true };

        public bool IsValveOpen => Valve is null or { IsOpen: true };

        public Vector3 Muzzle => Wand.TransformPoint(Nozzle);

        public Vector3 Direction => -Wand.up;

        public void Release()
        {
            Tank?.Release();
            Valve?.Release();
        }

        /// <summary>The arms are posed after this, and follow the wand.</summary>
        public void Hold(Transform root, bool isFirstPerson)
        {
            // Still where this left it: the game did not pose it again.
            if (root.localPosition == _posed)
            {
                return;
            }

            if (Wand != null)
            {
                Valve?.Pose(root, Wand, isFirstPerson, Player.HandsController is { Destroyed: true });
            }

            if (!isFirstPerson)
            {
                HoldAtHip(root);
            }
            else if (Wand != null)
            {
                root.position -= Direction * PullBack;
            }

            _posed = root.localPosition;
        }

        private void HoldAtHip(Transform root)
        {
            // Bending down to look at the floor lowers the shoulders as well.
            float share = Player.IsInPronePose || Player.IsSprintEnabled ? 0f : 1f - 0.5f * Mathf.InverseLerp(0f, 60f, Player.Rotation.y);
            _hipShare = Mathf.MoveTowards(_hipShare, share, Time.deltaTime / HipSeconds);
            root.position += Quaternion.Euler(0f, Player.Rotation.x, 0f) * ToHip * _hipShare;
            KeepInReach(root);
        }

        // Near a wall or looking down, the front grip can end up too far from the shoulder.
        private void KeepInReach(Transform root)
        {
            Transform grip = Player._ikTargets[0];
            if (grip == null)
            {
                return;
            }

            IKSolverLimb arm = Player._limbs[0].solver;
            Vector3 shoulder = arm.bone1.transform.position, elbow = arm.bone2.transform.position;
            float length = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, arm.bone3.transform.position);
            Vector3 way = shoulder - grip.position;
            root.position += way.normalized * Mathf.Max(0f, way.magnitude - length * Reach);
        }

        public void Pose()
        {
            if (Tank != null)
            {
                Tank.RearHand = Player.PointOfView != EPointOfView.FirstPerson ? Player.HandPosers[1] : null;
                Tank.Pose();
            }
        }
    }

    /// <summary>The tanks on someone's back, and the hose from there to the wand.</summary>
    internal sealed class WornTank
    {
        // From the upper spine: right, up and forward.
        private static readonly Vector3 Offset = new(0f, -0.12f, -0.05f);
        private static readonly Vector3 PreviewOffset = new(0f, 0.055f, -0.05f);

        // Next to the tanks with the muzzle down, in the space of the tanks.
        private static readonly Vector3 SlungWand = new(0.34f, 0.45f, -0.05f);

        // Among the bones of a hand: the palm, then three for each finger.
        private const int IndexFinger = 4;

        // How the game leaves a part in its slot.
        private static readonly Quaternion InSlot = Quaternion.Euler(90f, 0f, 0f);

        private readonly Transform _slot;
        private readonly Transform _tank;
        private readonly Transform _spine;
        private readonly Transform _waist;
        private readonly Transform _neck;
        private readonly Vector3 _offset;
        private readonly Renderer _restingHose;
        private readonly PlayerBody _body;
        private readonly Hose _hose;
        private Transform _slung;
        private Vector3 _slungShift;
        private Quaternion _slungTurn;

        /// <summary>Of whoever holds the wand, when seen from outside.</summary>
        public HandPoser RearHand;

        public Transform Model => _tank;

        private WornTank(Transform slot, Transform tank, Transform wandEnd, PlayerBody body, Transform spine, bool isHidden)
        {
            _slot = slot;
            _tank = tank;
            _body = body;
            _spine = spine;
            _waist = body.SkeletonRootJoint.transform.FindDeep("Base HumanSpine1");
            _neck = body.SkeletonRootJoint.transform.FindDeep("Base HumanNeck");
            _restingHose = tank.FindDeep("hose").GetComponent<Renderer>();
            _restingHose.forceRenderingOff = true;
            // The characters in the menus have no player, and a camera of their own.
            bool isPreview = body.GetComponentInParent<Player>() == null;
            _offset = isPreview ? PreviewOffset : Offset;
            if (!isHidden)
            {
                _hose = new Hose(tank.FindDeep("hose_start"), wandEnd, body.SkeletonRootJoint.transform, _restingHose, isPreview);
                Backpacks.Hide(body);
            }

            Place();
        }

        public bool IsValid => _tank != null && _slot != null && _spine != null && _tank.parent == _slot;

        /// <returns>Null when there are no tanks on the wand.</returns>
        public static WornTank Create(Transform weapon, PlayerBody body, bool isHidden)
        {
            Transform slot = weapon.FindDeep("mod_tank");
            Transform wandEnd = weapon.FindDeep("hose_end");
            // By name, as the character in the menu has none of the references a player has.
            Transform spine = body.SkeletonRootJoint != null ? body.SkeletonRootJoint.transform.FindDeep("Base HumanSpine3") : null;
            return spine != null && slot != null && wandEnd != null && slot.childCount > 0 && slot.GetChild(0).FindDeep("hose_start") != null
                ? new WornTank(slot, slot.GetChild(0), wandEnd, body, spine, isHidden)
                : null;
        }

        public void Sling(Transform model)
        {
            Transform weapon = model.FindDeep("weapon");
            _slungTurn = Quaternion.Inverse(Quaternion.Inverse(model.rotation) * weapon.rotation);
            _slungShift = SlungWand - _slungTurn * model.InverseTransformPoint(weapon.position);
            _slung = model;
            model.SetParent(_spine, false);
            Place();
        }

        /// <summary>Where a player's tanks are, even if there is no model to show them.</summary>
        public static void Locate(Player player, out Vector3 position, out Quaternion rotation)
        {
            Transform spine = player.PlayerBones.Spine3.Original;
            Locate(spine.position, spine.up, player.PlayerBones.Spine1.position, player.PlayerBones.Neck.position, Offset,
                out position, out rotation);
        }

        // Along the whole back, as the upper spine bends further forward than the rest.
        private static void Locate(Vector3 spine, Vector3 forward, Vector3 waist, Vector3 neck, Vector3 offset,
            out Vector3 position, out Quaternion rotation)
        {
            Vector3 up = (neck - waist).normalized;
            rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, up), up);
            position = spine + rotation * offset;
        }

        private void Place()
        {
            Locate(_spine.position, _spine.up, _waist.position, _neck.position, _offset, out Vector3 position, out Quaternion rotation);
            if (_slung != null)
            {
                _slung.SetPositionAndRotation(position + rotation * _slungShift, rotation * _slungTurn);
            }

            _tank.SetPositionAndRotation(position, rotation);
        }

        public void Pose()
        {
            if (!IsValid)
            {
                return;
            }

            Place();
            _hose?.Update();
            if (RearHand != null)
            {
                CloseHand(RearHand.Children);
            }
        }

        // The rear grip has no trigger, so the index finger bends like the middle one.
        private static void CloseHand(Il2CppReferenceArray<Transform> bones)
        {
            for (int i = IndexFinger; i < IndexFinger + 3; i++)
            {
                bones[i].localRotation = bones[i + 3].localRotation;
            }
        }

        /// <summary>The game reuses the models, so they have to go back the way they were.</summary>
        public void Release()
        {
            _hose?.Destroy();
            Backpacks.Show(_body);
            if (_restingHose != null)
            {
                _restingHose.forceRenderingOff = false;
            }

            if (_tank != null && _slot != null && _tank.parent == _slot)
            {
                _tank.SetLocalPositionAndRotation(Vector3.zero, InSlot);
            }
        }
    }

    /// <summary>Hidden while the tanks take up their place.</summary>
    internal static class Backpacks
    {
        private static readonly Dictionary<IntPtr, int> Wearers = new();

        public static void Hide(PlayerBody body)
        {
            Wearers[body.Pointer] = Wearers.GetValueOrDefault(body.Pointer) + 1;
            Refresh(body, Plugin.HideBackpack.Value);
        }

        public static void Show(PlayerBody body)
        {
            if (!Wearers.TryGetValue(body.Pointer, out int count))
            {
                return;
            }

            if (count > 1)
            {
                Wearers[body.Pointer] = count - 1;
                return;
            }

            Wearers.Remove(body.Pointer);
            if (body != null)
            {
                Refresh(body, false);
            }
        }

        public static void OnCreated(PlayerBody.SlotView view, PlayerBody body)
        {
            if (Wearers.ContainsKey(body.Pointer) && Plugin.HideBackpack.Value)
            {
                Refresh(view, true);
            }
        }

        public static void Refresh(PlayerBody.SlotView view, bool isHidden)
        {
            if (view._renderers == null)
            {
                return;
            }

            foreach (Renderer renderer in view._renderers)
            {
                if (renderer != null)
                {
                    renderer.forceRenderingOff = isHidden;
                }
            }
        }

        private static void Refresh(PlayerBody body, bool isHidden)
        {
            if (body.SlotViews != null && body.SlotViews.ContainsKey(EquipmentSlot.Backpack))
            {
                Refresh(body.SlotViews.GetByKey(EquipmentSlot.Backpack), isHidden);
            }
        }
    }

    /// <summary>A rope between the tanks and the wand that hangs, swings, and lies on the body and the ground.</summary>
    internal sealed class Hose
    {
        private const int Nodes = 22;
        private const int Rings = 43;
        private const int Sides = 9;
        private const float Length = 1.35f;
        private const float Radius = 0.015f;
        private const float FittedRadius = 0.0125f;
        private const float TextureLength = 0.4f;
        private const float MaxDistance = 40f;

        private const float Step = 1f / 90f;
        private const int MaxSteps = 4;
        private const int Iterations = 14;
        private const float Damping = 0.965f;
        private const float Gravity = 9.81f;

        // How much of the wearer's movement the hose makes along with them, so running does not leave it behind.
        private const float Carry = 0.85f;
        private const float TeleportDistance = 2f;

        private const float TorsoRadius = 0.16f;
        private const float ThighRadius = 0.09f;
        private const float GroundSearch = 2.5f;

        private readonly Transform _start;
        private readonly Transform _end;
        private readonly GameObject _look;
        private readonly (Transform From, Transform To, float Radius)[] _bones;
        private readonly bool _isPreview;
        private readonly GameObject _object;
        private readonly Mesh _mesh;
        private readonly MeshRenderer _renderer;

        private readonly Vector3[] _points = new Vector3[Nodes];
        private readonly Vector3[] _previous = new Vector3[Nodes];
        private readonly Vector3[] _centers = new Vector3[Rings];
        private readonly (Vector3 From, Vector3 To, float Radius)[] _body = new (Vector3, Vector3, float)[3];
        private readonly Il2CppStructArray<Vector3> _vertices = new(Rings * (Sides + 1));
        private readonly Il2CppStructArray<Vector3> _normals = new(Rings * (Sides + 1));
        private readonly Il2CppStructArray<Vector4> _tangents = new(Rings * (Sides + 1));

        private Vector3 _lastMiddle;
        private float _time;
        private float _ground;
        private bool _isLaidOut;

        public Hose(Transform start, Transform end, Transform skeleton, Renderer look, bool isPreview)
        {
            _start = start;
            _end = end;
            _look = look.gameObject;
            _bones = new[]
            {
                (skeleton.FindDeep("Base HumanPelvis"), skeleton.FindDeep("Base HumanRibcage"), TorsoRadius),
                (skeleton.FindDeep("Base HumanLThigh1"), skeleton.FindDeep("Base HumanLThigh2"), ThighRadius),
                (skeleton.FindDeep("Base HumanRThigh1"), skeleton.FindDeep("Base HumanRThigh2"), ThighRadius)
            };
            _isPreview = isPreview;
            _object = new GameObject("Flamethrower hose");
            // The characters in the menus stay while the map loads.
            Object.DontDestroyOnLoad(_object);
            _mesh = CreateMesh();
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = look.sharedMaterial;
            _renderer.shadowCastingMode = ShadowCastingMode.On;
        }

        public void Destroy()
        {
            if (_object != null)
            {
                Object.Destroy(_object);
                Object.Destroy(_mesh);
            }
        }

        public void Update()
        {
            if (_object == null || _start == null || _end == null)
            {
                return;
            }

            Vector3 from = _start.position, to = _end.position;
            Camera camera = Camera.main;
            bool isNear = _isPreview || camera == null || (camera.transform.position - from).sqrMagnitude < MaxDistance * MaxDistance;
            _renderer.enabled = isNear;
            if (!isNear)
            {
                _isLaidOut = false;
                return;
            }

            // The menus set theirs after the weapon is there.
            _object.layer = _look.layer;

            // Pulled tight it gives a little, rather than coming off.
            float length = Mathf.Max(Length, Vector3.Distance(from, to) * 1.03f);
            Vector3 middle = (from + to) / 2f;
            Vector3 moved = middle - _lastMiddle;
            if (!_isLaidOut || moved.sqrMagnitude > TeleportDistance * TeleportDistance)
            {
                LayOut(from, to, length);
                _time = Step * MaxSteps;
            }
            else
            {
                for (int i = 0; i < Nodes; i++)
                {
                    _points[i] += moved * Carry;
                    _previous[i] += moved * Carry;
                }

                _time = Mathf.Min(_time + Time.deltaTime, Step * MaxSteps);
            }

            _lastMiddle = middle;
            FindBody();
            _ground = !_isPreview && Physics.Raycast(middle, Vector3.down, out RaycastHit hit, GroundSearch, LayersMaskController.HighPolyWithTerrainMask)
                ? hit.point.y + Radius
                : float.NegativeInfinity;

            float segment = length / (Nodes - 1);
            for (; _time >= Step; _time -= Step)
            {
                Simulate(from, to, segment);
            }

            Pin(from, to, segment);
            Draw(from);
        }

        private void LayOut(Vector3 from, Vector3 to, float length)
        {
            _isLaidOut = true;
            float sag = Mathf.Sqrt(Mathf.Max(0f, length * length - (to - from).sqrMagnitude)) / 2f;
            for (int i = 0; i < Nodes; i++)
            {
                float share = i / (Nodes - 1f);
                _points[i] = Vector3.Lerp(from, to, share) + Vector3.down * (Mathf.Sin(share * Mathf.PI) * sag);
                _previous[i] = _points[i];
            }
        }

        private void FindBody()
        {
            for (int i = 0; i < _bones.Length; i++)
            {
                (Transform from, Transform to, float radius) = _bones[i];
                _body[i] = (from.position, to.position, radius);
            }
        }

        private void Simulate(Vector3 from, Vector3 to, float segment)
        {
            for (int i = 0; i < Nodes; i++)
            {
                Vector3 point = _points[i];
                _points[i] = point + (point - _previous[i]) * Damping + Vector3.down * (Gravity * Step * Step);
                _previous[i] = point;
            }

            for (int pass = 0; pass < Iterations; pass++)
            {
                Pin(from, to, segment);
                for (int i = 0; i < Nodes - 1; i++)
                {
                    Pull(i, i + 1, segment, 1f);
                }

                // It is a thick hose and does not fold.
                for (int i = 0; i < Nodes - 2; i++)
                {
                    if ((_points[i + 2] - _points[i]).sqrMagnitude < segment * segment * 3.4f)
                    {
                        Pull(i, i + 2, segment * 1.85f, 0.3f);
                    }
                }
            }

            for (int i = 2; i < Nodes - 2; i++)
            {
                Collide(i);
            }
        }

        // Two nodes at each end, so it leaves the fittings straight.
        private void Pin(Vector3 from, Vector3 to, float segment)
        {
            _points[0] = from;
            _points[1] = from + _start.forward * segment;
            _points[Nodes - 1] = to;
            // Your own view squashes the wand, and the fitting's direction with it.
            _points[Nodes - 2] = to + _end.parent.TransformVector(_end.localRotation * Vector3.forward).normalized * segment;
        }

        private void Pull(int a, int b, float distance, float strength)
        {
            Vector3 between = _points[b] - _points[a];
            float length = between.magnitude;
            if (length < 1e-5f)
            {
                return;
            }

            bool isFixedA = a < 2, isFixedB = b >= Nodes - 2;
            Vector3 change = between * ((length - distance) / length * strength * (isFixedA || isFixedB ? 1f : 0.5f));
            if (!isFixedA)
            {
                _points[a] += change;
            }

            if (!isFixedB)
            {
                _points[b] -= change;
            }
        }

        private void Collide(int node)
        {
            Vector3 point = _points[node];
            bool isTouching = false;
            foreach ((Vector3 from, Vector3 to, float radius) in _body)
            {
                Vector3 away = point - Geometry.ClosestOnSegment(from, to, point);
                float distance = away.magnitude;
                if (distance < radius + Radius && distance > 1e-4f)
                {
                    point += away * ((radius + Radius - distance) / distance);
                    isTouching = true;
                }
            }

            if (point.y < _ground)
            {
                point.y = _ground;
                isTouching = true;
            }

            _points[node] = point;
            if (isTouching)
            {
                _previous[node] = Vector3.Lerp(_previous[node], point, 0.4f);
            }
        }

        private void Draw(Vector3 origin)
        {
            for (int i = 0; i < Rings; i++)
            {
                float along = i * (Nodes - 1f) / (Rings - 1f);
                int node = Mathf.Min((int)along, Nodes - 2);
                _centers[i] = GetPoint(node, along - node) - origin;
            }

            Vector3 side = _start.up;
            var bounds = new Bounds(Vector3.zero, Vector3.zero);
            for (int i = 0; i < Rings; i++)
            {
                Vector3 forward = (_centers[Mathf.Min(i + 1, Rings - 1)] - _centers[Mathf.Max(i - 1, 0)]).normalized;
                // Carried along from ring to ring, so the hose does not twist.
                side = Vector3.ProjectOnPlane(side, forward).normalized;
                Vector3 up = Vector3.Cross(forward, side);
                var tangent = new Vector4(forward.x, forward.y, forward.z, -1f);
                bounds.Encapsulate(_centers[i]);
                float radius = i < Rings - 2 ? Radius : FittedRadius;
                for (int j = 0; j <= Sides; j++)
                {
                    float angle = j * Mathf.PI * 2f / Sides;
                    Vector3 normal = side * Mathf.Cos(angle) + up * Mathf.Sin(angle);
                    int vertex = i * (Sides + 1) + j;
                    _vertices[vertex] = _centers[i] + normal * radius;
                    _normals[vertex] = normal;
                    _tangents[vertex] = tangent;
                }
            }

            bounds.Expand(Radius * 4f);
            _object.transform.position = origin;
            _mesh.vertices = _vertices;
            _mesh.normals = _normals;
            _mesh.tangents = _tangents;
            _mesh.bounds = bounds;
        }

        // Straight inside the fittings at both ends, and curved in between.
        private Vector3 GetPoint(int node, float share)
        {
            Vector3 from = _points[node], to = _points[node + 1];
            if (node == 0 || node == Nodes - 2)
            {
                return Vector3.Lerp(from, to, share);
            }

            Vector3 before = node == 1 ? to - (from - _points[0]) * 2f : _points[node - 1];
            Vector3 after = node == Nodes - 3 ? from + (_points[Nodes - 1] - to) * 2f : _points[node + 2];
            return Geometry.CatmullRom(before, from, to, after, share);
        }

        private Mesh CreateMesh()
        {
            var uv = new Il2CppStructArray<Vector2>(_vertices.Length);
            var triangles = new Il2CppStructArray<int>((Rings - 1) * Sides * 6);
            int next = 0;
            for (int i = 0; i < Rings; i++)
            {
                for (int j = 0; j <= Sides; j++)
                {
                    int vertex = i * (Sides + 1) + j;
                    uv[vertex] = new Vector2(i * Length / (Rings - 1) / TextureLength, (float)j / Sides);
                    if (i == Rings - 1 || j == Sides)
                    {
                        continue;
                    }

                    int above = vertex + Sides + 1;
                    foreach (int corner in new[] { vertex, vertex + 1, above, above, vertex + 1, above + 1 })
                    {
                        triangles[next++] = corner;
                    }
                }
            }

            var mesh = new Mesh { name = "Flamethrower hose" };
            mesh.MarkDynamic();
            mesh.vertices = _vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            return mesh;
        }
    }

    internal static class Geometry
    {
        public static Vector3 ClosestOnSegment(Vector3 from, Vector3 to, Vector3 point)
        {
            Vector3 along = to - from;
            float length = along.sqrMagnitude;
            return length < 1e-6f ? from : from + along * Mathf.Clamp01(Vector3.Dot(point - from, along) / length);
        }

        /// <summary>The shortest distance between two lines with ends.</summary>
        public static float GetDistance(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1) => GetDistance(a0, a1, b0, b1, out _);

        /// <param name="share">How far along the first line that is, from 0 to 1.</param>
        public static float GetDistance(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, out float share)
        {
            Vector3 a = a1 - a0, b = b1 - b0, between = a0 - b0;
            float aa = a.sqrMagnitude, bb = b.sqrMagnitude, ab = Vector3.Dot(a, b);
            float divisor = aa * bb - ab * ab;
            share = divisor > 1e-6f
                ? Mathf.Clamp01((ab * Vector3.Dot(b, between) - bb * Vector3.Dot(a, between)) / divisor)
                : 0f;
            Vector3 onB = ClosestOnSegment(b0, b1, a0 + a * share);
            Vector3 onA = ClosestOnSegment(a0, a1, onB);
            share = aa > 1e-6f ? Vector3.Distance(a0, onA) / Mathf.Sqrt(aa) : 0f;
            return Vector3.Distance(onA, onB);
        }

        public static Vector3 CatmullRom(Vector3 before, Vector3 from, Vector3 to, Vector3 after, float t)
        {
            return from + (to - before) * (0.5f * t) +
                   (before * 2f - from * 5f + to * 4f - after) * (0.5f * t * t) +
                   (from * 3f - before - to * 3f + after) * (0.5f * t * t * t);
        }
    }
}
