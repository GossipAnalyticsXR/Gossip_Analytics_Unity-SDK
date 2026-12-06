using System;
using GossipSDK.Core.Connection;
using GossipSDK.Core.Data;
using GossipSDK.Core.Messaging;
using Newtonsoft.Json;

namespace GossipSDK.Tracking.PlatformSpecification
{
    [Serializable]
    public class EyePermissionTracker
        : GenericSocketConnection<EyePermissionTracker.EntityData, EyePermissionTracker.TrackerMessage>
    {
        protected override string EventName { get; } = "TrackingEyePermission";

        [Serializable]
        public class EntityData : Data
        {
            public string PlayerID { get; set; }
            public string SessionID { get; set; }

            /// <summary>
            /// Si el casco PUEDE seguir la mirada. Nullable a proposito, y los tres estados
            /// son distintos: true lo tiene, false no lo tiene, null no se ha podido
            /// preguntar.
            ///
            /// MetaSoportaSeguimientoOcular() de VRPermissionsHandler devuelve bool y
            /// colapsa en false cuatro situaciones: sin OVRPlugin (proyecto sin el paquete
            /// de Meta), sin la propiedad (paquete viejo), con excepcion al leerla, y el
            /// caso de verdad -- el casco no lo soporta. Un false inventado dice al cliente
            /// que compre hardware cuando lo que faltaba era un permiso.
            /// </summary>
            public bool? EyeTrackingSupported { get; set; }

            /// <summary>
            /// Si el usuario DIO el permiso de seguimiento ocular. Mismos tres estados, y
            /// null es el de fuera de Android: ahi este permiso no existe y responder false
            /// seria inventarse una denegacion.
            ///
            /// Es un hecho del ARRANQUE: VRPermissionsHandler pide los permisos una sola vez
            /// en Awake y no los vuelve a pedir al reanudar.
            /// </summary>
            public bool? EyeTrackingGranted { get; set; }

            public string TimestampUtc { get; set; }

            [JsonConstructor]
            public EntityData() { }
        }

        [Serializable]
        public class TrackerMessage : Message<EntityData> { }
    }
}
