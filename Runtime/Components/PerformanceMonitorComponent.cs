using System.Collections;
using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using GossipSDK.Core;
using GossipSDK.Tracking.GameplayMetrics;
using GossipSDK.Utilities;

namespace GossipSDK.Components
{
    [DisallowMultipleComponent]
    public class PerformanceMonitorComponent : MonoBehaviour
    {
        [Tooltip("Seconds between samples")]
        [SerializeField] private float sampleInterval = 5f;

        [Header("Freeze Detection")]
        [SerializeField] private float freezeFpsThreshold       = 10f;
        [SerializeField] private int   freezeConsecutiveSamples = 2;

        private int   _consecutiveLowFpsSamples = 0;
        private float _lowFpsStartTime          = 0f;

        private float lastTime;
        private int frames;
        private float fpsTimer;

        private void Start()
        {
            if (Gossip.Instance == null)
            {
                enabled = false;
                StartCoroutine(WaitAndSend());
                return;
            }
            lastTime = Time.realtimeSinceStartup;
            frames = 0;
            fpsTimer = 0f;
        }

        private IEnumerator WaitAndSend()
        {
            yield return new WaitUntil(() => Gossip.Instance != null);
            enabled = true;
            lastTime = Time.realtimeSinceStartup;
            frames = 0;
            fpsTimer = 0f;
        }

        /*
         * LA VENTANA DE LA REANUDACION NO ES UNA VENTANA.
         *
         * fpsTimer solo suma cuando corre Update, pero la puerta de abajo
         * compara realtimeSinceStartup, que sigue avanzando con la app
         * pausada. Al volver, la condicion ya esta cumplida y la muestra
         * sale en el primer frame: un frame partido por un delta enorme.
         *
         * Medido el 07-12-2026 en gossip_beta, sesion c88711a7: entre las
         * 23:00:26,95 y las 23:00:41,10 pasan 14,15 s sin muestra -la app
         * pausada- y la siguiente dice 4,33 fps contra un objetivo de 72,
         * y la de despues 13,84. El eje de la tarjeta baja de 97,5 a 85,4
         * por ciento en esa sesion solo por esas dos muestras.
         *
         * Y no es solo la tarjeta: judder.analyzer marca una muestra
         * cuando cae entre el suelo de freeze y el 90 por ciento del
         * objetivo, y con dos seguidas escribe un issue. Los 13,84
         * cumplen las tres condiciones. Una reanudacion un poco mas lenta
         * escribe un Judder que es una pausa.
         *
         * No se toca la primera muestra de la sesion: los primeros 5 s de
         * una app VR incluyen carga, asi que un valor bajo ahi puede ser
         * real y no hay nada medido que diga lo contrario.
         */
        private void OnApplicationPause(bool pausando)
        {
            if (pausando)
                return;

            lastTime = Time.realtimeSinceStartup;
            frames = 0;
            fpsTimer = 0f;
        }

        private void Update()
        {
            frames++;
            fpsTimer += Time.unscaledDeltaTime;

            float now = Time.realtimeSinceStartup;
            if (now - lastTime < sampleInterval) return;

            float currentFps = fpsTimer > 0f ? frames / fpsTimer : 0f;
            SampleAndCap(currentFps);

            // reset counters
            lastTime = now;
            frames = 0;
            fpsTimer = 0f;
        }

        private void SampleAndCap(float currentFps)
        {
            try
            {
                long totalAllocated = 0;
                long totalReserved = 0;
                long monoUsed = 0;

                // Profiler APIs can throw on some platforms, keep fallbacks
                try { totalAllocated = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(); } catch { totalAllocated = GC.GetTotalMemory(false); }
                try { totalReserved = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong(); } catch { totalReserved = totalAllocated; }
                try { monoUsed = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(); } catch { monoUsed = 0; }

                var data = new MemoryTracker.EntityData
                {
                    TotalAllocatedBytes = totalAllocated,
                    TotalReservedBytes = totalReserved,
                    MonoUsedBytes = monoUsed,
                    GcCollectionsGen0 = GC.CollectionCount(0),
                    GcCollectionsGen1 = GC.CollectionCount(1),
                    GcCollectionsGen2 = GC.CollectionCount(2),
                    CurrentFPS = currentFps,
                    // El objetivo del visor en ESTE instante. Cero si no se pudo leer.
                    TargetHz = GossipDisplay.TargetHz(),
                    TimestampUtc = DateTime.UtcNow.ToString("o")
                };

                // Prefer direct property if available
                var memTracker = Gossip.Instance?.MemoryTracker;
                if (memTracker != null)
                {
                    memTracker.CapSession(data);
                }
                else
                {
                    if (Gossip.Instance?.Settings?.EnableDebug == true)
                        Debug.LogWarning("[PerformanceMonitor] MemoryTracker not available (null).");
                }

                if (Gossip.Instance?.Settings?.EnableDebug == true)
                {
                    Debug.Log($"[PerformanceMonitor] CapSession memAlloc={totalAllocated} reserved={totalReserved} mono={monoUsed} fps={currentFps:F1}");
                }

                // ----- Freeze detection -----
                FreezeTracker freezeTracker = Gossip.Instance?.FreezeTracker;
                if (currentFps > 0f && currentFps < freezeFpsThreshold)
                {
                    _consecutiveLowFpsSamples++;
                    if (_consecutiveLowFpsSamples == 1) _lowFpsStartTime = Time.realtimeSinceStartup;
                    if (_consecutiveLowFpsSamples >= freezeConsecutiveSamples && freezeTracker != null)
                    {
                        float durationMs = (Time.realtimeSinceStartup - _lowFpsStartTime) * 1000f;
                        string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                        freezeTracker.CapFreeze(currentFps, durationMs, scene);
                        _consecutiveLowFpsSamples = 0;
                    }
                }
                else
                {
                    _consecutiveLowFpsSamples = 0;
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }
    }
}
