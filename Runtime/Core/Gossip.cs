using UnityEngine;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using System;
using UnityEngine.SceneManagement;

using GossipSDK.Core.Configuration;
using GossipSDK.Core.Utilities;
using GossipSDK.Tracking.GameplayMetrics;
using GossipSDK.Tracking.PlatformSpecification;
using GossipSDK.Core.Connection;
using GossipSDK.Tracking;
using GossipSDK.Core.Transport;
using GossipSDK.Tracking.Conectivity;
using GossipSDK.Tracking.UserInformation;
using GossipSDK.Tracking.A11y;

namespace GossipSDK.Core
{
    public class Gossip : MonoBehaviourSingleton<Gossip>
    {
        private GossipSettings settings;
        public GossipSettings Settings => settings;

        public static void Initialize(GossipSettings injectedSettings)
        {
            if (Instance != null) { Instance.settings = injectedSettings; Instance.EnsureTransport(); }
        }

        private void EnsureTransport()
        {
            if (EndpointClient != null) return;
            if (settings == null || !settings.UseHttpEndpoint) return;
            string key = settings.ApiKeyValue;
            if (string.IsNullOrWhiteSpace(key))
            {
                if (settings.EnableDebug) Debug.LogWarning("[Gossip] API key empty. Transport disabled.");
                return;
            }
            EndpointClient = new EndpointConnection(settings.ApiKeyHeader, key);
            if (Transport == null)
            {
                var transport = new EndpointTransport(settings.ApiKeyHeader, key, maxRetries: 2, timeoutSeconds: 10);
                RegisterTransport(transport);
            }
            if (settings.EnableDebug) Debug.Log("[Gossip] Endpoint client prepared.");
        }

        public ITransport Transport { get; private set; }

        public EndpointConnection EndpointClient { get; private set; }

        public PositionTracker PositionTracker { get; private set; }
        public SessionTracker SessionTracker { get; private set; }
        public PerformanceTracker PerformanceTracker { get; private set; }
        public RotationTracker RotationTracker { get; private set; }
        public PlatformTracker PlatformTracker { get; private set; }
        public BatteryTracker BatteryTracker { get; private set; }
        public MemoryTracker MemoryTracker { get; private set; }
        public LocomotionTracker LocomotionTracker { get; private set; }
        public InteractionTracker InteractionTracker { get; private set; }
        public DistanceTracker DistanceTracker { get; private set; }
        public MistakeTracker MistakeTracker { get; private set; }
        public AvatarTracker AvatarTracker { get; private set; }
        public DifficultyTracker DifficultyTracker { get; private set; }
        public LevelChangeTracker LevelChangeTracker { get; private set; }
        public SceneInventoryTracker SceneInventoryTracker { get; private set; }
        public PauseTracker PauseTracker { get; private set; }
        public ServerStatusTracker ServerStatusTracker { get; private set; }
        public AccessoriesTracker AccessoriesTracker { get; private set; }
        public MultiplayerTracker MultiplayerTracker { get; private set; }
        public PassthroughTracker PassthroughTracker { get; private set; }
        public ExperienceInfoTracker ExperienceInfoTracker { get; private set; }
        public AdTracker AdTracker { get; private set; }
        public ConnectivityTracker ConnectivityTracker { get; private set; }
        public RealityModeTracker RealityModeTracker { get; private set; }
        public PlayableAreaTracker PlayableAreaTracker { get; private set; }
        public AudioVolumeTracker AudioVolumeTracker { get; private set; }
        public InputUsageTracker InputUsageTracker { get; private set; }
        public EyeTrackingTracker EyeTrackingTracker { get; private set; }
        public AudioReactionTracker AudioReactionTracker { get; private set; }
        public HandControllerTracker HandControllerTracker { get; private set; }
        public MicPermissionTracker MicPermissionTracker { get; private set; }
        public EyePermissionTracker EyePermissionTracker { get; private set; }
        public A11yTracker A11yTracker { get; private set; }
        public A11ySettingsTracker A11ySettingsTracker { get; private set; }

        public UserInfoTracker UserInfoTracker { get; private set; }
        public UserPostureTracker UserPostureTracker { get; private set; }
        public UserEventTracker UserEventTracker { get; private set; }
        public UserBalanceTracker UserBalanceTracker { get; private set; }
        public PeripheralTracker PeripheralTracker { get; private set; }

        public NetworkUsageTracker NetworkUsageTracker { get; private set; }
        public CrashTracker CrashTracker { get; private set; }
        public FreezeTracker FreezeTracker { get; private set; }

        public string CurrentPlayerId { get; private set; }
        public string CurrentSessionId { get; private set; }

        public HeatmapTracker HeatmapTracker { get; private set; }
        public bool ApiKeyValid { get; private set; } = true;
        public bool IsSessionReady { get; private set; }

        /// <summary>
        /// Cuanto tardo el SDK en estar listo, en milisegundos desde que arranco el
        /// player de Unity: permisos, conexion y playerId/sessionId devueltos.
        /// </summary>
        /// <remarks>
        /// Vale -1 mientras la sesion no este lista. No es una metrica del producto
        /// del cliente, es nuestra: hasta que Gossip.Instance existe, lo que se manda
        /// se descarta, asi que este numero dice cuanto dato nos comemos al principio
        /// de cada sesion.
        ///
        /// Time.realtimeSinceStartupAsDouble cuenta desde el arranque del player, no
        /// desde el Awake de nadie: por eso no hace falta guardar un instante inicial.
        /// NO incluye lo que tarda el sistema en abrir el APK ni el splash del
        /// compositor, que quedan fuera del alcance de Unity.
        /// </remarks>
        public double SdkInitMs { get; private set; } = -1.0;


        private void Awake()
        {

            EnsureTransport();

            if (PositionTracker == null) PositionTracker = new PositionTracker();
            if (SessionTracker == null) SessionTracker = new SessionTracker();
            if (PerformanceTracker == null) PerformanceTracker = new PerformanceTracker();
            if (RotationTracker == null) RotationTracker = new RotationTracker();
            if (PlatformTracker == null) PlatformTracker = new PlatformTracker();
            if (BatteryTracker == null) BatteryTracker = new BatteryTracker();
            if (MemoryTracker == null) MemoryTracker = new MemoryTracker();
            if (LocomotionTracker == null) LocomotionTracker = new LocomotionTracker();
            if (InteractionTracker == null) InteractionTracker = new InteractionTracker();
            if (HeatmapTracker == null) HeatmapTracker = new HeatmapTracker();
            if (DistanceTracker == null) DistanceTracker = new DistanceTracker();
            if (MistakeTracker == null) MistakeTracker = new MistakeTracker();
            if (CrashTracker == null) CrashTracker = new CrashTracker();
            if (FreezeTracker == null) FreezeTracker = new FreezeTracker();
            if (AvatarTracker == null) AvatarTracker = new AvatarTracker();
            if (DifficultyTracker == null) DifficultyTracker = new DifficultyTracker();
            if (LevelChangeTracker == null) LevelChangeTracker = new LevelChangeTracker();
            if (SceneInventoryTracker == null) SceneInventoryTracker = new SceneInventoryTracker();
            if (PauseTracker == null) PauseTracker = new PauseTracker();
            if (ServerStatusTracker == null) ServerStatusTracker = new ServerStatusTracker();
            if (AccessoriesTracker == null) AccessoriesTracker = new AccessoriesTracker();
            if (MultiplayerTracker == null) MultiplayerTracker = new MultiplayerTracker();
            if (PassthroughTracker == null) PassthroughTracker = new PassthroughTracker();
            if (ExperienceInfoTracker == null) ExperienceInfoTracker = new ExperienceInfoTracker();
            if (AdTracker == null) AdTracker = new AdTracker();
            if (ConnectivityTracker == null) ConnectivityTracker = new ConnectivityTracker();
            if (RealityModeTracker == null) RealityModeTracker = new RealityModeTracker();
            if (PlayableAreaTracker == null) PlayableAreaTracker = new PlayableAreaTracker();
            if (AudioVolumeTracker == null) AudioVolumeTracker = new AudioVolumeTracker();
            if (InputUsageTracker == null) InputUsageTracker = new InputUsageTracker();
            if (EyeTrackingTracker == null) EyeTrackingTracker = new EyeTrackingTracker();
            if (AudioReactionTracker == null) AudioReactionTracker = new AudioReactionTracker();
            if(A11yTracker == null) A11yTracker = new A11yTracker();

            // ACC-31 F2. Las cuatro senales del sistema: lectura de apertura y alta a
            // sus eventos de cambio. Mismo sitio y misma forma que UserInfoTracker,
            // doce lineas mas abajo: automatico, el cliente no anade nada. Si dependiera
            // de un componente en la escena, la cobertura de R1 y R2 seria decision del
            // cliente y su denominador dejaria de significar lo que dice.
            if (A11ySettingsTracker == null) A11ySettingsTracker = new A11ySettingsTracker();
            A11ySettingsTracker.CaptureOnce();

            if (UserInfoTracker == null) UserInfoTracker = new UserInfoTracker();
            UserInfoTracker.CaptureOnce();
            if (!string.IsNullOrEmpty(Settings?.GetActiveServerUrl()))
            {
                StartCoroutine(SendUserInfoAfterCapture());
            }

            if (UserPostureTracker == null) UserPostureTracker = new UserPostureTracker();
            if (UserEventTracker == null) UserEventTracker = new UserEventTracker();
            if (UserBalanceTracker == null) UserBalanceTracker = new UserBalanceTracker();
            if (PeripheralTracker == null) PeripheralTracker = new PeripheralTracker();
            if (HandControllerTracker == null) HandControllerTracker = new HandControllerTracker();
            if (MicPermissionTracker == null) MicPermissionTracker = new MicPermissionTracker();
            if (EyePermissionTracker == null) EyePermissionTracker = new EyePermissionTracker();

            EnsureTransport();
        }

        private System.Collections.IEnumerator SendUserInfoAfterCapture()
        {
            yield return new WaitForEndOfFrame();
            UserInfoTracker.SendDataToSocket();
        }

        public void InvalidateApiKey(long responseCode)
        {
            if (!ApiKeyValid) return;

            ApiKeyValid = false;
            StopResendWorker();

            Debug.LogError(
                $"[Gossip] API KEY INVALID OR UNAUTHORIZED (HTTP {responseCode}). " +
                $"All tracking has been DISABLED."
            );
        }

        public void RegisterTransport(ITransport transport)
        {
            Transport = transport;
            if (Settings?.EnableDebug == true)
                Debug.Log("[Gossip] Transport registered.");
        }

        private void OnEnable()
        {
            if (!ApiKeyValid)
            {
                if (Settings?.EnableDebug == true)
                    Debug.LogWarning("[Gossip] SDK disabled due to invalid API key.");
                return;
            }

            StartResendWorker();
        }

        protected override void OnDestroy()
        {
            NetworkUsageTracker = null;
            UserPostureTracker = null;
            StopResendWorker();
            A11ySettingsTracker?.Unsubscribe();
        }

        public void SetCurrentIds(string playerId, string sessionId)
        {
            CurrentPlayerId = playerId;
            CurrentSessionId = sessionId;

            IsSessionReady = true;

            // Se congela en la primera vez. Si la sesion se renovara mas tarde, este
            // numero tiene que seguir describiendo el ARRANQUE, no la renovacion.
            if (SdkInitMs < 0.0)
            {
                SdkInitMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            }

            if (settings?.EnableDebug == true)
            {
                Debug.Log($"[Gossip] CurrentPlayerId='{CurrentPlayerId}' CurrentSessionId='{CurrentSessionId}'");
            }
        }

        public void RegisterSocketConnection(SocketConnection socketConnection)
        {
            if (socketConnection == null)
            {
                if (Settings?.EnableDebug == true)
                    Debug.Log("[Gossip] RegisterSocketConnection called with null - skipping NetworkUsageTracker creation.");
                return;
            }

            try
            {
                NetworkUsageTracker = new NetworkUsageTracker(socketConnection);

                if (Settings?.EnableDebug == true)
                    Debug.Log("[Gossip] NetworkUsageTracker registered.");
            }
            catch (System.Exception ex)
            {
                Debug.LogException(new System.Exception("Gossip.RegisterSocketConnection failed", ex));
            }
        }

        public string PlayerID => CurrentPlayerId;
        public string SessionID => CurrentSessionId;

        private float resendIntervalSeconds = 30f;

        private CancellationTokenSource resendCts;

        public void StartResendWorker()
        {
            StopResendWorker();

            resendCts = new CancellationTokenSource();
            RunResendLoopAsync(resendCts.Token).Forget();
        }

        public void StopResendWorker()
        {
            if (resendCts != null)
            {
                try { resendCts.Cancel(); } catch { }
                try { resendCts.Dispose(); } catch { }
                resendCts = null;
            }
        }

        private async UniTaskVoid RunResendLoopAsync(CancellationToken token)
        {
            if (Settings?.EnableDebug == true) Debug.Log("[Gossip] ResendWorker started.");
            try
            {
                var delayMs = Math.Max(1000, (int)(resendIntervalSeconds * 1000f));

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var trackers = new List<object>
                {
                    UserInfoTracker,
                    UserPostureTracker,
                    UserEventTracker,
                    UserBalanceTracker,
                    PositionTracker,
                    InteractionTracker,
                    HeatmapTracker,
                    PlatformTracker,
                    BatteryTracker,
                    MemoryTracker,
                    LocomotionTracker,
                    RotationTracker,
                    PerformanceTracker,
                    SessionTracker,
                    DistanceTracker,
                    MistakeTracker,
                    AvatarTracker,
                    DifficultyTracker,
                    LevelChangeTracker,
                    PauseTracker,
                    ServerStatusTracker,
                    AccessoriesTracker,
                    MultiplayerTracker,
                    PassthroughTracker,
                    PlayableAreaTracker,
                    ExperienceInfoTracker,
                    AdTracker,
                    ConnectivityTracker,
                    AudioReactionTracker,
                    HandControllerTracker,
                    A11yTracker,
                    A11ySettingsTracker,
                    EyeTrackingTracker,
                    InputUsageTracker,
                // Estos cuatro estaban SOLO en el barrido de 5 s de GossipManager, que no arranca
                // hasta que terminan los permisos (~31 s medidos el 8-sep). Sin red de 30 s, lo
                // capturado antes se quedaba en LiteDB hasta la sesion siguiente y se entregaba con
                // el SessionID de esa otra sesion.
                NetworkUsageTracker,
                AudioVolumeTracker,
                PeripheralTracker,
                RealityModeTracker,
                MicPermissionTracker,
                EyePermissionTracker
                };

                        foreach (var t in trackers)
                        {
                            if (t == null) continue;
                            if (string.IsNullOrEmpty(Settings?.GetActiveServerUrl())) continue;

                            try
                            {
                                var tType = t.GetType();
                                var getPending = tType.GetMethod("GetPendingCount");
                                var sendMethod = tType.GetMethod("SendDataToSocket");

                                int pending = 0;
                                if (getPending != null)
                                {
                                    var pendingObj = getPending.Invoke(t, null);
                                    if (pendingObj is int i) pending = i;
                                    else if (pendingObj is long l) pending = (int)l;
                                }

                                if (pending > 0)
                                {
                                    if (Settings?.EnableDebug == true)
                                        Debug.Log($"[Gossip.ResendWorker] {tType.Name} pending={pending} -> sending");


                                    if (Settings?.UseHttpEndpoint == true && string.IsNullOrWhiteSpace(Settings.ApiKeyValue))
                                    {
                                        if (Settings.EnableDebug) Debug.Log("[Gossip.ResendWorker] HTTP endpoint enabled but ApiKey empty — skipping resend loop.");
                                        break;
                                    }
                                    sendMethod?.Invoke(t, null);
                                }
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning($"[Gossip.ResendWorker] error checking tracker {t.GetType().Name}: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogException(new Exception("[Gossip.ResendWorker] loop error", ex));
                    }

                    try
                    {
                        await UniTask.Delay(delayMs, cancellationToken: token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                if (Settings?.EnableDebug == true) Debug.Log("[Gossip] ResendWorker stopped.");
            }
        }
    }
}
