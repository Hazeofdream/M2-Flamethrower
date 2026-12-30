using System;
using EFT.UI;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Flamethrower.Client
{
    /// <summary>Fuel and heat, in the bottom-right corner.</summary>
    internal static class FlameHud
    {
        private const float Width = 250f;
        private const float BarHeight = 7f;
        private const float BlinkSeconds = 1.2f;
        private const float LowFuel = 0.2f;

        private static readonly Color Neutral = new(0.85f, 0.83f, 0.78f);
        private static readonly Color Cold = new(1f, 1f, 1f, 0.85f);
        private static readonly Color Hot = new(0.95f, 0.18f, 0.1f);
        private static readonly Color Yellow = new(1f, 0.85f, 0.1f);
        private static readonly Color Low = new(0.9f, 0.33f, 0.27f);

        private static RectTransform _root;
        private static Image _icon;
        private static Image _heat;
        private static Image _bar;
        private static TextMeshProUGUI _label;
        private static string _written;

        public static void Hide()
        {
            if (_root != null)
            {
                _root.gameObject.SetActive(false);
            }
        }

        public static void Show(float fuel)
        {
            if (_root == null && !Create())
            {
                return;
            }

            _root.gameObject.SetActive(true);
            Vector2 offset = Plugin.HudOffset.Value;
            _root.anchoredPosition = new Vector2(-offset.x, offset.y);
            _root.localScale = Vector3.one * Plugin.HudScale.Value;
            ShowHeat();

            float capacity = Mathf.Max(FlameSettings.Current.Fuel.TankCapacity, 1f);
            float share = Mathf.Clamp01(Operator.IsRefueling ? Operator.RefuelProgress : fuel / capacity);
            _bar.rectTransform.sizeDelta = new Vector2(Width * share, BarHeight);
            _bar.color = Operator.IsRefueling ? Yellow : share < LowFuel ? Low : Neutral;
            Write(Operator.IsRefueling ? "REFUELING" : $"FUEL  {Mathf.CeilToInt(fuel)} / {capacity:0}",
                share < LowFuel && !Operator.IsRefueling ? Low : Neutral);
        }

        private static void ShowHeat()
        {
            float heat = Operator.Heat;
            _heat.fillAmount = heat;
            // Side by side, as the icon would shine through the red.
            _icon.fillAmount = 1f - heat;
            if (Operator.IsOverheated)
            {
                float elapsed = (1f - heat) * FlameSettings.Current.Heat.SecondsToCool;
                _icon.color = Mathf.Repeat(elapsed, BlinkSeconds) < BlinkSeconds / 2f ? Yellow : Cold;
                return;
            }

            _icon.color = Cold;
        }

        private static void Write(string text, Color color)
        {
            _label.color = color;
            if (text != _written)
            {
                _written = text;
                _label.text = text;
            }
        }

        private static bool Create()
        {
            // Menus and the inventory cover this screen.
            EftBattleUIScreen screen = MonoBehaviourSingleton<CommonUI>.Instantiated
                ? MonoBehaviourSingleton<CommonUI>.Instance.EftBattleUIScreen
                : null;
            if (screen == null || !MonoBehaviourSingleton<GameUI>.Instantiated)
            {
                return false;
            }

            Sprite sprite = CreateSprite();
            float height = Width * sprite.rect.height / sprite.rect.width;
            _root = CreateRect(screen.transform, "Flamethrower", new Vector2(Width, height + 40f));
            _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(1f, 0f);

            _icon = CreateImage("Icon", sprite, new Vector2(Width, height), new Vector2(0f, 40f));
            _heat = CreateImage("Heat", sprite, new Vector2(Width, height), new Vector2(0f, 40f));
            _heat.color = Hot;
            FillFrom(_icon, Image.OriginHorizontal.Right);
            FillFrom(_heat, Image.OriginHorizontal.Left);

            CreateImage("Bar back", null, new Vector2(Width, BarHeight), Vector2.zero).color = new Color(0f, 0f, 0f, 0.55f);
            _bar = CreateImage("Bar", null, new Vector2(Width, BarHeight), Vector2.zero);

            _label = CreateRect(_root, "Fuel", new Vector2(Width, 24f)).gameObject.AddComponent<TextMeshProUGUI>();
            Place(_label.rectTransform, new Vector2(0f, 10f));
            _label.font = MonoBehaviourSingleton<GameUI>.Instance.BattleUiPanelExtraction._extractionLabel.font;
            _label.fontSize = 19f;
            _label.alignment = TextAlignmentOptions.BottomRight;
            _label.raycastTarget = false;
            _written = null;
            return true;
        }

        private static Sprite CreateSprite()
        {
            Texture2D texture = FlameAssets.LoadTexture("overheat.png", true);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), Vector2.one / 2f);
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return sprite;
        }

        private static RectTransform CreateRect(Transform parent, string name, Vector2 size)
        {
            var rect = new GameObject(name, Il2CppType.Of<RectTransform>()).GetComponent<RectTransform>();
            rect.gameObject.layer = parent.gameObject.layer;
            rect.SetParent(parent, false);
            rect.sizeDelta = size;
            return rect;
        }

        private static Image CreateImage(string name, Sprite sprite, Vector2 size, Vector2 position)
        {
            var image = CreateRect(_root, name, size).gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            Place(image.rectTransform, position);
            return image;
        }

        private static void FillFrom(Image image, Image.OriginHorizontal side)
        {
            image.type = Image.Type.Filled;
            image.fillMethod = Image.FillMethod.Horizontal;
            image.fillOrigin = (int)side;
        }

        private static void Place(RectTransform rect, Vector2 position)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = position;
        }
    }
}
