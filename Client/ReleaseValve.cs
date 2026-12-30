using System.Collections.Generic;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Flamethrower.Client
{
    /// <summary>The knob at the hose. Opened by hand the first time a flamethrower is drawn, like chambering a gun.</summary>
    internal sealed class ReleaseValve
    {
        // Seconds since it was drawn, and from there on until the knob is held, turned, and the hand is back.
        private const float Begin = 0.45f;
        private const float Shown = 0.32f;
        private const float Gripped = 0.38f;
        private const float TurnStart = 0.44f;
        private const float SoundStart = 0.48f; // It hisses 0.1 s later.
        private const float TurnEnd = 0.72f;
        private const float Released = 0.78f;
        private const float End = 1.25f;
        private const float PutAwaySeconds = 0.2f;

        // The hand on the knob, in degrees around it. Counterclockwise opens it, and the fingers do half of the turn.
        private const float FirstAngle = 14f;
        private const float LastAngle = -22f;
        private const float KnobTurn = 2.2f;

        // Where the wand is while that happens: right, up and forward, then degrees up, right and rolled.
        private static readonly Vector3 ShownShift = new(-0.17f, 0f, 0.43f);
        private static readonly Vector3 ShownTurn = new(-17f, -34f, 10f);
        private static readonly Vector3 HipShift = new(-0.1f, 0.08f, 0.37f);
        private static readonly Vector3 HipTurn = new(-16f, -35f, 0f);

        // The rear grip, in the space of the wand. The right hand stays there.
        private static readonly Vector3 Pivot = new(0.008f, -0.17f, -0.08f);

        // Between the tips of thumb and index finger, from the palm.
        private static readonly Vector3 Pinch = new(-0.1178f, -0.085f, 0.0178f);
        private const float KnobHeight = 0.036f;
        private const float Clearance = 0.045f;

        // From above, with the fingers to the right and the wrist a little lower.
        private static readonly Quaternion Palm = Quaternion.AngleAxis(-25f, Vector3.up) * Quaternion.LookRotation(Vector3.up, Vector3.forward);

        private static readonly Quaternion Thumb = new(0.6246f, 0.1156f, 0.3558f, 0.6855f);

        // How far each joint bends, from the second of the thumb to the last of the little finger.
        private static readonly float[] Bends = { 10f, 2f, 47f, 57f, 20f, 42f, 52f, 30f, 48f, 58f, 34f, 52f, 60f, 36f };

        private static readonly HashSet<string> Opened = new();

        private readonly string _id;
        private readonly float _start;
        private readonly Transform _knob;
        private readonly GripPose _grip;
        private readonly Vector3 _gripPosition;
        private readonly Quaternion _gripRotation;
        private readonly Quaternion[] _gripFingers;
        private float _time = -1f;
        private float _presence = 1f;
        private bool _isHeard;
        private bool _isDone;

        private ReleaseValve(Item item, Transform knob, GripPose grip, float drawn)
        {
            _id = item.Id.ToString();
            _start = drawn + Begin;
            _knob = knob;
            _grip = grip;
            _gripPosition = grip.transform.localPosition;
            _gripRotation = grip.transform.localRotation;
            _gripFingers = grip.Fingers;
            _isDone = Opened.Contains(_id);
            if (_isDone)
            {
                Turn(LastAngle);
            }
        }

        public bool IsOpen => Opened.Contains(_id);

        /// <returns>Null when the model has no knob.</returns>
        public static ReleaseValve Create(Item item, Transform wand, float drawn)
        {
            return wand != null && wand.FindDeep("valve") is { } knob && wand.GetComponentInChildren<GripPose>() is { } grip && grip.IsCached
                ? new ReleaseValve(item, knob, grip, drawn)
                : null;
        }

        public static void Clear() => Opened.Clear();

        /// <summary>The game reuses the models, so they have to go back the way they were.</summary>
        public void Release()
        {
            if (_knob != null && _grip != null)
            {
                MoveHand(0f, 0f);
                _knob.localRotation = Quaternion.identity;
            }
        }

        /// <summary>Moves the left hand and the wand. The arms are posed after this.</summary>
        /// <param name="isPutAway">Before the knob is open it has to be done again.</param>
        public void Pose(Transform root, Transform wand, bool isFirstPerson, bool isPutAway)
        {
            if (_isDone)
            {
                return;
            }

            if (isPutAway)
            {
                _presence = Mathf.MoveTowards(_presence, 0f, Time.deltaTime / PutAwaySeconds);
            }
            else
            {
                _time = Time.time - _start;
            }

            float time = _time;
            if (time >= SoundStart && !_isHeard)
            {
                _isHeard = true;
                FlameSounds.Play("valve_open", _knob, 15, group: BetterAudio.AudioSourceGroupType.Weaponry);
            }

            if (time >= TurnEnd)
            {
                Opened.Add(_id);
            }

            _isDone = time >= End;
            float hand = (Ease(time, 0.06f, Gripped) - Ease(time, Released, End)) * _presence;
            float angle = Mathf.Lerp(FirstAngle, LastAngle, Ease(time, TurnStart, TurnEnd));
            MoveHand(hand, angle);
            Turn(angle);

            float shown = (Ease(time, 0f, Shown) - Ease(time, Released, End)) * _presence;
            if (shown > 0f)
            {
                Quaternion view = Quaternion.LookRotation(-wand.up, wand.forward);
                Quaternion turn = view * Quaternion.Euler((isFirstPerson ? ShownTurn : HipTurn) * shown) * Quaternion.Inverse(view);
                Vector3 pivot = wand.TransformPoint(Pivot);
                Vector3 shift = view * ((isFirstPerson ? ShownShift : HipShift) * shown);
                root.SetPositionAndRotation(pivot + turn * (root.position - pivot) + shift, turn * root.rotation);
            }
        }

        private void MoveHand(float share, float angle)
        {
            Quaternion around = Quaternion.AngleAxis(angle, Vector3.forward);
            Quaternion rotation = around * Palm;
            // Your own view squashes the wand, but not the hand.
            Transform wand = _knob.parent;
            Vector3 toPalm = wand.InverseTransformVector(wand.rotation * (Vector3.forward * KnobHeight - rotation * Pinch));
            Vector3 position = _knob.localPosition + toPalm;
            // Over the wand rather than through it.
            Vector3 lift = Vector3.forward * (Mathf.Sin(share * Mathf.PI) * Clearance);
            _grip.transform.localPosition = Vector3.Lerp(_gripPosition, position, share) + lift;
            _grip.transform.localRotation = Quaternion.Slerp(_gripRotation, rotation, share);

            Il2CppStructArray<Quaternion> fingers = _grip.Fingers;
            fingers[1] = Quaternion.Slerp(_gripFingers[1], Thumb, share);
            for (int i = 0; i < Bends.Length; i++)
            {
                fingers[i + 2] = Quaternion.Slerp(_gripFingers[i + 2], Quaternion.Euler(0f, 0f, Bends[i]), share);
            }
        }

        private void Turn(float angle) => _knob.localRotation = Quaternion.AngleAxis((angle - FirstAngle) * KnobTurn, Vector3.forward);

        private static float Ease(float time, float from, float to) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, time));
    }
}
