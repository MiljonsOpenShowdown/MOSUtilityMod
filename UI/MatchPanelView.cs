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
        internal const float BorderWidth = 0.3f; // below LayoutGroup's int-only padding, so drawn as a separate image
        private const float DefaultDesignWidth = 108f; // one 102-unit card + 2 x 3 panel padding (see the .bsml)
        private const double StartingGraceMs = 5000; // how long a starting count may sit at 0 before the clearing snapshot is assumed lost
        private const float CompactDesignWidth = 212f; // two 102-unit cards + 2-unit gap + 2 x 3 panel padding
        private const float PanelPad = 3f; // the panel's pad in the .bsml
        private const int MaxFlowSteps = 40;
        private const int FlowChipsPerLine = 12; // one-column layout; twice as many in the two-column layout
        private const float FlowChipHeight = 5.5f;
        private const float FlowGap = 0.6f;
        private const float PulseSeconds = 1.6f;
        private const float PulseMinAlpha = 0.35f;
        internal const float BgCornerRadius = 1.1f; // visible corner of the bg panels / cards in-game (measured ~1-1.2 units)
        private const int CornerTexturePx = 8;
        internal const float ChipCornerRadius = 0.4f;

        private static readonly Dictionary<float, Sprite> RoundedSprites = new Dictionary<float, Sprite>();
        private static readonly Dictionary<float, Sprite> BottomRoundedSprites = new Dictionary<float, Sprite>();
        private static readonly Dictionary<Vector2, Sprite> CardEdgeSprites = new Dictionary<Vector2, Sprite>(); // key: width, radius
        private static Texture2D _cornerTexture;
        private static Texture2D _bottomCornerTexture;

        private static readonly Color PanelBg = Hex(0x0a0a0a, 0.92f);
        private static readonly Color PanelBorder = Hex(0x262626);
        private static readonly Color Player1 = Hex(0x206bff);
        private static readonly Color Player2 = Hex(0xde0046);

        private readonly CoverCache _covers = new CoverCache();
        private readonly List<object> _rows = NewRows(MaxRows); // one pool of identical cards for both layouts
        private readonly List<object> _chips = NewChips(MaxFlowSteps);
        private FlowChip _currentChip; // the pulsing chip; null when no step is current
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
        [UIObject("flow")] private readonly GameObject _flow = null;
        [UIComponent("flow-label")] private readonly TextMeshProUGUI _flowLabel = null;
        [UIComponent("flow-caption")] private readonly TextMeshProUGUI _flowCaption = null;
        [UIComponent("flow-grid")] private readonly GridLayoutGroup _flowGrid = null;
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

        [UIValue("flow-chips")]
        private List<object> Chips => _chips;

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
                if (!HasAllElements() || !AllRowsValid() || !AllChipsValid())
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
                InitFlow();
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

        /// <summary>
        /// Main thread, every frame. Pulses the outline of the current pick &amp; ban step (colour only, so it never changes
        /// the layout). Never throws.
        /// </summary>
        public void TickPulse()
        {
            if (!IsReady || _currentChip == null)
            {
                return;
            }

            try
            {
                float wave = 0.5f + 0.5f * Mathf.Cos(Time.unscaledTime * (2f * Mathf.PI / PulseSeconds));
                _currentChip.Pulse(Mathf.Lerp(PulseMinAlpha, 1f, wave));
            }
            catch (Exception e)
            {
                Fail(e);
            }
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
            if (timeoutActive || startingActive)
            {
                ShowNotice(timeout, starting, timeoutActive);
            }

            ShowFlow(snapshot?.Flow); // after the notice, which may switch to the one-column width
        }

        private void ShowNotice(TimeoutInfo timeout, StartingInfo starting, bool timeoutActive)
        {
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

        /// <summary>The label keeps its full width; the caption takes the rest of the line (right-aligned, Ellipsis when too long).</summary>
        private void InitFlow()
        {
            _flowLabel.text = "<cspace=0.2em>PICK & BAN</cspace>";
            var label = LayoutOf(_flowLabel.gameObject);
            label.minWidth = _flowLabel.GetPreferredValues(_flowLabel.text).x;
            label.flexibleWidth = 0f;
            LayoutOf(_flowCaption.gameObject).flexibleWidth = 1f;

            _flowGrid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            _flowGrid.startAxis = GridLayoutGroup.Axis.Horizontal;
            _flowGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            _flowGrid.spacing = new Vector2(FlowGap, FlowGap);
            var rounded = _panel.GetComponent<ImageView>(); // calibrates the chips' rounded corners
            foreach (FlowChip chip in _chips)
            {
                chip.Init(rounded);
            }

            _flow.SetActive(false);
        }

        /// <summary>
        /// One chip per step (at most <see cref="MaxFlowSteps"/>). The chips of a line share the panel's inner width; with more
        /// steps than fit on a line they wrap with the same chip width, left-aligned, so the grid stays even.
        /// </summary>
        private void ShowFlow(FlowInfo flow)
        {
            int count = flow != null ? Math.Min(flow.Steps.Count, MaxFlowSteps) : 0;
            float aspect = 1f; // the cells' width / height, for the cover crops
            if (count > 0)
            {
                int perLine = Math.Min(count, IsCompact ? FlowChipsPerLine * 2 : FlowChipsPerLine);
                float width = (IsCompact ? CompactDesignWidth : DefaultDesignWidth) - 2f * PanelPad;
                var cell = new Vector2((width - (perLine - 1) * FlowGap) / perLine, FlowChipHeight);
                _flowGrid.constraintCount = perLine;
                _flowGrid.cellSize = cell;
                aspect = cell.x / cell.y;
            }

            _currentChip = null;
            for (int i = 0; i < MaxFlowSteps; i++)
            {
                var chip = (FlowChip)_chips[i];
                if (i >= count)
                {
                    chip.Hide();
                    continue;
                }

                var step = flow.Steps[i];
                chip.Show(step, _covers, aspect);
                if (step.Current && _currentChip == null)
                {
                    _currentChip = chip;
                }
            }

            _flow.SetActive(count > 0);
            if (count == 0)
            {
                return;
            }

            _flowCaption.text = FlowCaption(flow.Turn);
        }

        private static string FlowCaption(FlowTurn turn)
        {
            switch (turn?.Kind)
            {
                case FlowTurnKind.Step:
                    var name = turn.PlayerName ?? (turn.Slot == 1 ? "Player 1" : turn.Slot == 2 ? "Player 2" : "Player");
                    return "<color=" + SlotColorHex(turn.Slot) + ">" + NoParse(name) + "</color> <color=#8c8c8c>" + (turn.Ban ? "to ban" : "to pick") + "</color>";
                case FlowTurnKind.Tiebreaker:
                    return "<color=#f0cc4a>Tiebreaker</color>";
                case FlowTurnKind.Play:
                    return turn.SongName != null ? "<color=#8c8c8c>Playing:</color> " + NoParse(turn.SongName) : "<color=#8c8c8c>Playing</color>";
                case FlowTurnKind.Done:
                    return "<color=#8c8c8c>Pick & ban done</color>";
                default:
                    return string.Empty;
            }
        }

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
            && _playersLine != null && _players != null && _bestOf != null
            && _flow != null && _flowLabel != null && _flowCaption != null && _flowGrid != null
            && _defaultList != null && _compactGrid != null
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

        private bool AllChipsValid()
        {
            for (int i = 0; i < _chips.Count; i++)
            {
                if (!((FlowChip)_chips[i]).IsValid)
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

        private static List<object> NewChips(int count)
        {
            var chips = new List<object>(count);
            for (int i = 0; i < count; i++)
            {
                chips.Add(new FlowChip());
            }

            return chips;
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
        /// Adds a fresh square fill behind <paramref name="parent"/>'s content (and behind every fill added before it),
        /// stretched to its rect less <paramref name="inset"/> on every side, and ignored by its layout group. A new
        /// ImageView (not a BSML bg copy), so it has no override sprite, gradient or template colours, and it still curves
        /// with the canvas like every other ImageView. A thin outline is an inset fill in the background colour added
        /// first, then a full-size fill in the outline colour behind it (there is no outline sprite).
        /// </summary>
        internal static ImageView AddSquareFill(GameObject parent, float inset = 0f)
        {
            var go = new GameObject("MOSFill", typeof(RectTransform)) { layer = parent.layer };
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent.transform, false);
            rect.SetAsFirstSibling(); // render behind the text
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(-2f * inset, -2f * inset);
            go.AddComponent<LayoutElement>().ignoreLayout = true;

            var image = go.AddComponent<ImageView>();
            image.sprite = Utilities.ImageResources.WhitePixel;
            image.type = Image.Type.Simple;
            image.material = Utilities.ImageResources.NoGlowMat;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>
        /// Gives a fill from <see cref="AddSquareFill"/> rounded corners of <paramref name="radius"/> units (a Sliced
        /// <see cref="RoundedSprite"/>). Keeps the square sprite when <paramref name="reference"/> cannot calibrate it.
        /// </summary>
        internal static void MakeRounded(ImageView image, ImageView reference, float radius)
        {
            var sprite = RoundedSprite(reference, radius);
            if (sprite == null)
            {
                return;
            }

            image.sprite = sprite;
            image.type = Image.Type.Sliced;
        }

        /// <summary>
        /// A white rounded-rect sprite whose corner radius is <paramref name="radius"/> units on the canvas of
        /// <paramref name="reference"/> (a BSML bg ImageView). Not the bg's RoundRect10 with a raised pixelsPerUnitMultiplier:
        /// HMUI ImageView's sliced mesh divides by Image.pixelsPerUnit, not the multiplied value, so the multiplier does
        /// nothing there (checked in 1.29.1 and 1.42.0); the radius comes from the sprite's own pixelsPerUnit instead.
        /// Null when the reference cannot calibrate it (see <see cref="ReferencePixelsPerUnit"/>).
        /// <paramref name="bottomOnly"/>: square top corners and a top slice border of 0, so a strip shorter than two
        /// radii (the flow chip's slot bar) never has overlapping top and bottom borders.
        /// </summary>
        internal static Sprite RoundedSprite(ImageView reference, float radius, bool bottomOnly = false)
        {
            float? referencePixelsPerUnit = ReferencePixelsPerUnit(reference);
            if (!referencePixelsPerUnit.HasValue || radius <= 0f)
            {
                return null;
            }

            var cache = bottomOnly ? BottomRoundedSprites : RoundedSprites;
            if (cache.TryGetValue(radius, out var cached) && cached != null)
            {
                return cached;
            }

            var texture = CornerTexture(bottomOnly);
            var sprite = NewSprite(texture, CornerTexturePx * referencePixelsPerUnit.Value / radius,
                new Vector4(CornerTexturePx, CornerTexturePx, CornerTexturePx, bottomOnly ? 0f : CornerTexturePx));
            cache[radius] = sprite;
            return sprite;
        }

        /// <summary>
        /// A white bar for the left edge of a bg card, <paramref name="width"/> units wide: the left part of a rounded rect
        /// with corner <paramref name="radius"/> (the card's own, <see cref="BgCornerRadius"/>, unless the bar sits inside a
        /// border), cropped to the width, so its left corners follow the card's and its right edge is square. Sliced
        /// vertically only (border 0, R, 0, R): it stretches to the bar width and its curve keeps the card's scale. Null
        /// when the reference cannot calibrate it.
        /// </summary>
        internal static Sprite CardEdgeSprite(ImageView reference, float width, float radius = BgCornerRadius)
        {
            float? referencePixelsPerUnit = ReferencePixelsPerUnit(reference);
            if (!referencePixelsPerUnit.HasValue || width <= 0f || radius <= 0f)
            {
                return null;
            }

            var key = new Vector2(width, radius);
            if (CardEdgeSprites.TryGetValue(key, out var cached) && cached != null)
            {
                return cached;
            }

            int pixelWidth = Mathf.Max(1, Mathf.RoundToInt(CornerTexturePx * width / radius));
            const int height = CornerTexturePx * 2 + 2;
            var pixels = new Color32[pixelWidth * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < pixelWidth; x++)
                {
                    float dx = Mathf.Max(CornerTexturePx - (x + 0.5f), 0f);
                    float dy = Mathf.Max(CornerTexturePx - (y + 0.5f), (y + 0.5f) - (height - CornerTexturePx), 0f);
                    pixels[y * pixelWidth + x] = CornerPixel(dx, dy);
                }
            }

            var sprite = NewSprite(NewTexture(pixelWidth, height, pixels), CornerTexturePx * referencePixelsPerUnit.Value / radius,
                new Vector4(0f, CornerTexturePx, 0f, CornerTexturePx));
            CardEdgeSprites[key] = sprite;
            return sprite;
        }

        /// <summary>
        /// The canvas' reference pixels per unit, solved from a bg ImageView (RoundRect10): its slice border is assumed to be
        /// its visible corner, <see cref="BgCornerRadius"/> units in-game. Null when the reference has no sliced sprite.
        /// </summary>
        private static float? ReferencePixelsPerUnit(ImageView reference)
        {
            var bg = reference != null ? reference.overrideSprite : null; // the effective sprite (override wins over sprite)
            if (bg == null || bg.border.x <= 0f)
            {
                return null;
            }

            return BgCornerRadius * bg.pixelsPerUnit / bg.border.x;
        }

        /// <summary>
        /// White, a <see cref="CornerTexturePx"/>-pixel anti-aliased quarter circle in each corner, 2 stretchable pixels
        /// between. <paramref name="bottomOnly"/>: only the bottom corners are rounded (texture y = 0 is the bottom), and
        /// the texture is just tall enough for them.
        /// </summary>
        private static Texture2D CornerTexture(bool bottomOnly)
        {
            var existing = bottomOnly ? _bottomCornerTexture : _cornerTexture;
            if (existing != null)
            {
                return existing;
            }

            const int width = CornerTexturePx * 2 + 2;
            int height = bottomOnly ? CornerTexturePx + 2 : width;
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float dx = Mathf.Max(CornerTexturePx - (x + 0.5f), (x + 0.5f) - (width - CornerTexturePx), 0f);
                    float dy = Mathf.Max(CornerTexturePx - (y + 0.5f), bottomOnly ? 0f : (y + 0.5f) - (height - CornerTexturePx), 0f);
                    pixels[y * width + x] = CornerPixel(dx, dy);
                }
            }

            var texture = NewTexture(width, height, pixels);
            if (bottomOnly)
            {
                _bottomCornerTexture = texture;
            }
            else
            {
                _cornerTexture = texture;
            }

            return texture;
        }

        /// <summary>A white pixel whose alpha is its anti-aliased coverage, (dx, dy) pixels from the nearest corner circle's centre (0 inside the straight part).</summary>
        private static Color32 CornerPixel(float dx, float dy)
        {
            float coverage = Mathf.Clamp01(CornerTexturePx - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
            return new Color32(255, 255, 255, (byte)Mathf.RoundToInt(coverage * 255f));
        }

        private static Texture2D NewTexture(int width, int height, Color32[] pixels)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // border: left, bottom, right, top (texture pixels)
        private static Sprite NewSprite(Texture2D texture, float pixelsPerUnit, Vector4 border)
        {
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f),
                pixelsPerUnit, 0, SpriteMeshType.FullRect, border);
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return sprite;
        }

        internal static LayoutElement LayoutOf(GameObject go)
        {
            var element = go.GetComponent<LayoutElement>();
            return element != null ? element : go.AddComponent<LayoutElement>();
        }

        internal static Color Hex(int rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);
    }

    /// <summary>BSML host for one pooled map row (macro.for-each), shown in one column or moved into the two-column grid. Display only.</summary>
    internal sealed class MapRow
    {
        private const float DimAlpha = 0.4f;
        private const float CategoryDimAmount = 0.65f; // how far a banned row's category chip fades toward the row background
        private const float TextMinWidth = 20f;
        private const float ChipPadX = 0.8f; // chip padding each side; LayoutGroup padding is int-only, so added to the chip's preferred width
        private const float BadgeFontSize = 3.6f;
        private const float BadgeMinFontSize = 3f; // a status text too wide for its column ("Tiebreaker") shrinks down to this

        private static readonly Color RowBg = MatchPanelView.Hex(0x1c1c1c);
        private static readonly Color RowBgBanned = MatchPanelView.Hex(0x141414);
        private static readonly Color Muted = MatchPanelView.Hex(0xa6a6a6);
        private static readonly Color Dark = MatchPanelView.Hex(0x0a0a0a);
        private static readonly Color CoverPlaceholder = MatchPanelView.Hex(0x2e2e2e);
        private static readonly Color PlayingBorder = MatchPanelView.Hex(0xf2f2f2); // static for now; a pulse would tint this
        private const float PlayingBorderWidth = 0.4f;

        [UIObject("map-row")] private readonly GameObject _row = null;
        [UIObject("map-text")] private readonly GameObject _text = null;
        [UIComponent("map-accent")] private readonly ImageView _accent = null;
        [UIComponent("map-cover")] private readonly ImageView _cover = null;
        [UIComponent("map-title")] private readonly TextMeshProUGUI _title = null;
        [UIComponent("map-authors")] private readonly TextMeshProUGUI _authors = null;
        [UIComponent("map-difficulty")] private readonly TextMeshProUGUI _difficulty = null;
        [UIObject("map-chip-wrap")] private readonly GameObject _chipWrap = null;
        [UIObject("map-chip")] private readonly GameObject _chip = null;
        [UIComponent("map-chip-text")] private readonly TextMeshProUGUI _chipText = null;
        [UIObject("map-badge-wrap")] private readonly GameObject _badgeWrap = null;
        [UIObject("map-badge")] private readonly GameObject _badge = null;
        [UIComponent("map-badge-text")] private readonly TextMeshProUGUI _badgeText = null;
        [UIComponent("map-by")] private readonly TextMeshProUGUI _by = null;

        private ImageView _accentFill;
        private Sprite _accentSprite; // flush with the card's edge; null: the bar stays square
        private Sprite _accentSpriteInset; // inside the playing border, following the inner fill's corner
        private float _accentWidth;
        private ImageView _inner; // the row background inside the playing border; enabled only while playing
        private ImageView _chipFill;
        private ImageView _badgeFill;
        private float _badgeMaxWidth; // the status column's width less the chip padding

        private string _coverUrl;
        private bool _hasCover;
        private float _alpha = 1f;
        private Color _bg = RowBg;

        public bool IsValid =>
            _row != null && _text != null && _accent != null && _cover != null && _title != null && _authors != null
            && _difficulty != null && _chipWrap != null && _chip != null && _chipText != null
            && _badgeWrap != null && _badge != null && _badgeText != null && _by != null;

        public void Init()
        {
            MatchPanelView.SolidFill(_row);
            var rounded = _row.GetComponent<ImageView>(); // calibrates the chips' rounded corners
            _chipFill = MatchPanelView.AddSquareFill(_chip);
            _badgeFill = MatchPanelView.AddSquareFill(_badge);
            MatchPanelView.MakeRounded(_chipFill, rounded, MatchPanelView.ChipCornerRadius);
            MatchPanelView.MakeRounded(_badgeFill, rounded, MatchPanelView.ChipCornerRadius);
            InitLayout();
            InitChips();
            InitAccent();
            InitPlayingBorder(); // after the accent: its fill goes behind the bar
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
                element.flexibleHeight = 0f; // each column keeps its preferred height, centred in the row
                if (isText)
                {
                    element.minWidth = TextMinWidth;
                }
            }

            LineHeight(_title);
            LineHeight(_authors);
        }

        /// <summary>
        /// The chips and their wrappers never report a flexible height: a flexible child would take the row height the
        /// column does not need (its VerticalLayoutGroup hands extra space to flexible children even without
        /// child-expand-height), stretching the chip far past its pref-height. The chip texts (mixed case) are centred on
        /// the font's line metrics, not their glyph bounds: words with descenders ("Accuracy", "Speed") would otherwise sit
        /// higher than words without, so the baseline is the same in every chip.
        /// </summary>
        private void InitChips()
        {
            foreach (var go in new[] { _chipWrap, _chip, _badgeWrap, _badge })
            {
                MatchPanelView.LayoutOf(go).flexibleHeight = 0f;
            }

            _chipText.alignment = TextAlignmentOptions.Center;
            _badgeText.alignment = TextAlignmentOptions.Center;
            var column = _badgeWrap.transform.parent.GetComponent<LayoutElement>();
            _badgeMaxWidth = (column != null ? column.preferredWidth : 0f) - 2f * ChipPadX;
        }

        /// <summary>
        /// The state accent is a bar on the row's left edge, full row height, behind the content: its left corners follow
        /// the card's (<see cref="MatchPanelView.CardEdgeSprite"/>), its right edge is square, and it never leaves the card.
        /// Square when the corner cannot be calibrated. map-accent stays in the layout as an invisible spacer of the bar's
        /// width, so the cover and texts do not move.
        /// </summary>
        private void InitAccent()
        {
            var spacer = _accent.GetComponent<LayoutElement>();
            var rounded = _row.GetComponent<ImageView>();
            _accentWidth = spacer != null ? spacer.preferredWidth : 0f;
            _accentFill = MatchPanelView.AddSquareFill(_row);
            var rect = _accentFill.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 0.5f);
            _accentSprite = MatchPanelView.CardEdgeSprite(rounded, _accentWidth);
            _accentSpriteInset = MatchPanelView.CardEdgeSprite(rounded, _accentWidth, MatchPanelView.BgCornerRadius - PlayingBorderWidth);
            PlaceAccent(false);
            _accent.enabled = false;
        }

        /// <summary>
        /// The accent bar sits flush with the card's left edge, or, while the map is playing, inside the border (inset by
        /// its width on the left, top and bottom, with the inner fill's smaller corner). Set per show: pooled rows switch.
        /// </summary>
        private void PlaceAccent(bool playing)
        {
            float inset = playing ? PlayingBorderWidth : 0f;
            var rect = _accentFill.rectTransform;
            rect.anchoredPosition = new Vector2(inset, 0f);
            rect.sizeDelta = new Vector2(_accentWidth, -2f * inset);

            var sprite = playing ? _accentSpriteInset : _accentSprite;
            if (sprite != null)
            {
                _accentFill.sprite = sprite;
                _accentFill.type = Image.Type.Sliced;
            }
        }

        /// <summary>
        /// The border around the card being played: the row's own rounded bg turns <see cref="PlayingBorder"/> and this
        /// fill, inset by <see cref="PlayingBorderWidth"/> on every side in the row background colour, covers all but a
        /// ring. Its corner is the card's less the border width, so the ring keeps an even thickness; the row's own
        /// sprite when that cannot be calibrated. Disabled while not playing, so other cards have no fringe.
        /// </summary>
        private void InitPlayingBorder()
        {
            var source = _row.GetComponent<ImageView>();
            _inner = MatchPanelView.AddSquareFill(_row, PlayingBorderWidth);
            var sprite = MatchPanelView.RoundedSprite(source, MatchPanelView.BgCornerRadius - PlayingBorderWidth);
            if (sprite != null)
            {
                _inner.sprite = sprite;
                _inner.type = Image.Type.Sliced;
            }
            else if (source != null)
            {
                _inner.sprite = source.overrideSprite; // the effective sprite (override wins over sprite)
                _inner.type = source.type;
            }

            _inner.enabled = false;
        }

        /// <summary>Sets a chip's text and sizes the chip to it plus <see cref="ChipPadX"/> on each side.</summary>
        private static void ChipText(GameObject chip, TextMeshProUGUI text, string value)
        {
            text.text = value;
            MatchPanelView.LayoutOf(chip).preferredWidth = text.GetPreferredValues(value).x + 2f * ChipPadX;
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
            _bg = banned ? RowBgBanned : RowBg;

            MatchPanelView.Tint(_row, map.Playing ? PlayingBorder : _bg);
            _inner.enabled = map.Playing;
            _inner.color = _bg; // the cover placeholder fades into this colour too
            _accentFill.color = StateColor(map.State);
            PlaceAccent(map.Playing);

            var song = map.SongName != null ? MatchPanelView.NoParse(map.SongName) : "?";
            _title.text = banned ? "<s>" + song + "</s>" : song;
            _title.alpha = _alpha;
            _authors.text = Join(map.SongAuthorName, map.LevelAuthorName);
            _authors.alpha = _alpha;
            _difficulty.text = map.Difficulty ?? string.Empty;
            _difficulty.alpha = _alpha;

            // Banned: the chip turns into a dark version of its colour (opaque, so the dark text stays on a solid fill).
            _chipWrap.SetActive(map.Category != null);
            if (map.Category != null)
            {
                var categoryColor = CategoryColor(map.Category);
                _chipFill.color = banned ? Color.Lerp(categoryColor, _bg, CategoryDimAmount) : categoryColor;
                ChipText(_chip, _chipText, MatchPanelView.NoParse(Capitalize(map.Category)));
                _chipText.color = Dark;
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
                    Badge("Picked", MatchPanelView.Hex(0x5fd38d), Dark);
                    break;
                case MapState.Banned:
                    Badge("Banned", MatchPanelView.Hex(0xff5959), Dark);
                    break;
                case MapState.Tiebreaker:
                    Badge("Tiebreaker", MatchPanelView.Hex(0xe2b007), Dark);
                    break;
                default:
                    // Open maps have no status chip; the column keeps its width so the columns stay aligned across rows.
                    _badgeWrap.SetActive(false);
                    break;
            }
        }

        /// <summary>Text wider than the status column shrinks (text width scales with the font size) down to <see cref="BadgeMinFontSize"/>.</summary>
        private void Badge(string text, Color bg, Color fg)
        {
            _badgeFill.color = bg;
            _badgeText.color = fg;
            _badgeText.fontSize = BadgeFontSize;
            float width = _badgeText.GetPreferredValues(text).x;
            if (_badgeMaxWidth > 0f && width > _badgeMaxWidth)
            {
                _badgeText.fontSize = Mathf.Max(BadgeMinFontSize, BadgeFontSize * _badgeMaxWidth / width);
            }

            ChipText(_badge, _badgeText, text);
            _badgeWrap.SetActive(true);
        }

        private void SetCover(string url, CoverCache covers)
        {
            if (url != _coverUrl)
            {
                _coverUrl = url;
                _hasCover = false;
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
                        _cover.gradient = false;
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
                ShowPlaceholderCover();
            }
        }

        /// <summary>
        /// A horizontal gradient from <see cref="CoverPlaceholder"/> into the row background. A BSML image is a fresh
        /// ImageView, so its gradient direction is the default Horizontal (color0 left, color1 right). ImageView multiplies
        /// both gradient colours by <see cref="Graphic.color"/>, so the white colour's alpha still dims it.
        /// </summary>
        private void ShowPlaceholderCover()
        {
            _cover.sprite = Utilities.ImageResources.WhitePixel;
            _cover.color0 = CoverPlaceholder;
            _cover.color1 = _bg;
            _cover.gradient = true;
            _cover.color = new Color(1f, 1f, 1f, _alpha);
        }

        // "accuracy" / "ACCURACY" -> "Accuracy" (invariant culture).
        private static string Capitalize(string value) =>
            value.Substring(0, 1).ToUpperInvariant() + value.Substring(1).ToLowerInvariant();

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
        /// Category chip fill (under dark text). TECH and EXTREME keep the lighter variants of their hues (#a43fc0 / #d42a45)
        /// that were picked for contrast; they also read better under the #0a0a0a text.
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

    /// <summary>
    /// BSML host for one pooled pick &amp; ban step chip (macro.for-each), sized by the flow grid. Back to front: outline
    /// fill, background inset by the border width (current step), dimmed cover (done steps with a cover), slot bar along
    /// the bottom, text. Display only.
    /// </summary>
    internal sealed class FlowChip
    {
        private const float BarHeight = 0.6f;
        private const float SkippedAlpha = 0.25f;
        private const float MinFontSize = 2f; // auto-sized down from the .bsml font size when the chips get narrow

        // The cover is square; inset by r(1 - 1/sqrt 2) its corners touch the chip's rounded corner arc instead of poking
        // out past it (no mask needed).
        private const float CoverInset = MatchPanelView.ChipCornerRadius * 0.293f;

        private static readonly Color Bg = MatchPanelView.Hex(0x1c1c1c);
        private static readonly Color BgCurrent = MatchPanelView.Hex(0x2c2c2c);
        private static readonly Color Outline = MatchPanelView.Hex(0xf2f2f2);
        private static readonly Color TextCurrent = MatchPanelView.Hex(0xffffff);

        // Multiplies the cover sprite, so the label stays readable; bans darker and slightly red so they read as "out".
        private static readonly Color CoverDim = new Color(0.4f, 0.4f, 0.4f);
        private static readonly Color CoverDimBan = new Color(0.32f, 0.18f, 0.18f);

        [UIObject("flow-chip")] private readonly GameObject _chip = null;
        [UIComponent("flow-chip-text")] private readonly TextMeshProUGUI _text = null;

        private ImageView _outline;
        private ImageView _bg;
        private ImageView _cover;
        private ImageView _bar;
        private Sprite _barSprite; // bottom corners rounded like the chip; null: the bar stays square
        private Sprite _barSpriteInset; // the same, inside the current chip's outline (like _bg)
        private CanvasGroup _group;

        private FlowStep _step;
        private string _coverUrl;
        private float _aspect;
        private bool _hasCover;

        public bool IsValid => _chip != null && _text != null;

        public void Init(ImageView rounded)
        {
            _bar = MatchPanelView.AddSquareFill(_chip); // placed per step in PlaceBar
            var bar = _bar.rectTransform;
            bar.anchorMin = Vector2.zero;
            bar.anchorMax = new Vector2(1f, 0f);
            bar.pivot = new Vector2(0.5f, 0f);
            _cover = MatchPanelView.AddSquareFill(_chip, CoverInset);
            _bg = MatchPanelView.AddSquareFill(_chip, MatchPanelView.BorderWidth);
            _outline = MatchPanelView.AddSquareFill(_chip);

            // The inset fill's corner is smaller by the border width, so the outline ring keeps an even thickness.
            MatchPanelView.MakeRounded(_outline, rounded, MatchPanelView.ChipCornerRadius);
            MatchPanelView.MakeRounded(_bg, rounded, MatchPanelView.ChipCornerRadius - MatchPanelView.BorderWidth);
            _barSprite = MatchPanelView.RoundedSprite(rounded, MatchPanelView.ChipCornerRadius, true);
            _barSpriteInset = MatchPanelView.RoundedSprite(rounded, MatchPanelView.ChipCornerRadius - MatchPanelView.BorderWidth, true);

            // Fades the whole chip (fills and text) for skipped steps only; done labels and bars stay at full opacity.
            _group = _chip.AddComponent<CanvasGroup>();
            _group.interactable = false;
            _group.blocksRaycasts = false;

            _text.enableAutoSizing = true;
            _text.fontSizeMax = _text.fontSize;
            _text.fontSizeMin = MinFontSize;
            _chip.SetActive(false);
        }

        public void Hide() => _chip.SetActive(false);

        /// <param name="aspect">The grid cell's width / height: the cover is centre-cropped to it.</param>
        public void Show(FlowStep step, CoverCache covers, float aspect)
        {
            _step = step;
            SetCover(step.Status == FlowStepStatus.Done ? step.CoverUrl : null, covers, aspect);
            Restyle();
            _chip.SetActive(true);
        }

        /// <summary>
        /// Shows the cover once it is loaded (at once when cached); until then, and when it fails, the chip looks as if it
        /// had none. The callback is dropped when the chip was reused for another cover or the cell aspect changed meanwhile.
        /// </summary>
        private void SetCover(string url, CoverCache covers, float aspect)
        {
            _coverUrl = url;
            _aspect = aspect;
            _hasCover = false;
            if (url == null)
            {
                return;
            }

            covers.Get(url, sprite =>
            {
                if (_cover == null || _coverUrl != url || _aspect != aspect)
                {
                    return;
                }

                _cover.sprite = covers.Crop(url, sprite, aspect);
                _hasCover = true;
                Restyle();
            });
        }

        /// <summary>
        /// Non-current chips only draw the full-size fill, in the background colour: a single layer, so a faded chip has no
        /// rim where two translucent fills would overlap (the bar aside; only skipped chips fade, and they have no cover).
        /// </summary>
        private void Restyle()
        {
            var step = _step;
            string label;
            Color color;
            switch (step.Kind)
            {
                case FlowStepKind.Ban:
                    label = "BAN";
                    color = MatchPanelView.Hex(_hasCover ? 0xffb0b0 : 0xff8c8c);
                    break;
                case FlowStepKind.Pick:
                    label = "PICK";
                    color = MatchPanelView.Hex(_hasCover ? 0xb6f5cf : 0x8fe3b0);
                    break;
                default:
                    label = "TB";
                    color = MatchPanelView.Hex(0xf0cc4a);
                    break;
            }

            bool skipped = step.Status == FlowStepStatus.Skipped;
            _text.text = skipped ? "<s>" + label + "</s>" : label;
            _text.color = step.Current ? TextCurrent : color;
            _bg.enabled = step.Current;
            _bg.color = BgCurrent;
            _outline.color = step.Current ? Outline : Bg;
            _cover.enabled = _hasCover;
            _cover.color = step.Kind == FlowStepKind.Ban ? CoverDimBan : CoverDim;

            var bar = BarColor(step);
            _bar.enabled = bar.HasValue;
            _bar.color = bar ?? Bg;
            PlaceBar(step.Current);

            _group.alpha = skipped ? SkippedAlpha : 1f;
        }

        /// <summary>
        /// The slot bar sits along the chip's bottom edge, its bottom corners following the chip's. On the current chip it
        /// moves inside the outline ring (inset by the border width on the left, right and bottom, with _bg's smaller
        /// radius) and is drawn on top of _bg. Set per step: pooled chips change state.
        /// </summary>
        private void PlaceBar(bool current)
        {
            float inset = current ? MatchPanelView.BorderWidth : 0f;
            var rect = _bar.rectTransform;
            rect.anchoredPosition = new Vector2(0f, inset);
            rect.sizeDelta = new Vector2(-2f * inset, BarHeight);

            var sprite = current ? _barSpriteInset : _barSprite;
            if (sprite != null)
            {
                _bar.sprite = sprite;
                _bar.type = Image.Type.Sliced;
            }
        }

        public void Pulse(float alpha)
        {
            var color = Outline;
            color.a = alpha;
            _outline.color = color;
        }

        private static Color? BarColor(FlowStep step)
        {
            if (step.Kind == FlowStepKind.Tiebreaker)
            {
                return MatchPanelView.Hex(0xe2b007);
            }

            switch (step.Slot)
            {
                case 1: return MatchPanelView.Hex(0x206bff);
                case 2: return MatchPanelView.Hex(0xde0046);
                default: return null;
            }
        }
    }
}
