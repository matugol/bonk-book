using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using KnockoutStats.Ui;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KnockoutStats;

public enum ScoreboardRange
{
    Match,
    Session,
    AllTime,
}

/// <summary>
/// Adds a "vs You" column to the game's Tab scoreboard: "&lt;you KO'd them&gt; / &lt;they KO'd you&gt;" per row.
///
/// Driven by a postfix on ScoreboardEntry.PopulateWith (see Patches/ScoreboardPatches.cs). The game pools rows and
/// calls PopulateWith again on every refresh, so each row gets its cell once and it is reused.
///
/// Row layout (from the debug dump): the row's "Stats" HorizontalLayoutGroup (child sizes not controlled, fixed
/// preferred width via LayoutElement) holds Wins | Finishes | Strokes | Knockouts | Ping cells of 100/90 px. The cell is
/// a clone of the whole "Knockouts" cell (medal hidden), inserted right after it; "Stats" is widened by one cell and the
/// row's info background (stretched, ignoreLayout) shrunk by the same amount, so the name area gives up the space and
/// nothing overlaps Ping.
///
/// Header: the header cell above the knockouts column (an icon in a HorizontalLayoutGroup, found by position) gets a
/// "vs You" label inserted after it, cloned from a text header of that group ("Score"/"Ping"). After the next layout
/// pass the original knockouts header is compared with the row's knockouts cell; if the header group moved differently
/// than the rows (alignment), its padding is corrected once.
///
/// Anything unexpected: logged once, the changes are undone and the integration is off for the rest of the session.
/// If the knockouts label is not inside a layout group, the old fallback (manual placement right of the row) is used.
/// </summary>
internal static class ScoreboardColumns
{
    private const string CellName = "KnockoutStats_VsYou";
    private const string HeaderName = "KnockoutStats_VsYouHeader";
    private const string HeaderText = "vs You";
    private const string DealtColor = "#2E9E44";
    private const string ReceivedColor = "#D64535";

    private sealed class Row
    {
        public ScoreboardEntry Entry = null!;
        public GameObject Cell = null!;
        public TMP_Text Text = null!;
        public RectTransform Source = null!; // the original knockouts cell (layout child or the label itself)
        public bool InLayout;
        public bool Placed;
        public ulong Guid;

        // Widening applied to the row (undone on Disable).
        public float Widened;
        public LayoutElement? StatsLayout;
        public RectTransform? InfoBackground;
        public bool InfoOnLeft; // background left of the stats: shrink its right edge
    }

    private sealed class Header
    {
        public RectTransform Group = null!;
        public RectTransform Original = null!; // header cell above the knockouts column
        public GameObject Clone = null!;
        public Row Row = null!;
        public bool Checked;
    }

    private static ScoreboardRange _range = ScoreboardRange.Match;
    private static bool _enabled;
    private static bool _disabled;
    private static bool _dumpedRow;
    private static ScoreboardEntry? _pendingDump;
    private static bool _dumpedScoreboard;
    private static int _shownVersion = -1;
    private static Transform? _staging;

    private static readonly Dictionary<int, Row> Rows = new();
    /// <summary>Row parents (entryParent / red / blue team parents) whose header was handled (instance ids).</summary>
    private static readonly HashSet<int> HeaderDoneFor = new();
    private static readonly List<Header> Headers = new();
    private static readonly List<int> DeadRows = new();

    public static void Configure(bool enabled, ScoreboardRange range)
    {
        _enabled = enabled;
        _range = range;
    }

    // ---------------------------------------------------------------- called from the PopulateWith postfix

    public static void OnPopulate(ScoreboardEntry entry, ulong playerGuid)
    {
        if (!_enabled || _disabled || entry == null) return;
        try
        {
            // Dumped on the next frame, after a layout pass, so RectTransform sizes are real.
            if (Plugin.DebugMode && !_dumpedRow)
            {
                _dumpedRow = true;
                _pendingDump = entry;
            }

            var row = GetOrCreateRow(entry);
            if (row == null) return;
            row.Guid = playerGuid;
            SetCell(row.Text, playerGuid);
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
        if (_pendingDump != null)
        {
            // Also runs when the integration got disabled: that's when the dump is most useful.
            var entry = _pendingDump;
            _pendingDump = null;
            try { Canvas.ForceUpdateCanvases(); }
            catch (Exception) { /* dump anyway */ }
            DumpRow(entry);
        }
        if (_disabled || Rows.Count == 0) return;
        try
        {
            if (!ScoreboardVisible()) return;

            bool needsLayout = false;
            foreach (var row in Rows.Values)
            {
                if (row.Entry == null || row.Cell == null || !row.Entry.gameObject.activeInHierarchy) continue;
                if (!row.Placed || !HeaderDoneFor.Contains(ParentId(row.Entry))) { needsLayout = true; break; }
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
                    if (row.Entry == null || row.Cell == null) { DeadRows.Add(kv.Key); continue; }
                    if (!row.Entry.gameObject.activeInHierarchy) continue;
                    if (!row.Placed) PlaceManually(row);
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
                    if (row.Text != null && row.Entry != null) SetCell(row.Text, row.Guid);
            }

            if (Plugin.DebugMode && !_dumpedScoreboard)
            {
                _dumpedScoreboard = true;
                DumpScoreboard();
            }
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
            var go = new GameObject("KnockoutStats.Staging") { hideFlags = HideFlags.HideAndDontSave };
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
        if (Rows.TryGetValue(id, out var row) && row.Cell != null && row.Text != null) return row;

        var label = GetKnockoutsLabel(entry);
        if (label == null)
        {
            Disable("ScoreboardEntry.knockouts is not set on this row; unexpected scoreboard layout");
            return null;
        }

        var source = FindLayoutChild(entry.transform, label.transform, out bool inLayout);
        if (source is not RectTransform sourceRect)
        {
            Disable($"knockouts cell '{source.name}' has no RectTransform; unexpected scoreboard layout");
            return null;
        }

        // Reuse a clone that survived (e.g. our cache lost track of it) instead of duplicating it.
        var existing = source.parent != null ? source.parent.Find(CellName) : null;
        GameObject clone;
        if (existing != null)
        {
            clone = existing.gameObject;
        }
        else
        {
            clone = UnityEngine.Object.Instantiate(source.gameObject, Staging, false);
            UiKit.StripGameComponents(clone);
            clone.transform.SetParent(source.parent, false);
        }
        clone.name = CellName;

        // Hide the clone's copy of the knockouts medal (it's a child of the cell in the original, if anywhere).
        var medal = GetKnockoutMedal(entry);
        if (medal != null && medal.transform != source && medal.transform.IsChildOf(source))
        {
            var medalCopy = clone.transform.Find(UiKit.RelativePath(source, medal.transform));
            if (medalCopy != null)
            {
                medalCopy.gameObject.SetActive(false);
                medalCopy.name += " (KnockoutStats hidden)"; // the game never touches the copy; keep it off
            }
        }

        TMP_Text? text = label.transform == source
            ? clone.GetComponent<TMP_Text>()
            : clone.transform.Find(UiKit.RelativePath(source, label.transform))?.GetComponent<TMP_Text>();
        if (text == null)
        {
            UnityEngine.Object.Destroy(clone);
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

        row = new Row
        {
            Entry = entry,
            Cell = clone,
            Text = text,
            Source = sourceRect,
            InLayout = inLayout,
            Placed = inLayout, // layout groups position it; otherwise placed on the next Tick
        };

        if (inLayout)
        {
            clone.transform.SetSiblingIndex(source.GetSiblingIndex() + 1);
            if (existing == null) Widen(row);
        }
        else
        {
            IgnoreParentLayout(clone);
        }
        clone.SetActive(true);

        Rows[id] = row;
        Plugin.Log.LogDebug($"Scoreboard: added '{CellName}' to row {entry.name} " +
                            (inLayout ? $"(after '{source.name}' in '{source.parent!.name}', widened by {row.Widened:0})" : "(manual placement)"));
        return row;
    }

    /// <summary>
    /// Make room for the new cell: grow the stats group's fixed preferred width by one cell and shrink the stretched
    /// info background (which is sized to end where the stats begin) by the same amount.
    /// </summary>
    private static void Widen(Row row)
    {
        var stats = row.Source.parent as RectTransform;
        if (stats == null) return;
        float w = row.Source.rect.width > 1f ? row.Source.rect.width : row.Source.sizeDelta.x;
        if (stats.TryGetComponent<HorizontalLayoutGroup>(out var group)) w += group.spacing;
        if (w <= 1f) return;
        row.Widened = w;

        if (stats.TryGetComponent<LayoutElement>(out var le) && le.preferredWidth > 0f)
        {
            le.preferredWidth += w;
            if (le.minWidth > 0f) le.minWidth += w;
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
                if (row.InfoOnLeft) rt.offsetMax -= new Vector2(w, 0f);
                else rt.offsetMin += new Vector2(w, 0f);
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
    /// Walk up from the label to the first ancestor (inside the row) that has a HorizontalLayoutGroup; return the
    /// layout group's child on that path. If there is none, return the label itself (manual placement).
    /// </summary>
    private static Transform FindLayoutChild(Transform root, Transform label, out bool inLayout)
    {
        // The column cell is the HIGHEST ancestor of the label that still holds only this one label and sits in a
        // HorizontalLayoutGroup. E.g. Stats(HLG) > Knockouts(HLG: medal + label) > Knockouts Label: the cell is
        // "Knockouts", not the label inside it (0.3.0 stopped at the label and put the clone inside the cell).
        Transform? cell = null;
        var t = label;
        while (t != null && t != root)
        {
            if (t != label && t.GetComponentsInChildren<TMP_Text>(true).Length > 1) break; // a whole stats panel
            if (t.parent != null && t.parent.GetComponent<HorizontalLayoutGroup>() != null) cell = t;
            t = t.parent;
        }
        inLayout = cell != null;
        return cell ?? label;
    }

    /// <summary>Manually placed clones must not be moved by a (vertical/grid) layout group of their parent.</summary>
    private static void IgnoreParentLayout(GameObject clone)
    {
        var le = clone.GetComponent<LayoutElement>();
        if (le == null) le = clone.AddComponent<LayoutElement>();
        le.ignoreLayout = true;
    }

    /// <summary>No layout group: put the clone to the right of the rightmost element in the row.</summary>
    private static void PlaceManually(Row row)
    {
        row.Placed = true;
        if (row.InLayout) return;

        float maxRight = float.NegativeInfinity;
        var corners = new Vector3[4];
        foreach (var rt in row.Entry.GetComponentsInChildren<RectTransform>(false))
        {
            if (rt.transform.IsChildOf(row.Cell.transform)) continue;
            if (rt.rect.width <= 0.01f) continue;
            rt.GetWorldCorners(corners);
            if (corners[2].x > maxRight) maxRight = corners[2].x;
        }
        if (float.IsNegativeInfinity(maxRight)) return;

        row.Source.GetWorldCorners(corners);
        float srcLeft = corners[0].x;
        float width = corners[2].x - corners[0].x;
        float dx = maxRight + width * 0.15f - srcLeft;
        row.Cell.transform.position = row.Source.position + new Vector3(dx, 0f, 0f);
    }

    // ---------------------------------------------------------------- header

    private static int ParentId(ScoreboardEntry entry) =>
        entry.transform.parent != null ? entry.transform.parent.GetInstanceID() : 0;

    /// <summary>
    /// Find the header cell above this row's knockouts column: a child of a HorizontalLayoutGroup outside the rows,
    /// horizontally centred on the column, at most ~2.5 row heights above the top of the row list. Insert a
    /// "vs You" label right after it. If none is found, the column just has no header.
    /// </summary>
    private static void EnsureHeader(Row row)
    {
        int parentId = ParentId(row.Entry);
        if (!HeaderDoneFor.Add(parentId)) return;
        if (!row.InLayout)
        {
            Plugin.Log.LogInfo("Scoreboard: column placed manually; no 'vs You' header.");
            return;
        }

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
        // knockouts cell moved left by one column, so the untouched header's knockouts icon is above where the cell
        // WAS - i.e. above our clone. Matching against the moved cell picked the column to its left in 0.3.1.
        if (row.InfoOnLeft && row.Cell.transform is RectTransform cellRt)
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
            if (rt.name == HeaderName || rt.name == CellName) continue;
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
            Plugin.Log.LogInfo("Scoreboard: no header cell found above the knockouts column; the 'vs You' column has no header.");
            return;
        }
        if (group.Find(HeaderName) != null) return;

        // Text style: a label of the same header row ("Ping", "Score"), else the row's own label.
        TMP_Text? template = null;
        foreach (Transform child in group)
        {
            if (child.name == HeaderName || !child.TryGetComponent<TMP_Text>(out var t)) continue;
            if (template == null || child.name.IndexOf("Ping", StringComparison.OrdinalIgnoreCase) >= 0) template = t;
        }
        var style = template != null ? template : row.Text;

        // Same shift as the rows got (cell + spacing), so the header cells before it move exactly like the row cells.
        float spacing = group.TryGetComponent<HorizontalLayoutGroup>(out var hg) ? hg.spacing : 0f;
        float headerWidth = row.Widened > 0f ? Mathf.Max(40f, row.Widened - spacing) : best.rect.width;
        float headerHeight = Mathf.Max(best.rect.height, template != null ? template.rectTransform.rect.height : 0f);
        if (headerHeight < 30f) headerHeight = 60f;

        // The new header cell: a copy of the knockout icon cell (smaller, at the top) with "vs You" under it.
        var cell = new GameObject(HeaderName, typeof(RectTransform)) { layer = best.gameObject.layer };
        cell.SetActive(false);
        var crt = (RectTransform)cell.transform;
        crt.SetParent(Staging, false);
        crt.sizeDelta = new Vector2(headerWidth, headerHeight);
        var cle = cell.AddComponent<LayoutElement>();
        cle.preferredWidth = headerWidth;
        cle.preferredHeight = headerHeight;

        var icon = UnityEngine.Object.Instantiate(best.gameObject, Staging, false);
        UiKit.StripGameComponents(icon);
        icon.name = "Icon";
        var irt = (RectTransform)icon.transform;
        irt.SetParent(crt, false);
        if (icon.TryGetComponent<LayoutElement>(out var ile)) ile.ignoreLayout = true;
        irt.anchorMin = irt.anchorMax = new Vector2(0.5f, 1f);
        irt.pivot = new Vector2(0.5f, 1f);
        irt.sizeDelta = best.rect.size;
        irt.localScale = new Vector3(0.72f, 0.72f, 1f);
        irt.anchoredPosition = new Vector2(0f, -headerHeight * 0.04f);
        icon.SetActive(true);

        var labelGo = new GameObject("Label", typeof(RectTransform)) { layer = best.gameObject.layer };
        labelGo.SetActive(false);
        var lrt = (RectTransform)labelGo.transform;
        lrt.SetParent(crt, false);
        lrt.anchorMin = new Vector2(0f, 0f);
        lrt.anchorMax = new Vector2(1f, 0f);
        lrt.pivot = new Vector2(0.5f, 0f);
        lrt.sizeDelta = new Vector2(0f, headerHeight * 0.38f);
        lrt.anchoredPosition = new Vector2(0f, headerHeight * 0.02f);
        var text = labelGo.AddComponent<TextMeshProUGUI>();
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
        text.text = HeaderText;
        labelGo.SetActive(true);

        crt.SetParent(group, false);
        crt.localScale = Vector3.one;
        crt.SetSiblingIndex(best.GetSiblingIndex() + 1);
        cell.SetActive(true);
        var clone = cell;

        Headers.Add(new Header { Group = group, Original = best, Clone = clone, Row = row });
        Plugin.Log.LogDebug($"Scoreboard: header '{HeaderText}' inserted after '{best.name}' in '{group.name}' " +
                            $"(icon copy + label styled like {(template != null ? $"'{template.name}'" : "the row label")}).");
    }

    /// <summary>
    /// After a layout pass with the new header cell: the original knockouts header must still be above the row's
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
            if (h.Group == null || h.Original == null || h.Clone == null || h.Row.Source == null || h.Row.Cell == null) continue;
            if (!h.Row.Entry.gameObject.activeInHierarchy) { h.Checked = false; continue; }

            float Center(RectTransform rt)
            {
                rt.GetWorldCorners(corners);
                return (corners[0].x + corners[2].x) * 0.5f;
            }

            h.Row.Source.GetWorldCorners(corners);
            float colWidth = corners[2].x - corners[0].x;
            float delta = Center(h.Original) - Center(h.Row.Source);
            bool corrected = false;
            if (Mathf.Abs(delta) > Mathf.Max(colWidth * 0.1f, 2f) && h.Group.TryGetComponent<HorizontalLayoutGroup>(out var g))
            {
                corrected = true;
                float scale = Mathf.Approximately(h.Group.lossyScale.x, 0f) ? 1f : h.Group.lossyScale.x;
                int dx = Mathf.RoundToInt(-delta / scale);
                float align = (int)g.childAlignment % 3 * 0.5f; // 0 left, 0.5 center, 1 right
                var pad = g.padding;
                if (align < 0.25f) pad.left += dx;
                else if (align > 0.75f) pad.right -= dx;
                else pad.left += 2 * dx;
                g.padding = pad;
                LayoutRebuilder.MarkLayoutForRebuild(h.Group);
                Plugin.Log.LogInfo($"Scoreboard: header row was {delta:0.#} px off the rows after inserting 'vs You'; " +
                                   $"shifted '{h.Group.name}' by {dx} (alignment {g.childAlignment}).");
            }
            else if (Plugin.DebugMode)
            {
                float off = Center((RectTransform)h.Clone.transform) - Center((RectTransform)h.Row.Cell.transform);
                Plugin.Log.LogInfo($"[DEBUG] Scoreboard header aligned (knockouts header off by {delta:0.#} px, 'vs You' header off by {off:0.#} px).");
            }
            LogColumnPositions(h, corrected);
        }
    }

    /// <summary>
    /// One log line per header: for each header item, its x centre and the x centre of the matching row element
    /// (by name: "Wins title" -> "Wins", our header -> our cell), in canvas units, and the difference.
    /// </summary>
    private static void LogColumnPositions(Header h, bool relayout)
    {
        try
        {
            if (relayout) Canvas.ForceUpdateCanvases();
            var canvas = h.Group.GetComponentInParent<Canvas>();
            Transform space = canvas != null ? canvas.rootCanvas.transform : h.Group.root;
            var corners = new Vector3[4];
            float X(RectTransform rt)
            {
                rt.GetWorldCorners(corners);
                return space.InverseTransformPoint((corners[0] + corners[2]) * 0.5f).x;
            }

            var rowParts = h.Row.Entry.GetComponentsInChildren<RectTransform>(false);
            var sb = new StringBuilder("Scoreboard columns (header x / row x / diff, canvas units):");
            foreach (Transform child in h.Group)
            {
                if (!child.gameObject.activeInHierarchy || child is not RectTransform hrt) continue;
                RectTransform? match = null;
                if (child.name == HeaderName) match = h.Row.Cell.transform as RectTransform;
                else
                {
                    foreach (var part in rowParts)
                    {
                        if (part.name.Length < 3 || part.name == CellName || part.IsChildOf(h.Row.Cell.transform)) continue;
                        if (!child.name.StartsWith(part.name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (match == null || part.name.Length > match.name.Length) match = part;
                    }
                }
                float hx = X(hrt);
                if (match == null) sb.Append($" | {child.name} {hx:0}/-");
                else
                {
                    float rx = X(match);
                    sb.Append($" | {child.name} {hx:0}/{rx:0}/{hx - rx:+0;-0;0}");
                }
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Scoreboard: column position log failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- helpers

    private static void SetCell(TMP_Text text, ulong playerGuid)
    {
        text.text = Format(playerGuid, out bool big);
        if (text.enableAutoSizing != big)
        {
            text.enableAutoSizing = big;
            if (!big) text.fontSize = text.fontSizeMax;
        }
    }

    private static string Format(ulong playerGuid, out bool big)
    {
        big = false;
        if (playerGuid != 0 && playerGuid == PlayerIdentity.LocalGuid)
        {
            if (!Plugin.DebugMode) return "";
            big = Plugin.Tracker.DebugLargeNumbers;
            return big ? Pair(1234, 567) : Pair(3, 1); // debug: sample values to preview the column solo
        }

        var tracker = Plugin.Tracker;
        StatsView view = _range switch
        {
            ScoreboardRange.AllTime => tracker.AllTime,
            ScoreboardRange.Session => tracker.Session,
            _ => tracker.Match,
        };
        int dealt = 0, received = 0;
        if (playerGuid != 0)
        {
            var key = PlayerIdentity.Resolve(playerGuid).Key;
            if (view.Opponents.TryGetValue(key, out var o))
            {
                dealt = o.KnockedOutByMe;
                received = o.KnockedMeOut;
            }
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

    private static string RelativePath(Transform root, Transform target) => UiKit.RelativePath(root, target);

    private static void Disable(string reason)
    {
        if (_disabled) return;
        _disabled = true;
        Plugin.Log.LogWarning($"Scoreboard integration disabled for this session: {reason}");
        foreach (var row in Rows.Values)
        {
            try
            {
                if (row.Cell != null) row.Cell.SetActive(false);
                Unwiden(row);
            }
            catch (Exception) { /* best effort */ }
        }
        foreach (var h in Headers)
        {
            try { if (h.Clone != null) h.Clone.SetActive(false); }
            catch (Exception) { /* best effort */ }
        }
    }

    // ---------------------------------------------------------------- debug dumps ([Debug] EnableDebugKeys)

    private static void DumpRow(ScoreboardEntry entry)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[DEBUG] Scoreboard row hierarchy ({entry.name}, prefab row of {entry.transform.parent?.name ?? "<no parent>"}):");
            var label = GetKnockoutsLabel(entry);
            if (label != null) sb.AppendLine($"  knockouts label = {RelativePath(entry.transform, label.transform)}");
            var medal = GetKnockoutMedal(entry);
            if (medal != null) sb.AppendLine($"  knockoutMedal   = {RelativePath(entry.transform, medal.transform)}");
            DumpTransform(sb, entry.transform, 1, 12);
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogInfo($"[DEBUG] Scoreboard row dump failed: {e.Message}");
        }
    }

    private static void DumpScoreboard()
    {
        try
        {
            if (!SingletonBehaviour<Scoreboard>.HasInstance) return;
            var root = SingletonBehaviour<Scoreboard>.Instance.transform;
            var sb = new StringBuilder();
            sb.AppendLine("[DEBUG] Scoreboard labels outside rows (path | text | world center | size):");
            var corners = new Vector3[4];
            foreach (var t in root.GetComponentsInChildren<TMP_Text>(false))
            {
                if (t.GetComponentInParent<ScoreboardEntry>(true) != null) continue;
                t.rectTransform.GetWorldCorners(corners);
                var c = (corners[0] + corners[2]) * 0.5f;
                sb.AppendLine($"  {RelativePath(root, t.transform)} | \"{Trim(t.text)}\" | ({c.x:0},{c.y:0}) | {t.rectTransform.rect.size}" +
                              $" | layout parent: {LayoutDesc(t.transform.parent)}");
            }
            var normal = GetDefaultScoreboard(SingletonBehaviour<Scoreboard>.Instance);
            if (normal != null)
            {
                sb.AppendLine("[DEBUG] Scoreboard header hierarchy (rows excluded):");
                DumpTransform(sb, normal.transform, 1, 4, skipRows: true);
            }
            foreach (var row in Rows.Values)
            {
                if (row.Cell == null) continue;
                row.Cell.GetComponent<RectTransform>()?.GetWorldCorners(corners);
                sb.AppendLine($"  our cell in {row.Entry.name}: world ({(corners[0].x + corners[2].x) * 0.5f:0},{(corners[0].y + corners[1].y) * 0.5f:0}), " +
                              $"inLayout={row.InLayout}");
                break;
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogInfo($"[DEBUG] Scoreboard dump failed: {e.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GameObject? GetDefaultScoreboard(Scoreboard sb) => sb.defaultScoreboard;

    private static void DumpTransform(StringBuilder sb, Transform t, int depth, int maxDepth, bool skipRows = false)
    {
        if (skipRows && t.GetComponent<ScoreboardEntry>() != null) return;
        var indent = new string(' ', depth * 2);
        var comps = new List<string>();
        foreach (var c in t.GetComponents<Component>())
        {
            if (c == null || c is Transform) continue;
            comps.Add(c.GetType().Name);
        }
        sb.Append($"{indent}{t.name}{(t.gameObject.activeSelf ? "" : " (inactive)")} [{string.Join(", ", comps)}]");
        if (t is RectTransform rt)
            sb.Append($" size={rt.rect.size} pos={rt.anchoredPosition} anchors={rt.anchorMin}-{rt.anchorMax} pivot={rt.pivot}");
        var layout = LayoutDesc(t);
        if (layout != "none") sb.Append($" layout={layout}");
        if (t.TryGetComponent<LayoutElement>(out var le))
            sb.Append($" LE(min={le.minWidth} pref={le.preferredWidth} flex={le.flexibleWidth} ignore={le.ignoreLayout})");
        if (t.TryGetComponent<Image>(out var img) && img.sprite != null) sb.Append($" sprite={img.sprite.name}");
        if (t.TryGetComponent<TMP_Text>(out var text))
            sb.Append($" text=\"{Trim(text.text)}\" fontSize={text.fontSize} align={text.alignment}");
        sb.AppendLine();
        if (depth >= maxDepth) return;
        for (int i = 0; i < t.childCount; i++) DumpTransform(sb, t.GetChild(i), depth + 1, maxDepth, skipRows);
    }

    private static string LayoutDesc(Transform? t)
    {
        if (t == null) return "none";
        if (t.TryGetComponent<HorizontalOrVerticalLayoutGroup>(out var g))
            return $"{g.GetType().Name}(spacing={g.spacing}, ctrlW={g.childControlWidth}, expandW={g.childForceExpandWidth}, pad={g.padding})";
        if (t.TryGetComponent<LayoutGroup>(out var lg)) return lg.GetType().Name;
        return "none";
    }

    private static string Trim(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s!.Replace("\n", " ");
        return s.Length > 40 ? s.Substring(0, 40) + "..." : s;
    }
}
