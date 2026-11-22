using System;
using System.Collections.Generic;
using System.Threading;
using BeatSaberMarkupLanguage.FloatingScreen;
using HMUI;
using MOSUtilityMod.Configuration;
using MOSUtilityMod.Net;
using MOSUtilityMod.TA;
using MOSUtilityMod.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRUIControls;
using Zenject;

namespace MOSUtilityMod
{
    /// <summary>
    /// Menu-scoped orchestrator (main thread): detects the TA room + local match GUID, owns the websocket for that GUID,
    /// and shows/hides the floating panel.
    /// </summary>
    internal sealed class MatchPanelController : IInitializable, ITickable, IDisposable
    {
        private const float PollIntervalSeconds = 0.5f;
        private const string GameplaySceneName = "GameCore";
        private const string MatchPath = "/ingame/match/";

        // Used only when the game's right menu screen cannot be found (or AnchorToRightScreen is false):
        // roughly the right screen's spot, mirrored from the left (gameplay setup) screen.
        private static readonly Vector3 FallbackPosition = new Vector3(2.75f, 1.45f, 0.95f);
        private static readonly Quaternion FallbackRotation = Quaternion.Euler(0f, 71f, 0f);
        private static readonly Vector2 FallbackScreenSize = new Vector2(120f, 80f);
        private const float FallbackScale = 0.02f;

        private readonly PluginConfig _config;
        private readonly MainFlowCoordinator _mainFlowCoordinator;
        private readonly TournamentAssistantAdapter _ta;
        private readonly MatchPanelView _view;

        private FloatingScreen _screen;
        private MatchSocket _socket;
        private string _matchGuid;
        private Snapshot _snapshot;
        private Snapshot _incoming; // written by socket threads, swapped on the main thread
        private bool _inGameplay;
        private float _pollTimer;
        private bool _urlWarningLogged;
        private ScreenSystem _screenSystem;
        private CurvedCanvasSettings _curve;
        private bool _anchored;
        private bool _fallbackLogged;
        private bool _placementLogged;
        private bool _rightViewLogged;

        public MatchPanelController(PluginConfig config, MainFlowCoordinator mainFlowCoordinator, TournamentAssistantAdapter ta, MatchPanelView view)
        {
            _config = config;
            _mainFlowCoordinator = mainFlowCoordinator;
            _ta = ta;
            _view = view;
        }

        public void Initialize()
        {
            if (!_ta.IsAvailable)
            {
                return;
            }

            // Real placement happens in Place() each time the panel is shown.
            _screen = FloatingScreen.CreateFloatingScreen(FallbackScreenSize, false, FallbackPosition, FallbackRotation);
            _screen.name = "MOSUtilityModScreen";
            _screen.transform.localScale = Vector3.one * FallbackScale;
            ((RectTransform)_screen.transform).pivot = new Vector2(0.5f, 0.5f);
            _curve = _screen.GetComponent<CurvedCanvasSettings>();
            try
            {
                _screen.SetRootViewController(_view, ViewController.AnimationType.None); // parses the BSML
                MakeNonInteractive(_screen.gameObject);
            }
            catch (Exception e)
            {
                _view.Fail(e);
            }

            if (!_view.IsReady)
            {
                _view.Fail(null); // no-op if the view already reported; otherwise the single warning
                DisablePanel();
                return;
            }

            _screen.gameObject.SetActive(false);

            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        public void Tick()
        {
            if (_screen == null)
            {
                return;
            }

            var incoming = Interlocked.Exchange(ref _incoming, null);
            if (incoming != null && incoming.MatchId != null && string.Equals(incoming.MatchId, _matchGuid, StringComparison.OrdinalIgnoreCase))
            {
                _snapshot = incoming;
                _view.Show(_snapshot);
                if (_view.IsFailed)
                {
                    DisablePanel(); // the view already logged its single warning
                    return;
                }

                UpdateVisibility();
                if (_screen != null && _screen.gameObject.activeSelf)
                {
                    _view.FitTo(_screen.ScreenSize); // the pool size may have switched Default <-> Compact
                }
            }

            // Counts a running timeout / map-starting count down; when it ends the view re-renders the pool, which can change the layout width.
            if (_view.TickNotice() && _screen != null && _screen.gameObject.activeSelf)
            {
                _view.FitTo(_screen.ScreenSize);
            }

            // Pulses the current pick & ban step; colour only, so no refit.
            if (_screen != null && _screen.gameObject.activeSelf)
            {
                _view.TickPulse();
            }

            if (_view.IsFailed)
            {
                DisablePanel();
                return;
            }

            _pollTimer += Time.unscaledDeltaTime;
            if (_pollTimer < PollIntervalSeconds)
            {
                return;
            }

            _pollTimer = 0f;
            Poll();
        }

        public void Dispose()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            DisablePanel();
        }

        /// <summary>Drops the socket and the screen; with no screen, Tick does nothing.</summary>
        private void DisablePanel()
        {
            _socket?.Dispose();
            _socket = null;
            _matchGuid = null;
            if (_screen != null)
            {
                UnityEngine.Object.Destroy(_screen.gameObject);
            }

            _screen = null;
        }

        private void Poll()
        {
            if (_inGameplay)
            {
                return; // still in the room; keep the socket, stay hidden
            }

            LogRightScreenViewOnce();
            var room = _ta.FindActiveRoom(_mainFlowCoordinator);
            if (room == null)
            {
                SetMatch(null);
            }
            else if (_ta.TryGetLocalMatchGuid(room, out var guid))
            {
                SetMatch(guid);
            }

            UpdateVisibility();
        }

        private void SetMatch(string guid)
        {
            if (string.Equals(guid, _matchGuid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Plugin.Log.Info(guid == null ? "Left TA match." : $"TA match: {guid}");
            _matchGuid = guid;
            _snapshot = null;
            Interlocked.Exchange(ref _incoming, null);
            _view.Show(null);

            var previous = _socket;
            previous?.Dispose();
            _socket = null;

            if (guid != null)
            {
                var urls = BuildUrls(guid);
                if (urls.Count > 0)
                {
                    // The new socket waits for the previous one to finish closing before it connects.
                    _socket = new MatchSocket(urls, guid, s => Interlocked.Exchange(ref _incoming, s), previous);
                }
            }
        }

        private List<string> BuildUrls(string guid)
        {
            var urls = new List<string>();
            foreach (var baseUrl in _config.ServerBaseUrls ?? new List<string>())
            {
                var trimmed = baseUrl?.Trim().TrimEnd('/');
                if (string.IsNullOrEmpty(trimmed)
                    || !(trimmed.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                    || !Uri.TryCreate(trimmed, UriKind.Absolute, out _))
                {
                    WarnUrl($"Ignoring invalid ServerBaseUrls entry '{baseUrl}' (must start with ws:// or wss://).");
                    continue;
                }

                urls.Add(trimmed + MatchPath + Uri.EscapeDataString(guid));
            }

            if (urls.Count == 0)
            {
                WarnUrl("No usable ServerBaseUrls in UserData/MOSUtilityMod.json; panel will stay hidden.");
            }

            return urls;
        }

        private void WarnUrl(string message)
        {
            if (!_urlWarningLogged)
            {
                Plugin.Log.Warn(message);
            }

            _urlWarningLogged = true;
        }

        private void UpdateVisibility()
        {
            // Shown when there is a pool, or when the match is linked but has no pool yet (empty state).
            // Hidden when the server reports neither (match not linked).
            bool show = !_inGameplay && _matchGuid != null && _snapshot != null && (_snapshot.Maps != null || _snapshot.Match != null);
            if (_screen != null && _screen.gameObject.activeSelf != show)
            {
                _screen.gameObject.SetActive(show);
                if (show)
                {
                    Place(); // after activation, so the layout can be measured
                }
            }
        }

        /// <summary>
        /// Main thread. Default: re-parents our screen as a SIBLING of HMUI ScreenSystem.rightScreen and copies that screen's
        /// local RectTransform (anchors, pivot, sizeDelta, anchoredPosition3D, localRotation, localScale). Every HMUI view is its
        /// own nested Canvas (ViewController requires a BaseRaycaster) and its graphics take the curve radius from the ROOT
        /// canvas (CurvedCanvasSettingsHelper), so as a sibling our view bends exactly like the view on the right screen.
        /// Not parented inside the right screen: that screen deactivates itself while it has no view (inside a TA room).
        /// Offsets are metres along the right screen's own axes; Scale multiplies localScale.
        /// </summary>
        private void Place()
        {
            var t = (RectTransform)_screen.transform;
            float multiplier = _config.Scale > 0f ? _config.Scale : 1f;
            var offset = new Vector3(_config.OffsetX, _config.OffsetY, _config.OffsetZ);
            RectTransform right = null;
            if (_config.AnchorToRightScreen && TryGetRightScreen(out right))
            {
                if (t.parent != right.parent)
                {
                    t.SetParent(right.parent, false);
                    _anchored = true;
                }

                t.SetSiblingIndex(right.GetSiblingIndex() + 1);
                t.anchorMin = right.anchorMin;
                t.anchorMax = right.anchorMax;
                t.pivot = right.pivot;
                t.sizeDelta = right.sizeDelta;
                t.anchoredPosition3D = right.anchoredPosition3D;
                t.localRotation = right.localRotation;
                t.localScale = right.localScale * multiplier;
                t.position += right.rotation * offset;

                // Nested now: our own CurvedCanvasSettings is not what our graphics use (their view canvas resolves the root
                // canvas' settings), so make it inert and keep it from drawing anything.
                if (_curve != null)
                {
                    UnityEngine.Object.Destroy(_curve);
                    _curve = null;
                }
            }
            else if (!_anchored)
            {
                if (_config.AnchorToRightScreen && !_fallbackLogged)
                {
                    _fallbackLogged = true;
                    Plugin.Log.Debug("Right menu screen not found; using the fallback panel position.");
                }

                t.SetPositionAndRotation(FallbackPosition + FallbackRotation * offset, FallbackRotation);
                t.localScale = Vector3.one * (FallbackScale * multiplier);
                if (_screen.ScreenSize != FallbackScreenSize)
                {
                    _screen.ScreenSize = FallbackScreenSize;
                }
            }
            // else: anchored before and the lookup failed now; keep the last placement (our canvas lives under the menu's).

            _view.FitTo(t.rect.size);

            if (!_placementLogged)
            {
                _placementLogged = true;
                PlacementDiagnostics.LogPlacement(_screenSystem, right, t, _view.PanelRect);
            }
        }

        private bool TryGetRightScreen(out RectTransform rect)
        {
            rect = null;
            var screenSystem = FindScreenSystem();
            var screen = screenSystem != null ? screenSystem.rightScreen : null;
            rect = screen != null ? screen.transform as RectTransform : null;
            return rect != null && rect.parent != null && rect.rect.width > 1f && rect.rect.height > 1f;
        }

        /// <summary>
        /// The menu's ScreenSystem, found from the view currently shown by the active flow coordinator (that view sits on the
        /// main screen, under the ScreenSystem), so it is the live menu instance. Cached.
        /// </summary>
        private ScreenSystem FindScreenSystem()
        {
            if (_screenSystem != null)
            {
                return _screenSystem;
            }

            FlowCoordinator current = _mainFlowCoordinator;
            for (int depth = 0; current != null && depth < 32; depth++)
            {
                var view = current.topViewController;
                if (view != null && view.screen != null)
                {
                    var found = view.screen.GetComponentInParent<ScreenSystem>();
                    if (found != null)
                    {
                        _screenSystem = found;
                    }
                }

                current = current.childFlowCoordinator;
            }

            return _screenSystem;
        }

        /// <summary>Once: when another view (e.g. TA Patch Notes) is on the right screen, log where it is, for comparison.</summary>
        private void LogRightScreenViewOnce()
        {
            if (_rightViewLogged)
            {
                return;
            }

            var screenSystem = FindScreenSystem();
            var screen = screenSystem != null ? screenSystem.rightScreen : null;
            if (screen == null || !screen.gameObject.activeInHierarchy)
            {
                return;
            }

            var view = screen.GetComponentInChildren<ViewController>();
            if (view != null && view != _view)
            {
                _rightViewLogged = true;
                PlacementDiagnostics.LogRightScreenView(view);
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == GameplaySceneName)
            {
                _inGameplay = true;
                UpdateVisibility();
            }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (scene.name == GameplaySceneName)
            {
                _inGameplay = false;
                _pollTimer = PollIntervalSeconds; // re-evaluate on the next tick
            }
        }

        private static void MakeNonInteractive(GameObject root)
        {
            // No raycaster -> the laser pointer never hits the panel: no hover, click, scroll or drag.
            foreach (var raycaster in root.GetComponentsInChildren<VRGraphicRaycaster>(true))
            {
                raycaster.enabled = false;
            }

            var group = root.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = root.AddComponent<CanvasGroup>();
            }

            group.interactable = false;
            group.blocksRaycasts = false;

            // Belt and braces once the screen sits inside the menu's canvas hierarchy.
            foreach (var graphic in root.GetComponentsInChildren<Graphic>(true))
            {
                graphic.raycastTarget = false;
            }
        }
    }
}
