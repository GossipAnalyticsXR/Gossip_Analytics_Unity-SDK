using System;
using System.Collections;
using UnityEngine;
using GossipSDK.Core;
using GossipSDK.Tracking.PlatformSpecification;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace GossipSDK.Components
{
    [DisallowMultipleComponent]
    public class MicPermissionComponent : MonoBehaviour
    {
        private bool _emitted;

        // El propio VRPermissionsHandler pregunta a 5 Hz mientras espera el dialogo. Aqui
        // nadie espera la respuesta, asi que se pregunta cinco veces menos a menudo.
        private const float SEGUNDOS_ENTRE_RELECTURAS = 1f;

        private void OnEnable()
        {
            _emitted = false;
            StartCoroutine(EmitAndFollowPermission());
        }

        private IEnumerator EmitAndFollowPermission()
        {
            if (_emitted)
                yield break;
            _emitted = true;

            yield return new WaitUntil(() => VRPermissionsHandler.IsReady);

            bool micDenied = false;
            bool androidPathCompiled = false;
            bool rawHasAuth = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            androidPathCompiled = true;
            rawHasAuth = Permission.HasUserAuthorizedPermission(Permission.Microphone);
            micDenied = !rawHasAuth;
#endif
            Debug.Log($"[MicPermission] compiled={androidPathCompiled} rawHasAuth={rawHasAuth} micDenied={micDenied} isReady={VRPermissionsHandler.IsReady}");

            yield return new WaitUntil(() => (UnityEngine.Object)Gossip.Instance != null);

            var tracker = Gossip.Instance?.MicPermissionTracker;
            if (tracker == null)
                yield break;

            Emit(tracker, micDenied);

            // Un micDenied true puede ser PROVISIONAL. VRPermissionsHandler suelta IsReady a
            // los 10 s aunque el dialogo del sistema siga abierto, asi que emitir una sola vez
            // guarda -denegado- en una primera sesion donde el usuario concede en el segundo 12
            // y el microfono luego funciona. Es el mismo fallo que se cerro en el permiso de
            // mirada, medido en gafas el 06-12-2026: la primera lectura dijo false y la segunda,
            // 8,2 s despues, true.
            //
            // Sin plazo a proposito: el permiso solo puede ir de denegado a concedido -- el
            // gestor lo pide una vez en Awake y no lo revoca -- asi que el bucle termina en la
            // unica transicion que existe. Y se emite por CAMBIO, no por reloj.
            //
            // El procesador de ingesta ya lo absorbe sin tocar nada: escribe MicDenied en cada
            // sobre, asi que el segundo sustituye al primero.
            while (micDenied)
            {
                yield return new WaitForSecondsRealtime(SEGUNDOS_ENTRE_RELECTURAS);

                if (PermisoConcedido() != true)
                    continue;

                micDenied = false;
                Debug.Log("[MicPermission] permiso concedido mas tarde. micDenied=False");
                Emit(tracker, micDenied);
            }
        }

        private static void Emit(MicPermissionTracker tracker, bool micDenied)
        {
            var data = new MicPermissionTracker.EntityData
            {
                PlayerID = Gossip.Instance?.PlayerID,
                SessionID = Gossip.Instance?.SessionID,
                MicDenied = micDenied,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };
            tracker.CapSession(data);
        }

        /// <summary>
        /// Si el usuario dio el permiso del microfono. Fuera de Android devuelve null: ahi este
        /// permiso no existe y un valor seria inventado.
        /// </summary>
        private static bool? PermisoConcedido()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(Permission.Microphone);
#else
            return null;
#endif
        }
    }
}
