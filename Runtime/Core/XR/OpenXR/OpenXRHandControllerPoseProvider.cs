using UnityEngine;
using UnityEngine.XR;
using GossipSDK.Core.XR;

namespace GossipSDK.XR
{
    public sealed class OpenXRHandControllerPoseProvider : IHandControllerPoseProvider, IHandControllerPresence, IHandControllerTracking
    {
        private InputDevice left;
        private InputDevice right;

        public bool IsSupported
        {
            get
            {
                EnsureDevices();
                return left.isValid || right.isValid;
            }
        }

        /*
         * PRESENCIA: el dispositivo esta ENUMERADO. Distinto de trackeado.
         *
         * Es el mismo isValid que TryGetPose ya consulta y descarta una
         * linea despues, asi que no hay lectura nueva: solo deja de
         * perderse el porque. EnsureDevices vuelve a pedir el dispositivo
         * en cada lectura, asi que un mando que se enciende a mitad de
         * sesion entra sin reiniciar nada.
         */
        public bool IsLeftPresent
        {
            get
            {
                EnsureDevices();
                return left.isValid;
            }
        }

        public bool IsRightPresent
        {
            get
            {
                EnsureDevices();
                return right.isValid;
            }
        }

        /*
         * SEGUIDO: el sistema DICE que lo esta viendo. Distinto de enumerado.
         *
         * CommonUsages.isTracked no es trackingState, y en un mando no dicen
         * lo mismo: medido el 12-12-2026 en Quest 3, con el mando izquierdo
         * escondido isTracked bajo a false 37 ticks -racha de 24, 12,0 s- y
         * trackingState siguio completo en los 37. Por eso TryGetPose, que
         * mira trackingState, no veia nada.
         *
         * null cuando el dispositivo no esta enumerado o no publica la
         * bandera: un false ahi seria una perdida inventada.
         */
        public bool? IsLeftTracked
        {
            get
            {
                EnsureDevices();
                return Seguido(left);
            }
        }

        public bool? IsRightTracked
        {
            get
            {
                EnsureDevices();
                return Seguido(right);
            }
        }

        /*
         * MANO O MANDO, de la caracteristica HandTracking del dispositivo.
         *
         * Medido el 12-12-2026: el hand tracking se enumera como Hand
         * Interaction OpenXR con caracteristicas HeldInHand, HandTracking,
         * TrackedDevice; el mando, como Oculus Touch Controller OpenXR con
         * HeldInHand, TrackedDevice, Controller.
         */
        public bool? IsLeftHand
        {
            get
            {
                EnsureDevices();
                return EsMano(left);
            }
        }

        public bool? IsRightHand
        {
            get
            {
                EnsureDevices();
                return EsMano(right);
            }
        }

        private static bool? Seguido(InputDevice device)
        {
            if (!device.isValid)
                return null;

            bool seguido;
            if (!device.TryGetFeatureValue(CommonUsages.isTracked, out seguido))
                return null;

            return seguido;
        }

        private static bool? EsMano(InputDevice device)
        {
            if (!device.isValid)
                return null;

            return (device.characteristics & InputDeviceCharacteristics.HandTracking) != 0;
        }

        public OpenXRHandControllerPoseProvider()
        {
            left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        }

        public bool TryGetLeftPose(out Vector3 pos, out Quaternion rot)
        {
            EnsureDevices();
            return TryGetPose(left, out pos, out rot);
        }

        public bool TryGetRightPose(out Vector3 pos, out Quaternion rot)
        {
            EnsureDevices();
            return TryGetPose(right, out pos, out rot);
        }

        private void EnsureDevices()
        {
            if (!left.isValid)
                left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (!right.isValid)
                right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        }

        private bool TryGetPose(InputDevice device, out Vector3 pos, out Quaternion rot)
        {
            /*
             * UNA POSE SIN TRACKING NO ES UN DATO.
             *
             * `devicePosition` sigue devolviendo true cuando el mando se pierde:
             * entrega la ULTIMA pose conocida, congelada. Medido el 22-11-2026 en
             * Quest 3, la mano derecha se quedo clavada en (1.95, 0.68, 1.97)
             * durante cinco segundos y se grabaron diez muestras de una mano que
             * no estaba. Una mano sostenida por una persona siempre tiene jitter;
             * un valor identico bit a bit diez veces seguidas no es una postura,
             * es una lectura muerta.
             *
             * Solo se rechaza cuando el dispositivo DICE que no esta trackeado. Si
             * no publica `trackingState` se sigue como antes, porque es preferible
             * un dato de mas a quedarse sin manos en una plataforma que no lo
             * reporte.
             */
            InputTrackingState estado;
            if (device.TryGetFeatureValue(CommonUsages.trackingState, out estado) &&
                ((estado & InputTrackingState.Position) == 0 ||
                 (estado & InputTrackingState.Rotation) == 0))
            {
                pos = default;
                rot = default;
                return false;
            }

            if (device.isValid &&
                device.TryGetFeatureValue(CommonUsages.devicePosition, out pos) &&
                device.TryGetFeatureValue(CommonUsages.deviceRotation, out rot))
            {
                return true;
            }

            pos = default;
            rot = default;
            return false;
        }
    }
}
