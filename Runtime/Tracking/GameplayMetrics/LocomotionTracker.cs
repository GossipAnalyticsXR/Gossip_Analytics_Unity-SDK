using System;
using GossipSDK.Core.Connection;
using GossipSDK.Core.Data;
using GossipSDK.Core.Messaging;
using Newtonsoft.Json;
using UnityEngine;

namespace GossipSDK.Tracking.GameplayMetrics
{
    /*
     * LOCOMOCION ARTIFICIAL: el movimiento que pone la app, no el que pone la persona.
     *
     * POR QUE NO SALE DE LO QUE YA SE MANDA. `PlayerPos` es la posicion de
     * `Camera.main` en el mundo -DistanceTrackerComponent la tiene cableada a la
     * camara-, asi que mezcla al jugador andando con la app moviendole. Para la
     * incomodidad esas dos cosas son opuestas: si el mundo se mueve y la cabeza no,
     * los ojos ven movimiento que el oido interno no siente. Y la serie de cabeza de
     * `userposturetrackings` va a 2 Hz y en otra coleccion: restar dos series a 2 Hz
     * desde colecciones distintas inventa decenas de grados de conflicto cuando la
     * cabeza gira a mas de 100 grados/s. La resta tiene que hacerse DENTRO del SDK y
     * en el mismo frame, y eso es lo que hace LocomotionTrackerComponent.
     *
     * Una fila por ventana de 5 s, la misma cadencia que la muestra de memoria.
     */
    [Serializable]
    public class LocomotionTracker : GenericSocketConnection<LocomotionTracker.EntityData, LocomotionTracker.TrackerMessage>
    {
        protected override string EventName { get; } = "TrackingLocomotion";

        [Serializable]
        public class EntityData : Data
        {
            /* Traslacion continua del rig en la ventana, en metros, sin contar los
               saltos. Se mide EN LA CABEZA y no en el origen del rig: un giro brusco
               mueve `rig.position` -XROrigin.RotateAround pivota sobre la camara- y
               leeria como metros recorridos sin que el jugador se mueva. */
            [field: SerializeField] public float RigMetros { get; set; }

            /* Velocidad lineal maxima del rig en la ventana, en m/s. */
            [field: SerializeField] public float RigVelMaxMs { get; set; }

            /* Segundos por encima de 1,4 y de 2,8 m/s. Las dos cifras son de la guia
               de locomocion de Meta, que pide ajustar la velocidad del avatar a la del
               mundo real -andar ~1,4 m/s, correr ~2,8 m/s- para no generar flujo
               optico excesivo. Son los dos unicos umbrales citables de esa pagina. */
            [field: SerializeField] public float RigSegSobre14 { get; set; }

            [field: SerializeField] public float RigSegSobre28 { get; set; }

            /* Rotacion continua del rig en grados, sin contar los saltos. */
            [field: SerializeField] public float RigGrados { get; set; }

            /* Segundos que el rig paso girando por encima de UmbralGiroGradosSeg. */
            [field: SerializeField] public float RigSegGirando { get; set; }

            /* Giro de la cabeza DENTRO del rig. Es el control del detector: en una
               ventana donde esto sube y `RigGrados` es cero, el jugador se giro por su
               cuenta y no hubo conflicto. */
            [field: SerializeField] public float CabezaGrados { get; set; }

            /* Discontinuidades -teleports y snap turns-. Van APARTE y no suman a los
               campos de arriba, porque la guia de Meta los lista como MITIGACION de
               vection y a la vez como causa de desorientacion. Una medida que los
               sumara castigaria la tecnica recomendada. */
            [field: SerializeField] public int Saltos { get; set; }

            [field: SerializeField] public float SaltoMetrosMax { get; set; }

            [field: SerializeField] public float SaltoGradosMax { get; set; }

            /* Las dos constantes con las que se midio esta ventana. Viajan en la
               muestra a proposito: si manana el SDK afloja un umbral, las filas viejas
               siguen pudiendo decir con cual se midieron. Es lo mismo que hace
               `TargetHz` en la muestra de memoria. */
            [field: SerializeField] public float UmbralGiroGradosSeg { get; set; }

            [field: SerializeField] public float UmbralSaltoGradosSeg { get; set; }

            [field: SerializeField] public string TimestampUtc { get; set; }

            [JsonConstructor]
            public EntityData() { }
        }

        [Serializable]
        public class TrackerMessage : Message<EntityData> { }
    }
}
