using UnityEngine;
using GossipSDK.Core;
using GossipSDK.Tracking.GameplayMetrics;

/// <summary>
/// Los cinco verbos de Training, uno por boton.
///
/// Esto es lo que copia quien integra, y por eso aqui no se escribe ni una
/// sola categoria a mano: viven en TrainingEvents y del contrato responde el
/// compilador. Un "Finished" mal escrito se guardaria tan contento, no daria
/// error en ningun sitio, y apareceria semanas despues como una columna vacia
/// en el panel.
///
/// Que llena cada verbo en la tabla de participantes del dashboard:
///
///   Done    = Finished sobre Finished mas Incomplete. Es COMPLETION, no
///             nota: terminar y aprobar son cosas distintas, y por eso
///             Result va aparte.
///   Result  = Approved o Suspended. Es SUCCESS. Un intento puede estar
///             terminado y suspendido a la vez.
///   Repeats = una por cada vez que el participante vuelve a entrar. Cuando
///             una reentrada cuenta como repeticion lo decide tu training.
///
/// Un intento que acaba declara Finished o Incomplete, nunca los dos ni
/// ninguno. El abandono tambien es un intento que acaba.
///
/// Se arrastra a cualquier GameObject de la escena del modulo: no necesita
/// Canvas ni prefab, para que el ejemplo sea el codigo y no el montaje.
/// </summary>
public class TrainingDemoUI : MonoBehaviour
{
    [Header("Panel")]
    public bool mostrar = true;

    private string ultimo = "";

    private void OnGUI()
    {
        if (!mostrar)
        {
            return;
        }

        GUILayout.BeginArea(new Rect(12f, 12f, 268f, 240f), GUI.skin.box);
        GUILayout.Label("Gossip - Training demo");

        /*
         * El singleton es un MonoBehaviour, asi que la comparacion va contra
         * UnityEngine.Object: un objeto destruido pasa el == null de C# y no
         * el de Unity.
         */
        bool listo = (UnityEngine.Object)Gossip.Instance != null
            && Gossip.Instance.UserEventTracker != null;

        if (!listo)
        {
            GUILayout.Label("Esperando a Gossip.Instance...");
            GUILayout.EndArea();
            return;
        }

        bool finished = GUILayout.Button("Finished - llego al final");
        bool incomplete = GUILayout.Button("Incomplete - salio antes");
        bool repeat = GUILayout.Button("Repeat - vuelve a entrar");
        bool approved = GUILayout.Button("Approved - aprobado");
        bool suspended = GUILayout.Button("Suspended - suspendido");

        if (!string.IsNullOrEmpty(ultimo))
        {
            GUILayout.Label("Ultimo declarado: " + ultimo);
        }

        GUILayout.EndArea();

        /*
         * Los botones se LEEN dentro del area y se ACTUAN fuera. Asi ninguna
         * llamada de GUILayout queda detras de un && dentro de un grupo, que
         * es como se rompe el layout de IMGUI.
         */
        var tracker = Gossip.Instance.UserEventTracker;

        if (finished)
        {
            // API tipada: los literales viven en TrainingEvents, no aqui.
            tracker.CaptureTrainingFinished();
            ultimo = UserEventTracker.TrainingEvents.FinishedCategory;
        }

        if (incomplete)
        {
            tracker.CaptureTrainingIncomplete();
            ultimo = UserEventTracker.TrainingEvents.IncompleteCategory;
        }

        if (repeat)
        {
            tracker.CaptureTrainingRepeat();
            ultimo = UserEventTracker.TrainingEvents.RepeatCategory;
        }

        if (approved)
        {
            tracker.CaptureTrainingApproved();
            ultimo = UserEventTracker.TrainingEvents.ApprovedCategory;
        }

        if (suspended)
        {
            tracker.CaptureTrainingSuspended();
            ultimo = UserEventTracker.TrainingEvents.SuspendedCategory;
        }
    }
}
