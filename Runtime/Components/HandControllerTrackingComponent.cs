using UnityEngine;
using GossipSDK.Core.XR;
using GossipSDK.Tracking;
using GossipSDK.Core;
using GossipSDK.XR;
using GossipSDK.Tracking.GameplayMetrics;

[DisallowMultipleComponent]
public class HandControllerTrackingComponent : MonoBehaviour
{
    [SerializeField] private float sampleInterval = 0.5f;
    private float timer;

    // Ultima pose aceptada de cada mano, para descartar el mando posado.
    private Vector3 ultimaPosIzq, ultimaPosDer;
    private Quaternion ultimaRotIzq, ultimaRotDer;
    private bool hayUltimaIzq, hayUltimaDer;
    // LOS TRES SILENCIOS. Ver HandControllerTracker.EntityData.
    //
    // Cuando no se emite, la fila no existe, y hasta hoy el servidor no
    // podia saber por que: estimaba el denominador con duracion / 500 ms y
    // llamaba tracking perdido a todo lo que faltaba.
    //
    // Acumulados desde que desperto el componente, no deltas.
    private int sinDispositivoIzq, sinDispositivoDer;
    private int sinSeguirIzq, sinSeguirDer;
    private int suprimidasIzq, suprimidasDer;

    // LA CUARTA SENAL. No es un silencio: cuando esta sube, la fila se
    // emite igual. isTracked puede bajar con la pose todavia llegando, asi
    // que ese tick cuenta aqui Y en la rama que le toque, y por eso NO
    // entra en esperadas = emitidas + suprimidas + sinSeguir.
    //
    // Tambien acumulado desde que desperto el componente.
    private int noSeguidasIzq, noSeguidasDer;

    // Mano o mando, ultimo valor conocido: la fila de cierre puede salir con
    // el dispositivo ya desenumerado, y entonces el proveedor no lo sabe.
    private bool? esManoIzq, esManoDer;

    // Se mide POR MANO, y solo cuando el dispositivo publica la bandera: si no
    // la publica, el contador no es cero, es NO MEDIDO. Ver NoSeguidas.
    private bool haySegIzq, haySegDer;

    private void Start()
    {
    }

    private void Update()
    {
        timer += Time.deltaTime;
        if (timer < sampleInterval)
            return;
        timer = 0f;

        var provider = XRBootstrap.HandControllers;
        if (provider == null || !provider.IsSupported)
        {
            // Ni mano ni mando enumerados todavia: es arranque, no es perder
            // el seguimiento. Se cuenta aparte y NO entra en el denominador.
            sinDispositivoIzq++;
            sinDispositivoDer++;
            return;
        }

        // PRESENCIA POR MANO. IsSupported es un OR de las dos, asi que con
        // un solo mando encendido daba true y los ticks de la mano ausente
        // caian en sinSeguir, el contador que la tarjeta cuenta como
        // perdida. Medido el 07-12-2026 en gossip_beta, sesion 65528380:
        // las dos manos llegan a su primera fila con sinSeguir ya en 10 y
        // sinDispositivo en 0, cinco segundos de arranque contados como
        // perder el seguimiento. Un proveedor que no implemente la interfaz
        // deja presencia a null y conserva el comportamiento anterior.
        var presencia = provider as IHandControllerPresence;

        // EL TIPO Y LA BANDERA DEL DISPOSITIVO, AL LADO DE LA PRESENCIA.
        //
        // Va ANTES de la cadena y no como una rama suya a proposito: una
        // rama nueva se comeria la fila -con el mando escondido la pose
        // seguia llegando y la fila salia igual- y eso moveria el eje de
        // disponibilidad, que es lo que este cambio promete no tocar.
        //
        // La guarda de EmitirCierre no hace falta tocarla: un tick que sube
        // noSeguidas o emite su fila -y entonces el contador viaja en ella-
        // o cae en una de las tres ramas, que si estan en esa guarda.
        var seguimiento = provider as IHandControllerTracking;
        if (seguimiento != null)
        {
            esManoIzq = seguimiento.IsLeftHand ?? esManoIzq;
            esManoDer = seguimiento.IsRightHand ?? esManoDer;

            // Solo cuenta cuando el dispositivo DICE que no lo sigue, y solo
            // se da por medido cuando responde algo. Un null -no enumerado, o
            // plataforma que no publica la bandera- no es una perdida, y
            // tampoco es un cero: es que ahi no hay medida.
            //
            // Por mano y no por proveedor: una mano puede publicar la bandera
            // y la otra no, y un 0 de la segunda se leeria como sin perdida.
            var seguidaIzq = seguimiento.IsLeftTracked;
            if (seguidaIzq.HasValue)
            {
                haySegIzq = true;
                if (!seguidaIzq.Value)
                    noSeguidasIzq++;
            }

            var seguidaDer = seguimiento.IsRightTracked;
            if (seguidaDer.HasValue)
            {
                haySegDer = true;
                if (!seguidaDer.Value)
                    noSeguidasDer++;
            }
        }

        // Las tres ramas estaban colapsadas en un && que cortocircuitaba: no
        // habia pose y pose repetida caian en el mismo sitio, sin contarse.
        // La condicion de emitir no cambia; solo se separa el porque del no.
        if (presencia != null && !presencia.IsLeftPresent)
        {
            sinDispositivoIzq++;
        }
        else if (!provider.TryGetLeftPose(out var lPos, out var lRot))
        {
            sinSeguirIzq++;
        }
        else if (PoseRepetida(ref hayUltimaIzq, ref ultimaPosIzq, ref ultimaRotIzq, lPos, lRot))
        {
            suprimidasIzq++;
        }
        else
        {
            Send("left", lPos, lRot, sinDispositivoIzq, sinSeguirIzq,
                 suprimidasIzq, NoSeguidas(haySegIzq, noSeguidasIzq), esManoIzq);
        }

        if (presencia != null && !presencia.IsRightPresent)
        {
            sinDispositivoDer++;
        }
        else if (!provider.TryGetRightPose(out var rPos, out var rRot))
        {
            sinSeguirDer++;
        }
        else if (PoseRepetida(ref hayUltimaDer, ref ultimaPosDer, ref ultimaRotDer, rPos, rRot))
        {
            suprimidasDer++;
        }
        else
        {
            Send("right", rPos, rRot, sinDispositivoDer, sinSeguirDer,
                 suprimidasDer, NoSeguidas(haySegDer, noSeguidasDer), esManoDer);
        }
    }

    /*
     * EL MANDO POSADO NO ES UN BRAZO.
     *
     * Un mando dejado en una mesa sigue trackeado -trackingState completo- y
     * quieto, y el SDK le atribuia al brazo del jugador la postura de un
     * objeto apoyado. En la corrida del 22-11-2026 el mando derecho estuvo
     * 11 de 69 muestras quieto a 2.7 m del hombro mientras el jugador movia
     * el otro brazo.
     *
     * Medido despues sobre el corpus entero, usando Pitch -que no lo toca el
     * bug de coordenadas de la 2.0.63- y rachas de 3 muestras iguales:
     *
     *   base          muestras   posadas   de las de brazo alto
     *   gossip_beta      7.730     24.8%                  23.5%
     *   gossip_dev      88.012     10.5%                  26.8%
     *   gossip_prod        932     11.1%                  20.3%
     *
     * Una de cada cuatro muestras de brazo alto era un objeto apoyado, y la
     * contaminacion es PEOR en la banda alta que en el total: un mando en una
     * mesa se queda en una orientacion que lee como alta y ahi sigue. En dev
     * la mediana por sesion es 0%, pero 49 de 241 pasan del 10% y las peores
     * llegan al 92%: no esta repartido, hay sesiones que son un objeto.
     *
     * Por que repetir la pose y no el alcance del brazo. La otra opcion era
     * descartar lo que estuviera a mas de un brazo del hombro, pero el hombro
     * es una ESTIMACION -0.20 m bajo los ojos- y con ese error un alcance
     * legitimo por encima de la cabeza se acerca al limite: el umbral tiraria
     * justo las posturas extremas, que son las que el detector existe para
     * ver. Esta guarda no tiene ese riesgo, porque una mano sostenida nunca
     * repite pose a 2 Hz.
     *
     * La cadencia no se rompe: a un brazo sostenido no se le descarta nada,
     * asi que la conversion de muestras a segundos de HandReachStrain sigue
     * valiendo donde importa.
     */
    private bool PoseRepetida(
        ref bool hay,
        ref Vector3 ultimaPos,
        ref Quaternion ultimaRot,
        Vector3 pos,
        Quaternion rot)
    {
        bool repetida = hay && pos == ultimaPos && rot == ultimaRot;
        hay = true;
        ultimaPos = pos;
        ultimaRot = rot;
        return repetida;
    }

    /*
     * CERO NO ES LO MISMO QUE NO MEDIDO.
     *
     * Si el proveedor no implementa IHandControllerTracking, o si el
     * dispositivo no publica isTracked, el contador no se mueve nunca, y
     * mandar 0 ahi se leeria como medido y sin perdida. Por mano, y null
     * hasta que ESA mano responda algo.
     */
    private int? NoSeguidas(bool hay, int valor)
    {
        return hay ? (int?)valor : null;
    }
    private void Send(string hand, Vector3 pos, Quaternion rot,
                      int sinDispositivo, int sinSeguir, int suprimidas,
                      int? noSeguidas, bool? esMano)
    {
        float elevation = 0f;

        /*
         * LA CABEZA SE PIDE AL MISMO PROVEEDOR QUE LA MANO.
         *
         * `pos` viene de InputDevices y esta en espacio de TRACKING. Leer la
         * cabeza de Camera.main la traia en espacio de MUNDO, asi que la resta
         * mezclaba dos sistemas y el desplazamiento del rig entraba entero en
         * el brazo horizontal.
         *
         * Medido el 22-11-2026 en Quest 3, con el rig en (0.371, 0.000, 2.004):
         * horiz salia de 1.6 a 2.1 m cuando la distancia real hombro-mano era
         * de 0.08 a 0.58 m, y el atan2 aplastaba el angulo contra cero. Con el
         * brazo levantado el campo decia 15.8 grados y eran 53.8.
         *
         * El eje Y coincidia por casualidad, porque ese rig tenia offset
         * vertical 0: por eso el brazo bajando salia bien y el brazo subiendo
         * no. Esa asimetria -suelo de -63, techo de +25 en 265 sesiones- es la
         * firma del fallo.
         *
         * El angulo es invariante a la traslacion y al giro en Y del rig, asi
         * que calcularlo entero en espacio de tracking da el mismo numero sin
         * depender de como este montado el equipo.
         */
        var headPose = XRBootstrap.HeadPose;
        Vector3 headPos = Vector3.zero;
        Quaternion headRot = Quaternion.identity;
        bool hayCabeza = headPose != null && headPose.TryGetPose(out headPos, out headRot);
        if (hayCabeza)
        {
            // Hombro estimado: 0.20 m bajo los ojos (p50: 20.1 cm hombres / 18.5 cm mujeres)
            // y 0.19 m hacia el lado de la mano (media biacromial p50 / 2).
            float side = hand == "left" ? -1f : 1f;
            Vector3 headRight = headRot * Vector3.right;
            Vector3 flatRight = Vector3.ProjectOnPlane(headRight, Vector3.up);
            flatRight = flatRight.sqrMagnitude > 0.0001f ? flatRight.normalized : headRight;

            Vector3 shoulder = headPos - new Vector3(0f, 0.2f, 0f) + flatRight * (0.19f * side);
            Vector3 arm = pos - shoulder;
            float horiz = new Vector2(arm.x, arm.z).magnitude;
            elevation = Mathf.Atan2(arm.y, horiz) * Mathf.Rad2Deg;
        }
        Gossip.Instance?.HandControllerTracker?.CapSession(
            new HandControllerTracker.EntityData
            {
                // T-24, 23-sep-2026: Yaw y Roll salen del EntityData. Medido en los cuatro
                // repos -Front 1662/1662, Backend-Front 429/429, Backend-SDK 190/190,
                // CoreSDK main 161/161 y dev 160/160, 0 fallos-: su unico consumidor era
                // buildHandPositionAggExpr, que no llama nadie. El heatmap de Hand & Controller
                // usa otra coleccion (interactionimages), asi que esto no lo roza.
                Hand = hand, Pitch = rot.eulerAngles.x,
                HandElevation = elevation,

                // LA MEDIDA VA JUNTO A LA INTERPRETACION.
                //
                // HandElevation estima un hombro; estas seis son las dos poses
                // crudas en espacio de tracking. Con ellas, un fallo como el del
                // 22-11-2026 se ve desde Mongo sin tocar el casco. La cabeza va
                // null si el proveedor no responde, porque un 0 ahi no se
                // distingue de una cabeza en el origen del rig.
                PosX = pos.x,
                PosY = pos.y,
                PosZ = pos.z,
                HeadPosX = hayCabeza ? headPos.x : (float?)null,
                HeadPosY = hayCabeza ? headPos.y : (float?)null,
                HeadPosZ = hayCabeza ? headPos.z : (float?)null,

                // Los tres silencios acumulados de esta mano. Con ellos el
                // servidor calcula esperadas = emitidas + suprimidas +
                // sinSeguir, sin estimar nada.
                TicksSinDispositivo = sinDispositivo,
                TicksSinSeguir = sinSeguir,
                TicksSuprimidas = suprimidas,
                TicksNoSeguidas = noSeguidas,
                EsMano = esMano,
                TimestampUtc = System.DateTime.UtcNow.ToString("o")
            });
    }

    /*
     * LA FILA DE CIERRE.
     *
     * Cuando una mano deja de emitir, sus contadores siguen subiendo y no
     * llegan a ningun sitio, porque la fila no existe. Medido el
     * 07-12-2026 en la sesion 65528380: la mano izquierda dejo de emitir
     * 33,1 s -66 ticks- antes que la derecha, el 30 por ciento de su
     * sesion, y esos 66 ticks no estan en ningun contador guardado.
     *
     * CapSession escribe en la base local del dispositivo, sincrono, y
     * estampa la fila con su propia sesion, asi que esta sobrevive a que
     * maten el proceso y sube luego. OnApplicationPause SI corre antes del
     * kill en Android y Quest, al contrario que OnApplicationQuit: de
     * 8.482 sesiones medidas el 6-sep-2026 solo 6 tienen end, el 0,07 por
     * ciento.
     *
     * Solo para una mano que YA emitio. Una mano sin ninguna muestra no se
     * inventa: la agregacion promedia sobre las manos vistas y una fila
     * suelta la hundiria a cero.
     *
     * Sin pose: PosX, Pitch y HandElevation van null. Asi se reconoce esta
     * fila, y por eso las lecturas de ergonomia, que filtran PosX no nulo,
     * no la ven.
     */
    /*
     * SIN LATCH: CADA PAUSA CIERRA SU TRAMO.
     *
     * La 2.0.80 emitia el cierre UNA vez por proceso. Medido el 07-12-2026
     * en la sesion d18b4ef5: las dos filas salieron a los 4 s de una sesion
     * de 30 y los 26 s restantes quedaron otra vez sin cerrar.
     *
     * El disparador es la pausa, y eso tambien esta medido, en el logcat
     * del casco: quitarse el casco pausa la actividad -wm_pause_activity
     * con razon sleep- y salir de la app la pausa con userLeaving. El boton
     * de Oculus NO: la superposicion la dibuja el compositor, la actividad
     * no se pausa y la ventana no pierde el foco, asi que ahi no hay nada
     * que oir y OnApplicationFocus no se engancha.
     *
     * Las filas son acumulativas, asi que cerrar varias veces no estorba.
     * Lo que se evita es la fila REPETIDA: si ningun contador de esa mano
     * se ha movido desde su ultimo cierre, no hay tramo nuevo que contar.
     * Y el sello solo avanza si la fila se escribio, para que un fallo se
     * reintente en la pausa siguiente.
     */
    private int cierreDispIzq = -1, cierreSegIzq = -1, cierreSupIzq = -1;
    private int cierreDispDer = -1, cierreSegDer = -1, cierreSupDer = -1;

    private void OnApplicationPause(bool pausando)
    {
        if (pausando)
            EmitirCierre();
    }

    private void OnApplicationQuit()
    {
        EmitirCierre();
    }

    private void EmitirCierre()
    {
        if (hayUltimaIzq && (sinDispositivoIzq != cierreDispIzq
                             || sinSeguirIzq != cierreSegIzq
                             || suprimidasIzq != cierreSupIzq))
        {
            if (SendCierre("left", sinDispositivoIzq, sinSeguirIzq, suprimidasIzq,
                           NoSeguidas(haySegIzq, noSeguidasIzq), esManoIzq))
            {
                cierreDispIzq = sinDispositivoIzq;
                cierreSegIzq = sinSeguirIzq;
                cierreSupIzq = suprimidasIzq;
            }
        }

        if (hayUltimaDer && (sinDispositivoDer != cierreDispDer
                             || sinSeguirDer != cierreSegDer
                             || suprimidasDer != cierreSupDer))
        {
            if (SendCierre("right", sinDispositivoDer, sinSeguirDer, suprimidasDer,
                           NoSeguidas(haySegDer, noSeguidasDer), esManoDer))
            {
                cierreDispDer = sinDispositivoDer;
                cierreSegDer = sinSeguirDer;
                cierreSupDer = suprimidasDer;
            }
        }
    }

    /*
     * DEVUELVE SI SE ESCRIBIO, Y LO DEJA EN EL LOG.
     *
     * En la sesion 5a143a6b hubo una pausa de ocho minutos -medida en los
     * contadores, que no avanzaron- y no quedo ninguna fila de cierre. Con
     * el codigo de la 2.0.80 no habia forma de distinguir -no se ejecuto-
     * de -se ejecuto y no se escribio-, porque no se registraba nada.
     * Warning y no Log a proposito: GossipBuildPreprocessor apaga
     * EnableDebug fuera de Development, y esta linea es la que explica una
     * fila que no aparece.
     */
    private bool SendCierre(string hand, int sinDispositivo, int sinSeguir,
                            int suprimidas, int? noSeguidas, bool? esMano)
    {
        var tracker = Gossip.Instance?.HandControllerTracker;
        if (tracker == null)
        {
            Debug.LogWarning("[Gossip] cierre " + hand + ": sin tracker, no se escribe");
            return false;
        }

        bool escrito = tracker.CapSession(
            new HandControllerTracker.EntityData
            {
                Hand = hand,
                Pitch = null,
                HandElevation = null,
                PosX = null,
                PosY = null,
                PosZ = null,
                HeadPosX = null,
                HeadPosY = null,
                HeadPosZ = null,
                TicksSinDispositivo = sinDispositivo,
                TicksSinSeguir = sinSeguir,
                TicksSuprimidas = suprimidas,
                TicksNoSeguidas = noSeguidas,
                EsMano = esMano,
                TimestampUtc = System.DateTime.UtcNow.ToString("o")
            });

        Debug.LogWarning("[Gossip] cierre " + hand + " escrito=" + escrito +
                         " sinDispositivo=" + sinDispositivo +
                         " sinSeguir=" + sinSeguir +
                         " suprimidas=" + suprimidas);
        return escrito;
    }
}
