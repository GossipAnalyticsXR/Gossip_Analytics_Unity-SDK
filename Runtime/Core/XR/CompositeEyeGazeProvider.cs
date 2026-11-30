using UnityEngine;
using GossipSDK.Core.XR;

namespace GossipSDK.XR
{
    // Tries each eye-gaze provider in order and uses the first whose eye tracking is
    // available. Returns false when none produce eye gaze, so the tracking component
    // falls back to head pose.
    public sealed class CompositeEyeGazeProvider : IEyeGazeProvider
    {
        private readonly IEyeGazeProvider[] _providers;
        private string _lastSource = "head";

        // Diagnostico temporal, 30-nov-2026. Se quita al saber la respuesta.
        //
        // QUE proveedor sirve el rayo no viaja en ningun mensaje: Meta y OpenXR
        // etiquetan los dos "eye", asi que `sourceCoverage` no los distingue y ningun
        // log lo dice. Hasta hoy esto no se podia saber desde fuera.
        //
        // Por que hace falta, medido en el visor el 30-nov, mismo run y segundos de
        // diferencia, sobre la carga util cruda de TrackingEye:
        //   fuente head : origen del rayo en (0, 1,15, 0)  error medio 0,055 m
        //   fuente eye  : origen del rayo en (0, 0,00, 0)  error medio 0,004 m
        // Los de cabeza arrancan a altura de cabeza y los de ojo en el suelo. El
        // control interno -la fuente head del mismo run- sale correcto, asi que el
        // defecto esta en ESTA cadena. Lo unico que falta es cual de los dos la sirve.
        private string _lastProviderType;

        public CompositeEyeGazeProvider(params IEyeGazeProvider[] providers)
        {
            _providers = providers;
        }

        public bool IsAvailable
        {
            get
            {
                foreach (var p in _providers)
                    if (p != null && p.IsAvailable) return true;
                return false;
            }
        }

        public string TrackingSource => _lastSource;

        public bool TryGetEyeGaze(out Ray gaze)
        {
            foreach (var p in _providers)
            {
                if (p != null && p.IsAvailable && p.TryGetEyeGaze(out gaze))
                {
                    _lastSource = p.TrackingSource;
                    // Se escribe solo al CAMBIAR de proveedor. Esto corre en cada
                    // fotograma, y un log por fotograma a 72 Hz no se puede leer y
                    // falsearia la medida por el coste de escribir.
                    var tipo = p.GetType().Name;
                    if (tipo != _lastProviderType)
                    {
                        _lastProviderType = tipo;
                        Debug.Log($"[Gossip][eye-provider] serving={tipo}");
                    }
                    return true;
                }
            }

            gaze = default;
            return false;
        }
    }
}
