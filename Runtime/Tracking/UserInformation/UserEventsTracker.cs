using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using GossipSDK.Core.Connection;
using GossipSDK.Core.Data;
using GossipSDK.Core.Messaging;

namespace GossipSDK.Tracking.GameplayMetrics
{
    [Serializable]
    public class UserEventTracker : GenericSocketConnection<UserEventTracker.EntityData, UserEventTracker.TrackerMessage>
    {
        protected override string EventName { get; } = "TrackingUserEvent";

        [Serializable]
        public class EntityData : Data
        {
            public string EventName { get; set; }
            public string Category { get; set; }
            public string Label { get; set; }
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }
            public string SceneName { get; set; }
            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
            public string TimestampUtc { get; set; }

            [JsonConstructor] public EntityData() { }
        }

        [Serializable]
        public class TrackerMessage : Message<EntityData> { }

        public void CaptureEvent(string eventName, string category = null, string label = null, Vector3? worldPos = null, Dictionary<string, object> properties = null)
        {
            CaptureEventEnEscena(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                eventName, category, label, worldPos, properties);
        }

        /// <summary>
        /// Igual que CaptureEvent, pero con el nombre de escena dado a mano.
        /// </summary>
        private void CaptureEventEnEscena(string nombreEscena, string eventName, string category, string label, Vector3? worldPos, Dictionary<string, object> properties)
        {
            try
            {
                Vector3 p = worldPos ?? Vector3.zero;
                var data = new EntityData
                {
                    EventName = eventName ?? "unknown",
                    Category = category ?? "default",
                    Label = label,
                    X = p.x,
                    Y = p.y,
                    Z = p.z,
                    SceneName = nombreEscena,
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    Properties = properties ?? new Dictionary<string, object>()
                };

                CapSession(data);

                if (GossipSDK.Core.Gossip.Instance?.Settings?.EnableDebug == true)
                {
                    Debug.Log($"[UserEventTracker] Captured event '{data.EventName}' cat='{data.Category}' label='{data.Label}' pos=({data.X:F2},{data.Y:F2},{data.Z:F2})");
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(new Exception("[UserEventTracker] CaptureEvent failed", ex));
            }
        }

        public void CaptureEventAt(string eventName, Transform t, string category = null, string label = null, Dictionary<string, object> properties = null)
        {
            Vector3 pos = t != null ? t.position : Vector3.zero;
            CaptureEvent(eventName, category, label, pos, properties);
        }

        /// <summary>
        /// Los dos literales que el panel busca para las cards de escenas.
        ///
        /// La agregacion filtra por EventName "Level" y da por completada la
        /// que trae Category "CompleteLevel". Estaban escritos a mano en el
        /// script de ejemplo, y a mano otra vez en el backend, sin nada que los
        /// atara: una letra distinta y las cards se quedaban vacias para
        /// siempre, sin error en ningun sitio.
        /// </summary>
        public static class LevelEvents
        {
            public const string EventName = "Level";
            public const string CompletedCategory = "CompleteLevel";
        }
        /// <summary>
        /// El vocabulario de los cursos: las categorias que leen las cards
        /// Approved y Suspended del panel.
        ///
        /// El valor de aprobado lleva una sola p. Es una errata, pero es la que
        /// esta escrita en la base y en las consultas del backend, asi que se
        /// conserva a proposito: cambiarla aqui partiria el vocabulario en dos y
        /// dejaria fuera todo lo ya guardado. La constante existe justo para que
        /// nadie tenga que acordarse de la errata.
        ///
        /// El backend agrupa solo por Category; EventName no lo mira hoy, pero se
        /// manda igual para que el evento se pueda leer en la tabla.
        /// </summary>
        public static class TrainingEvents
        {
            public const string EventName = "Training";
            public const string ApprovedCategory = "Aproved";
            public const string SuspendedCategory = "Suspended";
            /*
            * Las tres que llenan Repeats y Done en la tabla de participantes.
            *
            * Done es COMPLETION, no nota: Finished sobre Finished mas Incomplete.
            * Un intento puede terminarse y aun asi suspenderse, y por eso Result
            * va aparte. Es la misma separacion que hacen cmi5 y xAPI entre
            * completion y success -su propio ejemplo se titula Failed But
            * Completed-, y el panel la respeta.
            */
            public const string RepeatCategory = "Repeats";
            public const string FinishedCategory = "Finished";
            public const string IncompleteCategory = "Incomplete";
        }

        /// <summary>
        /// Marca la escena activa como completada por este usuario.
        ///
        /// Usar esto en vez de CaptureEvent con los dos literales a mano: aqui
        /// del contrato responde el compilador, no la memoria de quien integra.
        ///
        /// La escena no se pasa: sale sola de la escena activa, que es por lo
        /// que agrupa el panel.
        /// </summary>
        public void CaptureLevelCompleted(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(LevelEvents.EventName, LevelEvents.CompletedCategory, label, null, properties);
        }

        /// <summary>
        /// Marca como completado un nivel que se nombra a mano.
        ///
        /// La version sin argumentos usa la escena activa de Unity. Esto sirve
        /// cuando los niveles NO son escenas separadas -- prefabs o estados
        /// dentro de una misma escena -- y sin esto todas las completadas se
        /// apilarian bajo un unico nombre.
        /// </summary>
        public void CaptureNamedLevelCompleted(string levelName, string label = null, Dictionary<string, object> properties = null)
        {
            var nombre = string.IsNullOrEmpty(levelName)
                ? UnityEngine.SceneManagement.SceneManager.GetActiveScene().name
                : levelName;

            CaptureEventEnEscena(nombre, LevelEvents.EventName, LevelEvents.CompletedCategory, label, null, properties);
        }
        /// <summary>
        /// Da por aprobado el curso a este usuario.
        ///
        /// Usar esto y no CaptureEvent con el literal a mano: la categoria lleva
        /// una errata historica y del contrato responde el compilador.
        ///
        /// El panel cuenta EVENTOS, no personas: dos llamadas para el mismo
        /// jugador suman dos. Llamarlo una vez por aprobacion real.
        /// </summary>
        public void CaptureTrainingApproved(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(TrainingEvents.EventName, TrainingEvents.ApprovedCategory, label, null, properties);
        }

        /// <summary>
        /// Da por suspendido el intento de este usuario.
        ///
        /// Mismo aviso que arriba: se cuentan eventos, asi que dos intentos
        /// fallidos del mismo jugador suman dos.
        /// </summary>
        public void CaptureTrainingSuspended(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(TrainingEvents.EventName, TrainingEvents.SuspendedCategory, label, null, properties);
        }
        /// <summary>
        /// El participante vuelve a entrar en este modulo.
        /// 
        /// Cuando una reentrada cuenta como repeticion lo decide el training y
        /// sus permisos: a veces se repite despues de aprobarlo y a veces
        /// porque no se dejo terminar. Las dos son repeticiones, y el SDK no
        /// elige por ti: llama a esto cuando TU training lo considere una.
        /// 
        /// La columna Repeats suma una por llamada.
        /// </summary>
        public void CaptureTrainingRepeat(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(TrainingEvents.EventName, TrainingEvents.RepeatCategory, label, null, properties);
        }

        /// <summary>
        /// Este intento llego al final del modulo.
        /// 
        /// Es COMPLETION, no nota: terminar y aprobar son cosas distintas, asi
        /// que esto no sustituye a CaptureTrainingApproved ni lo implica.
        /// 
        /// Una llamada por intento que acaba, y la contraria para el que no:
        /// Finished o CaptureTrainingIncomplete, nunca las dos ni ninguna. De
        /// ahi sale Done, que se pinta Finished sobre Finished mas Incomplete.
        /// </summary>
        public void CaptureTrainingFinished(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(TrainingEvents.EventName, TrainingEvents.FinishedCategory, label, null, properties);
        }

        /// <summary>
        /// Este intento acabo sin llegar al final del modulo.
        /// 
        /// Incluye el abandono: salirse a la mitad es un intento que termina,
        /// y cuenta en el denominador de Done. Un intento que acaba sin que
        /// nadie lo declare no existe para el panel.
        /// </summary>
        public void CaptureTrainingIncomplete(string label = null, Dictionary<string, object> properties = null)
        {
            CaptureEvent(TrainingEvents.EventName, TrainingEvents.IncompleteCategory, label, null, properties);
        }

        public int GetPendingCountSafe()
        {
            try { return GetPendingCount(); }
            catch { return 0; }
        }
    }
}
