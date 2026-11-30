#if META_CORE
using UnityEngine;
using GossipSDK.Core.XR;

namespace GossipSDK.XR
{
    // Meta Quest eye tracking via the Meta XR SDK (OVREyeGaze). Quest Pro does not expose
    // eye gaze through the generic OpenXR InputDevice API, so this provider is tried first
    // on Meta devices; other runtimes fall back to OpenXREyeGazeProvider.
    public sealed class MetaEyeGazeProvider : IEyeGazeProvider
    {
        private OVREyeGaze eyeGaze;

        public bool IsAvailable => eyeGaze != null && eyeGaze.EyeTrackingEnabled;
        public string TrackingSource => "eye";

        public MetaEyeGazeProvider(Transform cameraTransform)
        {
            try
            {
                var go = new GameObject("GossipMetaEyeGaze");
                if (cameraTransform != null)
                    go.transform.SetParent(cameraTransform.parent, false);
                eyeGaze = go.AddComponent<OVREyeGaze>();
                eyeGaze.Eye = OVREyeGaze.EyeId.Left; // tune on device (or combine L/R)
                // SIN ESTO el rayo arranca en el origen del mundo, a nivel de suelo.
                // TrackingMode no tiene inicializador en OVREyeGaze -su :87-, asi que
                // vale el primer miembro del enum, HeadSpace. Con HeadSpace el pose se
                // convierte a espacio de CABEZA -:175-176, pose.ToHeadSpacePose()- y
                // acto seguido se asigna a transform.position, que es MUNDO -:183-186-.
                // Una posicion en espacio de cabeza es de centimetros, asi que puesta
                // como mundo cae junto al origen.
                //
                // Medido en el visor tres sesiones distintas, sobre la carga util cruda
                // de TrackingEye: el origen del rayo de fuente eye sale en (0, 0.00, 0)
                // con 4 a 6 mm de error, y el de fuente head, del mismo run, en
                // (0, 1.15, 0). Con la 2.0.72 confirmado que sirve este proveedor:
                // [Gossip][eye-provider] serving=MetaEyeGazeProvider.
                //
                // Con WorldSpace, OVREyeGaze hace pose.ToWorldSpacePose(Camera.main) en
                // su :178-179, que es la misma conversion que OpenXREyeGazeProvider se
                // hace a mano en su :53-57.
                eyeGaze.TrackingMode = OVREyeGaze.EyeTrackingMode.WorldSpace;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[GossipMetaEyeGaze] init failed, falling back: {e.Message}");
                eyeGaze = null;
            }
        }

        public bool TryGetEyeGaze(out Ray gaze)
        {
            if (eyeGaze != null && eyeGaze.EyeTrackingEnabled && eyeGaze.Confidence >= 0.5f)
            {
                gaze = new Ray(eyeGaze.transform.position, eyeGaze.transform.forward);
                return true;
            }

            gaze = default;
            return false;
        }
    }
}
#endif
