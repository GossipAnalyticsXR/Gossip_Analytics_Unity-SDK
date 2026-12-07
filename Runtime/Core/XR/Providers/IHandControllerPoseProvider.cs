using UnityEngine;

namespace GossipSDK.Core.XR
{
    public interface IHandControllerPoseProvider
    {
        bool IsSupported
        {
            get;
        }
        bool TryGetLeftPose(out Vector3 pos, out Quaternion rot);
        bool TryGetRightPose(out Vector3 pos, out Quaternion rot);
    }

    /*
     * PRESENCIA POR MANO, EN UNA INTERFAZ APARTE.
     *
     * IsSupported es un OR de las dos manos -devuelve left.isValid ||
     * right.isValid-, asi que con un solo mando encendido da true y los
     * ticks de la mano ausente caen en el contador de perder el
     * seguimiento, que es el unico que la tarjeta cuenta como perdida.
     *
     * Medido el 07-12-2026 en gossip_beta, sesion 65528380: las dos manos
     * llegan a su primera fila con TicksSinSeguir ya en 10 y
     * TicksSinDispositivo en 0. Son cinco segundos de arranque contados
     * como perdida de seguimiento, que es justo lo que el componente dice
     * que NO quiere en el denominador.
     *
     * Va en una interfaz NUEVA y no como miembro de la de arriba porque
     * esa es publica y un integrador puede haberla implementado: anadirle
     * un miembro le rompe la compilacion, y las apps de los clientes no se
     * tocan. Un proveedor que no implemente esta conserva el
     * comportamiento anterior.
     */
    public interface IHandControllerPresence
    {
        bool IsLeftPresent
        {
            get;
        }
        bool IsRightPresent
        {
            get;
        }
    }
}
