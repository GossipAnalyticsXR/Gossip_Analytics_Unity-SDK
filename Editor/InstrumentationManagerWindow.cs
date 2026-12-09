#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GossipSDK.Components;
using GossipSDK.Core.Configuration;
using Object = UnityEngine.Object;

namespace GossipSDK.Editor
{
    public class InstrumentationManagerWindow : EditorWindow
    {
        // --- State ---
        private GossipInstrumentationData _data;
        private Dictionary<string, List<ScannedObject>> _sceneObjects = new Dictionary<string, List<ScannedObject>>();
        private Dictionary<string, bool> _sceneFoldouts = new Dictionary<string, bool>();
        private const int InteractablesPageSize = 50;
        private readonly Dictionary<string, bool> _sceneShowAll = new Dictionary<string, bool>();
        // Ruta real de cada escena escaneada y las que estan en Build Settings. Sin esto,
        // dos escenas de carpetas distintas con el mismo nombre eran indistinguibles: en
        // VR-Anatomy-Lab salian dos grupos llamados 0 y 0 (1) que resultaron ser copias
        // viejas en Assets/_Recovery/, fuera de Build Settings.
        private readonly Dictionary<string, string> _scenePaths = new Dictionary<string, string>();
        private readonly HashSet<string> _buildScenePaths = new HashSet<string>();
        private bool _hasNewObjects = false;
        private Vector2 _scrollPos;
        private static bool _isScanning = false;
        private int _cachedActiveTrackers = 0;

        private readonly List<string> _cachedHealthWarnings = new List<string>();        private static bool _tabSwitching = false;
        private static int  _tabSwitchTarget = 0;
        private static bool _tabDelayQueued = false;
        private double _lastTrackerCountTime = 0;
        private static bool _dataPreloaded = false;
        private SerializedObject _vrHandlerSO;
        private VRPermissionsHandler _cachedPermHandler;
        private static int _selectedTab = 0;
        private static bool _spatialExpanded = true;
        private static bool _deviceExpanded  = true;
        private static bool _xrExpanded      = true;
        private static bool _a11yExpanded    = true;
        private readonly string[] _tabLabels = new string[] { "1 · Select objects", "2 · Add trackers", "3 · Set permissions" };
        private GameObject _playerObject = null;
        private Camera _mainCamera = null;

        private static readonly string[] InteractableKeywords = new[]
        {
            "Interactable", "Grabbable", "Pickup", "Button", "Lever", "Trigger"
        };


        private static readonly string[] ExcludeNameKeywords = new[]
        {
            "wall", "floor", "ceiling", "ground", "terrain", "sky",
            "ambient", "light", "camera", "canvas", "event",
            "trigger", "collider", "volume", "bounds", "hitbox", "detector", "zone"
        };

        // --- XR Interaction Toolkit types (resolved at runtime via reflection) ---
        private static System.Type _xrOriginType;
        private static System.Type _ixrInteractableType;
        private static System.Type _ixrInteractorType;
        private static bool _xrTypesResolved;
        private static void ResolveXrTypes()
        {
            if (_xrTypesResolved) return;
            _xrTypesResolved = true;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (var t in asm.GetTypes())
                    {
                        if (_xrOriginType == null && t.Name == "XROrigin") _xrOriginType = t;
                        if (_ixrInteractableType == null && t.Name == "IXRInteractable") _ixrInteractableType = t;
                        if (_ixrInteractorType == null && t.Name == "IXRInteractor") _ixrInteractorType = t;
                    }
                }
                catch { }
                if (_xrOriginType != null && _ixrInteractableType != null && _ixrInteractorType != null) break;
            }
        }

        // --- Inner type ---
        private class ScannedObject
        {
            public string sceneName;
            public string hierarchyPath;
            public string objectName;
            public bool isChecked;
            public bool hasInteractable;
            public bool isNew;
        }

        // --- Tracker types ---
        public enum TrackerTarget { Player, Camera, AnyObject, Automatic }

        [System.Serializable]
        public class TrackerInfo
        {
            public string componentTypeName;
            public string displayName;
            public string description;
            public string category;
            public TrackerTarget target;
            public bool requiresConfiguration;
            public bool clientAdjustable;   // true = el cliente puede apagarlo
            public string preAddHint;   // shown in Case A (before adding)
            public string postAddHint;  // shown in Case B (after adding, when field may still be null)
        }

        private static readonly List<TrackerInfo> _recommendedTrackers = new List<TrackerInfo>
        {
            // SPATIAL
            new TrackerInfo { componentTypeName = "PositionTrackerComponent", displayName = "Position", description = "Tracks player position (X,Y,Z) over time. Feeds heatmaps.", category = "Spatial", target = TrackerTarget.Player, requiresConfiguration = false },
            new TrackerInfo { componentTypeName = "RotationAndVelocityTrackerComponent", displayName = "Rotation & Velocity", description = "Tracks player rotation, speed, and angular velocity.", category = "Spatial", target = TrackerTarget.Player, requiresConfiguration = false },
            new TrackerInfo { componentTypeName = "LocomotionTrackerComponent", displayName = "Artificial Locomotion", description = "Measures app-driven rig movement -meters, speed, degrees- apart from the player own motion. Speeds are compared against Meta comfort thresholds.", category = "Spatial", target = TrackerTarget.Camera, requiresConfiguration = false },
            new TrackerInfo {
                componentTypeName = "UserPostureComponent",
                displayName = "Posture",
                description = "Detects standing/sitting/crouching. Requires thresholds in Inspector.",
                category = "Spatial",
                target = TrackerTarget.Player,
                requiresConfiguration = true,
                preAddHint = "The SDK will auto-assign the head camera. You must set sitThreshold and crouchThreshold (in metres) to match your player's real-world standing height.",
                postAddHint = "Head Transform: auto-assigned ✔  |  You must still set sitThreshold and crouchThreshold (in metres) to match your player's real-world standing height before building. Thresholds are world-space head Y in meters (sit=0.9 m, crouch=1.2 m default)."
            },
            new TrackerInfo {
                componentTypeName = "PlayerMovementHeatmapComponent",
                displayName = "Movement Heatmap",
                description = "Samples player position to build a spatial movement heatmap. Must be on the Player or XROrigin object.",
                category = "Spatial",
                target = TrackerTarget.Player,
                requiresConfiguration = true,
                preAddHint = "Requires a Player or XROrigin in the scene — the SDK will place it there automatically. Set worldMinXZ and worldMaxXZ to your scene bounds for accurate heatmap resolution.",
                postAddHint = "Defaults: bounds ±50 m, cell 1 m, sample 0.25 s. Tighten worldMinXZ / worldMaxXZ to your actual play area for better heatmap resolution."
            },
            new TrackerInfo { componentTypeName = "UserBalanceTrackerComponent", displayName = "Balance", description = "Records body stability and oscillation.", category = "Spatial", target = TrackerTarget.Player, requiresConfiguration = false },
            // DEVICE & PERFORMANCE
            // 14-sep-2026: once fichas fuera del catalogo. Los componentes y sus trackers siguen
            // en el SDK y SIGUEN MIDIENDO: este fichero vive en Editor/ y no viaja en la build
            // del player, asi que quitar una ficha no apaga nada. Lo unico que cambia es que el
            // cliente deja de verla en el catalogo.
            // Sin nada que pintar (medido): Reality Mode (0 referencias en Backend-Front),
            // Audio Volume (endpoint avg-audio-volumes vivo y cero llamadas en el front:
            // 1637/1637 ficheros, 0 fallos, solo aparece en apidoc.json), Distance (solo lo lee
            // jobs/export) y Peripheral (0 en el codigo del front).
            // Con dato pero sin ficha, por decision de producto: Performance, Battery,
            // Connectivity, Input Usage, Platform, Level Change y Pause. Sus cards del dashboard
            // siguen pintando igual; solo dejan de tener entrada aqui.
            new TrackerInfo { componentTypeName = "HandControllerTrackingComponent", displayName = "Hand & Controller", description = "Tracks hand and controller movement.", category = "Device", target = TrackerTarget.AnyObject, requiresConfiguration = false },
            new TrackerInfo {
                componentTypeName = "ExperienceInfoComponent",
                displayName = "Experience Info",
                description = "Reports app version, target hardware, and scene load time (Awake-to-Start delta). App version is auto-filled from Player Settings.",
                category = "Device",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                postAddHint = "App version auto-filled from Player Settings (Application.version). Optionally set targetHardware to override the default value."
            },
            // XR SPECIFIC
            new TrackerInfo {
                componentTypeName = "EyeTrackingComponent",
                displayName = "Eye Tracking",
                description = "Tracks gaze hits and fixation. Attach to camera.",
                category = "XR",
                target = TrackerTarget.Camera,
                requiresConfiguration = true,
                preAddHint = "The SDK will auto-assign the main camera. Set worldMinXZ and worldMaxXZ to your scene's play area bounds (in metres) for accurate heatmaps.",
                postAddHint = "Cam: auto-assigned ✔  |  You must still set worldMinXZ and worldMaxXZ (in metres) to your scene's play area bounds before building."
            },
            new TrackerInfo {
                componentTypeName = "AudioReactionTrackerComponent",
                clientAdjustable = true,
                displayName = "Audio Reaction",
                description          = "Hears when players react out loud, and records a short clip.",
                category = "XR",
                target = TrackerTarget.Camera,
                requiresConfiguration = true,
                preAddHint = "The SDK will auto-assign the tracked transform to the main camera. Set worldMinXZ and worldMaxXZ to your scene bounds. Ensure Microphone permission is enabled in the 3 · Set permissions tab. On Android, also add RECORD_AUDIO to your AndroidManifest.xml.",
                postAddHint = "Tracked Transform: auto-assigned ✔  |  Set worldMinXZ and worldMaxXZ (in metres) to your scene bounds. Microphone permission must be enabled in the 3 · Set permissions tab."
            },
            new TrackerInfo {
                componentTypeName = "PlayableAreaComponent",
                displayName = "Playable Area",
                description = "Reports play-area / guardian bounds (width, depth, area in m2) on session start. Auto-reports; no configuration required.",
                category = "XR",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                postAddHint = "Auto-reports on scene start (autoReportOnStart = true). Optionally set areaTypeOverride (2D / 3D / XR)."
            },
            new TrackerInfo {
                componentTypeName = "HeatmapSceneAutoCapture",
                displayName = "Heatmap Scene Capture",
                description = "Captures a top-down image of the scene on start and uploads it as the heatmap background. Auto-frames to scene bounds.",
                category = "XR",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                postAddHint = "Auto-captures on scene start. Adjust cameraHeight / padding / textureSize only if the top-down framing is off."
            },
            // Difficulty Tracker fuera del catalogo el 14-sep-2026. La metrica queda
            // DESCONECTADA, no borrada: el componente y el tracker siguen en el SDK para
            // que las escenas que ya lo tienen no se rompan, pero deja de ofrecerse aqui.
            // Por que: no lo consume nadie. Barrido del dashboard en dev el 14-sep-2026:
            // 1633/1633 ficheros leidos, 0 fallos, y las dos unicas coincidencias eran
            // apidoc.json y el nombre del evento en una union de tipos. Ni card, ni query,
            // ni vista. Ya se habia pausado el alta automatica en GossipManager (9-sep) y
            // puesto autoReportOnStart en false (10-sep), pero este catalogo agrega el
            // componente por su cuenta con Undo.AddComponent, asi que seguia apareciendo.
            new TrackerInfo {
                componentTypeName = "MultiplayerTrackerComponent",
                clientAdjustable = true,
                displayName = "Multiplayer",
                description          = "See how many people share a room, and when.",
                category = "Device",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                postAddHint = "Set roomId / matchType or call StartTracking() from your netcode. Deselect this tracker if the app is single-user."
            },
            // Server Status fuera del catalogo el 14-sep-2026. El componente y el tracker
            // siguen en el SDK; lo que desaparece es la ficha que lo ofrecia al cliente,
            // porque describe algo que no ocurre: decia que hace polling al game-server del
            // cliente, y DoCheck() llama a CheckServerAsync() SIN url, asi que el tracker cae
            // en Settings.GetActiveServerUrl() y termina haciendo ping a NUESTRA ingesta.
            // Ademas no lo lee nadie: barrido del Backend-Front (feature/analytics) 424/424
            // ficheros, 0 fallos, 0 referencias a TrackingServerStatus; y del front en dev
            // 1614/1614, 0 fallos, cero. Ni card, ni query, ni vista: el catalogo le daba al
            // cliente un interruptor sobre algo que no ve y que no es suyo.
            new TrackerInfo {
                componentTypeName = "PassthroughComponent",
                displayName = "Passthrough",
                description = "Tracks MR passthrough enable/disable events and active duration. Requires wiring to your passthrough toggle logic.",
                category = "XR",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = true,
                preAddHint = "Call OnPassthroughEnabled() and OnPassthroughDisabled() on this component from your XR passthrough API callbacks or UI. Enable onActiveStart if passthrough is active from scene load.",
                postAddHint = "Wire component.OnPassthroughEnabled() and component.OnPassthroughDisabled() to your passthrough toggle callbacks. Enable onActiveStart if passthrough begins at scene start."
            },
            new TrackerInfo {
                componentTypeName = "AvatarTrackerComponent",
                clientAdjustable = true,
                displayName = "Avatar",
                description          = "See which avatars people choose and pay for.",
                category = "Device",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                preAddHint = "Set avatar name, price and payment type in the Inspector. Call NotifyAvatar() from your purchase button -- or enable autoReportOnStart to fire automatically on scene load.",
                postAddHint = "Call GetComponent<AvatarTrackerComponent>().NotifyAvatar() from your purchase UI. No parameters required."
            },
            new TrackerInfo {
                componentTypeName = "AccessoriesComponent",
                clientAdjustable = true,
                displayName = "Avatar Accessories",
                description          = "See which items and accessories people buy.",
                category = "Device",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                preAddHint = "Set item name, price and payment type in the Inspector. Call ReportPurchased() from your purchase button.",
                postAddHint = "Call GetComponent<AccessoriesComponent>().ReportPurchased() from your purchase UI. No parameters required."
            },
            new TrackerInfo {
                componentTypeName = "CrashReporterComponent",
                displayName = "Crash",
                description = "Auto-captures Unity exceptions and errors. Subscribes to Application.logMessageReceived. captureExceptions = true by default.",
                category = "Device",
                target = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                preAddHint = "captureExceptions is on by default. Enable captureErrors only if needed -- errors can be noisy.",
                postAddHint = "Crash Reporter active. Unity exceptions are captured automatically and sent to the Issues dashboard."
            },
            new TrackerInfo {
                componentTypeName    = "AdComponent",
                clientAdjustable = true,
                displayName          = "Ad",
                description          = "See how your ads do: views, taps and rewards.",
                category             = "Device",
                target               = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                preAddHint           = "Set adId, adNetwork and placementId in Inspector. Enable autoStartOnEnable if the ad starts immediately. Call OnAdOpened()/OnAdClosed() from your ad SDK callbacks.",
                postAddHint          = "Call RecordImpression(), RecordInteraction() or RecordReward() from your ad network SDK callbacks. OnAdOpened() and OnAdClosed() handle session timing automatically."
            },

            // ACCESSIBILITY
            // Categoria anadida el 24-sep-2026. Hasta ese dia el subsistema de
            // accesibilidad viajaba entero en el paquete y ninguna de sus piezas
            // estaba enganchada: cinco de sus seis ficheros tenian cero referencias
            // en las 144 fuentes del Runtime, y un barrido de "a11y|narration|
            // accessib" sobre los nueve ficheros de Editor/ daba cero. El componente
            // media, y solo podia anadirlo quien leyera el codigo fuente del paquete.
            new TrackerInfo {
                componentTypeName    = "TextNarrationCoverageTracker",
                displayName          = "Text narration coverage",
                description          = "Counts the on-screen text that is labelled for narration, once per scene load. Text with no label counts as not covered.",
                category             = "Accessibility",
                target               = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                clientAdjustable     = false,   // 4-oct-2026: bloqueado para el cliente; ver AutoAddTrackers.
                preAddHint           = "Measures the text your users can actually see. Hidden UI stays out of the count.",
                postAddHint          = "Add a GossipA11yLabel component to each text you narrate, and tick decorative on the text that needs no narration."
            },

            // La pasada geometrica, anadida el 3-oct-2026. Va aqui por la misma
            // razon que la de narracion: un medidor que no sale en esta ventana
            // solo lo puede anadir quien lea el codigo fuente del paquete, y eso
            // es lo que dejo a P1 sin una sola fila durante dos semanas.
            new TrackerInfo {
                componentTypeName    = "A11yGeometryPassTracker",
                displayName          = "Accessibility geometry pass",
                description          = "Measures hit target size and text legibility once per scene load, with the figures their documents publish: 3 degrees of FOV at 0.42 m for targets (Meta), and 1.5 degrees at 0.5 m or more for text (Daydream UX-D1).",
                category             = "Accessibility",
                target               = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                clientAdjustable     = false,   // 4-oct-2026: bloqueado para el cliente; ver AutoAddTrackers.
                preAddHint           = "Reads what the user can see: inactive objects and hidden UI stay out of the count.",
                postAddHint          = "Nothing to configure. Targets are the objects that already carry InteractableComponent. What the pass cannot measure travels as its own coverage signal instead of disappearing from the denominator."
            },
            // La pasada de contraste va aparte de la geometrica a proposito: son
            // dos recorridos distintos y un cliente puede querer uno sin el otro.
            new TrackerInfo {
                componentTypeName    = "A11yContrastPassTracker",
                displayName          = "Accessibility contrast pass",
                description          = "Measures text and non-text contrast once per scene load, against a background resolved strictly: only an opaque Image or RawImage that is an ancestor, or a sibling drawn behind, counts. WCAG 2.2: 4.5:1 for text, 3:1 for large text and for user interface components.",
                category             = "Accessibility",
                target               = TrackerTarget.AnyObject,
                requiresConfiguration = false,
                clientAdjustable     = false,   // 4-oct-2026: bloqueado para el cliente; ver AutoAddTrackers.
                preAddHint           = "Needs no setup, but it only measures where the background is knowable: a text over passthrough, video or a textured sprite has no colour this pass can read.",
                postAddHint          = "Nothing to configure. How much of the scene it could measure travels as its own coverage signals, so a low number shows up as coverage and never as a failing grade."
            },
        };

        // ---------------------------------------------------------------------------
        // Chip metadata: tracker componentTypeName -> (chipLabel, whyText).
        // chipLabel: "AUTO" (green) | "REVIEW" (amber) | "CODE" (blue)
        // ---------------------------------------------------------------------------
        private static readonly Dictionary<string, (string chipLabel, string whyText)> s_chipInfo =
            new Dictionary<string, (string, string)>
            {
                { "MultiplayerTrackerComponent",   ("REVIEW", "Single-player app? Turn it off. It logs an empty room each session.") },
                { "AvatarTrackerComponent",        ("REVIEW", "No data until you add NotifyAvatar() to your purchase code.") },
                { "AccessoriesComponent",          ("REVIEW", "No data until you add ReportPurchased() to your purchase code.") },
                { "AdComponent",                   ("REVIEW", "No data until your ad code calls RecordImpression() and RecordReward().") },
                { "AudioReactionTrackerComponent", ("REVIEW", "Needs microphone permission from the player.") },
            };
        private static Dictionary<string, Type> _trackerTypeCache = null;
        private static Type _cachedXROriginType;
        private static Type _cachedXRInputModalityManagerType;
        private static bool _healthCheckTypesCached;
        private static GUIStyle _wordWrapMiniLabel;
        private static GUIStyle _footerSummaryStyle;
        private static GUIStyle _footerHintStyle;
        private static GUIContent _doneButtonContent;
        private static GUIStyle _chipAutoStyle;
        private static GUIStyle _chipReviewStyle;
        private static GUIStyle _chipCodeStyle;
        private static Dictionary<string, Component> _trackerComponentCache = new Dictionary<string, Component>();

        // --- Menu entry ---
        [MenuItem("Window/Gossip Analytics/2 — Instrumentation Manager", false, 2)]
        public static void Open()
        {
            _selectedTab = 0;
            _dataPreloaded = true;
            _isScanning = true;
            var win = GetWindow<InstrumentationManagerWindow>("Instrumentation Manager");
            try
            {
                win.LoadOrCreateDataAsset();
                win.ScanNow();
                win.AutoDetectPlayer();
                win.AutoAddTrackers();
            } finally {
                _isScanning = false;
                // GetWindow no llama a OnEnable cuando la ventana ya estaba abierta, asi que
                // el flag se quedaba armado y el siguiente OnEnable salia por su puerta
                // temprana sin AutoDetectPlayer ni AutoAddTrackers. Se desarma aqui, que es
                // donde consta que el trabajo ya esta hecho.
                _dataPreloaded = false;
            }
        }

        // --- Lifecycle ---
        private void OnEnable()
        {
            LoadOrCreateDataAsset();
            // La suscripcion va ANTES de la salida temprana: con el flag armado esta linea no
            // llegaba a ejecutarse y la ventana se quedaba sorda a los cambios de jerarquia.
            // El -= previo evita una doble suscripcion si OnEnable corre dos veces.
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            if (_dataPreloaded) { _dataPreloaded = false; return; }
            ScanAllScenes();
            AutoDetectPlayer();
            AutoAddTrackers();
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
        }

        private void OnHierarchyChanged()
        {
            _trackerComponentCache.Clear();
            _lastTrackerCountTime = 0;
            var openSceneNames = new HashSet<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (sc.isLoaded) openSceneNames.Add(sc.name);
            }
            bool foundNew = false;
            foreach (var sceneName in openSceneNames)
            {
                var sc = SceneManager.GetSceneByName(sceneName);
                if (!sc.isLoaded) continue;
                var scannedPaths = new HashSet<string>();
                foreach (var root in sc.GetRootGameObjects())
                    CollectInteractableObjects(root, sceneName, scannedPaths);
                var storedEntry = _data?.scenes.FirstOrDefault(e => e.sceneName == sceneName);
                var storedPaths = storedEntry?.instrumentedPaths ?? new List<string>();
                foreach (var path in scannedPaths)
                {
                    if (!storedPaths.Contains(path)) { foundNew = true; break; }
                }
                if (foundNew) break;
            }
            if (foundNew != _hasNewObjects) { _hasNewObjects = foundNew; Repaint(); }
        }

        // --- OnGUI ---
        private void OnGUI()
        {
            // Refresh tracker component cache (max once every 2s)
            if (EditorApplication.timeSinceStartup - _lastTrackerCountTime > 2.0)
            {
                if (_selectedTab == 1)
                {
                    _cachedActiveTrackers = 0;
                    _trackerComponentCache.Clear();
                    foreach (var t in _recommendedTrackers)
                    {
                        var tp = GetTrackerType(t.componentTypeName);
                        var comp = tp != null ? (Object.FindObjectOfType(tp) as Component) : null;
                        if (comp != null)
                        {
                            _cachedActiveTrackers++;
                            _trackerComponentCache[t.componentTypeName] = comp;
                        }
                    }
                
                    RecomputeHealthWarnings();
                }
                _lastTrackerCountTime = EditorApplication.timeSinceStartup;
            }
            int newTab = GUILayout.Toolbar(_selectedTab, _tabLabels, GUILayout.Height(30));
            if (newTab != _selectedTab && !_tabSwitching)
            {
                _tabSwitching = true;
                _tabSwitchTarget = newTab;
                if (!_tabDelayQueued)
                {
                    _tabDelayQueued = true;
                    EditorApplication.delayCall += () =>
                    {
                        _selectedTab = _tabSwitchTarget;
                        _tabSwitching = false;
                        _tabDelayQueued = false;
                        GetWindow<InstrumentationManagerWindow>()?.Repaint();
                    };
                }
            }
            EditorGUILayout.Space(4);
            float footerHeight = 36f;
            Rect footerRect = new Rect(0, position.height - footerHeight, position.width, footerHeight);
            Rect contentRect = new Rect(0, 40, position.width, position.height - 40 - footerHeight);
            GUILayout.BeginArea(contentRect);
            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);
            if (_isScanning)
            {
                GUILayout.FlexibleSpace();
                EditorGUILayout.LabelField("Scanning scenes, please wait...",
                    EditorStyles.centeredGreyMiniLabel, GUILayout.ExpandWidth(true));
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
                DrawFooter(footerRect);
                Repaint();
                return;
            }
            if (_tabSwitching)
            {
                GUILayout.FlexibleSpace();
                string[] _loadingLabels = { "Loading Interactables...", "Loading Trackers...", "Loading Permissions..." };
                string _loadingText = (_tabSwitchTarget >= 0 && _tabSwitchTarget < _loadingLabels.Length)
                    ? _loadingLabels[_tabSwitchTarget] : "Loading...";
                EditorGUILayout.LabelField(_loadingText,
                    EditorStyles.centeredGreyMiniLabel, GUILayout.ExpandWidth(true));
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
                DrawFooter(footerRect);
                return;
            }
            else if (_selectedTab == 0)
                DrawInteractablesTab();
            else if (_selectedTab == 1)
                DrawTrackersTab();
            else if (_selectedTab == 2)
                DrawPermissionsTab();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
            DrawFooter(footerRect);
        }

        // --- Footer ---
        private void DrawFooter(Rect rect)
        {
            if (_footerSummaryStyle == null)
            {
                _footerSummaryStyle = new GUIStyle(EditorStyles.label);
                _footerSummaryStyle.normal.textColor = Color.white;
                _footerSummaryStyle.alignment = TextAnchor.MiddleLeft;
                _footerSummaryStyle.fontSize = 11;
                _footerSummaryStyle.richText = true;
            }
            if (_footerHintStyle == null)
            {
                _footerHintStyle = new GUIStyle(EditorStyles.miniLabel);
                _footerHintStyle.normal.textColor = new Color(1f, 1f, 1f, 0.45f);
                _footerHintStyle.alignment = TextAnchor.MiddleRight;
            }
            EditorGUI.DrawRect(rect, new Color(0.15f, 0.15f, 0.15f, 1f));
            int trackedCount = 0;
            foreach (var kvp in _sceneObjects)
                foreach (var obj in kvp.Value)
                    if (obj.isChecked) trackedCount++;
            int totalObjects = 0;
            foreach (var kvp2 in _sceneObjects)
                totalObjects += kvp2.Value.Count;
            int totalTrackers = _recommendedTrackers.Count;
            int activeTrackers = _cachedActiveTrackers;
            if (_cachedPermHandler == null)
                _cachedPermHandler = Object.FindObjectOfType<VRPermissionsHandler>();
            var handler = _cachedPermHandler;
            int enabledPerms = 0;
            if (handler != null)
            {
                if (handler.enableEyeTracking)   enabledPerms++;
                if (handler.enableSpatialScene)  enabledPerms++;
                if (handler.enableHeadsetCamera) enabledPerms++;
                if (handler.enableMicrophone)    enabledPerms++;
            }
            int totalPerms = 4;
            string objColor  = (trackedCount == totalObjects) ? "#88ff88" : "#ffcc44";
            string trkColor  = (activeTrackers == totalTrackers) ? "#88ff88"
                               : (activeTrackers > 0 ? "#ffcc44" : "#ff6666");
            string permColor = (handler == null)              ? "#ff6666"
                               : (enabledPerms == totalPerms) ? "#88ff88"
                               : (enabledPerms > 0)           ? "#ffcc44" : "#ff6666";
            string summary = string.Format(
                "<color={0}>{1}/{2} objects</color>  ·  " +
                "<color={3}>{4}/{5} trackers</color>  ·  " +
                "<color={6}>Permissions {7}/{8}</color>",
                objColor,  trackedCount,   totalObjects,
                trkColor,  activeTrackers, totalTrackers,
                permColor, enabledPerms,   totalPerms);
            var summaryStyle = _footerSummaryStyle;
            float btnW = 160f;
            Rect lblRect = new Rect(rect.x + 8, rect.y, rect.width - btnW - 20, rect.height);
            Rect btnRect = new Rect(rect.xMax - btnW - 8, rect.y + 4, btnW, rect.height - 8);
            GUI.Label(lblRect, summary, summaryStyle);
            var hintStyle = _footerHintStyle;
            Rect hintRect = new Rect(rect.xMax - btnW - 8 - 170, rect.y, 165f, rect.height);
            GUI.Label(hintRect, "▶ Play to test — then build →", hintStyle);
            var doneStyle = new GUIStyle(GUI.skin.button);
            doneStyle.normal.textColor = Color.white;
            doneStyle.fontStyle = FontStyle.Bold;
            // Derive Done button color from worst state
            Color doneColor;
            bool trackersAllActive = (activeTrackers == totalTrackers);
            bool objectsAllTracked = (trackedCount == totalObjects);
            bool permsComplete = (handler != null && enabledPerms == totalPerms);
                if (handler == null)
                    doneColor = new Color(0.75f, 0.35f, 0.1f, 1f);
                else if (!permsComplete || !trackersAllActive)
                    doneColor = new Color(0.75f, 0.60f, 0.1f, 1f);
                else
                    doneColor = new Color(0.2f, 0.60f, 0.2f, 1f);
            bool buildReady = trackersAllActive && permsComplete;
            string doneLabel = buildReady ? "✅ Done — Save & Close" : "⚠ Save & Close Anyway";
            var prevBg = GUI.backgroundColor;
            GUI.backgroundColor = doneColor;
            if (_doneButtonContent == null)
                _doneButtonContent = new GUIContent("",
                    "Saves all instrumentation data and open scenes, then closes this window.\nRun this before building your APK.");
            _doneButtonContent.text = doneLabel;
            if (GUI.Button(btnRect,
                _doneButtonContent,
                doneStyle))
            {
                AssetDatabase.SaveAssets();
                EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
                bool anyDirty = false;
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var sc = SceneManager.GetSceneAt(i);
                    if (sc.isLoaded && sc.isDirty) { anyDirty = true; break; }
                }
                if (!anyDirty)
                {
                    Close();
                }
                else
                {
                    EditorApplication.delayCall += () =>
                        EditorUtility.DisplayDialog(
                            "Instrumentation not saved",
                            "Some scene changes were not saved. Your trackers / permissions / interactables will be lost on the next Unity restart. Save the scene (Ctrl+S), or click Save & Close again and choose Save.",
                            "OK");
                }
            }
            GUI.backgroundColor = prevBg;
        }

        // --- Tab: Interactables ---
        private void DrawInteractablesTab()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox("These are the interactive objects detected in your scenes. All are pre-selected - " +
                "deselect any you do not want to track. InteractableComponent will be added automatically.", MessageType.Info);
            EditorGUILayout.Space(4);
            if (_data == null) { EditorGUILayout.HelpBox("No data asset found. Try reopening the window.", MessageType.Error); return; }
            if (_hasNewObjects)
                EditorGUILayout.HelpBox("New interactable objects detected. Click Refresh to review them.", MessageType.Info);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Refresh", GUILayout.Width(70)))
            {
                EditorUtility.DisplayProgressBar("Gossip Analytics", "Scanning scenes, please wait...", 0.2f);
                ScanNow();
                EditorUtility.ClearProgressBar();
                _hasNewObjects = false;
            }
            if (GUILayout.Button("Select All Scenes", GUILayout.Width(115)))
                SetAllChecked(true);
            if (GUILayout.Button("Deselect All", GUILayout.Width(90)))
                SetAllChecked(false);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(6);
            if (_sceneObjects.Count == 0)
            {
                EditorGUILayout.HelpBox("No interactable objects found. Click Refresh after adding objects.", MessageType.Info);
                return;
            }
            foreach (var kvp in _sceneObjects)
            {
                string sceneName = kvp.Key;
                var objs = kvp.Value;
                if (!_sceneFoldouts.ContainsKey(sceneName)) _sceneFoldouts[sceneName] = true;
                EditorGUILayout.BeginHorizontal();
                int selectedCount = objs.Count(o => o.isChecked);
                int totalCount = objs.Count;
                string _carpeta = _scenePaths.TryGetValue(sceneName, out var _sp)
                    ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(_sp)) : null;
                bool _enBuild = _scenePaths.TryGetValue(sceneName, out var _sp2) && _buildScenePaths.Contains(_sp2);
                string sceneLabel = $"{sceneName}  ({selectedCount} of {totalCount})"
                    + (string.IsNullOrEmpty(_carpeta) ? "" : "   ·  " + _carpeta)
                    + (_enBuild ? "" : "   ·  not in Build Settings");
                _sceneFoldouts[sceneName] = EditorGUILayout.Foldout(
                    _sceneFoldouts[sceneName],
                    sceneLabel,
                    true, EditorStyles.foldoutHeader);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("All", GUILayout.Width(36)))
                    foreach (var obj in objs) obj.isChecked = true;
                if (GUILayout.Button("None", GUILayout.Width(44)))
                    foreach (var obj in objs) obj.isChecked = false;
                EditorGUILayout.EndHorizontal();
                if (_sceneFoldouts[sceneName])
                {
                    var sorted = objs.OrderByDescending(o => o.isNew).ThenBy(o => o.objectName).ToList();
                    int totalInScene = sorted.Count;
                    bool showAll = _sceneShowAll.TryGetValue(sceneName, out var sa) && sa;
                    int visibleCount = showAll ? totalInScene : Mathf.Min(InteractablesPageSize, totalInScene);
                    for (int i = 0; i < visibleCount; i++)
                        DrawObjectRow(sorted[i]);
                    if (totalInScene > InteractablesPageSize)
                    {
                        EditorGUILayout.BeginHorizontal();
                        GUILayout.FlexibleSpace();
                        string btnLabel = showAll
                            ? "Show less "
                            : $"Show all {totalInScene} objects ";
                        if (GUILayout.Button(btnLabel, GUILayout.Width(180)))
                            _sceneShowAll[sceneName] = !showAll;
                        EditorGUILayout.EndHorizontal();
                    }
                }
            }
        }

        // --- DrawObjectRow ---
        private void DrawObjectRow(ScannedObject obj)
        {
            EditorGUILayout.BeginHorizontal();
            bool newChecked = EditorGUILayout.Toggle(obj.isChecked, GUILayout.Width(18));
            if (newChecked != obj.isChecked)
            {
                if (!newChecked && obj.hasInteractable)
                {
                    var captured = obj;
                    EditorApplication.delayCall += () =>
                    {
                        bool confirm = EditorUtility.DisplayDialog(
                            "Deselect " + captured.objectName + "?",
                            "InteractableComponent will be removed from this object. It will no longer track interactions.",
                            "Deselect", "Cancel");
                        if (confirm)
                        {
                            RemoveInstrumentationForObject(captured);
                            captured.hasInteractable = false;
                            captured.isChecked = false;
                        }
                        Repaint();
                    };
                }
                else
                {
                    obj.isChecked = newChecked;
                }
            }
            EditorGUILayout.LabelField(obj.objectName, GUILayout.ExpandWidth(true));
            // Las dos ramas de abajo imprimian EL MISMO texto, "New Tracked", asi que el unico
            // dato real era el color: verde lo que ya estaba guardado, azul lo recien detectado.
            // Y el texto mentia en las dos direcciones, llamando New a un objeto instrumentado
            // desde hace semanas. Medido el 19-09-2026 en Hospital Zone: 24 filas y las 24 decian
            // "New Tracked".
            //
            // Ojo con lo que significa New, porque no es obvio: dura UN escaneo.
            // CollectInteractableObjectsForScan escribe la ruta en el asset nada mas verla, asi
            // que en el siguiente Refresh esa misma fila ya sale como Tracked.
            if (obj.hasInteractable && !obj.isNew)
            {
                var prevC = GUI.color;
                GUI.color = new Color(0.4f, 0.9f, 0.4f);
                GUILayout.Label("Tracked", GUILayout.Width(80));
                GUI.color = prevC;
            }
            else if (obj.isNew)
            {
                var prevC = GUI.color;
                GUI.color = new Color(0.4f, 0.6f, 1.0f);
                GUILayout.Label("New", GUILayout.Width(80));
                GUI.color = prevC;
            }
            EditorGUILayout.EndHorizontal();
        }

        // --- Scanning ---
        private void ScanAllScenes()
        {
            _isScanning = true;
            Repaint();
            EditorApplication.delayCall += () =>
            {
                ScanNow();
                _isScanning = false;
                Repaint();
            };
        }

        // --- Sync scan (used by Open() pre-load and Refresh button) ---
        private void ScanNow()
        {
            _sceneObjects.Clear();
            _sceneShowAll.Clear();
            _scenePaths.Clear();
            _buildScenePaths.Clear();
            foreach (var _bs in EditorBuildSettings.scenes)
                if (_bs.enabled && !string.IsNullOrEmpty(_bs.path)) _buildScenePaths.Add(_bs.path);
            var allStoredPaths = new Dictionary<string, HashSet<string>>();
            if (_data != null)
                foreach (var entry in _data.scenes)
                {
                    if (!allStoredPaths.ContainsKey(entry.sceneName))
                        allStoredPaths[entry.sceneName] = new HashSet<string>(entry.instrumentedPaths);
                }
                // --- D3: collect scenes from all 3 sources ---
                var allScenePaths = new HashSet<string>();

                // Source 1: active scene
                var activeScenePath = EditorSceneManager.GetActiveScene().path;
                if (!string.IsNullOrEmpty(activeScenePath))
                    if (!activeScenePath.Replace("\\", "/").Contains("/Samples/"))
                        allScenePaths.Add(activeScenePath);

                // Source 2: scenes enabled in Build Settings
                foreach (var buildScene in EditorBuildSettings.scenes)
                {
                    if (buildScene.enabled && !string.IsNullOrEmpty(buildScene.path))
                        if (!buildScene.path.Replace("\\", "/").Contains("/Samples/"))
                            allScenePaths.Add(buildScene.path);
                }

                // Source 3: all .unity files in Assets/
                var guids = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" });
                foreach (var guid in guids)
                {
                    var scenePath = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(scenePath) && !scenePath.Replace("\\", "/").Contains("/Samples/"))
                        allScenePaths.Add(scenePath);
                }

                // L6: track which scenes were already open before scanning
                var alreadyOpen = new HashSet<string>();
                for (int i = 0; i < EditorSceneManager.sceneCount; i++)
                    alreadyOpen.Add(EditorSceneManager.GetSceneAt(i).path);

                int totalScenes = allScenePaths.Count;
                int sceneIndex = 0;
                // Scan each scene path (deduplicated)
                foreach (var scenePath in allScenePaths)
                {
                    EditorUtility.DisplayProgressBar(
                        "Gossip Analytics",
                        $"Scanning {System.IO.Path.GetFileNameWithoutExtension(scenePath)} ({sceneIndex + 1}/{totalScenes})",
                        totalScenes > 0 ? (float)sceneIndex / totalScenes : 0f);
                    sceneIndex++;
                    bool wasAlreadyOpen = alreadyOpen.Contains(scenePath);
                    string sceneName = System.IO.Path.GetFileNameWithoutExtension(scenePath);

                    UnityEngine.SceneManagement.Scene scene = default;
                    try
                    {
                        if (wasAlreadyOpen)
                            scene = EditorSceneManager.GetSceneByPath(scenePath);
                        else
                            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

                        if (!scene.isLoaded) continue;
                        var sceneList = new List<ScannedObject>();

                        var storedPaths = allStoredPaths.ContainsKey(sceneName)
                            ? allStoredPaths[sceneName] : new HashSet<string>();
                        var scannedPaths = new HashSet<string>();
                        foreach (var root in scene.GetRootGameObjects())
                            CollectInteractableObjectsForScan(root, sceneName, scannedPaths, storedPaths, sceneList);
                        if (sceneList.Count > 0)
                        {
                            _sceneObjects[sceneName] = sceneList;
                            _scenePaths[sceneName] = scenePath;
                        }

                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogWarning($"[Gossip Analytics] Could not scan scene {scenePath}: {ex.Message}");
                    }
                    finally
                    {
                        if (!wasAlreadyOpen && scene.IsValid())
                            EditorSceneManager.CloseScene(scene, true);
                    }
                }
                EditorUtility.ClearProgressBar();
            _hasNewObjects = false;
        }

        private void CollectInteractableObjectsForScan(
            GameObject go, string sceneName, HashSet<string> scannedPaths,
            HashSet<string> storedPaths, List<ScannedObject> sceneList)
        {
            if (go == null) return;
            ResolveXrTypes();
            if (_xrOriginType != null && go.GetComponent(_xrOriginType) != null) return; // skip XR rig
            string path = GetHierarchyPath(go);
            if (IsInteractable(go) && !scannedPaths.Contains(path))
            {
                scannedPaths.Add(path);
                bool hadInteractable = go.GetComponent<InteractableComponent>() != null;
                bool wasStored = storedPaths.Contains(path);
                if (!hadInteractable)
                {
                    Undo.AddComponent<InteractableComponent>(go);
                    hadInteractable = true;
                }
                bool isNew = !wasStored;
                sceneList.Add(new ScannedObject
                {
                    sceneName = sceneName,
                    hierarchyPath = path,
                    objectName = go.name,
                    isChecked = true,
                    hasInteractable = hadInteractable,
                    isNew = isNew
                });
                // El escaneo ya NO marca la ruta como instrumentada.
                //
                // Lo hacia aqui mismo, justo despues de calcular isNew, y eso volvia la
                // etiqueta New invisible: abrir la ventana desde el menu llama a ScanNow() dos
                // veces -una en Open() y otra en OnEnable()-, asi que el primer escaneo guardaba
                // la ruta y el segundo ya la encontraba guardada. La UI solo enseña el ultimo, o
                // sea que un objeto recien anadido salia Tracked la primera vez que lo mirabas.
                // Medido el 22-09-2026 en Hospital Zone con dos objetos nuevos: los 21 en verde.
                //
                // Guardar que esta instrumentado es trabajo de Apply, que ya lo hace en
                // ApplyInstrumentation. Asi New significa lo que dice: detectado y sin confirmar.
            }
            foreach (Transform child in go.transform)
                CollectInteractableObjectsForScan(child.gameObject, sceneName, scannedPaths, storedPaths, sceneList);
        }

        private void CollectInteractableObjects(GameObject go, string sceneName, HashSet<string> scannedPaths)
        {
            if (go == null) return;
            string path = GetHierarchyPath(go);
            if (IsInteractable(go) && !scannedPaths.Contains(path)) scannedPaths.Add(path);
            foreach (Transform child in go.transform)
                CollectInteractableObjects(child.gameObject, sceneName, scannedPaths);
        }

        private bool IsInteractable(GameObject go)
        {
            if (go == null) return false;
            ResolveXrTypes();
            // Exclude XR Interactors (tools, not targets)
            if (_ixrInteractorType != null && go.GetComponent(_ixrInteractorType) != null) return false;
            string lowerName = go.name.ToLower();
            foreach (var keyword in ExcludeNameKeywords)
                if (lowerName.Contains(keyword)) return false;
            // Authoritative signal: XR Interactable component
            if (_ixrInteractableType != null && go.GetComponent(_ixrInteractableType) != null) return true;
            foreach (var keyword in InteractableKeywords)
                if (lowerName.Contains(keyword.ToLower())) return true;
            if (go.GetComponent<Rigidbody>() != null) return true;
            if (go.tag == "Interactable" || go.tag == "Pickup") return true;
            return false;
        }

        // --- Apply / Remove ---
        private void ApplyInstrumentation()
        {
            if (_data == null) return;
            var dirtySceneNames = new List<string>();
            foreach (var kvp in _sceneObjects)
            {
                string sceneName = kvp.Key;
                var entry = GetOrCreateSceneEntry(sceneName);
                int changed = 0;
                foreach (var obj in kvp.Value)
                {
                    if (obj.isChecked) { if (!entry.instrumentedPaths.Contains(obj.hierarchyPath)) { entry.instrumentedPaths.Add(obj.hierarchyPath); changed++; } }
                    else { if (entry.instrumentedPaths.Contains(obj.hierarchyPath)) { entry.instrumentedPaths.Remove(obj.hierarchyPath); changed++; } }
                }
                if (changed > 0) dirtySceneNames.Add(sceneName);
            }
            EditorUtility.SetDirty(_data);
            AssetDatabase.SaveAssets();
            foreach (var name in dirtySceneNames)
            {
                var sc = SceneManager.GetSceneByName(name);
                if (sc.isLoaded) EditorSceneManager.MarkSceneDirty(sc);
            }
            EditorUtility.DisplayDialog("Gossip Analytics — Applied!", "Data saved across " + dirtySceneNames.Count + " scene(s).", "OK");
            ScanNow();
        }

        private void RemoveInstrumentationForObject(ScannedObject obj)
        {
            var go = FindGameObjectByPath(obj.hierarchyPath, obj.sceneName);
            if (go != null) { var ic = go.GetComponent<InteractableComponent>(); if (ic != null) Undo.DestroyObjectImmediate(ic); }
            if (_data != null)
            {
                var entry = _data.scenes.FirstOrDefault(e => e.sceneName == obj.sceneName);
                if (entry != null) entry.instrumentedPaths.Remove(obj.hierarchyPath);
                EditorUtility.SetDirty(_data);
            }
        }

        // --- Data helpers ---
        private void LoadOrCreateDataAsset()
        {
            string[] guids = AssetDatabase.FindAssets("t:GossipInstrumentationData");
            if (guids.Length > 0)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[0]);
                _data = AssetDatabase.LoadAssetAtPath<GossipInstrumentationData>(assetPath);
            }
            else
            {
                _data = ScriptableObject.CreateInstance<GossipInstrumentationData>();
                string dir = "Assets/Gossip Analytics";
                if (!System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);
                AssetDatabase.CreateAsset(_data, dir + "/GossipInstrumentationData.asset");
                AssetDatabase.SaveAssets();
            }
        }

        private SceneInstrumentationEntry GetOrCreateSceneEntry(string sceneName)
        {
            var entry = _data.scenes.FirstOrDefault(e => e.sceneName == sceneName);
            if (entry == null)
            {
                entry = new SceneInstrumentationEntry { sceneName = sceneName, instrumentedPaths = new List<string>() };
                _data.scenes.Add(entry);
            }
            return entry;
        }

        private static string GetHierarchyPath(GameObject go)
        {
            string path = go.name;
            Transform parent = go.transform.parent;
            while (parent != null) { path = parent.name + "/" + path; parent = parent.parent; }
            return path;
        }

        private static GameObject FindGameObjectByPath(string path, string sceneName)
        {
            var scene = SceneManager.GetSceneByName(sceneName);
            if (!scene.isLoaded) return null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var result = FindByPath(root, path);
                if (result != null) return result;
            }
            return null;
        }

        private static GameObject FindByPath(GameObject root, string path)
        {
            if (GetHierarchyPath(root) == path) return root;
            foreach (Transform child in root.transform)
            {
                var result = FindByPath(child.gameObject, path);
                if (result != null) return result;
            }
            return null;
        }

        private void SetAllChecked(bool value)
        {
            foreach (var kvp in _sceneObjects)
                foreach (var obj in kvp.Value)
                    obj.isChecked = value;
        }

        // --- Player auto-detect ---
        private void AutoDetectPlayer()
        {
            // 1. XROrigin via reflection (highest priority - OpenXR standard)
            try
            {
                var xrOriginType = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return new System.Type[0]; } })
                    .FirstOrDefault(tp => tp.FullName == "UnityEngine.XR.Interaction.Toolkit.XROrigin" ||
                                          tp.FullName == "Unity.XR.CoreUtils.XROrigin");
                if (xrOriginType != null)
                {
                    var xrOrigin = FindObjectOfType(xrOriginType) as Component;
                    if (xrOrigin != null) { _playerObject = xrOrigin.gameObject; return; }
                }
            }
            catch { }

            // 2. Tag "Player"
            if (_playerObject == null)
                _playerObject = GameObject.FindWithTag("Player");

            // 3. Direct parent of the Main Camera
            if (_playerObject == null)
            {
                var cam = Camera.main;
                if (cam != null && cam.transform.parent != null)
                    _playerObject = cam.transform.parent.gameObject;
            }

            // 4. Root of the Main Camera hierarchy
            if (_playerObject == null)
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    var root = cam.transform.root.gameObject;
                    if (root != cam.gameObject) _playerObject = root;
                }
            }

            // 5. Generic OpenXR rig names as last resort
            if (_playerObject == null)
            {
                string[] openXRRigNames = { "XR Origin", "XRRig", "XR Rig", "CameraRig", "PlayerRig", "Player" };
                foreach (var rigName in openXRRigNames)
                {
                    var go = GameObject.Find(rigName);
                    if (go != null) { _playerObject = go; break; }
                }
            }

            _mainCamera = Camera.main;
        }

        // --- Auto-add trackers on open ---
        private void AutoAddTrackers()
        {
            // La capa de las cajas de mirada de la UI de mundo, igual que aqui mismo se
            // ponen los trackers: al integrador no se le pide nada.
            GossipAnalyticsSetup.AsegurarCapaDeMirada();
            // ACC-63: el catalogo tambien respeta el interruptor. Hasta hoy
            // EnsureTrackers() consultaba GossipSettings antes de anadir nada y
            // este bucle no, asi que apagar un tracker duraba hasta la siguiente
            // vez que alguien abria la ventana - y la ventana se abre sola:
            // AutoAddTrackers() corre en Open() y en OnEnable().
            var ajustes = FindGossipSettings();
            foreach (var info in _recommendedTrackers)
            {
                var trackerType = GetTrackerType(info.componentTypeName);
                if (trackerType == null) continue;
                // Los trackers que no son ajustables ignoran el interruptor: su checkbox
                // esta bloqueado, asi que un apagado guardado antes de bloquearlos los
                // dejaria apagados para siempre y sin forma de recuperarlos desde aqui.
                if (info.clientAdjustable && ajustes != null && ajustes.IsTrackerDisabled(info.componentTypeName)) continue;
                bool isPresent = (Object.FindObjectOfType(trackerType) as Component) != null;
                if (isPresent) continue;
                Component addedComp = null;
                if (info.target == TrackerTarget.AnyObject)
                {
                    var manager = Object.FindObjectOfType<GossipManager>();
                    GameObject deviceHost;
                    if (manager != null)
                    {
                        deviceHost = manager.gameObject;
                    }
                    else
                    {
                        // Fallback: use Player object; if also null, create a dedicated host
                        if (_playerObject != null)
                        {
                            deviceHost = _playerObject;
                        }
                        else
                        {
                            deviceHost = GameObject.Find("Gossip Device Trackers");
                            if (deviceHost == null)
                            {
                                deviceHost = new GameObject("Gossip Device Trackers");
                                Undo.RegisterCreatedObjectUndo(deviceHost, "Create Device Tracker Host");
                            }
                        }
                    }
                    addedComp = (Component)Undo.AddComponent(deviceHost, trackerType);
                }
                else if (info.target == TrackerTarget.Player && _playerObject != null)
                {
                    Undo.AddComponent(_playerObject, trackerType);
                }
                else if (info.target == TrackerTarget.Camera)
                {
                    if (_mainCamera == null) _mainCamera = Camera.main;
                    if (_mainCamera != null) Undo.AddComponent(_mainCamera.gameObject, trackerType);
                }
            // Queue auto-assign for trackers that have a transform field
            if (info.componentTypeName == "UserPostureComponent" ||
                info.componentTypeName == "EyeTrackingComponent"  ||
                info.componentTypeName == "AudioReactionTrackerComponent" ||
                info.componentTypeName == "DistanceTrackerComponent")
            {
                string fieldName = info.componentTypeName == "UserPostureComponent" ? "headTransform"
                        : info.componentTypeName == "EyeTrackingComponent" ? "cam"
                        : info.componentTypeName == "DistanceTrackerComponent" ? "playerTransform"
                        : "trackedTransform";
                string typeName  = info.componentTypeName;
                EditorApplication.delayCall += () =>
                {
                    var tp2 = GetTrackerType(typeName);
                    if (tp2 == null) return;
                    var comp = Object.FindObjectOfType(tp2) as Component;
                    if (comp != null) AutoAssignCameraField(comp, fieldName);
                };
            }

            // Auto-fill appVersion for ExperienceInfoComponent
            if (info.componentTypeName == "ExperienceInfoComponent" && addedComp != null)
            {
                var capturedComp = addedComp;
                EditorApplication.delayCall += () =>
                {
                    if ((UnityEngine.Object)capturedComp == null) return;
                    var so = new SerializedObject(capturedComp);
                    so.Update();
                    var prop = so.FindProperty("appVersion");
                    if (prop != null && (string.IsNullOrEmpty(prop.stringValue) || prop.stringValue == "0.0.0"))
                    {
                        prop.stringValue = Application.version;
                        so.ApplyModifiedProperties();
                        EditorSceneManager.MarkSceneDirty(capturedComp.gameObject.scene);
                    }
                    var hwProp = so.FindProperty("targetHardware");
                    if (hwProp != null && (string.IsNullOrEmpty(hwProp.stringValue) || hwProp.stringValue == "Unity"))
                    {
                        string detectedHardware;
                        switch (EditorUserBuildSettings.activeBuildTarget)
                        {
                                case BuildTarget.Android:             detectedHardware = "Android XR"; break;
                                case BuildTarget.StandaloneWindows:
                                case BuildTarget.StandaloneWindows64: detectedHardware = "PC VR";      break;
                                case BuildTarget.StandaloneOSX:       detectedHardware = "Mac VR";     break;
                                case BuildTarget.iOS:                 detectedHardware = "iOS";         break;
                                default:                              detectedHardware = "Unknown";     break;
                        }
                        hwProp.stringValue = detectedHardware;
                        so.ApplyModifiedProperties();
                    }
                };
            }
            }
        }

        // --- Tab: Trackers ---
        // Puente entre este catalogo (Editor/) y el runtime. Al apagar un tracker
        // ajustable se anota en el asset de GossipSettings, que es lo unico que
        // EnsureTrackers() consulta antes de volver a anadir el componente.
        private static GossipSettings _settingsCache;

        private static GossipSettings FindGossipSettings()
        {
            if (_settingsCache != null) return _settingsCache;
            var guids = AssetDatabase.FindAssets("t:GossipSettings");
            if (guids == null || guids.Length == 0) return null;
            _settingsCache = AssetDatabase.LoadAssetAtPath<GossipSettings>(
                AssetDatabase.GUIDToAssetPath(guids[0]));
            return _settingsCache;
        }

        private static void MarcarTrackerApagado(string componentTypeName, bool apagado)
        {
            var ajustes = FindGossipSettings();
            if (ajustes == null)
            {
                Debug.LogWarning("[Gossip] No se encontro el asset GossipAnalyticsSettings, " +
                                 "asi que no se pudo guardar el estado de " + componentTypeName +
                                 ". El tracker se volvera a anadir al arrancar.");
                return;
            }

            Undo.RecordObject(ajustes, "Gossip tracker");
            ajustes.SetTrackerDisabled(componentTypeName, apagado);
            EditorUtility.SetDirty(ajustes);
            AssetDatabase.SaveAssets();
        }

        private void DrawTrackersTab()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(
                "Trackers collect analytics data from your player and device. Spatial trackers " +
                "require a Player object assigned below. Device trackers run automatically.",
                MessageType.Info);
            DrawSceneHealthCheck();
            EditorGUILayout.Space(4);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Player:", GUILayout.Width(60));
            _playerObject = (GameObject)EditorGUILayout.ObjectField(_playerObject, typeof(GameObject), true);
            if (GUILayout.Button("Auto-detect", GUILayout.Width(90)))
            {
                _playerObject = null;
                AutoDetectPlayer();
                if (_playerObject == null)
                    EditorUtility.DisplayDialog("Player Not Found", "No object with tag Player, XROrigin, or XR Rig was found.", "OK");
            }
            EditorGUILayout.EndHorizontal();
            if (_playerObject == null)
            {
                var hintStyle = new GUIStyle(EditorStyles.miniLabel);
                hintStyle.wordWrap = true;
                EditorGUILayout.LabelField(
                    "Assign your XR player root (XROrigin or equivalent). Spatial trackers attach here.", hintStyle);
            }
            if (_mainCamera == null) _mainCamera = Camera.main;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Camera:", GUILayout.Width(60));
            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.ObjectField(_mainCamera, typeof(Camera), true);
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(8);
            int missingCount = 0, presentCount = 0;
            foreach (var info in _recommendedTrackers)
            {
                _trackerComponentCache.TryGetValue(info.componentTypeName, out var cachedComp);
                if ((UnityEngine.Object)cachedComp != null) presentCount++; else missingCount++;
            }
            bool showAddAll     = missingCount > 0;
            bool showDeselectAll = presentCount > 0;
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUI.BeginDisabledGroup(!showAddAll);
            if (GUILayout.Button("Add All to Scene", GUILayout.Width(130)))
                AddAllTrackers();
            EditorGUI.EndDisabledGroup();
            EditorGUI.BeginDisabledGroup(!showDeselectAll);
            if (GUILayout.Button("Deselect All", GUILayout.Width(90)))
            {
                EditorApplication.delayCall += () =>
                {
                    bool confirm = EditorUtility.DisplayDialog("Deselect All Trackers", "Remove all tracker components from the scene?", "Deselect All", "Cancel");
                    if (confirm) RemoveAllTrackers();
                };
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4);

            int spatialActive = 0, spatialTotal = 0;
            int deviceActive  = 0, deviceTotal  = 0;
            int xrActive      = 0, xrTotal      = 0;
            int a11yActive    = 0, a11yTotal    = 0;
            foreach (var _ci in _recommendedTrackers)
            {
                bool _isActive = _trackerComponentCache.TryGetValue(_ci.componentTypeName, out var _cmp)
                                && (UnityEngine.Object)_cmp != null;
                if      (_ci.category == "Spatial") { spatialTotal++; if (_isActive) spatialActive++; }
                else if (_ci.category == "Device")  { deviceTotal++;  if (_isActive) deviceActive++;  }
                else if (_ci.category == "XR")      { xrTotal++;      if (_isActive) xrActive++;      }
                else if (_ci.category == "Accessibility") { a11yTotal++; if (_isActive) a11yActive++; }
            }

            string currentCategory = null;
            bool _currentCategoryExpanded = true;
                if (_wordWrapMiniLabel == null)
                {
                    _wordWrapMiniLabel = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
                    _chipAutoStyle   = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.2f, 0.8f, 0.2f) }, fontStyle = FontStyle.Bold };
                    _chipReviewStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(1.0f, 0.75f, 0.0f) }, fontStyle = FontStyle.Bold };
                    _chipCodeStyle   = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.35f, 0.65f, 1.0f) }, fontStyle = FontStyle.Bold };
                }
            foreach (var info in _recommendedTrackers.OrderBy(t => t.category == "Spatial" ? 0 : t.category == "Device" ? 1 : t.category == "XR" ? 2 : 3))
            {
                if (info.category != currentCategory)
                {
                    currentCategory = info.category;
                    bool expanded = currentCategory == "Spatial" ? _spatialExpanded
                                  : currentCategory == "Device"  ? _deviceExpanded
                                  : currentCategory == "XR"      ? _xrExpanded
                                  : _a11yExpanded;
                    EditorGUILayout.Space(4);
                    string catLabel = currentCategory == "Spatial" ? string.Format("Spatial  ({0} of {1})", spatialActive, spatialTotal)
                                    : currentCategory == "Device"  ? string.Format("Device  ({0} of {1})", deviceActive, deviceTotal)
                                    : currentCategory == "XR"      ? string.Format("XR  ({0} of {1})", xrActive, xrTotal)
                                    :                                string.Format("Accessibility  ({0} of {1})", a11yActive, a11yTotal);
                    expanded = EditorGUILayout.Foldout(expanded, catLabel, true, EditorStyles.foldoutHeader);
                    if (currentCategory == "Spatial") _spatialExpanded = expanded;
                    else if (currentCategory == "Device") _deviceExpanded = expanded;
                    else if (currentCategory == "XR") _xrExpanded = expanded;
                    else _a11yExpanded = expanded;
                    _currentCategoryExpanded = expanded;
                }
                if (!_currentCategoryExpanded) continue;
                var trackerType = GetTrackerType(info.componentTypeName);
                _trackerComponentCache.TryGetValue(info.componentTypeName, out Component existing);
                bool isPresent = (UnityEngine.Object)existing != null;
                // Pre-capture chip data before any Begin* call (IMGUI rule)
                // El chip dice en que estado esta la ficha:
                //   AUTO   -> siempre activo y sin nada que hacer
                //   REVIEW -> tu decides si lo quieres (checkbox real)
                //   CODE   -> hay que llamar a algo desde tu codigo para que mida
                // Por defecto se deriva del estado. s_chipInfo es la tabla de excepciones para
                // los ajustables que ademas piden una llamada (Avatar y Accessories).
                // Passthrough salio de CODE el 15-sep-2026: el dato no llega por la llamada del
                // integrador sino por RealityModeMonitor, que es auto-tracker y lee el runtime
                // cada frame. La via del trigger lleva 0 filas en produccion.
                s_chipInfo.TryGetValue(info.componentTypeName, out var _chipEntry);
                string _chipWhy   = _chipEntry.whyText;
                string _chipLabel = !string.IsNullOrEmpty(_chipEntry.chipLabel)
                    ? _chipEntry.chipLabel
                    : (info.clientAdjustable ? "REVIEW" : "AUTO");
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                bool wasPresent = isPresent;
                // Tres estados. Ajustable: el checkbox funciona y ademas se anota en
                // GossipSettings, que es lo que EnsureTrackers consulta al arrancar.
                // Informativo: se ve el estado, pero no se puede tocar, porque apagarlo
                // dejaria sin dato una pantalla que el cliente ya usa.
                bool ajustable = info.clientAdjustable;
                bool _guiAntes = GUI.enabled;
                if (!ajustable) GUI.enabled = false;
                bool nowSelected = EditorGUILayout.Toggle(wasPresent, GUILayout.Width(20));
                GUI.enabled = _guiAntes;
                if (ajustable && nowSelected != wasPresent)
                {
                    if (nowSelected)
                    {
                        AddTracker(info);
                        MarcarTrackerApagado(info.componentTypeName, false);
                    }
                    else
                    {
                        bool confirm = EditorUtility.DisplayDialog(
                            "Deselect " + info.displayName + "?",
                            "Removing this tracker will stop recording: " + info.description + " Are you sure?",
                            "Deselect", "Cancel");
                        if (confirm)
                        {
                            var _scnRem = existing.gameObject.scene;
                            Undo.DestroyObjectImmediate(existing);
                            MarcarTrackerApagado(info.componentTypeName, true);
                            _lastTrackerCountTime = 0;
                            _trackerComponentCache.Clear();
                            EditorSceneManager.MarkSceneDirty(_scnRem);
                            EditorApplication.delayCall += () =>
                            {
                                if (_scnRem.IsValid() && _scnRem.isLoaded)
                                    EditorSceneManager.SaveScene(_scnRem);
                            };
                        }
                    }
                }
                // Draw chip: AUTO (green) / REVIEW (amber) / CODE (blue)
                {
                    var _cStyle = _chipLabel == "REVIEW" ? _chipReviewStyle : (_chipLabel == "CODE" ? _chipCodeStyle : _chipAutoStyle);
                    string _chipDisp = _chipLabel == "AUTO" ? "● AUTO" : (_chipLabel == "REVIEW" ? "● REVIEW" : "● CODE");
                    GUILayout.Label(_chipDisp, _cStyle, GUILayout.ExpandWidth(false));
                }
                EditorGUILayout.BeginVertical();
                EditorGUILayout.LabelField(info.displayName, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(info.description, _wordWrapMiniLabel);
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
                if (_chipLabel != "AUTO" && !string.IsNullOrEmpty(_chipWhy))
                    EditorGUILayout.LabelField(_chipWhy, _wordWrapMiniLabel);
                // Linea de ajustes: donde vive la ficha y como llegar a sus campos. Solo en las
                // ajustables; las AUTO no tienen nada que tocar y se quedan como estaban.
                // Va en su PROPIA linea, fuera del BeginHorizontal de arriba: ese es el bloque
                // donde esta ventana ya se rompio por orden de llamadas (ver el pre-captura del
                // chip). Aqui es pura adicion y el par Begin/End esta balanceado.
                if (_chipLabel != "AUTO")
                {
                    EditorGUILayout.BeginHorizontal();
                    // El nombre se lee al pintar, no de una cache: si el cliente mueve el
                    // componente de objeto, la etiqueta no se queda un ciclo desfasada.
                    string _hostTxt = isPresent
                        ? "on " + existing.gameObject.name
                        : "Turn it on to configure it";
                    GUILayout.Label(_hostTxt, _wordWrapMiniLabel, GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();
                    bool _guiAntesBtn = GUI.enabled;
                    GUI.enabled = isPresent;
                    if (GUILayout.Button("Open settings", EditorStyles.miniButton, GUILayout.Width(110)))
                    {
                        Selection.activeObject = existing.gameObject;
                        EditorGUIUtility.PingObject(existing);
                        var _insp = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.InspectorWindow");
                        if (_insp != null) EditorWindow.GetWindow(_insp);
                    }
                    GUI.enabled = _guiAntesBtn;
                    EditorGUILayout.EndHorizontal();
                }
                if (!isPresent && info.requiresConfiguration)
                {
                    string hintA = !string.IsNullOrEmpty(info.preAddHint)
                        ? info.preAddHint
                        : "Requires Inspector configuration after adding — the SDK cannot know your app's specific thresholds. Add it, then open the Inspector to configure.";
                    EditorGUILayout.HelpBox(hintA, MessageType.Info);
                }
                // Case B: already added, prompt action
                if (isPresent && info.requiresConfiguration)
                {
                    // Detect whether the auto-assign transform field is still null
                    bool needsAutoAssign = false;
                    string autoAssignField = null;
                    if (info.componentTypeName == "UserPostureComponent")   autoAssignField = "headTransform";
                    else if (info.componentTypeName == "EyeTrackingComponent") autoAssignField = "cam";
                    else if (info.componentTypeName == "AudioReactionTrackerComponent") autoAssignField = "trackedTransform";
                    if (autoAssignField != null)
                    {
                        var checkSO = new SerializedObject(existing);
                        var checkProp = checkSO.FindProperty(autoAssignField);
                        needsAutoAssign = checkProp != null && checkProp.objectReferenceValue == null;
                    }
                    string hintB = !string.IsNullOrEmpty(info.postAddHint)
                        ? info.postAddHint
                        : "Requires configuration in Inspector — the SDK cannot know your app's specific thresholds. Open the Inspector and configure before building.";
                    MessageType hintBType = needsAutoAssign ? MessageType.Warning : MessageType.Info;
                    bool showAutoAssignBtn = needsAutoAssign;
                    EditorGUILayout.BeginHorizontal();
                    // El aviso, solo cuando queda algo por hacer. Con el transform ya asignado el
                    // texto no pedia nada y salia igual en todas las fichas ya instaladas.
                    if (needsAutoAssign)
                    {
                        EditorGUILayout.HelpBox(hintB, hintBType);
                    }
                    // El boton de abrir el Inspector se retiro el 14-sep-2026. El cliente instala,
                    // no mide: entrar a las tripas del tracker le deja cambiar valores que SON el
                    // dato. El caso medido es Passthrough, donde exposure y qualityMetric se
                    // tecleaban a mano en el Inspector y acababan pintados en una card.
                    // Se conserva solo la auto-asignacion, que es instalacion, no medida.
                    if (showAutoAssignBtn)
                    {
                        EditorGUILayout.BeginVertical(GUILayout.Width(70));
                        if (GUILayout.Button("Auto-assign\nCamera", GUILayout.Width(70), GUILayout.Height(36)))
                            AutoAssignCameraField(existing, autoAssignField);
                        EditorGUILayout.EndVertical();
                    }
                    EditorGUILayout.EndHorizontal();
                }
                // Aqui se pintaba el postAddHint de los trackers que NO requieren configuracion.
                // Eran 9 de los 13 que traen texto, y ninguno pedia nada que hacer: el chip ya
                // dice si el cliente tiene que decidir algo y la descripcion ya dice que mide.
                // Retirado el 22-09-2026: la ficha instalada es chip + nombre + descripcion.
                EditorGUILayout.EndVertical();
            }
        }

        // --- Tracker helpers ---
        private void AddTracker(TrackerInfo info)
        {
            var trackerType = GetTrackerType(info.componentTypeName);
            if (trackerType == null)
            {
                EditorUtility.DisplayDialog("Not Found", info.componentTypeName + " not found. Make sure the SDK is fully imported.", "OK");
                return;
            }
            GameObject target = null;
            if (info.target == TrackerTarget.Player)
                target = _playerObject;
            else if (info.target == TrackerTarget.Camera)
            {
                if (_mainCamera == null) _mainCamera = Camera.main;
                if (_mainCamera != null) target = _mainCamera.gameObject;
            }
            else   // TrackerTarget.AnyObject
            {
                var manager = Object.FindObjectOfType<GossipManager>();
                if (manager != null)
                    target = manager.gameObject;
                else if (_playerObject != null)
                    target = _playerObject;
                else
                {
                    var host = GameObject.Find("Gossip Device Trackers");
                    if (host == null)
                    {
                        host = new GameObject("Gossip Device Trackers");
                        Undo.RegisterCreatedObjectUndo(host, "Create Device Tracker Host");
                    }
                    target = host;
                }
            }
            if (target == null)
            {
                var go = new GameObject(info.displayName);
                Undo.RegisterCreatedObjectUndo(go, "Create Tracker");
                target = go;
            }
            Undo.AddComponent(target, trackerType);
            var _scnAdd = target.scene;
            EditorSceneManager.MarkSceneDirty(_scnAdd);
            _lastTrackerCountTime = 0;
            _trackerComponentCache.Clear();
            EditorApplication.delayCall += () =>
            {
                if (_scnAdd.IsValid() && _scnAdd.isLoaded)
                    EditorSceneManager.SaveScene(_scnAdd);
            };
        }

        private void AddAllTrackers()
        {
            foreach (var info in _recommendedTrackers)
            {
                var tp = GetTrackerType(info.componentTypeName);
                bool present = tp != null && (Object.FindObjectOfType(tp) as Component) != null;
                if (!present) AddTracker(info);
            }
        }

        private void RemoveAllTrackers()
        {
            foreach (var info in _recommendedTrackers)
            {
                var tp = GetTrackerType(info.componentTypeName);
                if (tp == null) continue;
                var existing = Object.FindObjectOfType(tp) as Component;
                if (existing != null) { EditorSceneManager.MarkSceneDirty(existing.gameObject.scene); Undo.DestroyObjectImmediate(existing); }
                _lastTrackerCountTime = 0;
                _trackerComponentCache.Clear();
            }
        }

        // --- Tracker type cache ---
        private static Type GetTrackerType(string componentTypeName)
        {
            if (_trackerTypeCache == null)
            {
                _trackerTypeCache = new Dictionary<string, Type>();
                var allTypes = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return new Type[0]; } });
                foreach (var info in _recommendedTrackers)
                {
                    var found = allTypes.FirstOrDefault(t => t.Name == info.componentTypeName);
                    _trackerTypeCache[info.componentTypeName] = found;
                }
            }
            if (_trackerTypeCache.TryGetValue(componentTypeName, out var tp)) return tp;
            return null;
        }

        // --- Auto-assign camera transform field ---
        private void AutoAssignCameraField(Component comp, string fieldName)
        {
            var mainCam = Camera.main;
            if (mainCam == null)
            {
                EditorUtility.DisplayDialog(
                    "No Main Camera",
                    "Camera.main not found. Make sure your scene has a camera tagged 'MainCamera'.",
                    "OK");
                return;
            }
            var so = new SerializedObject(comp);
            so.Update();
            var prop = so.FindProperty(fieldName);
            if (prop != null)
            {
                prop.objectReferenceValue = mainCam.transform;
                so.ApplyModifiedProperties();
                EditorSceneManager.MarkSceneDirty(comp.gameObject.scene);
            }
        }

        // --- Scene Health Check (XR config warnings) ---
                private void RecomputeHealthWarnings()
        {
                    _cachedHealthWarnings.Clear();
            if (!_healthCheckTypesCached)
            {
                _cachedXROriginType = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                    .FirstOrDefault(t => t.FullName == "UnityEngine.XR.Interaction.Toolkit.XROrigin");
                _cachedXRInputModalityManagerType = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                    .FirstOrDefault(t => t.FullName == "UnityEngine.XR.Interaction.Toolkit.XRInputModalityManager");
                _healthCheckTypesCached = true;
            }
            // 1. XROrigin Tracking Origin Mode = Not Specified (0)
            try
            {
                var xrOriginType = _cachedXROriginType;
                if (xrOriginType != null)
                {
                    var xrOrigin = Object.FindObjectOfType(xrOriginType) as Component;
                    if (xrOrigin != null)
                    {
                        var originSO = new SerializedObject(xrOrigin);
                        var trackProp = originSO.FindProperty("m_TrackingOriginMode")
                            ?? originSO.FindProperty("trackingOriginMode");
                        if (trackProp != null && trackProp.intValue == 0)
                        {
                            _cachedHealthWarnings.Add(
                    "⚠ XR Origin: Tracking Origin Mode is 'Not Specified'. " +
                                "Set it to 'Floor' (standing / room-scale) or 'Device' (seated / head-level) " +
                                "in the XR Origin Inspector before building.");
                        }
                    }
                }
            }
            catch { }

            // 2. XRInputModalityManager Left/Right Hand not assigned
            try
            {
                var modalityType = _cachedXRInputModalityManagerType;
                if (modalityType != null)
                {
                    var manager = Object.FindObjectOfType(modalityType) as Component;
                    if (manager != null)
                    {
                        var modSO = new SerializedObject(manager);
                        var leftProp  = modSO.FindProperty("m_LeftHand")  ?? modSO.FindProperty("leftHand");
                        var rightProp = modSO.FindProperty("m_RightHand") ?? modSO.FindProperty("rightHand");
                        bool leftMissing  = leftProp  != null && leftProp.objectReferenceValue  == null;
                        bool rightMissing = rightProp != null && rightProp.objectReferenceValue == null;
                        if (leftMissing || rightMissing)
                        {
                            string side = (leftMissing && rightMissing) ? "Left Hand and Right Hand are"
                                        : leftMissing  ? "Left Hand is"
                                        : "Right Hand is";
                            _cachedHealthWarnings.Add(
                    "⚠ XR Input Modality Manager: " + side + " not assigned. " +
                                "Hand tracking will not function. Assign the hand prefabs in the Inspector.");
                        }
                    }
                }
            }
            catch { }

            // 3. Spatial trackers with default (too-large) world bounds

            try
            {
                string[] boundedTrackers = {
                    "PlayerMovementHeatmapComponent", "EyeTrackingComponent", "AudioReactionTrackerComponent"
                };

                foreach (var typeName in boundedTrackers)
                {
                    var tp = GetTrackerType(typeName);
                    if (tp == null) continue;

                    var comp = Object.FindObjectOfType(tp) as Component;
                    if (comp == null) continue;

                    var so = new SerializedObject(comp);
                    var minP = so.FindProperty("worldMinXZ");
                    var maxP = so.FindProperty("worldMaxXZ");
                    if (minP == null || maxP == null) continue;

                    Vector2 mn = minP.vector2Value, mx = maxP.vector2Value;
                    float width = mx.x - mn.x, depth = mx.y - mn.y;
                    if (width > 20f || depth > 20f)
                    {
                        _cachedHealthWarnings.Add(
                    "⚠ " + typeName + ": world bounds are " + width.ToString("F0") + " x " + depth.ToString("F0") +
                            " m (default). Tighten worldMinXZ / worldMaxXZ to your real play area for usable heatmap resolution.");
                    }
                }
            }
            catch { }

            // 4. Audio Reaction present but Microphone permission disabled

            try
            {
                var arType = GetTrackerType("AudioReactionTrackerComponent");
                var arComp = arType != null ? Object.FindObjectOfType(arType) as Component : null;
                if (arComp != null)
                {
                    var permHandler = _cachedPermHandler ?? Object.FindObjectOfType<VRPermissionsHandler>();
                    if (permHandler != null && !permHandler.enableMicrophone)
                    {
                        _cachedHealthWarnings.Add(
                    "⚠ Audio Reaction tracker is present but Microphone permission is disabled in the 3 · Set permissions tab. " +
                            "No audio reactions will be captured. Enable Microphone (and add RECORD_AUDIO to AndroidManifest.xml).");
                    }
                }
            }
            catch { }
            // 5. La capa de mirada de la UI de mundo no se pudo crear

            // Lo unico de esta pieza que el SDK no puede resolver solo. Avisa AQUI, en la
            // lista que se pinta en la ventana, y no con un LogWarning en la consola, que
            // no la mira nadie.
            if (GossipAnalyticsSetup.AsegurarCapaDeMirada() < 0)
            {
                _cachedHealthWarnings.Add(
                    "⚠ Layers: all 24 project layers are in use, so the gaze layer " +
                    "could not be created. Gaze on world-space UI will not be measured " +
                    "until one layer slot is free.");
            }
        }

        private void DrawSceneHealthCheck()
        {
            foreach (var w in _cachedHealthWarnings)
                EditorGUILayout.HelpBox(w, MessageType.Warning);
        }

        // --- Tab: Permissions ---
        private void DrawPermissionsTab()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(
                "These Android permissions are required for full data collection on Android XR devices. " +
                "Only Microphone can be deselected. The other three feed sections of your dashboard and stay on.",
                MessageType.Info);
            EditorGUILayout.Space(4);
            if ((UnityEngine.Object)_cachedPermHandler == null)
                _cachedPermHandler = Object.FindObjectOfType<VRPermissionsHandler>();
            var handler = _cachedPermHandler;
            if ((UnityEngine.Object)handler == null)
            {
                EditorGUILayout.HelpBox(
                    "VRPermissionsHandler is not in the scene. Add it to enable Android XR permissions.",
                    MessageType.Warning);
                if (GUILayout.Button("Add VRPermissionsHandler", GUILayout.Height(30)))
                {
                    var go = new GameObject("VRPermissionsHandler");
                    Undo.RegisterCreatedObjectUndo(go, "Create VRPermissionsHandler");
                    Undo.AddComponent<VRPermissionsHandler>(go);
                    EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
                    _cachedPermHandler = go.GetComponent<VRPermissionsHandler>();
                }
                return;
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.HelpBox("✔ VRPermissionsHandler active — Your app will request the selected permissions on Android VR device launch.", MessageType.Info);
            var prevBgHandler = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.7f, 0.3f, 0.3f);
            if (GUILayout.Button("Deselect\nHandler", GUILayout.Width(90), GUILayout.Height(38)))
            {
                var h = handler;
                EditorApplication.delayCall += () =>
                {
                    if ((UnityEngine.Object)h == null) return;
                    string msg = "Deselecting VRPermissionsHandler will disable the following on Android XR devices:" +
                    System.Environment.NewLine + "• Eye Tracking — gaze data will not be captured" +
                    System.Environment.NewLine + "• Spatial / Scene — heatmap environment data will be lost" +
                    System.Environment.NewLine + "• Headset Camera — passthrough and MR will not work" +
                    System.Environment.NewLine + "• Microphone — audio reaction tracking will be silent" +
                    System.Environment.NewLine + System.Environment.NewLine + "Are you sure?";
                    if (EditorUtility.DisplayDialog("Deselect VRPermissionsHandler", msg, "Deselect Anyway", "Cancel"))
                    {
                        Undo.DestroyObjectImmediate(h.gameObject);
                        _cachedPermHandler = null;
                        _vrHandlerSO = null;
                        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
                    }
                    Repaint();
                };
            }
            GUI.backgroundColor = prevBgHandler;
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(6);
            if ((UnityEngine.Object)handler != null)
            {
                if (_vrHandlerSO == null || _vrHandlerSO.targetObject != handler)
                    _vrHandlerSO = new SerializedObject(handler);
                _vrHandlerSO.Update();
            }
            else
            {
                _vrHandlerSO = null;
            }
            if (_vrHandlerSO == null || (UnityEngine.Object)handler == null) return;
            var propEye = _vrHandlerSO.FindProperty("enableEyeTracking");
            var propSpatial = _vrHandlerSO.FindProperty("enableSpatialScene");
            var propCamera = _vrHandlerSO.FindProperty("enableHeadsetCamera");
            var propMic = _vrHandlerSO.FindProperty("enableMicrophone");

            DrawPermissionRow(_vrHandlerSO, propEye,
                "Eye Tracking",
                "Gaze data and fixation. Powers heat-of-gaze analytics.",
                "Deselecting will stop gaze data capture. Heat-of-gaze analytics will not function.", true);

            DrawPermissionRow(_vrHandlerSO, propSpatial,
                "Scene / Spatial",
                "Environment mesh for spatial heatmaps.",
                "Deselecting will disable spatial heatmaps. Environment data will not be captured.", true);

            DrawPermissionRow(_vrHandlerSO, propCamera,
                "Headset Camera",
                "Passthrough and MR features.",
                "Deselecting will disable passthrough and mixed reality features.", true);

            DrawPermissionRow(_vrHandlerSO, propMic,
                "Microphone",
                "Emotion detection via brief audio samples. Privacy: audio processed on-device and discarded. No recordings stored or transmitted.",
                "Deselecting will disable audio-based emotion detection.");

            _vrHandlerSO.ApplyModifiedProperties();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Select All", GUILayout.Width(80)))
            {
                if (_vrHandlerSO != null)
                {
                    _vrHandlerSO.Update();
                    foreach (var p in new[]{"enableEyeTracking","enableSpatialScene",
                                             "enableHeadsetCamera","enableMicrophone"})
                    {
                        var prop = _vrHandlerSO.FindProperty(p);
                        if (prop != null) prop.boolValue = true;
                    }
                    _vrHandlerSO.ApplyModifiedProperties();
                }
            }
            if (GUILayout.Button("Deselect Mic", GUILayout.Width(90)))
            {
                if (_vrHandlerSO != null)
                {
                    _vrHandlerSO.Update();
                    // Solo Microphone. Las otras tres estan bloqueadas en su fila, asi que este
                    // boton no puede ser la puerta de atras que las apague.
                    foreach (var p in new[]{"enableMicrophone"})
                    {
                        var prop = _vrHandlerSO.FindProperty(p);
                        if (prop != null) prop.boolValue = false;
                    }
                    _vrHandlerSO.ApplyModifiedProperties();
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        // --- DrawPermissionRow ---
        private void DrawPermissionRow(SerializedObject so, SerializedProperty prop, string label, string description, string deselectImpact, bool bloqueado = false)
        {
            if (prop == null) return;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            // Bloqueado: se ve el estado, no se puede tocar. Solo Microphone es del cliente.
            bool _guiAntes = GUI.enabled;
            if (bloqueado) GUI.enabled = false;
            bool newVal = EditorGUILayout.Toggle(prop.boolValue, GUILayout.Width(18));
            GUI.enabled = _guiAntes;
            EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            var titleStyle = new GUIStyle(EditorStyles.label);
            titleStyle.fontStyle = FontStyle.Bold;
            EditorGUILayout.LabelField(label, titleStyle);
            var descStyle = new GUIStyle(EditorStyles.miniLabel);
            descStyle.wordWrap = true;
            EditorGUILayout.LabelField(description, descStyle);
            EditorGUILayout.EndVertical();
            if (!bloqueado && newVal != prop.boolValue)
            {
                if (!newVal)
                {
                    string propPath = prop.propertyPath; var soRef = so; string lbl = label, impact = deselectImpact;
                    EditorApplication.delayCall += () =>
                    {
                        if (soRef == null || (UnityEngine.Object)soRef.targetObject == null) return;
                        if (EditorUtility.DisplayDialog("Deselect " + lbl + " permission?", impact, "Deselect", "Cancel"))
                        {
                            soRef.Update();
                            var p = soRef.FindProperty(propPath);
                            if (p != null) { p.boolValue = false; soRef.ApplyModifiedProperties(); }
                        }
                        Repaint();
                    };
                }
                else
                    prop.boolValue = true;
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

    }
}
#endif
