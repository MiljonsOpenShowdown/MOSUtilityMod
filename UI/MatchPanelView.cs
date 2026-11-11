using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using MOSUtilityMod.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MOSUtilityMod.UI
{
    [ViewDefinition("MOSUtilityMod.UI.MatchPanelView.bsml")]
    internal class MatchPanelView : BSMLAutomaticViewController
    {
        private const int MaxDefaultRows = 9;
        private const int MaxCompactRowsPerColumn = 10;
        private const int MaxRows = MaxCompactRowsPerColumn * 2;
        private const float BorderWidth = 0.3f; // below LayoutGroup's int-only padding, so drawn as a separate image
        private const float DefaultDesignWidth = 108f; // one 102-unit card + 2 x 3 panel padding (see the .bsml)
        private const double StartingGraceMs = 5000; // how long a starting count may sit at 0 before the clearing snapshot is assumed lost
        private const float CompactDesignWidth = 212f; // two 102-unit cards + 2-unit gap + 2 x 3 panel padding

        private static readonly Color PanelBg = Hex(0x0a0a0a, 0.92f);
        private static readonly Color PanelBorder = Hex(0x262626);
        private static readonly Color Player1 = Hex(0x206bff);
        private static readonly Color Player2 = Hex(0xde0046);

        private readonly CoverCache _covers = new CoverCache();
        private readonly List<object> _rows = NewRows(MaxRows); // one pool of identical cards for both layouts
        private bool _cardsInGrid;
        private bool _parsed;
        private bool _failed;
        private bool _loggedFirstMap;
        private Snapshot _pending;
        private TimeoutInfo _timeout; // the running timeout shown instead of the pool; null otherwise
        private StartingInfo _starting; // the map-starting count shown instead of the pool; null otherwise (never set together with _timeout)
        private int _shownSeconds = -1;

        [UIObject("panel-border")] private readonly GameObject _panelBorder = null;
        [UIObject("panel")] private readonly GameObject _panel = null;
        [UIComponent("eyebrow")] private readonly TextMeshProUGUI _eyebrow = null;
        [UIComponent("coordinator")] private readonly TextMeshProUGUI _coordinator = null;
        [UIComponent("title")] private readonly TextMeshProUGUI _title = null;
        [UIComponent("score")] private readonly TextMeshProUGUI _score = null;
        [UIObject("players-line")] private readonly GameObject _playersLine = null;
        [UIComponent("players")] private readonly TextMeshProUGUI _players = null;
        [UIComponent("best-of")] private readonly TextMeshProUGUI _bestOf = null;
        [UIObject("default-list")] private readonly GameObject _defaultList = null;
        [UIObject("compact-grid")] private readonly GameObject _compactGrid = null;
        [UIObject("compact-left")] private readonly GameObject _compactLeft = null;
        [UIObject("compact-right")] private readonly GameObject _compactRight = null;
        [UIObject("empty-border")] private readonly GameObject _emptyBorder = null;
        [UIObject("empty")] private readonly GameObject _empty = null;
        [UIComponent("empty-title")] private readonly TextMeshProUGUI _emptyTitle = null;
        [UIObject("notice-border")] private readonly GameObject _noticeBorder = null;
        [UIObject("notice")] private readonly GameObject _noticeBox = null;
        [UIComponent("notice-icon")] private readonly ImageView _noticeIcon = null;
        [UIComponent("notice-title")] private readonly TextMeshProUGUI _noticeTitle = null;
        [UIComponent("notice-by")] private readonly TextMeshProUGUI _noticeBy = null;
        [UIComponent("notice-time")] private readonly TextMeshProUGUI _noticeTime = null;
        [UIComponent("overflow")] private readonly TextMeshProUGUI _overflow = null;
        [UIObject("footer")] private readonly GameObject _footer = null;

        [UIValue("default-rows")]
        private List<object> Rows => _rows;

        /// <summary>True when the last snapshot needed the wide two-column layout.</summary>
        public bool IsCompact { get; private set; }

        /// <summary>True once the BSML parsed and every referenced element exists.</summary>
        public bool IsReady => _parsed && !_failed;

        public bool IsFailed => _failed;

        /// <summary>The panel column (for placement diagnostics); null if parsing failed.</summary>
        public RectTransform PanelRect => _panelBorder != null ? _panelBorder.transform as RectTransform : null;

        // BSML also raises #post-parse after parsing its "Invalid BSML" fallback with this host, so every reference may be null.
        [UIAction("#post-parse")]
        private void PostParse()
        {
            if (_failed)
            {
                return;
            }

            try
            {
                if (!HasAllElements() || !AllRowsValid())
                {
                    Fail(null);
                    return;
                }

                // Everything inside the panel is sized by its parent layout group; BSML's per-tag ContentSizeFitters would
                // override that with each element's preferred size and stop the title column from taking the free width.
                foreach (var fitter in _panel.GetComponentsInChildren<ContentSizeFitter>(true))
                {
                    fitter.enabled = false;
                }

                SolidFill(_panel);
                SolidFill(_empty);
                SolidFill(_noticeBox);
                Tint(_panel, PanelBg);
                Tint(_empty, Hex(0x141414));
                Tint(_noticeBox, Hex(0x141414));
                AddBorder(_panelBorder, _panel, PanelBorder);
                AddBorder(_emptyBorder, _empty, Hex(0x3a3a3a)); // mockup is dashed; there is no dashed sprite, so solid
                AddBorder(_noticeBorder, _noticeBox, Hex(0x3a3a3a));
                _eyebrow.text = "<cspace=0.3em>MAP POOL</cspace>";
                _emptyTitle.text = "<cspace=0.15em>NO POOL SELECTED YET</cspace>";
                foreach (MapRow row in _rows)
                {
                    row.Init();
                }
                _parsed = true;
            }
            catch (Exception e)
            {
                Fail(e);
                return;
            }

            Show(_pending);
        }

        /// <summary>
        /// Main thread, while the screen is active. Gives the panel column its design width, then scales it uniformly so it fits
        /// inside <paramref name="area"/> (the screen's size in canvas units), centred like the game's side-screen views
        /// (e.g. TA Patch Notes). Never throws.
        /// </summary>
        public void FitTo(Vector2 area)
        {
            if (!IsReady)
            {
                return;
            }

            try
            {
                var rect = (RectTransform)_panelBorder.transform;
                float width = IsCompact ? CompactDesignWidth : DefaultDesignWidth;
                rect.localScale = Vector3.one;
                rect.anchorMin = new Vector2(0.5f, 0.5f);
                rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
                LayoutRebuilder.ForceRebuildLayoutImmediate(rect);

                float height = LayoutUtility.GetPreferredHeight(rect);
                float scale = area.x / width;
                if (height > 0f && area.y > 0f)
                {
                    scale = Mathf.Min(scale, area.y / height);
                }

                rect.localScale = new Vector3(scale, scale, 1f);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        /// <summary>
        /// Main thread, every frame. Counts the running timeout / map-starting count down and only touches the text when the
        /// displayed number changes. When a timeout runs out, or a starting count is overdue by more than
        /// <see cref="StartingGraceMs"/> (the clearing snapshot was lost), the view goes back to the pool of the current
        /// snapshot. Returns true when the layout changed (the caller must refit). Never throws.
        /// </summary>
        public bool TickNotice()
        {
            if (!IsReady || (_timeout == null && _starting == null))
            {
                return false;
            }

            try
            {
                if (_timeout != null)
                {
                    double remaining = _timeout.RemainingNowMs();
                    if (remaining <= 0)
                    {
                        Render(_pending);
                        return true;
                    }

                    UpdateTimeoutCountdown(remaining);
                }
                else
                {
                    double remaining = _starting.RemainingNowMs();
                    if (remaining < -StartingGraceMs)
                    {
                        Render(_pending);
                        return true;
                    }

                    UpdateStartingCount(remaining);
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }

            return false;
        }

        /// <summary>Disables the view for good; logs a single warning.</summary>
        public void Fail(Exception e)
        {
            if (_failed)
            {
                return;
            }

            _failed = true;
            Plugin.Log.Warn("MatchPanelView failed to parse; panel disabled");
            if (e != null)
            {
                Plugin.Log.Debug(e);
            }
        }

        /// <summary>Main thread only. A null snapshot or pool clears the rows. Never throws.</summary>
        public void Show(Snapshot snapshot)
        {
            _pending = snapshot;
            if (!IsReady)
            {
                return;
            }

            try
            {
                Render(snapshot);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        private void Render(Snapshot snapshot)
        {
            var match = snapshot?.Match;
            var maps = snapshot?.Maps;

            _coordinator.text = match?.CoordinatorName != null ? "Coordinator: " + match.CoordinatorName : string.Empty;
            _title.text = Title(snapshot);

            bool hasPlayers = match?.Player1 != null && match.Player2 != null;
            bool hasScore = hasPlayers && match.Score1.HasValue && match.Score2.HasValue;
            _score.gameObject.SetActive(hasScore); // hidden: the title keeps the full row width
            _score.text = hasScore ? match.Score1.Value.ToString(CultureInfo.InvariantCulture) + "-" + match.Score2.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
            _playersLine.SetActive(hasPlayers);
            if (hasPlayers)
            {
                _players.text = new StringBuilder()
                    .Append("<color=#206bff>").Append(NoParse(match.Player1)).Append("</color>")
                    .Append("<color=#555555> vs </color>")
                    .Append("<color=#de0046>").Append(NoParse(match.Player2)).Append("</color>")
                    .ToString();
                _bestOf.text = match.BestOf.HasValue ? "BO" + match.BestOf.Value : string.Empty;
            }

            int count = maps?.Count ?? 0;
            if (!_loggedFirstMap && count > 0 && maps[0] != null)
            {
                _loggedFirstMap = true;
                Plugin.Log.Debug($"First map parsed: SongName='{maps[0].SongName}' Category='{maps[0].Category}'");
            }

            IsCompact = count > MaxDefaultRows;
            bool empty = maps == null;
            _emptyBorder.SetActive(empty);
            _footer.SetActive(!empty);
            _defaultList.SetActive(!empty && !IsCompact);
            _compactGrid.SetActive(!empty && IsCompact);

            PlaceCards(IsCompact);
            int capacity = IsCompact ? MaxRows : MaxDefaultRows;
            int shown = 0;
            for (int i = 0; i < MaxRows; i++)
            {
                shown += ShowRow((MapRow)_rows[i], i < capacity && i < count ? maps[i] : null, match);
            }

            int hidden = count - shown;
            _overflow.gameObject.SetActive(hidden > 0);
            _overflow.text = hidden > 0 ? $"+{hidden} more" : string.Empty;

            // A running timeout (wins) or a map-starting count replaces everything below the header; the one-column width applies meanwhile.
            var timeout = snapshot?.Timeout;
            var starting = snapshot?.Starting;
            bool timeoutActive = timeout != null && timeout.RemainingNowMs() > 0;
            bool startingActive = !timeoutActive && starting != null && starting.RemainingNowMs() >= -StartingGraceMs;
            _timeout = timeoutActive ? timeout : null;
            _starting = startingActive ? starting : null;
            _noticeBorder.SetActive(timeoutActive || startingActive);
            if (!timeoutActive && !startingActive)
            {
                return;
            }

            IsCompact = false;
            _emptyBorder.SetActive(false);
            _footer.SetActive(false);
            _defaultList.SetActive(false);
            _compactGrid.SetActive(false);
            _overflow.gameObject.SetActive(false);

            _shownSeconds = -1;
            if (timeoutActive)
            {
                _noticeIcon.color = Hex(0xffb020); // the sprite is plain white; the image colour tints it
                _noticeTitle.text = "<cspace=0.15em>TIMEOUT CALLED</cspace>";
                _noticeBy.gameObject.SetActive(timeout.PlayerName != null);
                if (timeout.PlayerName != null)
                {
                    _noticeBy.text = "<color=#8c8c8c>by </color><color=" + SlotColorHex(timeout.Slot) + ">" + NoParse(timeout.PlayerName) + "</color>";
                }

                UpdateTimeoutCountdown(timeout.RemainingNowMs());
            }
            else
            {
                _noticeIcon.color = Hex(0x8c8c8c);
                _noticeTitle.text = "<cspace=0.15em>MAP STARTING</cspace>";
                _noticeBy.gameObject.SetActive(starting.SongName != null);
                if (starting.SongName != null)
                {
                    _noticeBy.text = "<color=#8c8c8c>" + NoParse(starting.SongName) + "</color>";
                }

                UpdateStartingCount(starting.RemainingNowMs());
            }
        }

        /// <summary>A single number, seconds rounded up (5, 4, 3, 2, 1, then 0 until the next snapshot clears it).</summary>
        private void UpdateStartingCount(double remainingMs)
        {
            int seconds = (int)Math.Min(Math.Max(0.0, Math.Ceiling(remainingMs / 1000.0)), 5999);
            if (seconds == _shownSeconds)
            {
                return;
            }

            _shownSeconds = seconds;
            _noticeTime.text = "<mspace=0.6em>" + seconds.ToString(CultureInfo.InvariantCulture) + "</mspace>";
        }

        /// <summary>M:SS, seconds rounded up (0:01 until it is over); digits sit in fixed-width cells so the text does not jitter.</summary>
        private void UpdateTimeoutCountdown(double remainingMs)
        {
            int seconds = (int)Math.Min(Math.Ceiling(remainingMs / 1000.0), 5999 * 60 + 59);
            if (seconds == _shownSeconds)
            {
                return;
            }

            _shownSeconds = seconds;
            _noticeTime.text = "<mspace=0.6em>" + (seconds / 60).ToString(CultureInfo.InvariantCulture)
                + "</mspace>:<mspace=0.6em>" + (seconds % 60).ToString("00", CultureInfo.InvariantCulture) + "</mspace>";
        }

        private static string SlotColorHex(int? slot) => slot == 1 ? "#206bff" : slot == 2 ? "#de0046" : "#f2f2f2";

        private int ShowRow(MapRow row, MapEntry map, MatchInfo match)
        {
            if (map == null)
            {
                row.Hide();
                return 0;
            }

            row.Show(map, ByColor(map.ByPlayerName, match), _covers);
            return 1;
        }

        private bool HasAllElements() =>
            _panelBorder != null && _panel != null && _eyebrow != null && _coordinator != null && _title != null && _score != null
            && _playersLine != null && _players != null && _bestOf != null && _defaultList != null && _compactGrid != null
            && _compactLeft != null && _compactRight != null
            && _emptyBorder != null && _empty != null && _emptyTitle != null
            && _noticeBorder != null && _noticeBox != null && _noticeIcon != null && _noticeTitle != null && _noticeBy != null && _noticeTime != null
            && _overflow != null && _footer != null;

        private bool AllRowsValid()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!((MapRow)_rows[i]).IsValid)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Moves the same pooled cards between the one-column list and the two grid columns, only when the layout changes.
        /// Two columns are filled left-to-right then top-to-bottom: card i goes to column i % 2, row i / 2, so cards with
        /// the same row index sit at the same height (both columns are top-aligned and use the same card height and spacing).
        /// </summary>
        private void PlaceCards(bool grid)
        {
            if (grid == _cardsInGrid)
            {
                return;
            }

            _cardsInGrid = grid;
            for (int i = 0; i < _rows.Count; i++)
            {
                var parent = !grid ? _defaultList.transform : (i % 2 == 0 ? _compactLeft.transform : _compactRight.transform);
                var card = ((MapRow)_rows[i]).Card;
                card.SetParent(parent, false);
                card.SetAsLastSibling();
            }
        }

        /// <summary>
        /// Draws a <see cref="BorderWidth"/> outline: a copy of the inner panel's rounded background, placed behind it
        /// and grown by the border width on every side. The wrapper's layout group ignores it.
        /// </summary>
        private static void AddBorder(GameObject wrapper, GameObject inner, Color color)
        {
            var source = inner.GetComponent<ImageView>();
            if (source == null)
            {
                return;
            }

            var go = new GameObject("MOSBorder", typeof(RectTransform)) { layer = inner.layer };
            var rect = (RectTransform)go.transform;
            rect.SetParent(wrapper.transform, false);
            rect.SetAsFirstSibling(); // render behind the inner panel
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(BorderWidth * 2f, BorderWidth * 2f);
            go.AddComponent<LayoutElement>().ignoreLayout = true;

            var image = go.AddComponent<ImageView>();
            image.sprite = source.sprite;
            image.type = source.type;
            image.material = source.material;
            image.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier;
            image.raycastTarget = false;
            image.color = color;
        }

        private static List<object> NewRows(int count)
        {
            var rows = new List<object>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new MapRow());
            }

            return rows;
        }

        protected override void OnDestroy()
        {
            _covers.Dispose();
            base.OnDestroy();
        }

        private static string Title(Snapshot snapshot)
        {
            var match = snapshot?.Match;
            var name = match?.RoundName ?? snapshot?.PoolName ?? string.Empty;
            return match?.MatchNumber != null ? $"{name} #{match.MatchNumber.Value}" : name;
        }

        private static Color? ByColor(string byPlayer, MatchInfo match)
        {
            if (byPlayer == null || match == null)
            {
                return null;
            }

            if (byPlayer == match.Player1)
            {
                return Player1;
            }

            return byPlayer == match.Player2 ? Player2 : (Color?)null;
        }

        internal static string NoParse(string value) => "<noparse>" + value.Replace("</noparse>", string.Empty) + "</noparse>";

        internal static void Tint(GameObject go, Color color)
        {
            if (go != null && go.GetComponent<ImageView>() is ImageView image)
            {
                image.color = color;
            }
        }

        /// <summary>
        /// A BSML <c>bg</c> ImageView is a field-by-field copy of a game template (the keyboard's "KeyboardWrapper"
        /// background), including its gradient, gradient colours, ScriptableObject colour mode and material. Those
        /// multiply or replace <see cref="Graphic.color"/>, so a tint would not show its real colour. This turns the
        /// image into a plain fill whose colour is exactly what <see cref="Tint"/> sets. The rounded sprite stays: the copy
        /// also set <c>overrideSprite</c> (the template's RoundRect10), which wins over <c>sprite</c>.
        /// </summary>
        internal static void SolidFill(GameObject go)
        {
            if (go == null || !(go.GetComponent<ImageView>() is ImageView image))
            {
                return;
            }

            image.useScriptableObjectColors = false;
            image.gradient = false;
            image.color0 = Color.white;
            image.color1 = Color.white;
            image.material = Utilities.ImageResources.NoGlowMat;
        }

        /// <summary>
        /// Adds a fresh square fill behind <paramref name="parent"/>'s content, stretched to its rect and ignored by its
        /// layout group. A new ImageView (not a BSML bg copy), so it has no override sprite, gradient or template colours,
        /// and it still curves with the canvas like every other ImageView.
        /// </summary>
        internal static ImageView AddSquareFill(GameObject parent)
        {
            var go = new GameObject("MOSFill", typeof(RectTransform)) { layer = parent.layer };
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent.transform, false);
            rect.SetAsFirstSibling(); // render behind the text
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            go.AddComponent<LayoutElement>().ignoreLayout = true;

            var image = go.AddComponent<ImageView>();
            image.sprite = Utilities.ImageResources.WhitePixel;
            image.type = Image.Type.Simple;
            image.material = Utilities.ImageResources.NoGlowMat;
            image.raycastTarget = false;
            return image;
        }

        internal static Color Hex(int rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);
    }

    /// <summary>BSML host for one pooled map row (macro.for-each), shown in one column or moved into the two-column grid. Display only.</summary>
    internal sealed class MapRow
    {
        private const float DimAlpha = 0.4f;
        private const float CategoryDimAlpha = 0.6f;
        private const float TextMinWidth = 20f;

        private static readonly Color RowBg = MatchPanelView.Hex(0x1c1c1c);
        private static readonly Color RowBgBanned = MatchPanelView.Hex(0x141414);
        private static readonly Color Muted = MatchPanelView.Hex(0xa6a6a6);
        private static readonly Color Dark = MatchPanelView.Hex(0x0a0a0a);
        private static readonly Color OpenBg = MatchPanelView.Hex(0x333333);
        private static readonly Color OpenText = MatchPanelView.Hex(0xc8c8c8);
        private static readonly Color CoverPlaceholder = MatchPanelView.Hex(0x262626);

        [UIObject("map-row")] private readonly GameObject _row = null;
        [UIObject("map-text")] private readonly GameObject _text = null;
        [UIComponent("map-accent")] private readonly ImageView _accent = null;
        [UIComponent("map-cover")] private readonly ImageView _cover = null;
        [UIComponent("map-title")] private readonly TextMeshProUGUI _title = null;
        [UIComponent("map-authors")] private readonly TextMeshProUGUI _authors = null;
        [UIComponent("map-difficulty")] private readonly TextMeshProUGUI _difficulty = null;
        [UIObject("map-chip")] private readonly GameObject _chip = null;
        [UIComponent("map-chip-text")] private readonly TextMeshProUGUI _chipText = null;
        [UIObject("map-badge")] private readonly GameObject _badge = null;
        [UIComponent("map-badge-text")] private readonly TextMeshProUGUI _badgeText = null;
        [UIComponent("map-by")] private readonly TextMeshProUGUI _by = null;

        private ImageView _badgeFill;

        private string _coverUrl;
        private bool _hasCover;
        private float _alpha = 1f;

        public bool IsValid =>
            _row != null && _text != null && _accent != null && _cover != null && _title != null && _authors != null
            && _difficulty != null && _chip != null && _chipText != null && _badge != null && _badgeText != null && _by != null;

        public void Init()
        {
            MatchPanelView.SolidFill(_row);
            _badgeFill = MatchPanelView.AddSquareFill(_badge);
            InitLayout();
            _accent.sprite = Utilities.ImageResources.WhitePixel;
            ShowPlaceholderCover();
            _row.SetActive(false);
        }

        public void Hide() => _row.SetActive(false);

        public Transform Card => _row.transform;

        /// <summary>
        /// The title column takes all free row width (flexible), the other columns keep their preferred width. TMP reports
        /// a min size of 0 and an Ellipsis text draws nothing when its first line does not fit its rect, so the title and
        /// author lines get a one-line min height and the title column a min width the row cannot shrink them below.
        /// (Done in code: BSML 1.29.1 has no flexible-width / min-height attributes.)
        /// </summary>
        private void InitLayout()
        {
            foreach (Transform child in _row.transform)
            {
                var element = child.GetComponent<LayoutElement>();
                if (element == null)
                {
                    continue;
                }

                bool isText = child.gameObject == _text;
                element.flexibleWidth = isText ? 1f : 0f;
                if (isText)
                {
                    element.minWidth = TextMinWidth;
                }
            }

            LineHeight(_title);
            LineHeight(_authors);
        }

        private static void LineHeight(TextMeshProUGUI text)
        {
            if (text == null)
            {
                return;
            }

            var element = text.GetComponent<LayoutElement>();
            if (element == null)
            {
                element = text.gameObject.AddComponent<LayoutElement>();
            }

            element.minHeight = text.GetPreferredValues("Ag").y;
        }

        public void Show(MapEntry map, Color? byColor, CoverCache covers)
        {
            bool banned = map.State == MapState.Banned;
            _alpha = banned ? DimAlpha : 1f;

            MatchPanelView.Tint(_row, banned ? RowBgBanned : RowBg);
            _accent.color = StateColor(map.State);

            var song = map.SongName != null ? MatchPanelView.NoParse(map.SongName) : "?";
            _title.text = banned ? "<s>" + song + "</s>" : song;
            _title.alpha = _alpha;
            _authors.text = Join(map.SongAuthorName, map.LevelAuthorName);
            _authors.alpha = _alpha;
            _difficulty.text = map.Difficulty ?? string.Empty;
            _difficulty.alpha = _alpha;

            _chip.SetActive(map.Category != null);
            if (map.Category != null)
            {
                var categoryColor = CategoryColor(map.Category);
                categoryColor.a = banned ? CategoryDimAlpha : 1f;
                _chipText.text = map.Category.ToUpperInvariant();
                _chipText.color = categoryColor;
            }

            SetBadge(map.State);
            bool showBy = map.ByPlayerName != null && (map.State == MapState.Picked || banned);
            _by.gameObject.SetActive(showBy);
            _by.text = showBy ? "by " + map.ByPlayerName : string.Empty;
            _by.color = byColor ?? Muted;

            SetCover(map.CoverUrl, covers);
            _row.SetActive(true);
        }

        private void SetBadge(MapState state)
        {
            switch (state)
            {
                case MapState.Picked:
                    Badge("PICKED", MatchPanelView.Hex(0x5fd38d), Dark);
                    break;
                case MapState.Banned:
                    Badge("BANNED", MatchPanelView.Hex(0xff5959), Dark);
                    break;
                case MapState.Tiebreaker:
                    Badge("TIEBREAKER", MatchPanelView.Hex(0xe2b007), Dark);
                    break;
                default:
                    // Mockup uses an outline; approximated with a solid neutral fill since BSML has no outline background.
                    Badge("OPEN", OpenBg, OpenText);
                    break;
            }
        }

        private void Badge(string text, Color bg, Color fg)
        {
            _badgeFill.color = bg;
            _badgeText.text = text;
            _badgeText.color = fg;
        }

        private void SetCover(string url, CoverCache covers)
        {
            if (url != _coverUrl)
            {
                _coverUrl = url;
                _hasCover = false;
                ShowPlaceholderCover();
                if (url != null)
                {
                    covers.Get(url, sprite =>
                    {
                        // The row may have been destroyed or reused for another map while downloading.
                        if (_cover == null || _coverUrl != url)
                        {
                            return;
                        }

                        _hasCover = true;
                        _cover.sprite = sprite;
                        _cover.color = new Color(1f, 1f, 1f, _alpha);
                    });
                }
            }

            if (_hasCover)
            {
                _cover.color = new Color(1f, 1f, 1f, _alpha);
            }
            else
            {
                var placeholder = CoverPlaceholder;
                placeholder.a = _alpha;
                _cover.color = placeholder;
            }
        }

        private void ShowPlaceholderCover()
        {
            _cover.sprite = Utilities.ImageResources.WhitePixel;
            _cover.color = CoverPlaceholder;
        }

        private static string Join(string songAuthor, string levelAuthor)
        {
            if (songAuthor != null && levelAuthor != null)
            {
                return songAuthor + " | " + levelAuthor;
            }

            return songAuthor ?? levelAuthor ?? string.Empty;
        }

        private static Color StateColor(MapState state)
        {
            switch (state)
            {
                case MapState.Picked: return MatchPanelView.Hex(0x5fd38d);
                case MapState.Banned: return MatchPanelView.Hex(0xff5959);
                case MapState.Tiebreaker: return MatchPanelView.Hex(0xe2b007);
                default: return MatchPanelView.Hex(0x3a3a3a);
            }
        }

        /// <summary>
        /// Category text colour. TECH and EXTREME use lighter variants of their hues (#a43fc0 / #d42a45 are only ~3.3:1 on
        /// the #1c1c1c row; these are ~5.2:1).
        /// </summary>
        private static Color CategoryColor(string category)
        {
            switch (category.ToLowerInvariant())
            {
                case "accuracy": return MatchPanelView.Hex(0x5ab8ff);
                case "midspeed": return MatchPanelView.Hex(0x4fae3a);
                case "tech": return MatchPanelView.Hex(0xc46ad9);
                case "speed": return MatchPanelView.Hex(0xd0662a);
                case "extreme": return MatchPanelView.Hex(0xea5d72);
                default: return MatchPanelView.Hex(0xff6730);
            }
        }
    }
}
