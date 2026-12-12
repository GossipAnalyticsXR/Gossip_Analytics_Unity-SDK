using System;
using UnityEngine;
using GossipSDK.Core.Connection;
using GossipSDK.Core.Data;
using GossipSDK.Core.Messaging;
using GossipSDK.Core;
using Newtonsoft.Json;

namespace GossipSDK.Tracking.GameplayMetrics
{
    [Serializable]
    public class HandControllerTracker
        : GenericSocketConnection<
            HandControllerTracker.EntityData,
            HandControllerTracker.TrackerMessage>
    {
        protected override string EventName { get; } = "TrackingHandController";

        [Serializable]
        public class EntityData : Data
        {
            public string Hand
            {
                get; set;
            }
            /*
             * NULABLES DESDE LA 2.0.80, POR LA FILA DE CIERRE.
             *
             * Esa fila se emite al pausar o salir, cuando puede no haber
             * pose: un 0 en Pitch o en HandElevation seria un brazo
             * horizontal inventado. Las filas normales siguen llevando su
             * numero; solo la de cierre va con null, y se reconoce porque
             * PosX tambien es null.
             */
            public float? Pitch
            {
                get; set;
            }
            public float? HandElevation
            {
                get; set;
            }

            // LA POSE CRUDA, EN ESPACIO DE TRACKING.
            //
            // HandElevation no es una medida sino una interpretacion: el SDK
            // estima un hombro a partir de la cabeza y devuelve un angulo. El
            // fallo del 22-11-2026 -mezclaba espacio de tracking con espacio de
            // mundo- estuvo 265 sesiones en produccion y NO se podia comprobar
            // con los datos guardados, porque el angulo ya venia cocinado. Hubo
            // que reproducirlo con una sonda en el casco.
            //
            // Estas seis son la medida. Nullable a proposito: si el proveedor de
            // cabeza no responde, el campo va null, no un 0 que tiene pinta de
            // dato.
            public float? PosX
            {
                get; set;
            }
            public float? PosY
            {
                get; set;
            }
            public float? PosZ
            {
                get; set;
            }
            public float? HeadPosX
            {
                get; set;
            }
            public float? HeadPosY
            {
                get; set;
            }
            public float? HeadPosZ
            {
                get; set;
            }
            // LOS TRES SILENCIOS, CONTADOS POR SEPARADO.
            //
            // Cuando el SDK no emite una muestra, la fila no existe y hoy no
            // hay forma de saber por que. Medido el 07-dic-2026 en gossip_beta
            // sobre Hand tracking availability (76,55 %): de los 23,45 puntos
            // que faltaban, 8,63 son tiempo antes de la primera muestra, 8,66
            // despues de la ultima, ~7,7 huecos del medio y ~1,4 el redondeo
            // del servidor a 500 ms. Suman exacto, y ninguno se puede
            // atribuir a una causa.
            //
            // Con estos tres el servidor deja de estimar el denominador:
            //     esperadas = emitidas + suprimidas + sinSeguir
            // y TicksSinDispositivo queda FUERA, porque el arranque no es
            // perder el seguimiento y ya tiene su propia tarjeta al lado.
            //
            // Son ACUMULADOS desde que desperto el componente, no deltas: un
            // sobre guardado dos veces o una fila perdida no los corrompe. El
            // backend saca lo de una sesion con max menos min, y el primer
            // valor de la sesion es la cabeza.

            // Ticks sin ningun dispositivo enumerado: arranque, o sin XR.
            public int TicksSinDispositivo
            {
                get; set;
            }

            // Ticks con dispositivo pero sin pose valida: mando apagado o
            // mano fuera de vista. Esto SI es perder el seguimiento.
            public int TicksSinSeguir
            {
                get; set;
            }

            // Ticks con pose identica a la anterior, descartada a proposito
            // para no contar un mando apoyado como si fuera un brazo. Aqui
            // SI hubo seguimiento, asi que suma al numerador.
            public int TicksSuprimidas
            {
                get; set;
            }

            // LA CUARTA SENAL, Y NO ES UN SILENCIO.
            //
            // Las tres de arriba se excluyen entre si: un tick cae en una y
            // en una sola. Esta no. Es un hecho del dispositivo -la bandera
            // isTracked- que puede acompanar a cualquiera de ellas, asi que
            // NO entra en esperadas = emitidas + suprimidas + sinSeguir, y
            // el eje de disponibilidad no se mueve.
            //
            // Medido el 12-12-2026 en Quest 3: con el mando escondido esta
            // bandera bajo 37 ticks -24 seguidos, 12,0 s- mientras
            // trackingState seguia diciendo Position+Rotation, o sea que la
            // fila se emitia igual y la perdida no quedaba en ningun sitio.
            //
            // Nullable y no int: un proveedor que no implemente
            // IHandControllerTracking manda ausente, que es NO MEDIDO. Un 0
            // ahi diria medido y sin perdida, que es lo contrario.
            public int? TicksNoSeguidas
            {
                get; set;
            }

            // Mano o mando, de la caracteristica HandTracking. Sin esto una
            // pose repetida no se distingue de un mando apoyado en la mesa.
            public bool? EsMano
            {
                get; set;
            }

            public string SceneName
            {
                get; set;
            }
            public string PlayerID
            {
                get; set;
            }
            public string SessionID
            {
                get; set;
            }
            public string TimestampUtc
            {
                get; set;
            }

            [JsonConstructor]
            public EntityData()
            {
            }
        }

        [Serializable]
        public class TrackerMessage : Message<EntityData>
        {
        }

        public void CapHandPose(
            string hand,
            Quaternion rotation,
            string sceneName = null)
        {
            var euler = rotation.eulerAngles;

            var data = new EntityData
            {
                Hand = hand,
                Pitch = NormalizeAngle(euler.x),

                SceneName = sceneName
                    ?? UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,

                PlayerID = Gossip.Instance?.PlayerID,
                SessionID = Gossip.Instance?.SessionID,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };

            CapSession(data);
        }

        private static float NormalizeAngle(float angle)
        {
            if (angle > 180f)
                angle -= 360f;
            return angle;
        }
    }
}
