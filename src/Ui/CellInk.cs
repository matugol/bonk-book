using System.Globalization;
using UnityEngine;

namespace BonkBook.Ui;

/// <summary>
/// Text colours for grid cells, picked from the cell's actual background by WCAG contrast: dark text on light
/// shades, light text on dark shades. The secondary part (zeros and the "/") is the same ink blended towards the
/// background, just enough to stay at least 3.5:1, instead of a fixed grey.
/// </summary>
internal static class CellInk
{
    private const float PrimaryMin = 4.5f, SecondaryMin = 3.5f;
    /// <summary>Values from here on are shown abbreviated ("9.6k"), with the exact value in a hover tooltip.</summary>
    private const int AbbreviateFrom = 1000;

    public static (Color Primary, Color Secondary) For(Color background, Color darkInk, Color lightInk)
    {
        background.a = 1f;
        darkInk.a = 1f;
        lightInk.a = 1f;
        float dark = Contrast(darkInk, background), light = Contrast(lightInk, background);
        var ink = dark >= light ? darkInk : lightInk;
        float best = Mathf.Max(dark, light);
        // A theme ink that is too weak here: fall back to pure black / white.
        if (best < PrimaryMin) ink = Contrast(Color.black, background) >= Contrast(Color.white, background) ? Color.black : Color.white;

        var secondary = ink;
        for (float a = 0.55f; a <= 1.001f; a += 0.05f)
        {
            var mixed = Color.Lerp(background, ink, a);
            if (Contrast(mixed, background) < SecondaryMin) continue;
            secondary = mixed;
            break;
        }
        secondary.a = 1f;
        return (ink, secondary);
    }

    private static float Contrast(Color a, Color b)
    {
        float la = RelativeLuminance(a), lb = RelativeLuminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05f) / (lb + 0.05f);
    }

    private static float RelativeLuminance(Color c) => 0.2126f * Lin(c.r) + 0.7152f * Lin(c.g) + 0.0722f * Lin(c.b);

    private static float Lin(float v) => v <= 0.03928f ? v / 12.92f : Mathf.Pow((v + 0.055f) / 1.055f, 2.4f);

    /// <summary>Rich-text cell content for the current cell mode; non-zero counts bold in the primary ink.</summary>
    public static string Text(int knockouts, int eliminations, CellMode mode, Color primary, Color secondary)
    {
        string p = UiKit.Hex(primary), s = UiKit.Hex(secondary);
        string N(int v) => v > 0 ? $"<color={p}><b>{Compact(v)}</b></color>" : $"<color={s}>0</color>";
        return mode switch
        {
            CellMode.Knockouts => N(knockouts),
            CellMode.Eliminations => N(eliminations),
            _ => $"{N(knockouts)}<color={s}> / </color>{N(eliminations)}",
        };
    }

    /// <summary>
    /// Up to 999 as is; from 1000 abbreviated, so a cell never needs more than 5 characters per side: 9641 = "9.6k",
    /// 12673 = "12.7k", 123456 = "123k", 1234567 = "1.2M".
    /// </summary>
    private static string Compact(int v)
    {
        var inv = CultureInfo.InvariantCulture;
        if (v < AbbreviateFrom) return v.ToString(inv);
        if (v < 100000) return (v / 1000f).ToString("0.#", inv) + "k";
        if (v < 1000000) return (v / 1000).ToString(inv) + "k";
        return (v / 1000000f).ToString("0.#", inv) + "M";
    }

    /// <summary>
    /// The exact values ("9,641 / 168" in Both mode) when the cell text abbreviates any of them, else null (no
    /// tooltip needed).
    /// </summary>
    public static string? ExactIfAbbreviated(int knockouts, int eliminations, CellMode mode)
    {
        static string F(int v) => v.ToString("N0", CultureInfo.InvariantCulture);
        return mode switch
        {
            CellMode.Knockouts => knockouts >= AbbreviateFrom ? F(knockouts) : null,
            CellMode.Eliminations => eliminations >= AbbreviateFrom ? F(eliminations) : null,
            _ => knockouts >= AbbreviateFrom || eliminations >= AbbreviateFrom ? $"{F(knockouts)} / {F(eliminations)}" : null,
        };
    }

    /// <summary><paramref name="color"/>, darkened or lightened just enough to reach <paramref name="min"/>:1 on the background.</summary>
    public static Color Readable(Color color, Color background, float min)
    {
        color.a = 1f;
        background.a = 1f;
        if (Contrast(color, background) >= min) return color;
        var target = Contrast(Color.black, background) >= Contrast(Color.white, background) ? Color.black : Color.white;
        for (float t = 0.1f; t < 1f; t += 0.1f)
        {
            var mixed = Color.Lerp(color, target, t);
            if (Contrast(mixed, background) >= min) return mixed;
        }
        return target;
    }
}
