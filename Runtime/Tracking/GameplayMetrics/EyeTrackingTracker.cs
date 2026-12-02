using System;
using GossipSDK.Core.Connection;
using GossipSDK.Core.Data;
using GossipSDK.Core.Messaging;

namespace GossipSDK.Tracking.GameplayMetrics
{
    [Serializable]
    public class EyeTrackingTracker
        : GenericSocketConnection<EyeTrackingTracker.EntityData, EyeTrackingTracker.TrackerMessage>
    {
        protected override string EventName { get; } = "TrackingEye";

        public void Capture(EntityData data)
        {
            CapSession(data);
        }

        [Serializable]
        public class EntityData : Data
        {
            public string HitObjectName { get; set; }
            public string HitObjectTag { get; set; }

            public float HitX { get; set; }
            public float HitY { get; set; }
            public float HitZ { get; set; }

            public float FixationDurationSeconds { get; set; }
            public string SceneName { get; set; }
            public string TrackingSource { get; set; }
            // Que CLASE de superficie se miro. Cuatro valores, en minuscula como el
            // resto de cadenas de la SDK (interaction, eye_gaze, player_movement):
            //
            //   object    golpeo algo con InteractableComponent. Hasta hoy, el unico
            //             caso que llegaba a emitir fijacion.
            //   ground    suelo, segun EsSuelo (misma regla que IsGroundLike).
            //   scenery   escenario no accionable: el edificio, las paredes, las
            //             peanas. Se llama scenery y NO environment porque environment
            //             ya significa Beta/Dev/Prod en los ajustes de la SDK y en el
            //             env de cada mensaje del ingest: dos campos con la misma
            //             palabra en el mismo documento seria un error permanente.
            //   none      el rayo NO golpeo nada dentro de maxDistance (20 m).
            //             Se llama none y no sky A PROPOSITO: lo que se mide es un
            //             fallo de raycast, no el cielo. En una escena cerrada, una
            //             pared a 25 m tambien da none. Quien lo pinte puede rotularlo
            //             Sky; el dato dice lo que paso.
            //
            // El dato historico no trae el campo. Su ausencia se lee como object, que
            // es lo unico que podia ser: antes de este cambio no se emitia fijacion de
            // nada que no estuviera instrumentado.
            public string HitSurface { get; set; }
            public string TimestampUtc { get; set; }

            // El rayo que produjo esta fijacion: origen y direccion UNITARIA, del mismo
            // rayo del que sale HitX/Y/Z y en el mismo fotograma. No es la pose de la
            // camara al capturar la foto: es pendingGazeRay, el rayo que TryEmitFixation
            // tenia pendiente, porque la fijacion que se emite no es la del fotograma en
            // curso.
            //
            // Para que sirve: sin el origen no hay distancia de mirada, y un punto de
            // suelo no se puede situar respecto a los pies. En las filas con HitSurface
            // none el punto ES origen + direccion * 20, asi que |punto - origen| tiene
            // que dar 20 m exactos: esa es la autocomprobacion del campo.
            public float OriginX { get; set; }
            public float OriginY { get; set; }
            public float OriginZ { get; set; }
            public float DirX { get; set; }
            public float DirY { get; set; }
            public float DirZ { get; set; }
        }

        [Serializable]
        public class TrackerMessage : Message<EntityData> { }
    }
}
