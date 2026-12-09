using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BonkBook.Ui;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BonkBook;

public enum ScoreboardRange
{
    Match,
    Session,
    AllTime,
}

/// <summary>
/// Adds two columns to the game's Tab scoreboard, right after its knockouts column: "Taken" (how often each player was
/// knocked out this match) and "vs You" ("&lt;you KO'd them&gt; / &lt;they KO'd you&gt;").
///
/// Driven by a postfix on ScoreboardEntry.PopulateWith (see Patches/ScoreboardPatches.cs). The game pools rows and
/// calls PopulateWith again on every refresh, so each row gets its cells once and they are reused.
///
/// Row layout (from the debug dump): the row's "Stats" HorizontalLayoutGroup (child sizes not controlled, fixed
/// preferred width via LayoutElement) holds Wins | Finishes | Strokes | Knockouts | Ping cells of 100/90 px. Each cell
/// is a clone of the whole "Knockouts" cell (medal hidden), inserted after it; "Stats" is widened by one cell per column
/// and the row's info background (stretched, ignoreLayout) shrunk by the same amount, so the name area gives up the
/// space and nothing overlaps Ping.
///
/// Header: after the header cell above the knockouts column (an icon in a HorizontalLayoutGroup, found by name or
/// position) one cell per column is inserted: a smaller copy of that icon with a label styled like the header's "Ping"
/// text. After the next layout pass the original knockouts header is compared with the row's knockouts cell; if the
/// header group moved differently than the rows (alignment), its padding is corrected once.
///
/// Anything unexpected (including a knockouts label that is not inside a layout group): logged once, the changes are
/// undone and the integration is off for the rest of the session.
/// </summary>
internal static partial class ScoreboardColumns
{
    /// <summary>The added columns, left to right after the game's knockouts column: cell name, header name, label (null: icon only).</summary>
    private static readonly (string Cell, string Header, string? Label)[] Columns =
    {
        ("BonkBook_Taken", "BonkBook_TakenHeader", null),
        ("BonkBook_VsYou", "BonkBook_VsYouHeader", "vs You"),
    };
    private const int TakenColumn = 0;
    private const int VsYouColumn = 1;
    /// <summary>Header labels' resting height above the header cell's bottom, as a share of the header height.</summary>
    private const float HeaderLabelRestY = 0.02f;
    /// <summary>
    /// How much of the lowering computed by <see cref="AlignHeaderLabel"/> (onto the "Ping" baseline, clear of the icon)
    /// is applied, measured from the rest height: 0 = rest height, 1 = fully lowered.
    /// </summary>
    private const float HeaderLabelLowering = 0.5f;
    private const string DealtColor = "#2E9E44";
    private const string ReceivedColor = "#D64535";
    /// <summary>Your own row: a dim dash, like the game's own empty stats (e.g. "Best Hole Score -").</summary>
    private const string OwnRow = "<alpha=#80>-";

    private sealed class Row
    {
        public ScoreboardEntry Entry = null!;
        public readonly GameObject[] Cells = new GameObject[Columns.Length];
        public readonly TMP_Text[] Texts = new TMP_Text[Columns.Length];
        public RectTransform Source = null!; // the original knockouts cell (child of the stats layout group)
        public ulong Guid;
        public GameObject? TakenMedal; // the Taken cell's copy of the knockouts medal, showing the L medal (null: none)
        public int Taken;              // value shown in the Taken cell

        public bool Alive => Entry != null && Array.TrueForAll(Cells, c => c != null);

        // Widening applied to the row (undone on Disable).
        public float ColumnWidth; // one cell plus spacing
        public float Widened;
        public LayoutElement? StatsLayout;
        public RectTransform? InfoBackground;
        public bool InfoOnLeft; // background left of the stats: shrink its right edge
    }

    private sealed class Header
    {
        public RectTransform Group = null!;
        public RectTransform Original = null!; // header cell above the knockouts column
        public readonly GameObject[] Clones = new GameObject[Columns.Length];
        public readonly RectTransform[] Icons = new RectTransform[Columns.Length]; // copies of the knockouts icon
        public readonly TMP_Text?[] Labels = new TMP_Text?[Columns.Length];        // "vs You" (Taken has none)
        public Row Row = null!;
        public bool Checked;
        public TMP_Text? Template;          // the header's own text ("Ping"), for the baseline
        public float Height;
    }

    private static ScoreboardRange _range = ScoreboardRange.Match;
    private static bool _enabled;
    private static bool _disabled;
    private static int _shownVersion = -1;
    private static Transform? _staging;
    private static Sprite? _takenIcon;
    private static bool _takenIconLoaded;
    private static Sprite? _leaderMedal;
    private static bool _leaderMedalLoaded;
    /// <summary>Name suffix of the Taken cell's medal copy (also how a reused cell's copy is found again).</summary>
    private const string LeaderMedalSuffix = " (Bonk Book leader)";

    private static readonly Dictionary<int, Row> Rows = new();
    /// <summary>Row parents (entryParent / red / blue team parents) whose header was handled (instance ids).</summary>
    private static readonly HashSet<int> HeaderDoneFor = new();
    private static readonly List<Header> Headers = new();
    private static readonly List<int> DeadRows = new();

    public static void Configure(bool enabled, ScoreboardRange range)
    {
        _enabled = enabled;
        _range = range;
        _shownVersion = -1; // [Scoreboard] Range changed at runtime: refresh the cells on the next tick
    }

    // Debug build only (DebugTools.cs): one-time hierarchy dumps and the showcase's scoreboard rows. Calls are removed
    // in Release.
    static partial void DebugOnPopulate(ScoreboardEntry entry, ulong playerGuid);
    static partial void DebugTick();
    static partial void DebugKey(ulong playerGuid, ref string? key);

    // ---------------------------------------------------------------- called from the PopulateWith postfix

    public static void OnPopulate(ScoreboardEntry entry, ulong playerGuid)
    {
        if (!_enabled || _disabled || entry == null) return;
        try
        {
            DebugOnPopulate(entry, playerGuid);
            var row = GetOrCreateRow(entry);
            if (row == null) return;
            row.Guid = playerGuid;
            SyncShown(row);
            SetCells(row);
            UpdateLeaderMedals();
        }
        catch (Exception e)
        {
            Disable($"row update failed: {e}");
        }
    }

    // ---------------------------------------------------------------- per-frame (Runner.Update)

    /// <summary>Deferred placement/header work (needs a layout pass) and refresh when stats change.</summary>
    public static void Tick(int statsVersion)
    {
        if (!_enabled) return;
        DebugTick(); // also when the integration got disabled: that's when a dump is most useful
        if (_disabled || Rows.Count == 0) return;
        try
        {
            if (!ScoreboardVisible()) return;

            bool needsLayout = false;
            foreach (var row in Rows.Values)
            {
                if (!row.Alive || !row.Entry.gameObject.activeInHierarchy || !Shown(row)) continue;
                if (!HeaderDoneFor.Contains(ParentId(row.Entry))) { needsLayout = true; break; }
            }
            foreach (var h in Headers)
                if (!h.Checked) { needsLayout = true; break; }

            if (needsLayout)
            {
                Canvas.ForceUpdateCanvases();
                CheckHeaderAlignment();
                foreach (var kv in Rows)
                {
                    var row = kv.Value;
                    if (!row.Alive) { DeadRows.Add(kv.Key); continue; }
                    if (!row.Entry.gameObject.activeInHierarchy || !Shown(row)) continue; // hidden: no header either
                    EnsureHeader(row);
                    if (_disabled) return;
                }
                foreach (var id in DeadRows) Rows.Remove(id);
                DeadRows.Clear();
            }

            if (statsVersion != _shownVersion)
            {
                _shownVersion = statsVersion;
                foreach (var row in Rows.Values)
                    if (row.Alive) SetCells(row);
            }
            UpdateLeaderMedals(); // every frame while shown: rows are pooled and (de)activated by the game after PopulateWith

        }
        catch (Exception e)
        {
            Disable($"deferred update failed: {e}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScoreboardVisible() => Scoreboard.IsVisible;

    /// <summary>Hidden, inactive parent for clones, so the game's scripts on them never run before they are stripped.</summary>
    private static Transform Staging
    {
        get
        {
            if (_staging != null) return _staging;
            var go = new GameObject("BonkBook.Staging") { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(go);
            _staging = go.transform;
            return _staging;
        }
    }

    // ---------------------------------------------------------------- row cell

    private static Row? GetOrCreateRow(ScoreboardEntry entry)
    {
        int id = entry.GetInstanceID();
        if (Rows.TryGetValue(id, out var row) && row.Alive) return row;

        var label = GetKnockoutsLabel(entry);
        if (label == null)
        {
            Disable("ScoreboardEntry.knockouts is not set on this row; unexpected scoreboard layout");
            return null;
        }

        if (FindLayoutChild(entry.transform, label.transform) is not RectTransform source)
        {
            Disable("the knockouts label is not inside a layout group; unexpected scoreboard layout");
            return null;
        }

        row = new Row { Entry = entry, Source = source };
        var medal = GetKnockoutMedal(entry);
        int added = 0;
        for (int i = 0; i < Columns.Length; i++)
        {
            // Reuse a clone that survived (e.g. our cache lost track of it) instead of duplicating it.
            var existing = source.parent != null ? source.parent.Find(Columns[i].Cell) : null;
            GameObject clone;
            if (existing != null)
            {
                clone = existing.gameObject;
            }
            else
            {
                clone = UnityEngine.Object.Instantiate(source.gameObject, Staging, false);
                UiKit.StripGameComponents(clone);
                clone.SetActive(false); // shown (and the row widened for it) by SyncShown
                clone.transform.SetParent(source.parent, false);
                clone.name = Columns[i].Cell;
                added++;
            }

            // The clone's copy of the knockouts medal (a child of the cell in the original, if anywhere): hidden; in
            // the Taken cell it becomes the L medal, shown for the player knocked out most (UpdateLeaderMedals).
            if (medal != null && medal.transform != source && medal.transform.IsChildOf(source))
            {
                var medalCopy = clone.transform.Find(UiKit.RelativePath(source, medal.transform));
                if (medalCopy == null && i == TakenColumn) medalCopy = FindLeaderMedal(clone.transform); // reused cell
                if (medalCopy != null)
                {
                    medalCopy.gameObject.SetActive(false);
                    if (i == TakenColumn && LeaderMedal(medal) is { } sprite && SetMedalSprite(medalCopy.gameObject, sprite))
                    {
                        if (!medalCopy.name.EndsWith(LeaderMedalSuffix, StringComparison.Ordinal)) medalCopy.name += LeaderMedalSuffix;
                        row.TakenMedal = medalCopy.gameObject;
                    }
                    else if (!medalCopy.name.EndsWith(" (Bonk Book hidden)", StringComparison.Ordinal))
                    {
                        medalCopy.name += " (Bonk Book hidden)"; // the game never touches the copy; keep it off
                    }
                }
            }

            TMP_Text? text = label.transform == source
                ? clone.GetComponent<TMP_Text>()
                : clone.transform.Find(UiKit.RelativePath(source, label.transform))?.GetComponent<TMP_Text>();
            if (text == null)
            {
                if (existing == null) UnityEngine.Object.Destroy(clone);
                Disable("could not find the label inside the cloned knockouts cell");
                return null;
            }
            text.richText = true;
            text.fontStyle = FontStyles.Normal;
            text.overflowMode = TextOverflowModes.Overflow;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            // "1234 / 567" must fit the cell: big values shrink (never grow) to the label's width; small ones keep the
            // game's size and overflow behaviour exactly as before (see SetCell).
            text.fontSizeMax = text.fontSize;
            text.fontSizeMin = Mathf.Max(8f, text.fontSize * 0.45f);
            text.enableAutoSizing = false;

            clone.transform.SetSiblingIndex(source.GetSiblingIndex() + 1 + i);
            row.Cells[i] = clone;
            row.Texts[i] = text;
        }

        SyncShown(row);

        Rows[id] = row;
        Plugin.Log.LogDebug($"Scoreboard: added {added} of {Columns.Length} columns to row {entry.name} " +
                            $"(after '{source.name}' in '{source.parent!.name}', " +
                            (Shown(row) ? $"widened by {row.Widened:0})" : "hidden: the game hides its knockouts column here)"));
        return row;
    }

    /// <summary>The added cells are shown, i.e. the game shows its knockouts column in this row.</summary>
    private static bool Shown(Row row) => row.Cells[0] != null && row.Cells[0].activeSelf;

    /// <summary>
    /// The added cells follow the game's knockouts cell: shown only while it is. The Teams scoreboard's rows keep their
    /// stats cells (knockouts included) hidden and show only score and ping, so there the added columns are hidden too
    /// and the row keeps its own width.
    /// </summary>
    private static void SyncShown(Row row)
    {
        bool show = row.Source.gameObject.activeSelf;
        int change = 0;
        foreach (var cell in row.Cells) if (cell.activeSelf != show) change++;
        if (change == 0 && (!show || row.Widened > 0f)) return;
        Widen(row, show ? change : -change);
        foreach (var cell in row.Cells) cell.SetActive(show);
    }

    /// <summary>
    /// Make room for shown cells (<paramref name="delta"/> &gt; 0) or give it back (&lt; 0): grow the stats group's
    /// fixed preferred width by one cell per column and shrink the stretched info background (which is sized to end
    /// where the stats begin) by the same amount. Cells that are already shown were widened for when they were shown.
    /// All of it is recorded, so <see cref="Unwiden"/> undoes it.
    /// </summary>
    private static void Widen(Row row, int delta)
    {
        var stats = row.Source.parent as RectTransform;
        if (stats == null) return;
        float w = row.Source.rect.width > 1f ? row.Source.rect.width : row.Source.sizeDelta.x;
        if (stats.TryGetComponent<HorizontalLayoutGroup>(out var group)) w += group.spacing;
        if (w <= 1f) return;
        int shownAfter = 0;
        foreach (var cell in row.Cells) if (cell.activeSelf) shownAfter++;
        shownAfter += delta;
        row.ColumnWidth = w;
        row.Widened = w * shownAfter;
        float grow = w * delta;

        if (stats.TryGetComponent<LayoutElement>(out var le) && le.preferredWidth > 0f)
        {
            le.preferredWidth += grow;
            if (le.minWidth > 0f) le.minWidth += grow;
            row.StatsLayout = le;
        }

        var bg = GetInfoBackground(row.Entry);
        if (bg != null && bg.transform.parent == stats.parent)
        {
            var rt = bg.rectTransform;
            bool ignored = !bg.TryGetComponent<LayoutElement>(out var ble) || ble.ignoreLayout;
            if (ignored && Mathf.Approximately(rt.anchorMin.x, 0f) && Mathf.Approximately(rt.anchorMax.x, 1f))
            {
                // Stats is the last layout child (right side) in free-for-all rows; mirrored rows shrink the other edge.
                row.InfoOnLeft = stats.GetSiblingIndex() > IndexOfFirstLayoutChild(stats.parent);
                if (row.InfoOnLeft) rt.offsetMax -= new Vector2(grow, 0f);
                else rt.offsetMin += new Vector2(grow, 0f);
                row.InfoBackground = rt;
            }
        }
    }

    private static int IndexOfFirstLayoutChild(Transform? parent)
    {
        if (parent == null) return 0;
        for (int i = 0; i < parent.childCount; i++)
        {
            var c = parent.GetChild(i);
            if (!c.gameObject.activeSelf) continue;
            if (c.TryGetComponent<LayoutElement>(out var le) && le.ignoreLayout) continue;
            return i;
        }
        return 0;
    }

    private static void Unwiden(Row row)
    {
        if (row.Widened <= 0f) return;
        if (row.StatsLayout != null)
        {
            row.StatsLayout.preferredWidth -= row.Widened;
            if (row.StatsLayout.minWidth > 0f) row.StatsLayout.minWidth -= row.Widened;
        }
        if (row.InfoBackground != null)
        {
            if (row.InfoOnLeft) row.InfoBackground.offsetMax += new Vector2(row.Widened, 0f);
            else row.InfoBackground.offsetMin -= new Vector2(row.Widened, 0f);
        }
        row.Widened = 0f;
    }

    /// <summary>
    /// The column cell of <paramref name="label"/>: its highest ancestor (inside the row) that still holds only this one
    /// label and sits in a HorizontalLayoutGroup, or null if there is none. E.g. Stats(HLG) > Knockouts(HLG: medal +
    /// label) > Knockouts Label: the cell is "Knockouts", not the label inside it.
    /// </summary>
    private static Transform? FindLayoutChild(Transform root, Transform label)
    {
        Transform? cell = null;
        var t = label;
        while (t != null && t != root)
        {
            if (t != label && t.GetComponentsInChildren<TMP_Text>(true).Length > 1) break; // a whole stats panel
            if (t.parent != null && t.parent.GetComponent<HorizontalLayoutGroup>() != null) cell = t;
            t = t.parent;
        }
        return cell;
    }

    // ---------------------------------------------------------------- header

    private static int ParentId(ScoreboardEntry entry) =>
        entry.transform.parent != null ? entry.transform.parent.GetInstanceID() : 0;

    /// <summary>
    /// Find the header cell above this row's knockouts column: a child of a HorizontalLayoutGroup outside the rows,
    /// horizontally centred on the column, at most ~2.5 row heights above the top of the row list. Insert one header
    /// cell per column right after it. If none is found, the columns just have no header.
    /// </summary>
    private static void EnsureHeader(Row row)
    {
        int parentId = ParentId(row.Entry);
        if (!HeaderDoneFor.Add(parentId)) return;

        var scoreboard = row.Entry.GetComponentInParent<Scoreboard>(true);
        if (scoreboard == null)
        {
            Plugin.Log.LogInfo("Scoreboard: row is not under the Scoreboard object; no header added.");
            return;
        }

        var corners = new Vector3[4];
        row.Source.GetWorldCorners(corners);
        float colCenter = (corners[0].x + corners[2].x) * 0.5f;
        float colWidth = corners[2].x - corners[0].x;
        float rowHeight = corners[1].y - corners[0].y;
        // The rows were already widened, the header not yet. When the stats grew leftward (Ping kept its place) the
        // knockouts cell moved left by one column per added column, so the untouched header's knockouts icon is above
        // where the cell WAS - i.e. above our last clone. Matching against the moved cell would pick a column to its left.
        if (row.InfoOnLeft && row.Cells[Columns.Length - 1].transform is RectTransform cellRt)
        {
            cellRt.GetWorldCorners(corners);
            colCenter = (corners[0].x + corners[2].x) * 0.5f;
        }
        // Top of the first visible row of this list (the header sits just above it).
        float listTop = corners[1].y;
        var list = row.Entry.transform.parent;
        if (list != null)
        {
            foreach (Transform sibling in list)
            {
                if (!sibling.gameObject.activeInHierarchy || sibling is not RectTransform srt) continue;
                if (sibling.GetComponent<ScoreboardEntry>() == null) continue;
                srt.GetWorldCorners(corners);
                listTop = Mathf.Max(listTop, corners[1].y);
            }
        }
        float tolerance = Mathf.Max(colWidth * 0.35f, 4f);

        RectTransform? best = null;
        RectTransform? byName = null; // e.g. "Knockouts title" for the row cell "Knockouts"
        float bestDy = float.PositiveInfinity, byNameDy = float.PositiveInfinity;
        string sourceName = row.Source.name;
        foreach (var rt in scoreboard.GetComponentsInChildren<RectTransform>(false))
        {
            var parent = rt.parent;
            if (parent == null || parent.GetComponent<HorizontalLayoutGroup>() == null) continue;
            if (IsOurs(rt.name)) continue;
            if (rt.GetComponentInParent<ScoreboardEntry>(true) != null) continue;
            if (rt.GetComponentInParent<ScoreboardStat>(true) != null) continue;
            if (rt.GetComponentInChildren<Graphic>(false) == null) continue;
            rt.GetWorldCorners(corners);
            float width = corners[2].x - corners[0].x;
            if (width <= 0.01f || width > colWidth * 2.5f) continue;
            float cx = (corners[0].x + corners[2].x) * 0.5f;
            float cy = (corners[0].y + corners[1].y) * 0.5f;
            float dy = cy - listTop;
            if (dy <= 0f || dy > rowHeight * 2.5f) continue;
            if (sourceName.Length > 0 && rt.name.StartsWith(sourceName, StringComparison.OrdinalIgnoreCase) && dy < byNameDy)
            {
                byNameDy = dy;
                byName = rt;
            }
            if (Mathf.Abs(cx - colCenter) > tolerance) continue;
            if (dy < bestDy)
            {
                bestDy = dy;
                best = rt;
            }
        }

        if (byName != null) best = byName;
        if (best == null || best.parent is not RectTransform group)
        {
            Plugin.Log.LogInfo("Scoreboard: no header cell found above the knockouts column; the added columns have no header.");
            return;
        }
        if (group.Find(Columns[0].Header) != null) return;

        // Text style: a label of the same header row ("Ping", "Score"), else the row's own label.
        TMP_Text? template = null;
        foreach (Transform child in group)
        {
            if (IsOurs(child.name) || !child.TryGetComponent<TMP_Text>(out var t)) continue;
            if (template == null || child.name.IndexOf("Ping", StringComparison.OrdinalIgnoreCase) >= 0) template = t;
        }
        var style = template != null ? template : row.Texts[0];

        // Same shift as the rows got (cell + spacing), so the header cells before them move exactly like the row cells.
        float spacing = group.TryGetComponent<HorizontalLayoutGroup>(out var hg) ? hg.spacing : 0f;
        float headerWidth = row.ColumnWidth > 0f ? Mathf.Max(40f, row.ColumnWidth - spacing) : best.rect.width;
        float headerHeight = Mathf.Max(best.rect.height, template != null ? template.rectTransform.rect.height : 0f);
        if (headerHeight < 30f) headerHeight = 60f;

        var header = new Header { Group = group, Original = best, Row = row, Template = template, Height = headerHeight };
        for (int i = 0; i < Columns.Length; i++)
        {
            var cell = AddHeaderCell(best, Columns[i].Header, Columns[i].Label, i == TakenColumn ? TakenIcon() : null,
                style, headerWidth, headerHeight, out header.Icons[i], out header.Labels[i]);
            cell.transform.SetSiblingIndex(best.GetSiblingIndex() + 1 + i);
            header.Clones[i] = cell;
        }
        Headers.Add(header);
        Plugin.Log.LogDebug($"Scoreboard: {Columns.Length} header cells inserted after '{best.name}' in '{group.name}' " +
                            $"(icon copy + label styled like {(template != null ? $"'{template.name}'" : "the row label")}).");
    }

    /// <summary>
    /// A header cell in the header row of <paramref name="best"/>: a copy of that icon (showing <paramref name="sprite"/>
    /// instead, if given). With a label: the icon smaller, at the top, and a small label under it. Without: the icon
    /// alone at full size, like the game's own stat headers (moved to the original's height by CheckHeaderAlignment).
    /// </summary>
    private static GameObject AddHeaderCell(RectTransform best, string name, string? label, Sprite? sprite, TMP_Text style,
        float width, float height, out RectTransform iconRt, out TMP_Text? text)
    {
        var cell = new GameObject(name, typeof(RectTransform)) { layer = best.gameObject.layer };
        cell.SetActive(false);
        var crt = (RectTransform)cell.transform;
        crt.SetParent(Staging, false);
        crt.sizeDelta = new Vector2(width, height);
        var cle = cell.AddComponent<LayoutElement>();
        cle.preferredWidth = width;
        cle.preferredHeight = height;

        var icon = UnityEngine.Object.Instantiate(best.gameObject, Staging, false);
        UiKit.StripGameComponents(icon);
        icon.name = "Icon";
        iconRt = (RectTransform)icon.transform;
        iconRt.SetParent(crt, false);
        if (icon.TryGetComponent<LayoutElement>(out var ile)) ile.ignoreLayout = true;
        iconRt.anchorMin = iconRt.anchorMax = new Vector2(0.5f, 1f);
        iconRt.pivot = new Vector2(0.5f, 1f);
        iconRt.sizeDelta = best.rect.size;
        iconRt.localScale = new Vector3(0.72f, 0.72f, 1f);
        iconRt.anchoredPosition = new Vector2(0f, -height * 0.04f);
        if (sprite != null && icon.GetComponentInChildren<Image>(true) is { } image) image.sprite = sprite;
        icon.SetActive(true);

        if (label == null)
        {
            iconRt.anchorMin = iconRt.anchorMax = iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.localScale = Vector3.one;
            iconRt.anchoredPosition = Vector2.zero;
            text = null;
            return Place(cell, best);
        }

        var labelGo = new GameObject("Label", typeof(RectTransform)) { layer = best.gameObject.layer };
        labelGo.SetActive(false);
        var lrt = (RectTransform)labelGo.transform;
        lrt.SetParent(crt, false);
        lrt.anchorMin = new Vector2(0f, 0f);
        lrt.anchorMax = new Vector2(1f, 0f);
        lrt.pivot = new Vector2(0.5f, 0f);
        lrt.sizeDelta = new Vector2(0f, height * 0.38f);
        lrt.anchoredPosition = Vector2.zero; // measured from here after layout, then placed by AlignHeaderLabel
        text = labelGo.AddComponent<TextMeshProUGUI>();
        text.font = style.font;
        if (style.fontSharedMaterial != null) text.fontSharedMaterial = style.fontSharedMaterial;
        text.color = style.color;
        text.fontStyle = FontStyles.Bold;
        text.fontSize = Mathf.Clamp(style.fontSize * 0.7f, 12f, 20f);
        text.enableAutoSizing = true;
        text.fontSizeMax = text.fontSize;
        text.fontSizeMin = 10f;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Overflow;
        text.raycastTarget = false;
        text.text = label;
        labelGo.SetActive(true);

        return Place(cell, best);
    }

    private static GameObject Place(GameObject cell, RectTransform best)
    {
        cell.transform.SetParent(best.parent, false);
        cell.transform.localScale = Vector3.one;
        cell.SetActive(true);
        return cell;
    }

    /// <summary>The "Taken" header icon (assets/taken.png, embedded): dizzy stars. Null if it can't be loaded; the glove stays.</summary>
    private static Sprite? TakenIcon()
    {
        if (_takenIconLoaded) return _takenIcon;
        _takenIconLoaded = true;
        try
        {
            using var stream = typeof(ScoreboardColumns).Assembly.GetManifestResourceStream("BonkBook.assets.taken.png");
            using var bytes = new MemoryStream();
            stream!.CopyTo(bytes);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave };
            if (!ImageConversion.LoadImage(tex, bytes.ToArray(), true)) throw new InvalidDataException("not a PNG");
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            _takenIcon = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            _takenIcon.hideFlags = HideFlags.HideAndDontSave;
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Scoreboard: Taken icon not loaded, using the knockouts icon: {e.Message}");
        }
        return _takenIcon;
    }

    /// <summary>
    /// The L medal (assets/taken-leader.png, embedded): the game's own silver scoreboard medal with a red ribbon and an
    /// L. Same pixel size, pivot and pixels per unit as the game's medal sprite, so it sits exactly like it. Null if it
    /// can't be loaded; then the Taken column has no medal.
    /// </summary>
    private static Sprite? LeaderMedal(GameObject gameMedal)
    {
        if (_leaderMedalLoaded) return _leaderMedal;
        _leaderMedalLoaded = true;
        try
        {
            var game = MedalImage(gameMedal)?.sprite;
            using var stream = typeof(ScoreboardColumns).Assembly.GetManifestResourceStream("BonkBook.assets.taken-leader.png");
            using var bytes = new MemoryStream();
            stream!.CopyTo(bytes);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            if (!ImageConversion.LoadImage(tex, bytes.ToArray(), true)) throw new InvalidDataException("not a PNG");
            tex.filterMode = game != null ? game.texture.filterMode : FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            var pivot = game != null && game.rect.width > 0f && game.rect.height > 0f
                ? new Vector2(game.pivot.x / game.rect.width, game.pivot.y / game.rect.height)
                : new Vector2(0.5f, 0.5f);
            _leaderMedal = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), pivot, game != null ? game.pixelsPerUnit : 100f);
            _leaderMedal.hideFlags = HideFlags.HideAndDontSave;
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Scoreboard: L medal not loaded, no medal in the Taken column: {e.Message}");
        }
        return _leaderMedal;
    }

    private static Image? MedalImage(GameObject medal) =>
        medal.GetComponent<Image>() ?? medal.GetComponentInChildren<Image>(true);

    private static bool SetMedalSprite(GameObject medal, Sprite sprite)
    {
        var image = MedalImage(medal);
        if (image == null) return false;
        image.sprite = sprite;
        image.color = Color.white; // the game may tint its medal images; ours carries its own colours
        return true;
    }

    private static Transform? FindLeaderMedal(Transform cell)
    {
        foreach (var t in cell.GetComponentsInChildren<Transform>(true))
            if (t.name.EndsWith(LeaderMedalSuffix, StringComparison.Ordinal)) return t;
        return null;
    }

    /// <summary>
    /// The L medal in the Taken column: on every shown row with the most knockouts taken (all of them on a tie, like the
    /// game's own medals), none while that is 0.
    /// </summary>
    private static void UpdateLeaderMedals()
    {
        int max = 0;
        foreach (var row in Rows.Values)
            if (Counts(row)) max = Mathf.Max(max, row.Taken);
        foreach (var row in Rows.Values)
        {
            if (row.TakenMedal == null) continue;
            bool on = max > 0 && Counts(row) && row.Taken == max;
            if (row.TakenMedal.activeSelf != on) row.TakenMedal.SetActive(on);
        }

        static bool Counts(Row r) => r.Alive && r.Guid != 0 && r.Entry.gameObject.activeSelf && Shown(r);
    }

    private static bool IsOurs(string name) => Array.Exists(Columns, c => c.Cell == name || c.Header == name);

    /// <summary>
    /// After a layout pass with the new header cells: the original knockouts header must still be above the row's
    /// knockouts cell. If the header group is aligned differently than the rows (e.g. left- instead of right-aligned),
    /// shift its children back via the group's padding, once.
    /// </summary>
    private static void CheckHeaderAlignment()
    {
        var corners = new Vector3[4];
        foreach (var h in Headers)
        {
            if (h.Checked) continue;
            h.Checked = true;
            if (h.Group == null || h.Original == null || h.Clones[0] == null || h.Row.Source == null || !h.Row.Alive) continue;
            if (!h.Row.Entry.gameObject.activeInHierarchy) { h.Checked = false; continue; }

            float Center(RectTransform rt)
            {
                rt.GetWorldCorners(corners);
                return (corners[0].x + corners[2].x) * 0.5f;
            }

            float Middle(RectTransform rt)
            {
                rt.GetWorldCorners(corners);
                return (corners[0].y + corners[1].y) * 0.5f;
            }

            h.Row.Source.GetWorldCorners(corners);
            float colWidth = corners[2].x - corners[0].x;
            float delta = Center(h.Original) - Center(h.Row.Source);
            if (Mathf.Abs(delta) > Mathf.Max(colWidth * 0.1f, 2f) && h.Group.TryGetComponent<HorizontalLayoutGroup>(out var g))
            {
                float scale = Mathf.Approximately(h.Group.lossyScale.x, 0f) ? 1f : h.Group.lossyScale.x;
                int dx = Mathf.RoundToInt(-delta / scale);
                float align = (int)g.childAlignment % 3 * 0.5f; // 0 left, 0.5 center, 1 right
                var pad = g.padding;
                if (align < 0.25f) pad.left += dx;
                else if (align > 0.75f) pad.right -= dx;
                else pad.left += 2 * dx;
                g.padding = pad;
                LayoutRebuilder.MarkLayoutForRebuild(h.Group);
                Plugin.Log.LogInfo($"Scoreboard: header row was {delta:0.#} px off the rows after inserting the columns; " +
                                   $"shifted '{h.Group.name}' by {dx} (alignment {g.childAlignment}).");
            }
            else
            {
                float off = Center((RectTransform)h.Clones[0].transform) - Center((RectTransform)h.Row.Cells[0].transform);
                Plugin.Log.LogDebug($"Scoreboard header aligned (knockouts header off by {delta:0.#} px, first added header off by {off:0.#} px).");
            }
            for (int i = 0; i < Columns.Length; i++)
            {
                if (h.Labels[i] is { } label) AlignHeaderLabel(h, label, h.Icons[i]);
                else if (h.Icons[i] != null) h.Icons[i].position += new Vector3(0f, Middle(h.Original) - Middle(h.Icons[i]), 0f);
            }
        }
    }

    /// <summary>
    /// Lower an added header's label ("vs You") towards the baseline of the header's own text ("Ping"), and in any case clear of the
    /// icon above it (at most a quarter of the header height), then apply <see cref="HeaderLabelLowering"/> of that,
    /// measured from <see cref="HeaderLabelRestY"/>. Cosmetic: failures are ignored.
    /// </summary>
    private static void AlignHeaderLabel(Header h, TMP_Text label, RectTransform icon)
    {
        try
        {
            if (label == null || icon == null) return;
            float scale = label.rectTransform.lossyScale.y;
            if (Mathf.Abs(scale) < 1e-6f) return;
            label.ForceMeshUpdate();
            if (label.textInfo == null || label.textInfo.lineCount == 0) return;

            float dy = 0f; // world units; negative = down
            if (h.Template != null && h.Template.isActiveAndEnabled)
            {
                h.Template.ForceMeshUpdate();
                var ti = h.Template.textInfo;
                if (ti != null && ti.lineCount > 0)
                    dy = Baseline(h.Template, ti.lineInfo[0].baseline) - Baseline(label, label.textInfo.lineInfo[0].baseline);
            }
            // Clear of the icon: the text's top at least 2 px (header units) under the icon's bottom.
            var corners = new Vector3[4];
            icon.GetWorldCorners(corners);
            float iconBottom = corners[0].y;
            float textTop = label.transform.TransformPoint(new Vector3(0f, label.textBounds.max.y, 0f)).y;
            dy = Mathf.Min(dy, iconBottom - 2f * scale - textTop);

            float local = Mathf.Clamp(dy / scale, -h.Height * 0.25f, 0f);
            var pos = label.rectTransform.anchoredPosition;
            float rest = h.Height * HeaderLabelRestY;
            float lowered = pos.y + local;
            pos.y = rest + HeaderLabelLowering * (lowered - rest);
            label.rectTransform.anchoredPosition = pos;
            Plugin.Log.LogDebug($"Scoreboard: '{label.text}' label at {pos.y:0.#} px (rest {rest:0.#}, fully lowered {lowered:0.#}).");
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Scoreboard: header label alignment skipped: {e.Message}");
        }
    }

    private static float Baseline(TMP_Text text, float localBaseline) =>
        text.transform.TransformPoint(new Vector3(0f, localBaseline, 0f)).y;

    // ---------------------------------------------------------------- helpers

    private static void SetCells(Row row)
    {
        bool local = row.Guid != 0 && row.Guid == PlayerIdentity.LocalGuid;
        string? key = null;
        if (row.Guid != 0 && !local)
        {
            DebugKey(row.Guid, ref key);
            key ??= PlayerIdentity.Resolve(row.Guid).Key;
        }
        row.Taken = Taken(Plugin.Tracker.Match, key, local);
        SetCell(row.Texts[TakenColumn], row.Taken.ToString(), false);
        SetCell(row.Texts[VsYouColumn], VsYou(key, local, out bool big), big);
    }

    private static void SetCell(TMP_Text text, string value, bool big)
    {
        text.text = value;
        if (text.enableAutoSizing != big)
        {
            text.enableAutoSizing = big;
            if (!big) text.fontSize = text.fontSizeMax;
        }
    }

    /// <summary>
    /// How often the player was knocked out in <paramref name="view"/>: by you plus by the others (no self knockouts,
    /// like the game's knockouts column, which only counts knockouts credited to a player).
    /// </summary>
    private static int Taken(StatsView view, string? key, bool local)
    {
        if (local) return view.Totals.KnockoutsReceived;
        if (key == null) return 0;
        int n = view.Opponents.TryGetValue(key, out var o) ? o.KnockedOutByMe : 0;
        foreach (var p in view.Pairs)
            if (p.Victim == key) n += p.Knockouts;
        return n;
    }

    private static string VsYou(string? key, bool local, out bool big)
    {
        big = false;
        if (local)
        {
#if DEBUG
            if (DebugTools.Enabled && !AutoScreenshots.Showcase)
            {
                big = DebugTools.LargeNumbers;
                return big ? Pair(1234, 567) : Pair(3, 1); // sample values to preview the column solo
            }
#endif
            return OwnRow;
        }

        var tracker = Plugin.Tracker;
        StatsView view = _range switch
        {
            ScoreboardRange.AllTime => tracker.AllTime,
            ScoreboardRange.Session => tracker.Session,
            _ => tracker.Match,
        };
        int dealt = 0, received = 0;
        if (key != null && view.Opponents.TryGetValue(key, out var o))
        {
            dealt = o.KnockedOutByMe;
            received = o.KnockedMeOut;
        }
        big = dealt >= 100 || received >= 100;
        return Pair(dealt, received);
    }

    /// <summary>"3 / 1": non-zero numbers bold and coloured (green = you KO'd them, red = they KO'd you), zeros plain.</summary>
    private static string Pair(int dealt, int received)
    {
        static string N(int v, string color) => v > 0 ? $"<color={color}><b>{v}</b></color>" : "0";
        return $"{N(dealt, DealtColor)} / {N(received, ReceivedColor)}";
    }

    // Separate, non-inlined: publicized private fields; a game update removing them throws here (caught by callers).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TMP_Text? GetKnockoutsLabel(ScoreboardEntry entry) => entry.knockouts;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GameObject? GetKnockoutMedal(ScoreboardEntry entry) => entry.knockoutMedal;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Image? GetInfoBackground(ScoreboardEntry entry) => entry.infoBackground;

    private static void Disable(string reason)
    {
        if (_disabled) return;
        _disabled = true;
        Plugin.Log.LogWarning($"Scoreboard integration disabled for this session: {reason}");
        foreach (var row in Rows.Values)
        {
            try
            {
                foreach (var cell in row.Cells) if (cell != null) cell.SetActive(false);
                Unwiden(row);
            }
            catch (Exception) { /* best effort */ }
        }
        foreach (var h in Headers)
        {
            try { foreach (var clone in h.Clones) if (clone != null) clone.SetActive(false); }
            catch (Exception) { /* best effort */ }
        }
    }
}
