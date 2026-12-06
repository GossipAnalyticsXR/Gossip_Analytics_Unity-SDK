using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.XR;
using GossipSDK.Core;
using GossipSDK.Core.Utilities;
using GossipSDK.Tracking.PlatformSpecification;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace GossipSDK.Components
{
    [DisallowMultipleComponent]
    public class EyePermissionComponent : MonoBehaviour
    {
        private const string PERMISO_DE_MIRADA = "com.oculus.permission.EYE_TRACKING";

        // El propio VRPermissionsHandler pregunta a 5 Hz mientras espera el dialogo. Aqui
        // nadie espera la respuesta, asi que se pregunta cinco veces menos a menudo.
        private const float SEGUNDOS_ENTRE_RELECTURAS = 1f;

        private bool _emitted;

        private void OnEnable()
        {
            _emitted = false;
            StartCoroutine(EmitirYSeguirAlPermiso());
        }

        private IEnumerator EmitirYSeguirAlPermiso()
        {
            if (_emitted)
                yield break;
            _emitted = true;

            yield return new WaitUntil(() => VRPermissionsHandler.IsReady);
            yield return new WaitUntil(() => (UnityEngine.Object)Gossip.Instance != null);

            var tracker = Gossip.Instance?.EyePermissionTracker;
            if (tracker == null)
                yield break;

            bool? soporta = SoportaSeguimientoOcular();
            bool? concedido = PermisoConcedido();

            Debug.Log($"[EyePermission] supported={Texto(soporta)} granted={Texto(concedido)} " +
                $"isReady={VRPermissionsHandler.IsReady}");
            Emitir(tracker, soporta, concedido);

            // Un false aqui puede ser PROVISIONAL. VRPermissionsHandler suelta IsReady a los
            // 10 s aunque el dialogo del sistema siga abierto, asi que una primera sesion en
            // la que el usuario concede en el segundo 12 se guardaria como denegada y la
            // mirada funcionaria igual. Se sigue leyendo hasta que cambie.
            //
            // No lleva plazo a proposito: el permiso solo puede ir de false a true -- el
            // gestor lo pide una vez en Awake y no lo revoca -- asi que el bucle termina en
            // la unica transicion que existe. Y se emite por CAMBIO, no por reloj.
            //
            // La segunda lectura vuelve a preguntar por el soporte a proposito: el
            // dispositivo de OpenXR con la caracteristica EyeTracking aparece DESPUES del
            // dialogo, asi que el soporte puede pasar de null a true con el permiso.
            while (concedido == false)
            {
                yield return new WaitForSecondsRealtime(SEGUNDOS_ENTRE_RELECTURAS);

                bool? ahora = PermisoConcedido();
                if (ahora != true)
                    continue;

                concedido = ahora;
                bool? soportaAhora = SoportaSeguimientoOcular();
                Debug.Log($"[EyePermission] permiso concedido mas tarde. supported={Texto(soportaAhora)}");
                Emitir(tracker, soportaAhora, ahora);
            }
        }

        private static void Emitir(EyePermissionTracker tracker, bool? soporta, bool? concedido)
        {
            var data = new EyePermissionTracker.EntityData
            {
                PlayerID = Gossip.Instance?.PlayerID,
                SessionID = Gossip.Instance?.SessionID,
                EyeTrackingSupported = soporta,
                EyeTrackingGranted = concedido,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };
            tracker.CapSession(data);
        }

        /// <summary>
        /// Si el usuario dio el permiso. Fuera de Android devuelve null: ahi este permiso no
        /// existe y un false seria inventarse una denegacion.
        /// </summary>
        private static bool? PermisoConcedido()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(PERMISO_DE_MIRADA);
#else
            return null;
#endif
        }

        /// <summary>
        /// Si el casco PUEDE seguir la mirada, por dos vias y con null cuando ninguna
        /// contesta.
        ///
        /// MetaSoportaSeguimientoOcular() de VRPermissionsHandler devuelve bool y colapsa en
        /// false cuatro situaciones: sin OVRPlugin, sin la propiedad, con excepcion al
        /// leerla, y el casco que de verdad no lo soporta. Aqui se separan.
        ///
        /// 1. OVRPlugin.eyeTrackingSupported, por reflexion -- el mismo patron que el gestor
        ///    de permisos -- para que el SDK compile en un proyecto de PICO o de Vive.
        /// 2. Un dispositivo de OpenXR con la caracteristica EyeTracking. Si existe, el
        ///    hardware existe; su AUSENCIA no prueba lo contrario, porque ese dispositivo
        ///    aparece despues del dialogo del permiso (OpenXREyeGazeProvider lo documenta).
        ///
        /// Devuelve false solo cuando Meta lo dijo Y no hay dispositivo de OpenXR. null es
        /// -- nadie ha podido contestar.
        /// </summary>
        private static bool? SoportaSeguimientoOcular()
        {
            bool? deMeta = null;

            var tipo = ReflectionUtil.FindType("OVRPlugin");
            if (tipo != null)
            {
                var prop = tipo.GetProperty(
                    "eyeTrackingSupported", BindingFlags.Public | BindingFlags.Static);
                if (prop != null)
                {
                    try { deMeta = (bool)prop.GetValue(null); }
                    catch { deMeta = null; }
                }
            }

            if (deMeta == true)
                return true;

            bool hayDispositivo = false;
            try
            {
                var encontrados = new List<InputDevice>();
                InputDevices.GetDevicesWithCharacteristics(
                    InputDeviceCharacteristics.EyeTracking, encontrados);
                hayDispositivo = encontrados.Count > 0;
            }
            catch { hayDispositivo = false; }

            if (hayDispositivo)
                return true;

            return deMeta;
        }

        private static string Texto(bool? valor)
        {
            return valor.HasValue ? valor.Value.ToString() : "null";
        }
    }
}
