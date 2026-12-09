using System;
using System.Collections;
using UnityEngine;
using GossipSDK.Core;
using GossipSDK.Tracking.GameplayMetrics;

namespace GossipSDK.Components
{
    /*
     * LA LOCOMOCION QUE PONE LA APP, SEPARADA DE LA QUE PONE LA PERSONA.
     *
     * Cuelga del GameObject de la CAMARA -GROUP A en GossipManager.EnsureTrackers-,
     * asi que `transform` es la cabeza y `transform.parent` es el rig. Esa es la misma
     * definicion que usa OpenXRHeadPoseProvider: "la camara cuelga de la raiz de
     * tracking", y mezclar los dos espacios ya costo un detector -el brazo horizontal
     * daba 15,8 grados y eran 53,8, PR #250-. Si la camara no tiene padre no hay nada
     * que separar y este componente no manda nada.
     *
     * LA TRASLACION SE MIDE EN LA CABEZA, NO EN EL ORIGEN DEL RIG. XROrigin.RotateAround
     * pivota sobre la posicion de la camara, asi que un giro -snap o continuo- mueve
     * `rig.position` sin que el jugador se desplace: medir ahi contaria metros que nadie
     * recorrio. Lo que se mide es cuanto movio el rig AL PUNTO DONDE ESTABA LA CABEZA:
     *
     *     metros = | rig_ahora.TransformPoint(cabezaLocal_antes) - cabezaMundo_antes |
     *
     * El mismo punto local en los dos terminos, asi que el movimiento fisico de la
     * persona se cae de la cuenta y queda solo el del rig. En un giro puro sobre la
     * camara el punto es el pivote y la cuenta da ~0. Los metros son 3D: un rig que
     * sube o baja al jugador suma, porque la elevacion no tiene columna propia todavia.
     *
     * EL SALTO SE CLASIFICA POR RITMO, NO POR GRADOS POR FRAME. Un teleport o un snap
     * turn cambian la camara de golpe, y la guia de Meta los pone como MITIGACION de
     * vection -y a la vez como causa de desorientacion-: suman a sus propios campos y
     * no a los continuos. La sonda v5 los clasificaba con "mas de 20 grados en UN
     * frame", y eso depende del tiempo de frame: un giro de 60 grados/s durante un
     * tiron de 400 ms son 24 grados y leeria como snap. Aqui se divide por dt.
     *
     * Una fila cada 5 s, la misma cadencia que la muestra de memoria, y los
     * acumuladores se reinician al reanudar: el reloj de la app sigue corriendo con la
     * app pausada y una ventana que cruza la pausa describe un tramo que no existio
     * -el mismo artefacto que se arreglo en el FPS en la 2.0.82-.
     */
    [DisallowMultipleComponent]
    public class LocomotionTrackerComponent : MonoBehaviour
    {
        [Tooltip("Seconds between samples")]
        [SerializeField] private float sampleInterval = 5f;

        /* Los dos umbrales de la guia de locomocion de Meta. No son nuestros. */
        private const float UmbralAndarMs = 1.4f;
        private const float UmbralCorrerMs = 2.8f;

        /*
         * Y los tres que si son nuestros, con el porque delante:
         *
         * - Giro: 10 grados/s es el umbral con el que se midio la sonda v5 del
         *   9-dic-2026, que separo 19,82 s de giro artificial de 0,00 s con la cabeza
         *   girando 1.408 grados.
         * - Salto angular: 500 grados/s. El proveedor de giro continuo de XRI viene a
         *   60 grados/s y el ajuste mas agresivo que se ve en apps ronda los 180; un
         *   snap de 45 grados en un frame son 1.350 grados/s a 30 fps y 3.240 a 72. El
         *   hueco entre 180 y 1.350 esta vacio y 500 es su media geometrica.
         * - Salto lineal: 15 m/s. La locomocion mas rapida que recomienda la guia son
         *   2,8 m/s y un teleport de 2 m en un frame son 60 m/s a 30 fps. Media
         *   geometrica de 3 y 60. No tiene columna propia en el evento: la fila publica
         *   el umbral angular, y este queda declarado aqui.
         */
        private const float UmbralGiroGradosSeg = 10f;
        private const float UmbralSaltoGradosSeg = 500f;
        private const float UmbralSaltoMs = 15f;

        private float _lastTime;
        private int _framesMedidos;
        private bool _primerFrame = true;

        private Vector3 _cabezaLocalAnterior;
        private Vector3 _cabezaMundoAnterior;
        private float _yawRigAnterior;
        private float _yawCabezaAnterior;

        private float _rigMetros;
        private float _rigVelMax;
        private float _segSobre14;
        private float _segSobre28;
        private float _rigGrados;
        private float _segGirando;
        private float _cabezaGrados;
        private int _saltos;
        private float _saltoMetrosMax;
        private float _saltoGradosMax;

        private void Start()
        {
            if (Gossip.Instance == null)
            {
                enabled = false;
                StartCoroutine(WaitAndSend());
                return;
            }
            Reiniciar();
        }

        private IEnumerator WaitAndSend()
        {
            yield return new WaitUntil(() => Gossip.Instance != null);
            enabled = true;
            Reiniciar();
        }

        /* El reloj de la app no se para con la app, asi que una ventana que cruza una
           pausa mide frames de antes con segundos de despues. Se tira y se empieza. */
        private void OnApplicationPause(bool pausada)
        {
            if (!pausada) Reiniciar();
        }

        private void OnApplicationFocus(bool enfocada)
        {
            if (enfocada) Reiniciar();
        }

        /* Dos reinicios distintos a proposito. Al rodar la ventana se tiran los
           acumuladores pero NO las poses de referencia: si tambien se tiraran, el
           primer frame de cada ventana no se mediria y un teleport que cayese justo
           ahi no se contaria. El reinicio completo -con las poses- es solo para el
           arranque y para la vuelta de una pausa, donde la referencia vieja ya no
           describe nada. */
        private void Reiniciar()
        {
            ReiniciarVentana();
            _primerFrame = true;
        }

        private void ReiniciarVentana()
        {
            _lastTime = Time.realtimeSinceStartup;
            _framesMedidos = 0;
            _rigMetros = 0f;
            _rigVelMax = 0f;
            _segSobre14 = 0f;
            _segSobre28 = 0f;
            _rigGrados = 0f;
            _segGirando = 0f;
            _cabezaGrados = 0f;
            _saltos = 0;
            _saltoMetrosMax = 0f;
            _saltoGradosMax = 0f;
        }

        /* Solo el yaw. El giro que produce vection es el horizontal, y el pitch de un
           rig lo mueve el juego muy pocas veces. */
        private static float YawDe(Quaternion q)
        {
            Vector3 f = q * Vector3.forward;
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private static bool Finito(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }

        private void Update()
        {
            Transform rig = transform.parent;
            if (rig == null) return;

            /* Las dos poses, leidas en el MISMO frame. Es la unica forma de restarlas
               sin inventarse el tramo de en medio. */
            Vector3 cabezaLocal = rig.InverseTransformPoint(transform.position);
            Vector3 cabezaMundo = transform.position;
            float yawRig = YawDe(rig.rotation);
            float yawCabeza = YawDe(Quaternion.Inverse(rig.rotation) * transform.rotation);

            if (_primerFrame)
            {
                _cabezaLocalAnterior = cabezaLocal;
                _cabezaMundoAnterior = cabezaMundo;
                _yawRigAnterior = yawRig;
                _yawCabezaAnterior = yawCabeza;
                _primerFrame = false;
                return;
            }

            float dt = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);

            /* Cuanto movio el rig al punto donde estaba la cabeza. */
            float metros = (rig.TransformPoint(_cabezaLocalAnterior) - _cabezaMundoAnterior).magnitude;
            float dRig = Mathf.Abs(Mathf.DeltaAngle(_yawRigAnterior, yawRig));
            float dCabeza = Mathf.Abs(Mathf.DeltaAngle(_yawCabezaAnterior, yawCabeza));

            _cabezaLocalAnterior = cabezaLocal;
            _cabezaMundoAnterior = cabezaMundo;
            _yawRigAnterior = yawRig;
            _yawCabezaAnterior = yawCabeza;

            _framesMedidos++;

            /* El giro de la cabeza se acumula siempre, tambien en un frame de salto:
               es movimiento real de la persona y es el control del detector. */
            _cabezaGrados += dCabeza;

            float velocidad = metros / dt;
            float ritmoGiro = dRig / dt;

            if (ritmoGiro >= UmbralSaltoGradosSeg || velocidad >= UmbralSaltoMs)
            {
                _saltos++;
                if (dRig > _saltoGradosMax) _saltoGradosMax = dRig;
                if (metros > _saltoMetrosMax) _saltoMetrosMax = metros;
            }
            else
            {
                _rigMetros += metros;
                _rigGrados += dRig;
                if (velocidad > _rigVelMax) _rigVelMax = velocidad;
                if (velocidad >= UmbralAndarMs) _segSobre14 += dt;
                if (velocidad >= UmbralCorrerMs) _segSobre28 += dt;
                if (ritmoGiro >= UmbralGiroGradosSeg) _segGirando += dt;
            }

            float ahora = Time.realtimeSinceStartup;
            if (ahora - _lastTime < sampleInterval) return;

            Emitir();
            ReiniciarVentana();
        }

        /* Una ventana de ceros NO se calla: es la prueba de que la app no sometio al
           jugador a locomocion artificial en esos 5 s, y es el denominador que necesita
           el analizador para decir "tantos segundos de tantos". */
        private void Emitir()
        {
            try
            {
                if (_framesMedidos <= 0) return;

                /* Un valor no finito tumbaria el sobre entero: el DTO valida con
                   @IsNumber y Newtonsoft escribe NaN como NaN, que no es JSON. */
                if (!Finito(_rigMetros) || !Finito(_rigVelMax) || !Finito(_segSobre14)
                    || !Finito(_segSobre28) || !Finito(_rigGrados) || !Finito(_segGirando)
                    || !Finito(_cabezaGrados) || !Finito(_saltoMetrosMax)
                    || !Finito(_saltoGradosMax))
                {
                    if (Gossip.Instance?.Settings?.EnableDebug == true)
                        Debug.LogWarning("[Locomotion] ventana descartada por un valor no finito.");
                    return;
                }

                var data = new LocomotionTracker.EntityData
                {
                    RigMetros = _rigMetros,
                    RigVelMaxMs = _rigVelMax,
                    RigSegSobre14 = _segSobre14,
                    RigSegSobre28 = _segSobre28,
                    RigGrados = _rigGrados,
                    RigSegGirando = _segGirando,
                    CabezaGrados = _cabezaGrados,
                    Saltos = _saltos,
                    SaltoMetrosMax = _saltoMetrosMax,
                    SaltoGradosMax = _saltoGradosMax,
                    UmbralGiroGradosSeg = UmbralGiroGradosSeg,
                    UmbralSaltoGradosSeg = UmbralSaltoGradosSeg,
                    TimestampUtc = DateTime.UtcNow.ToString("o")
                };

                var tracker = Gossip.Instance?.LocomotionTracker;
                if (tracker != null)
                {
                    tracker.CapSession(data);
                }
                else if (Gossip.Instance?.Settings?.EnableDebug == true)
                {
                    Debug.LogWarning("[Locomotion] LocomotionTracker not available (null).");
                }

                if (Gossip.Instance?.Settings?.EnableDebug == true)
                {
                    Debug.Log(
                        "[Locomotion] CapSession metros=" + _rigMetros.ToString("F2")
                        + " velMax=" + _rigVelMax.ToString("F2")
                        + " seg14=" + _segSobre14.ToString("F2")
                        + " seg28=" + _segSobre28.ToString("F2")
                        + " gradosRig=" + _rigGrados.ToString("F1")
                        + " segGirando=" + _segGirando.ToString("F2")
                        + " gradosCabeza=" + _cabezaGrados.ToString("F1")
                        + " saltos=" + _saltos
                        + " frames=" + _framesMedidos
                    );
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }
    }
}
