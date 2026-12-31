using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Comfort.Common;
using EFT;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Flamethrower.Client
{
    internal static class FlameSounds
    {
        private static readonly Dictionary<string, AudioClip> Clips = new();

        /// <summary>The game resets the audio before every raid, which silences clips made in code.</summary>
        public static void Enable() => AudioSettings.add_OnAudioConfigurationChanged(new Action<bool>(_ => Forget()));

        private static void Forget()
        {
            foreach (AudioClip clip in Clips.Values)
            {
                if (clip != null)
                {
                    Object.Destroy(clip);
                }
            }

            Clips.Clear();
        }

        public static BetterSource Play(string name, Transform at, int range, bool isLooped = false,
            BetterAudio.AudioSourceGroupType group = BetterAudio.AudioSourceGroupType.Gunshots)
        {
            try
            {
                if (at == null || !Singleton<BetterAudio>.Instantiated)
                {
                    return null;
                }

                PlayOptions options = PlayOptions.Default;
                options.volume = Plugin.Volume.Value;
                options.isLooped = isLooped;
                BetterSource source = Singleton<BetterAudio>.Instance.PlayAtPoint(at.position, GetClip(name),
                    group, range, ref options);
                if (source != null)
                {
                    source.SetBaseVolume(options.volume);
                    source.UpdateSourceVolume();
                    source.StartTrackingPosition(at);
                }

                return source;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not play {name}: {ex.Message}");
                return null;
            }
        }

        private static AudioClip GetClip(string name)
        {
            if (Clips.TryGetValue(name, out AudioClip clip) && clip != null)
            {
                return clip;
            }

            using var reader = new BinaryReader(typeof(FlameSounds).Assembly.GetManifestResourceStream(name + ".wav"));
            reader.ReadBytes(12);
            int channels = 1, rate = 48000;
            while (true)
            {
                string chunk = Encoding.ASCII.GetString(reader.ReadBytes(4));
                byte[] data = reader.ReadBytes(reader.ReadInt32());
                if (chunk == "fmt ")
                {
                    channels = BitConverter.ToInt16(data, 2);
                    rate = BitConverter.ToInt32(data, 4);
                }
                else if (chunk == "data")
                {
                    var samples = new float[data.Length / 2];
                    for (int i = 0; i < samples.Length; i++)
                    {
                        samples[i] = BitConverter.ToInt16(data, i * 2) / 32768f;
                    }

                    clip = AudioClip.Create("Flamethrower_" + name, samples.Length / channels, channels, rate, false);
                    clip.SetData(samples, 0);
                    clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    return Clips[name] = clip;
                }
            }
        }

        /// <summary>A sound that goes on until it is stopped.</summary>
        internal sealed class Loop
        {
            private readonly string _name;
            private readonly int _range;
            private readonly BetterAudio.AudioSourceGroupType _group;
            private BetterSource _source;

            public Loop(string name, int range, BetterAudio.AudioSourceGroupType group = BetterAudio.AudioSourceGroupType.Gunshots)
            {
                _name = name;
                _range = range;
                _group = group;
            }

            public void Start(Transform at, float fade)
            {
                Stop();
                _source = Play(_name, at, _range, true, _group);
                if (_source != null)
                {
                    _source.VolumeFadeIn(fade);
                }
            }

            public void SetPitch(float pitch)
            {
                if (_source != null)
                {
                    _source.SetPitch(pitch);
                }
            }

            public void Stop()
            {
                if (_source != null)
                {
                    _source.StopTrackingPosition();
                    _source.Release(0.12f);
                }

                _source = null;
            }
        }
    }

    /// <summary>Gas rushing into the tanks of whoever is refuelling, rising in pitch as they fill up.</summary>
    public sealed class RefuelSound
    {
        private const int Range = 15;
        private const float LoopStart = 0.55f;
        private const float StartLength = 0.7f;
        private const float Patience = 2f;

        private static readonly Dictionary<IntPtr, RefuelSound> Playing = new();
        private static readonly List<IntPtr> Finished = new();

        private readonly FlameSounds.Loop _loop = new("refuel_loop", Range, BetterAudio.AudioSourceGroupType.Weaponry);
        private readonly Player _player;
        private readonly Transform _tank;
        private readonly BetterSource _start;
        private readonly float _since = Time.time;
        private bool _isLooping;

        private RefuelSound(Player player, Transform tank)
        {
            _player = player;
            _tank = tank;
            _start = Play("refuel_start");
        }

        /// <summary>You or someone else started, finished or gave up.</summary>
        public static void Set(Player player, bool isRefueling)
        {
            if (player == null || Plugin.IsHeadless)
            {
                return;
            }

            if (Playing.Remove(player.Pointer, out RefuelSound old))
            {
                old.Stop();
                old.Play("refuel_end");
            }

            if (isRefueling && TankRig.GetHeld(player)?.Tank is { IsValid: true } tank)
            {
                Playing[player.Pointer] = new RefuelSound(player, tank.Model);
            }
        }

        internal static void UpdateAll()
        {
            float seconds = FlameSettings.Current.Fuel.RefuelSeconds;
            foreach ((IntPtr key, RefuelSound sound) in Playing)
            {
                float time = Time.time - sound._since;
                // Someone who left the raid never says that they stopped.
                if (sound._player == null || sound._tank == null || !sound._player.HealthController.IsAlive || time > seconds + Patience)
                {
                    sound.Stop();
                    Finished.Add(key);
                    continue;
                }

                if (!sound._isLooping && time > LoopStart)
                {
                    sound._isLooping = true;
                    sound._loop.Start(sound._tank, 0.2f);
                }

                sound._loop.SetPitch(Mathf.Lerp(0.92f, 1.18f, time / Mathf.Max(seconds, 0.01f)));
            }

            foreach (IntPtr key in Finished)
            {
                Playing.Remove(key);
            }

            Finished.Clear();
        }

        internal static void Clear()
        {
            foreach (RefuelSound sound in Playing.Values)
            {
                sound.Stop();
            }

            Playing.Clear();
        }

        private void Stop()
        {
            _loop.Stop();
            // Later on the game may already use the source for something else.
            if (_start != null && Time.time < _since + StartLength)
            {
                _start.VolumeFadeOut(0.08f);
            }
        }

        private BetterSource Play(string name) => FlameSounds.Play(name, _tank, Range, group: BetterAudio.AudioSourceGroupType.Weaponry);
    }
}
