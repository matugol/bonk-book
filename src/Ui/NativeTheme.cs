using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KnockoutStats.Ui;

/// <summary>
/// The game's look, harvested at runtime from its own UI so the stats menu matches it.
///
/// Sources, best first:
/// 1. The Tab scoreboard (<c>SingletonBehaviour&lt;Scoreboard&gt;.Instance</c>, else any Scoreboard found with
///    <c>Resources.FindObjectsOfTypeAll</c>): panel sprite, row colours, text styles, and templates that are cloned
///    as-is (the "Your Score" side panel, a striped stat label pill, the round player avatar of a row).
/// 2. <c>MenuTabs</c> (match setup's coloured tabs; any loaded instance) for the tab buttons, and a small
///    "close" Button (red X) for the close button.
/// 3. The most used TMP font among loaded labels (main menu) if no scoreboard is around.
/// 4. Generated rounded sprites and colours sampled from screenshots of the game.
///
/// Templates are references to live game objects: only use them right after <see cref="Harvest"/>, in the same frame.
/// </summary>
internal sealed class NativeTheme
{
    /// <summary>0 = nothing from the game, 1 = game font only, 2 = scoreboard assets.</summary>
    public int Quality;
    /// <summary>The scoreboard was the live scene instance (best source: real layout sizes).</summary>
    public bool FromSceneScoreboard;
    public readonly List<string> Notes = new();

    /// <summary>
    /// Completeness, to decide whether a later harvest is worth a rebuild: quality first, then which templates were
    /// found, then whether they came from the live scoreboard.
    /// </summary>
    public int Score => Quality * 100 + (InfoPanel != null ? 20 : 0) + (PillTemplate != null ? 10 : 0)
                        + (AvatarTemplate != null ? 4 : 0) + (Tabs != null ? 4 : 0) + (CloseButton != null ? 2 : 0)
                        + (FromSceneScoreboard ? 1 : 0);
    public const int MaxScore = 2 * 100 + 20 + 10 + 4 + 4 + 2 + 1;

    public TextStyle Title = new(Rgb(0x3B3B3B), 32f, FontStyles.Bold);
    public TextStyle ColumnHeader = new(Rgb(0x4F5D4F), 26f, FontStyles.Bold);
    public TextStyle Heading = new(Rgb(0x6E3517), 34f, FontStyles.Bold);
    public TextStyle Big = new(Rgb(0x3B3B3B), 48f, FontStyles.Bold);
    public TextStyle Pill = new(Rgb(0xC26B3C), 24f, FontStyles.Bold);
    public TextStyle Value = new(Rgb(0x3B3B3B), 30f, FontStyles.Bold);
    public TextStyle Row = new(Rgb(0x3B3B3B), 26f, FontStyles.Bold);
    public TextStyle Number = new(Rgb(0x8C8C80), 26f);
    public TextStyle TabLabel = new(Rgb(0x4A3420), 28f, FontStyles.Bold);

    public SpriteStyle Panel = new(null, Rgb(0xFFFAEB));
    public SpriteStyle PillBg = new(null, Rgb(0xF6E6C8));

    public Color[] RowColors = { Rgb(0xFFFAEB), Rgb(0xFBF2DC) };
    public Color LocalRow = Rgb(0xFFE680);
    public Color Muted = Rgb(0xA59C8A);
    public Color Accent = Rgb(0xFFD54A);
    public Color Dealt = Rgb(0x2E9E44);
    public Color Received = Rgb(0xD64535);

    public Color[] TabColors = { Rgb(0x63BE4F), Rgb(0xFF9E45), Rgb(0x45D4D8) };
    public Color TabSelectedText = Color.white;

    // ---- live templates (valid only in the frame of Harvest)
    public RectTransform? InfoPanel;
    public RectTransform? InfoTitle;
    public RectTransform? InfoScore;
    public RectTransform? InfoAvatar;
    public RectTransform? InfoExtraStats;
    public RectTransform? PillTemplate;
    public RectTransform? AvatarTemplate;
    public string? AvatarImagePath;
    public MenuTabs? Tabs;
    public Button? CloseButton;
    public Sprite? DefaultAvatar;

    public static Color Rgb(int rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

    public TMP_FontAsset? Font => Row.Font;

    public static NativeTheme Harvest()
    {
        var t = new NativeTheme();
        t.Panel = new SpriteStyle(UiKit.RoundedSprite, t.Panel.Color);
        t.PillBg = new SpriteStyle(UiKit.RoundedSprite, t.PillBg.Color);

        Try(t, "scoreboard", () => HarvestScoreboard(t));
        if (t.Font == null) Try(t, "font", () => HarvestFontFromScene(t));
        Try(t, "tabs", () => HarvestTabs(t));
        Try(t, "close button", () => HarvestCloseButton(t));
        Try(t, "default avatar", () => t.DefaultAvatar = DefaultIcon());

        if (t.Font != null) t.SpreadFont();
        if (t.Quality == 0 && t.Font != null) t.Quality = 1;
        return t;
    }

    private static void Try(NativeTheme t, string what, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            t.Notes.Add($"{what}: failed ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Styles that were not harvested still need a font.</summary>
    private void SpreadFont()
    {
        var font = Font;
        Material? mat = Row.Material;
        void Fix(ref TextStyle s)
        {
            if (s.Font != null) return;
            s.Font = font;
            s.Material = mat;
        }
        Fix(ref Title);
        Fix(ref ColumnHeader);
        Fix(ref Heading);
        Fix(ref Big);
        Fix(ref Pill);
        Fix(ref Value);
        Fix(ref Number);
        Fix(ref TabLabel);
    }

    // ---------------------------------------------------------------- scoreboard

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HarvestScoreboard(NativeTheme t)
    {
        Scoreboard? sb = SingletonBehaviour<Scoreboard>.HasInstance ? SingletonBehaviour<Scoreboard>.Instance : null;
        string source = "scene instance";
        if (sb == null)
        {
            Scoreboard? prefab = null;
            foreach (var s in Resources.FindObjectsOfTypeAll<Scoreboard>())
            {
                if (s == null) continue;
                if (s.gameObject.scene.IsValid()) { sb = s; break; }
                prefab ??= s;
            }
            if (sb == null && prefab != null)
            {
                sb = prefab;
                source = "loaded prefab";
            }
            else if (sb != null) source = "inactive scene object";
        }
        if (sb == null)
        {
            t.Notes.Add("scoreboard: not loaded (fallback sprites)");
            return;
        }
        t.FromSceneScoreboard = source == "scene instance";
        bool isPrefab = source == "loaded prefab";

        int got = 0;
        var fallbackPanel = t.Panel;
        if (SpriteStyle.TryFrom(sb.fullBackground, ref t.Panel))
        {
            // Expect an opaque, light panel (the cream one behind the rows); anything else: keep the drawn one.
            Color.RGBToHSV(t.Panel.Color, out _, out _, out float v);
            if (t.Panel.Color.a < 0.8f || v < 0.6f) t.Panel = fallbackPanel;
            else got++;
        }

        var alt = sb.alternatingBackgroundColors;
        if (alt != null && alt.Length > 0)
        {
            t.RowColors = (Color[])alt.Clone();
            for (int i = 0; i < t.RowColors.Length; i++) t.RowColors[i].a = 1f;
        }
        var local = sb.localPlayerColor;
        if (local.a > 0.01f)
        {
            t.LocalRow = Color.Lerp(t.RowColors[0], local, local.a);
            t.LocalRow.a = 1f;
        }

        // Text styles.
        TextStyle.TryFrom(sb.localPlayerScore, ref t.Big);
        var entry = sb.entryPrefab;
        if (entry != null)
        {
            if (TextStyle.TryFrom(entry.name, ref t.Row)) got++;
            TextStyle.TryFrom(entry.knockouts, ref t.Number);
            t.Number.Style = FontStyles.Normal;

            var icon = entry.playerIcon;
            var container = icon != null && icon.transform.parent != null ? icon.transform.parent.parent : null;
            if (container != null && container != entry.transform && container is RectTransform crt)
            {
                t.AvatarTemplate = crt;
                t.AvatarImagePath = UiKit.RelativePath(container, icon!.transform);
            }
        }

        var stat = sb.bestHoleScore;
        if (stat != null)
        {
            TextStyle.TryFrom(stat.label, ref t.Value);
            foreach (Transform child in stat.transform)
            {
                if (stat.label != null && stat.label.transform.IsChildOf(child)) continue;
                var pillLabel = child.GetComponentInChildren<TMP_Text>(true);
                var pillImage = child.GetComponent<Image>();
                if (pillLabel == null) continue;
                TextStyle.TryFrom(pillLabel, ref t.Pill);
                SpriteStyle.TryFrom(pillImage, ref t.PillBg);
                t.PillTemplate = child as RectTransform;
                got++;
                break;
            }
        }

        // The "Your Score" side panel: parent of the local score label, which also holds the extra stats.
        var score = sb.localPlayerScore;
        var info = score != null ? score.transform.parent as RectTransform : null;
        // A prefab that's not under a sized canvas can report tiny rects for stretched objects; the menu then uses
        // the scoreboard's in-match size for it.
        if (info != null && stat != null && stat.transform.IsChildOf(info) && (isPrefab || (info.rect.width > 50f && info.rect.height > 200f)))
        {
            t.InfoPanel = info;
            t.InfoScore = score!.rectTransform;
            t.InfoExtraStats = stat.transform.parent as RectTransform;
            if (sb.localPlayerIcon != null && sb.localPlayerIcon.transform.IsChildOf(info))
                t.InfoAvatar = sb.localPlayerIcon.rectTransform;
            foreach (Transform child in info)
            {
                if (child == score.transform || child.GetComponent<TMP_Text>() is not { } title) continue;
                TextStyle.TryFrom(title, ref t.Heading);
                t.InfoTitle = title.rectTransform;
                break;
            }
            got++;
        }

        // Header labels: "Free-for-All" (mode title) and "Score"/"Ping" (column headers).
        var normal = sb.defaultScoreboard;
        if (normal != null)
        {
            foreach (var label in normal.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label.GetComponentInParent<ScoreboardEntry>(true) != null) continue;
                string n = label.gameObject.name;
                if (n.IndexOf("Mode", StringComparison.OrdinalIgnoreCase) >= 0) TextStyle.TryFrom(label, ref t.Title);
                else if (n.Equals("Score", StringComparison.OrdinalIgnoreCase) || n.IndexOf("Ping", StringComparison.OrdinalIgnoreCase) >= 0)
                    TextStyle.TryFrom(label, ref t.ColumnHeader);
            }
        }

        if (got > 0) t.Quality = 2;
        t.Notes.Add($"scoreboard ({source}): panel={Name(t.Panel.Sprite)}, pill={Name(t.PillTemplate)}, " +
                    $"side panel={(t.InfoPanel != null ? t.InfoPanel.name : "-")}, avatar={(t.AvatarTemplate != null ? "yes" : "no")}, " +
                    $"font={(t.Row.Font != null ? t.Row.Font.name : "-")}");
    }

    // ---------------------------------------------------------------- other sources

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HarvestFontFromScene(NativeTheme t)
    {
        var counts = new Dictionary<TMP_FontAsset, int>();
        foreach (var label in UnityEngine.Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (label == null || label.font == null) continue;
            counts.TryGetValue(label.font, out int c);
            counts[label.font] = c + 1;
        }
        TMP_FontAsset? best = null;
        int bestCount = 0;
        foreach (var kv in counts)
        {
            if (kv.Value > bestCount)
            {
                best = kv.Key;
                bestCount = kv.Value;
            }
        }
        if (best == null)
        {
            t.Notes.Add("font: no TMP labels loaded");
            return;
        }
        t.Row.Font = best;
        t.Row.Material = null;
        t.Notes.Add($"font: '{best.name}' (most used of {counts.Count} fonts in loaded UI)");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HarvestTabs(NativeTheme t)
    {
        MenuTabs? best = null;
        int bestScore = -1;
        foreach (var tabs in Resources.FindObjectsOfTypeAll<MenuTabs>())
        {
            if (tabs == null || tabs.tabButtons == null || tabs.tabButtons.Length == 0) continue;
            bool valid = true;
            foreach (var b in tabs.tabButtons)
            {
                if (b == null || b.transform.childCount < 2 || b.transform.GetChild(1).GetComponent<TMP_Text>() == null)
                {
                    valid = false;
                    break;
                }
            }
            if (!valid) continue;
            int score = Math.Min(tabs.tabButtons.Length, 3) * 10
                        + (tabs.GetComponentInParent<MatchSetupMenu>(true) != null ? 100 : 0)
                        + (tabs.gameObject.scene.IsValid() ? 1 : 0);
            if (score > bestScore)
            {
                best = tabs;
                bestScore = score;
            }
        }
        if (best == null)
        {
            t.Notes.Add("tabs: no MenuTabs loaded (drawn tabs)");
            return;
        }
        t.Tabs = best;
        t.TabSelectedText = best.textSelectionColor;
        var label = best.tabButtons[0].transform.GetChild(1).GetComponent<TMP_Text>();
        TextStyle.TryFrom(label, ref t.TabLabel);
        t.Notes.Add($"tabs: cloned from '{best.name}' ({best.tabButtons.Length} buttons)");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HarvestCloseButton(NativeTheme t)
    {
        Button? best = null;
        int bestScore = -1;
        foreach (var b in Resources.FindObjectsOfTypeAll<Button>())
        {
            if (b == null || b.gameObject.name.IndexOf("close", StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (b.image == null || b.image.sprite == null) continue;
            var rt = (RectTransform)b.transform;
            var size = rt.rect.size;
            if (size.x < 16f || size.y < 16f || size.x > 160f || size.y > 160f) continue;
            int score = (b.GetComponentInParent<MatchSetupMenu>(true) != null ? 10 : 0) + (b.gameObject.scene.IsValid() ? 1 : 0);
            if (score > bestScore)
            {
                best = b;
                bestScore = score;
            }
        }
        t.CloseButton = best;
        t.Notes.Add(best != null ? $"close button: cloned from '{best.name}'" : "close button: drawn");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Sprite? DefaultIcon() => PlayerIconManager.DefaultIcon;

    private static string Name(UnityEngine.Object? o) => o != null ? o.name : "-";
}
