using System;
using System.IO;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace Flamethrower.Client
{
    /// <summary>
    /// Draws everything that burns. The game is built without most of what Unity's own particle systems can do,
    /// so these are moved here and drawn as one mesh for each material.
    /// </summary>
    internal static class FlameParticles
    {
        private const float SmokeChance = 0.3f;
        private const float GlowChance = 0.4f;

        private static readonly Color Near = new(1f, 0.8f, 0.55f, 0.6f);
        private static readonly Color Far = new(1f, 0.72f, 0.45f, 0.8f);
        private static readonly Color Glow = new(1f, 0.3f, 0.07f, 0.16f);
        private static readonly Color Hot = new(1f, 0.5f, 0.16f, 0.3f);
        private static readonly Color Soot = new(0.07f, 0.06f, 0.055f, 0.3f);

        private const string Additive = "Legacy Shaders/Particles/Additive";
        private const string Blended = "Legacy Shaders/Particles/Alpha Blended";

        // The body of the flames covers what is behind it, or a long stream would add up to plain white.
        private static readonly ParticleMesh Body = new(Blended, 3000, 3005, 1.1f);
        private static readonly ParticleMesh Light = new(Additive, 2000, 3010, 0.5f);
        private static readonly ParticleMesh Smoke = new(Blended, 300, 3000, 0.5f);

        /// <param name="share">How far along the stream it is: from 0 at the muzzle to 1 at the end.</param>
        /// <param name="stretch">See <see cref="ParticleMesh.Emit"/>.</param>
        public static void EmitFire(Vector3 position, Vector3 velocity, float size, float seconds, float share, float stretch = 0f)
        {
            Body.Emit(position, velocity, size, seconds, Color.Lerp(Near, Far, share), stretch);
            if (Random.value < GlowChance)
            {
                Light.Emit(position, velocity, size * 1.3f, seconds, Glow, stretch);
            }
        }

        /// <summary>The bright streaks in the first few metres.</summary>
        public static void EmitJet(Vector3 position, Vector3 velocity, float size)
        {
            Light.Emit(position, velocity, size, Random.Range(0.05f, 0.09f), Hot, 1f / 14f);
        }

        public static void EmitPilot(Vector3 muzzle, Vector3 direction)
        {
            Body.Emit(muzzle + direction * 0.06f, direction * 2.5f + Random.insideUnitSphere * 0.4f,
                Random.Range(0.1f, 0.18f), 0.09f, Near);
        }

        public static void EmitBall(Vector3 position, Vector3 velocity, float share)
        {
            Vector3 drift = velocity * 0.12f + Vector3.up * 1.3f;
            float size = Mathf.Lerp(1.2f, 4.2f, share);
            Body.Emit(position + Random.insideUnitSphere * (size * 0.3f), drift + Random.insideUnitSphere * 1.6f,
                size * Random.Range(0.6f, 1.15f), Random.Range(0.55f, 1.05f), Far);
            Light.Emit(position + Random.insideUnitSphere * (size * 0.3f), drift + Random.insideUnitSphere * 1.6f,
                size * Random.Range(0.8f, 1.3f), Random.Range(0.4f, 0.8f), Glow);

            if (Plugin.Smoke.Value && Random.value < SmokeChance)
            {
                Smoke.Emit(position + Vector3.up * (size * 0.25f), drift + Vector3.up * 0.9f + Random.insideUnitSphere * 0.5f,
                    size * Random.Range(0.9f, 1.4f), Random.Range(1.8f, 3.2f), Soot);
            }
        }

        public static void Draw(Camera camera)
        {
            Body.Draw(camera);
            Light.Draw(camera);
            Smoke.Draw(camera);
        }

        public static void Clear()
        {
            Body.Clear();
            Light.Clear();
            Smoke.Clear();
        }
    }

    /// <summary>Particles that face the camera and play a sheet of frames over their life.</summary>
    internal sealed class ParticleMesh
    {
        private const int SheetSize = 8;
        private const float FadeIn = 0.12f;
        private const float FadeOut = 0.6f;

        // Closer than this to your eyes they would only be in the way.
        private const float NearFade = 1.6f;

        private static Texture2D _sheet;

        private readonly string _shader;
        private readonly int _queue;
        private readonly float _brightness;
        private readonly Particle[] _particles;
        private readonly int _capacity;
        private int _count;
        private int _drawn;

        private GameObject _object;
        private Mesh _mesh;
        private Material _material;
        private MeshRenderer _renderer;
        private Il2CppStructArray<Vector3> _vertices;
        private Il2CppStructArray<Vector2> _uv;
        private Il2CppStructArray<Color32> _colors;

        public ParticleMesh(string shader, int capacity, int queue, float brightness)
        {
            _brightness = brightness;
            _shader = shader;
            _capacity = capacity;
            _queue = queue;
            _particles = new Particle[capacity];
        }

        private struct Particle
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public Color Color;
            public float Size;
            public float Age;
            public float Life;
            public float Angle;
            public float Stretch;
        }

        /// <param name="stretch">Seconds of movement it is drawn out over. 0 for a puff that is as wide as it is long.</param>
        public void Emit(Vector3 position, Vector3 velocity, float size, float seconds, Color color, float stretch = 0f)
        {
            if (_count < _capacity)
            {
                _particles[_count++] = new Particle
                {
                    Position = position, Velocity = velocity, Size = size, Life = seconds, Color = color, Stretch = stretch,
                    Angle = Random.Range(0f, Mathf.PI * 2f)
                };
            }
        }

        public void Draw(Camera camera)
        {
            if (_count == 0 && _drawn == 0)
            {
                return;
            }

            if (_object == null)
            {
                Create();
            }

            Vector3 eye = camera.transform.position, right = camera.transform.right, up = camera.transform.up;
            var bounds = new Bounds(_count > 0 ? _particles[0].Position : Vector3.zero, Vector3.zero);
            float seconds = Time.deltaTime;
            for (int i = 0; i < _count; i++)
            {
                ref Particle particle = ref _particles[i];
                particle.Age += seconds;
                if (particle.Age >= particle.Life)
                {
                    particle = _particles[--_count];
                    i--;
                    continue;
                }

                particle.Position += particle.Velocity * seconds;
                bounds.Encapsulate(particle.Position);
                Write(i, particle, eye, right, up);
            }

            for (int i = _count * 4; i < _drawn * 4; i++)
            {
                _vertices[i] = Vector3.zero;
            }

            _drawn = _count;
            _renderer.enabled = _count > 0;
            bounds.Expand(12f);
            _mesh.vertices = _vertices;
            _mesh.uv = _uv;
            _mesh.colors32 = _colors;
            _mesh.bounds = bounds;
        }

        public void Clear()
        {
            _count = _drawn = 0;
            if (_object != null)
            {
                Object.Destroy(_object);
                Object.Destroy(_mesh);
                Object.Destroy(_material);
            }
        }

        private void Write(int index, in Particle particle, Vector3 eye, Vector3 right, Vector3 up)
        {
            float age = particle.Age / particle.Life;
            float half = particle.Size * Mathf.Lerp(0.33f, 0.58f, age);
            Vector3 x, y;
            if (particle.Stretch > 0f)
            {
                Vector3 length = particle.Velocity * (particle.Stretch / 2f);
                y = length + length.normalized * half;
                x = Vector3.Cross(particle.Position - eye, y).normalized * half;
            }
            else
            {
                float cos = Mathf.Cos(particle.Angle) * half, sin = Mathf.Sin(particle.Angle) * half;
                x = right * cos + up * sin;
                y = up * cos - right * sin;
            }

            int vertex = index * 4;
            _vertices[vertex] = particle.Position - x - y;
            _vertices[vertex + 1] = particle.Position - x + y;
            _vertices[vertex + 2] = particle.Position + x + y;
            _vertices[vertex + 3] = particle.Position + x - y;

            // The sheet starts at the top.
            int frame = Mathf.Min((int)(age * SheetSize * SheetSize), SheetSize * SheetSize - 1);
            float left = frame % SheetSize / (float)SheetSize, bottom = 1f - (frame / SheetSize + 1) / (float)SheetSize;
            const float size = 1f / SheetSize;
            _uv[vertex] = new Vector2(left, bottom);
            _uv[vertex + 1] = new Vector2(left, bottom + size);
            _uv[vertex + 2] = new Vector2(left + size, bottom + size);
            _uv[vertex + 3] = new Vector2(left + size, bottom);

            Color color = particle.Color;
            color.a *= Mathf.Clamp01(age / FadeIn) * Mathf.Clamp01((1f - age) / (1f - FadeOut)) *
                       Mathf.Clamp01((particle.Position - eye).magnitude / NearFade);
            Color32 packed = color;
            for (int i = 0; i < 4; i++)
            {
                _colors[vertex + i] = packed;
            }
        }

        private void Create()
        {
            _vertices = new Il2CppStructArray<Vector3>(_capacity * 4);
            _uv = new Il2CppStructArray<Vector2>(_capacity * 4);
            _colors = new Il2CppStructArray<Color32>(_capacity * 4);
            var triangles = new Il2CppStructArray<int>(_capacity * 6);
            for (int i = 0; i < _capacity; i++)
            {
                int vertex = i * 4, next = i * 6;
                triangles[next] = triangles[next + 3] = vertex;
                triangles[next + 1] = vertex + 1;
                triangles[next + 2] = triangles[next + 4] = vertex + 2;
                triangles[next + 5] = vertex + 3;
            }

            _mesh = new Mesh { name = "Flamethrower flames", indexFormat = IndexFormat.UInt32 };
            _mesh.MarkDynamic();
            _mesh.vertices = _vertices;
            _mesh.triangles = triangles;

            _material = CreateMaterial();
            _object = new GameObject("Flamethrower flames");
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
        }

        private Material CreateMaterial()
        {
            Shader shader = Shader.Find(_shader);
            if (shader == null)
            {
                Plugin.Log.LogError($"The game has no shader called {_shader}, flames will look wrong");
                shader = Shader.Find("Sprites/Default");
            }

            if (_sheet == null)
            {
                _sheet = FlameAssets.LoadTexture("flames.png", true);
            }

            var material = new Material(shader) { mainTexture = _sheet, renderQueue = _queue };
            material.SetColor("_TintColor", new Color(_brightness, _brightness, _brightness, 0.5f));
            return material;
        }
    }

    internal static class FlameAssets
    {
        public static Texture2D LoadTexture(string name, bool hasMipmaps)
        {
            using Stream stream = typeof(FlameAssets).Assembly.GetManifestResourceStream(name);
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, hasMipmaps)
            {
                wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            texture.LoadImage(new Il2CppStructArray<byte>(data), true);
            return texture;
        }
    }
}
