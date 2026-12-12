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

    /*
     * SEGUIMIENTO Y TIPO DE DISPOSITIVO, EN OTRA INTERFAZ APARTE.
     *
     * Por la misma razon que la de arriba: las dos publicas ya estan en
     * manos de integradores, y anadir un miembro a una interfaz publica
     * rompe la compilacion de quien la implemente.
     *
     * IsLeftTracked responde a CommonUsages.isTracked, que NO es
     * trackingState. Medido el 12-12-2026 en Quest 3 con una sonda
     * temporal, 180 ticks a 0,5 s por corrida: con el mando izquierdo
     * escondido isTracked bajo a false en 37 ticks -racha de 24 seguidos,
     * 12,0 s- y trackingState siguio diciendo Position+Rotation en los 37,
     * asi que TryGetLeftPose devolvia true y la perdida no caia en ningun
     * contador. Con hand tracking las dos banderas coinciden -8 de 8 en la
     * mano izquierda, 18 de 18 en la derecha-, asi que ahi esto no anade
     * nada: la oclusion de una mano la delata la pose congelada.
     *
     * IsLeftHand mira la caracteristica HandTracking. Sin ella una pose
     * repetida no se distingue de un mando apoyado en la mesa, que esta
     * quieto a proposito.
     *
     * Los cuatro devuelven null cuando no hay dato -dispositivo no
     * enumerado, o plataforma que no publica la bandera-, nunca un valor
     * por defecto: un false ahi se leeria como medido.
     */
    public interface IHandControllerTracking
    {
        bool? IsLeftTracked
        {
            get;
        }
        bool? IsRightTracked
        {
            get;
        }
        bool? IsLeftHand
        {
            get;
        }
        bool? IsRightHand
        {
            get;
        }
    }
}
