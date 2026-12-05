using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BonkBook.Ui;

/// <summary>Font + colour + size of one kind of text.</summary>
internal struct TextStyle
{
    public TMP_FontAsset? Font;
    public Material? Material;
    public Color Color;
    public float Size;
    public FontStyles Style;

    public TextStyle(Color color, float size, FontStyles style = FontStyles.Normal)
    {
        Font = null;
        Material = null;
        Color = color;
        Size = size;
        Style = style;
    }

    public TextStyle With(Color? color = null, float? size = null, FontStyles? style = null)
    {
        var s = this;
        if (color.HasValue) s.Color = color.Value;
        if (size.HasValue) s.Size = size.Value;
        if (style.HasValue) s.Style = style.Value;
        return s;
    }

    /// <summary>Copy font, material, colour, size and style from a game label.</summary>
    public static bool TryFrom(TMP_Text? label, ref TextStyle style)
    {
        if (label == null || label.font == null) return false;
        style.Font = label.font;
        // Only keep the material if it is a preset of that same font (atlas must match).
        var mat = label.fontSharedMaterial;
        style.Material = mat != null && label.font.atlasTexture != null && mat.mainTexture == label.font.atlasTexture ? mat : null;
        style.Color = label.color;
        if (label.fontSize > 1f) style.Size = label.fontSize;
        style.Style = label.fontStyle & ~FontStyles.Underline;
        return true;
    }
}

/// <summary>How a panel/pill image is drawn (sprite, slicing, tint).</summary>
internal struct SpriteStyle
{
    public Sprite? Sprite;
    public Image.Type Type;
    public float PixelsPerUnitMultiplier;
    public Color Color;

    public SpriteStyle(Sprite? sprite, Color color)
    {
        Sprite = sprite;
        Type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        PixelsPerUnitMultiplier = 1f;
        Color = color;
    }

    /// <summary>
    /// Copy sprite, slicing and colour from a game image. Not its material: custom UI materials (soft masks etc.) depend
    /// on their hierarchy; the default material is fine.
    /// </summary>
    public static bool TryFrom(Image? img, ref SpriteStyle style)
    {
        if (img == null || img.sprite == null) return false;
        style.Sprite = img.sprite;
        style.Type = img.type;
        style.PixelsPerUnitMultiplier = img.pixelsPerUnitMultiplier;
        style.Color = img.color;
        return true;
    }

    public void Apply(Image img, Color? tint = null)
    {
        img.sprite = Sprite;
        img.type = Sprite != null ? Type : Image.Type.Simple;
        img.pixelsPerUnitMultiplier = PixelsPerUnitMultiplier > 0f ? PixelsPerUnitMultiplier : 1f;
        img.color = tint ?? Color;
    }
}

/// <summary>Small uGUI construction helpers. Coordinates are top-left based (x right, y down) in reference pixels.</summary>
internal static class UiKit
{
    public const int UiLayer = 5;

    public static RectTransform Rect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = UiLayer };
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        return rt;
    }

    /// <summary>Place with top-left anchor/pivot at (x, y) from the parent's top-left corner.</summary>
    public static RectTransform At(this RectTransform rt, float x, float y, float w, float h)
    {
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x, -y);
        rt.sizeDelta = new Vector2(w, h);
        return rt;
    }

    /// <summary>Stretch over the parent with insets.</summary>
    public static RectTransform Fill(this RectTransform rt, float left = 0f, float top = 0f, float right = 0f, float bottom = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
        return rt;
    }

    public static Image Image(Transform parent, string name, in SpriteStyle style, Color? tint = null, bool raycast = false)
    {
        var rt = Rect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        style.Apply(img, tint);
        img.raycastTarget = raycast;
        return img;
    }

    public static TextMeshProUGUI Text(Transform parent, string name, string text, in TextStyle style,
        TextAlignmentOptions align = TextAlignmentOptions.Left, float minAutoSize = 0f)
    {
        var rt = Rect(name, parent);
        var go = rt.gameObject;
        // Configure while inactive so TMP's Awake sees our font (no default-font lookup/warnings).
        go.SetActive(false);
        var t = go.AddComponent<TextMeshProUGUI>();
        if (style.Font != null) t.font = style.Font;
        if (style.Material != null && style.Font != null) t.fontSharedMaterial = style.Material;
        t.color = style.Color;
        t.fontSize = style.Size;
        t.fontStyle = style.Style;
        t.alignment = align;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Truncate; // the game font has no ellipsis glyph; TMP would fall back to this and log a warning per text
        t.richText = true;
        t.raycastTarget = false;
        if (minAutoSize > 0f)
        {
            t.enableAutoSizing = true;
            t.fontSizeMax = style.Size;
            t.fontSizeMin = Mathf.Min(minAutoSize, style.Size);
        }
        t.text = text;
        go.SetActive(true);
        return t;
    }

    /// <summary>A plain button on <paramref name="go"/>; its click handler is set by the caller.</summary>
    public static Button Button(GameObject go, Graphic target)
    {
        var b = go.AddComponent<Button>();
        b.targetGraphic = target;
        var colors = b.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(0.93f, 0.93f, 0.93f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        colors.selectedColor = Color.white;
        colors.fadeDuration = 0.06f;
        b.colors = colors;
        b.navigation = new Navigation { mode = Navigation.Mode.None };
        return b;
    }

    /// <summary>Height for a vertical layout: fixed (<paramref name="prefH"/>, also the minimum) and/or flexible.</summary>
    public static void Layout(GameObject go, float prefH = -1f, float flexH = -1f)
    {
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.preferredWidth = -1f;
        le.preferredHeight = prefH;
        le.minWidth = -1f;
        le.minHeight = prefH;
        le.flexibleWidth = -1f;
        le.flexibleHeight = flexH;
    }

    public static void DestroyChildren(Transform t)
    {
        for (int i = t.childCount - 1; i >= 0; i--)
        {
            var c = t.GetChild(i).gameObject;
            c.SetActive(false);
            UnityEngine.Object.Destroy(c);
        }
    }

    public static string RelativePath(Transform root, Transform target)
    {
        var parts = new List<string>();
        for (var t = target; t != null && t != root; t = t.parent) parts.Add(t.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    public static string Hex(Color c) => "#" + ColorUtility.ToHtmlStringRGBA(c);

    // ---------------------------------------------------------------- cloning game objects

    /// <summary>
    /// Remove every MonoBehaviour that is not plain UI (uGUI, TextMeshPro, the game's SoftMask package): game
    /// logic, localization (would overwrite our text), sounds, controller navigation, layout tweaks per locale...
    /// </summary>
    public static void StripGameComponents(GameObject go)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            bool any = false;
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || IsPlainUi(mb.GetType())) continue;
                try
                {
                    UnityEngine.Object.DestroyImmediate(mb);
                    any = true;
                }
                catch (Exception)
                {
                    // Required by another component; try again on the next pass.
                }
            }
            if (!any) break;
        }
    }

    private static bool IsPlainUi(Type type)
    {
        var ns = type.Namespace ?? "";
        return ns.StartsWith("UnityEngine.UI", StringComparison.Ordinal)
               || ns.StartsWith("UnityEngine.EventSystems", StringComparison.Ordinal)
               || ns.StartsWith("TMPro", StringComparison.Ordinal)
               || ns.StartsWith("SoftMasking", StringComparison.Ordinal);
    }

    /// <summary>
    /// Instantiate a game UI object under an inactive staging parent (so none of its game scripts run Awake/OnEnable),
    /// strip it, then move it under <paramref name="parent"/>. The clone ends up active.
    /// </summary>
    public static GameObject CloneStripped(GameObject original, Transform staging, Transform parent)
    {
        var clone = UnityEngine.Object.Instantiate(original, staging, false);
        StripGameComponents(clone);
        // The source may be faded out (scoreboard hidden) or sit on its own sorting layer: make the copy plain.
        foreach (var group in clone.GetComponentsInChildren<CanvasGroup>(true))
        {
            group.alpha = 1f;
            group.interactable = true;
            group.blocksRaycasts = true;
        }
        foreach (var canvas in clone.GetComponentsInChildren<Canvas>(true)) canvas.overrideSorting = false;
        clone.transform.SetParent(parent, false);
        clone.SetActive(true);
        return clone;
    }

    // ---------------------------------------------------------------- generated fallback sprites

    private static Sprite? _rounded;
    private static Sprite? _circle;
    private static Sprite? _stripes;
    private static Sprite? _ring;

    /// <summary>White rounded rectangle, 9-sliced (radius 18 px at 1x).</summary>
    public static Sprite RoundedSprite => _rounded != null ? _rounded : (_rounded = MakeRounded(64, 18f));

    public static Sprite CircleSprite => _circle != null ? _circle : (_circle = MakeRounded(64, 32f, sliced: false));

    /// <summary>Rounded-rectangle outline (white, 4 px at 1x), 9-sliced: a highlight frame.</summary>
    public static Sprite RingSprite => _ring != null ? _ring : (_ring = MakeRounded(64, 14f, ring: 4f));

    /// <summary>Diagonal stripes (white on transparent), meant for Image.Type.Tiled.</summary>
    public static Sprite StripesSprite => _stripes != null ? _stripes : (_stripes = MakeStripes(32));

    private static Texture2D NewTexture(int size)
    {
        return new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.HideAndDontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
    }

    private static Sprite MakeRounded(int size, float radius, bool sliced = true, float ring = 0f)
    {
        var tex = NewTexture(size);
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            // Distance outside the inner rectangle (corner circles), anti-aliased over 1 px.
            float cx = Mathf.Clamp(x + 0.5f, radius, size - radius);
            float cy = Mathf.Clamp(y + 0.5f, radius, size - radius);
            float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
            float a = Mathf.Clamp01(radius - d + 0.5f);
            if (ring > 0f)
            {
                // Outline only: cut out the same shape inset by the ring width.
                float ir = Mathf.Max(0.5f, radius - ring);
                float ix = Mathf.Clamp(x + 0.5f, ring + ir, size - ring - ir);
                float iy = Mathf.Clamp(y + 0.5f, ring + ir, size - ring - ir);
                float id = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(ix, iy));
                a *= 1f - Mathf.Clamp01(ir - id + 0.5f);
            }
            px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        float b = sliced ? radius + 1f : 0f;
        var sprite = Sprite.Create(tex, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
            SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }

    private static Sprite MakeStripes(int size)
    {
        var tex = NewTexture(size);
        tex.wrapMode = TextureWrapMode.Repeat;
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int band = ((x + y) % size) < size / 2 ? 255 : 0;
            px[y * size + x] = new Color32(255, 255, 255, (byte)band);
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        var sprite = Sprite.Create(tex, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
