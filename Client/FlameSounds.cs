using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Comfort.Common;
using UnityEngine;

namespace Flamethrower.Client
{
    internal static class FlameSounds
    {
        private static readonly Dictionary<string, AudioClip> Clips = new();

        public static BetterSource Play(string name, Transform at, int range, bool isLooped = false)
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
                    BetterAudio.AudioSourceGroupType.Gunshots, range, ref options);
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
            private BetterSource _source;

            public Loop(string name, int range)
            {
                _name = name;
                _range = range;
            }

            public void Start(Transform at, float fade)
            {
                Stop();
                _source = Play(_name, at, _range, true);
                if (_source != null)
                {
                    _source.VolumeFadeIn(fade);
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
}
