using UnityEngine;
using UnityEngine.SceneManagement;
using GossipSDK.Core;
using GossipSDK.Heatmaps;
using System;
using GossipSDK.Tracking;
using GossipSDK.XR;

namespace GossipSDK.Components
{
    [DisallowMultipleComponent]
    public class EyeTrackingComponent : MonoBehaviour
    {
        [Header("Fixation")]
        [SerializeField] private float fixationThreshold = 0.25f;
        // Una fijacion es mirar AL MISMO SITIO, no estar sobre el mismo GameObject. Medido el
        // 28-09-2026 sobre 20.454 mensajes: el suelo de Hospital Zone es UN solo objeto de
        // 36 x 41 m, asi que el cronometro no se reiniciaba mientras el rayo siguiera cayendo
        // en el, y salian fijaciones de hasta 51 s. El suelo se llevaba 3.925 s contra 903 s de
        // TODOS los objetos juntos. En SampleScene, con objetos pequenos, la mediana es 0,26 s:
        // misma definicion, resultado opuesto, solo cambia el tamano de la geometria.
        // Se corta por las dos vias, porque fallan en casos distintos: girar la cabeza sobre un
        // objeto grande mueve el ANGULO, y andar mirando al suelo mueve los METROS.
        [SerializeField] private float fixationMaxDriftMeters = 0.5f;
        [SerializeField] private float fixationMaxDriftDegrees = 10f;
        [SerializeField] private float maxDistance = 20f;
        [SerializeField] private LayerMask raycastLayers = ~0;

        [Header("Image Throttling")]
        [SerializeField] private float minDistanceDelta = 0.5f;
        [SerializeField] private float minRotationDelta = 10f;
        [SerializeField] private float minTimeBetweenImages = 5f;
        [SerializeField] private float headFallbackCooldownMultiplier = 1.5f;
        [SerializeField] private float headFallbackThresholdMultiplier = 2.5f;

        [Header("Heatmap")]
        [SerializeField] private Vector2 worldMinXZ = new(-5, -5);
        [SerializeField] private Vector2 worldMaxXZ = new(5, 5);
        [SerializeField] private float cellSizeMeters = 0.5f;
        [SerializeField] private float heatmapFlushInterval = 10f;

        [Header("Auto Bounds")]
        [SerializeField] public bool autoBounds = true;

        public Transform cam;
        private string sceneName;

        private HeatmapManager heatmap;
        private float fixationTimer;
        private Vector3 fixationAnchorPoint;
        private Vector3 fixationAnchorDir;
        private float heatmapTimer;

        private GameObject currentObject;
        private GameObject lastImageObject;
        private RaycastHit pendingHit;
        private Ray pendingGazeRay;
        private string pendingSource;

        // Las cuatro superficies que puede mirar el rayo. En minuscula, como el resto de
        // cadenas de la SDK. El porque de cada nombre esta en EyeTrackingTracker.EntityData.
        private const string SURFACE_OBJECT  = "object";
        private const string SURFACE_GROUND  = "ground";
        private const string SURFACE_SCENERY = "scenery";
        private const string SURFACE_NONE    = "none";

        // La superficie del golpe que espera a emitirse. Va al lado de pendingHit porque
        // TryEmitFixation emite el pendiente, no el del fotograma en curso: guardarla en
        // una variable viva la pisaria con la superficie nueva antes de enviarla.
        private string pendingSurface = SURFACE_OBJECT;

        // El rayo sin golpear nada no tiene GameObject, asi que no cabe en currentObject
        // ni en el reloj de fixationTimer. Lleva su propio estado, con el MISMO umbral y
        // la misma deriva angular que una fijacion normal.
        private bool sinGolpeAbierto;
        private float sinGolpeTimer;
        private Vector3 sinGolpeAnchorOrigin;
        private Vector3 sinGolpeAnchorDir;

        private Vector3 lastCamPos;
        private Quaternion lastCamRot;
        private float lastImageTime;

        // Bufer fijo para el raycast de mirada: RaycastNonAlloc no reserva memoria y
        // esto corre en cada Update dentro del visor. 16 impactos a lo largo de 20 m
        // es de sobra; si alguna vez se llenara, se toma el mas cercano de esos 16.
        private readonly RaycastHit[] gazeHits = new RaycastHit[16];

        // ============================================================
        // DIAGNOSTICO TEMPORAL - act. 30-nov-2026. Se quita cuando la puerta pase.
        //
        // CORRECCION de lo que decia este bloque antes: afirmaba que fallaba la
        // DETECCION y no la direccion. Era falso, y lo afirme sobre un origen que habia
        // supuesto en vez de medido. Medido despues sobre la carga util cruda de
        // TrackingEye: el rayo de ojo arrancaba en (0, 0.00, 0) -el origen del mundo, a
        // nivel de suelo- y el de cabeza, del mismo run, en (0, 1.15, 0). La causa era
        // que MetaEyeGazeProvider no asignaba TrackingMode, y se arreglo en la 2.0.73:
        // con ella el origen pasa a (0, 1.40, 0) con 8,8 mm de error.
        //
        // Y estos contadores, en la sesion de la 2.0.73, descartaron tres hipotesis mias:
        //   todosDelRig = 0 siempre  -> las manos NUNCA se comieron el rayo.
        //   buferLleno  = 0 siempre  -> el bufer de 16 nunca se lleno.
        //   devueltosMax = 1         -> el rayo devuelve UN collider, no varios.
        // Siguen aqui porque son los que dicen QUE se golpea: ultimoGolpe destapo que lo
        // que intercepta la mirada al organo es el Socket, un collider TRIGGER de 20 a
        // 30 cm que lo envuelve. De ahi el QueryTriggerInteraction.Ignore de esta version.
        //
        // Que mide cada uno:
        //   sinImpacto       RaycastNonAlloc devolvio 0: no hay nada en el rayo.
        //   todosDelRig      devolvio impactos y todos se descartaron por ser del rig.
        //   buferLleno       count llego a 16; RaycastNonAlloc no garantiza los mas
        //                    cercanos, asi que algo pudo quedar fuera del bufer.
        //   conSuperviviente hubo golpe bueno, y ultimoGolpe dice de que.
        //
        // NO cambia comportamiento: solo cuenta y escribe un resumen por segundo.
        private float diagTimer;
        private int diagFrames;
        private int diagSinImpacto;
        private int diagTodosDelRig;
        private int diagConSuperviviente;
        private int diagBufferLleno;
        private int diagDevueltosMax;
        private int diagDescartadosMax;
        private string diagUltimoNombre = "-";
        private readonly string[] diagNombresRig = new string[3] { "-", "-", "-" };

        private const string SOURCE_EYE = "eye";
        private const string SOURCE_HEAD = "head";

        private void Awake()
        {
            sceneName = SceneManager.GetActiveScene().name;

            if (cam != null)
            {
                lastCamPos = cam.position;
                lastCamRot = cam.rotation;
            }

            lastImageTime = -minTimeBetweenImages;
        }

        private void Start()
        {
            if (autoBounds && HeatmapBoundsResolver.ResolveSceneBoundsXZ(
                out Vector2 resolvedMin, out Vector2 resolvedMax))
            {
                worldMinXZ = resolvedMin;
                worldMaxXZ = resolvedMax;
            }

            heatmap = new HeatmapManager(sceneName, worldMinXZ, worldMaxXZ, cellSizeMeters);
        }

        private void Update()
        {
            if (cam == null)
                return;

            heatmapTimer += Time.deltaTime;

            Ray gazeRay;
            string source;

            var eyeProvider = XRBootstrap.EyeGaze;

            if (eyeProvider != null &&
                eyeProvider.IsAvailable &&
                eyeProvider.TryGetEyeGaze(out gazeRay))
            {
                source = eyeProvider.TrackingSource;
            }
            else if (XRBootstrap.HeadPose != null &&
                XRBootstrap.HeadPose.TryGetPose(out Vector3 pos, out Quaternion rot))
            {
                gazeRay = new Ray(pos, rot * Vector3.forward);
                source = SOURCE_HEAD;
            }
            else
            {
                return;
            }

            if (!RaycastIgnoringSelf(gazeRay, out RaycastHit hit))
            {
                TryEmitFixation();
                currentObject = null;
                fixationTimer = 0f;

                // El rayo no golpea nada dentro de maxDistance. Eso es la superficie
                // SURFACE_NONE, y abre su propia fijacion: en una escena abierta es el
                // cielo, y mirarlo un rato largo dice algo. Aqui NO se llama a
                // RegisterHit: sin impacto no hay celda, y por eso la rejilla del mapa
                // nunca ha tenido cielo.
                if (sinGolpeAbierto &&
                    Vector3.Angle(gazeRay.direction, sinGolpeAnchorDir) <= fixationMaxDriftDegrees)
                {
                    sinGolpeTimer += Time.deltaTime;
                }
                else
                {
                    CerrarSinGolpe(source);
                    sinGolpeAbierto = true;
                    sinGolpeTimer = 0f;
                    sinGolpeAnchorOrigin = gazeRay.origin;
                    sinGolpeAnchorDir = gazeRay.direction;
                }
                return;
            }

            // Volvio a golpear algo: se cierra el tramo de cielo que hubiera abierto.
            CerrarSinGolpe(source);

            heatmap.RegisterHit(hit.point);

            // 5-oct-2026: el impacto alimenta el mapa SIEMPRE, pero solo cuenta como objeto mirado
            // lo que la escena instrumenta, o sea lo que lleva InteractableComponent, que es la misma
            // fuente que usan SceneInventoryComponent y el marco de escena del #184.
            // Medido sobre los 20.518 mensajes de fijacion del historico: Ground 16.078 -78,4 %-,
            // Socket 1.727 -8,4 %- y XR Origin (XR Rig) 858 -4,2 %- no estan en el inventario de 36
            // objetos de Hospital Zone; los que si estan suman 1.847, el 9,0 %. Mismo patron que el
            // #174 con el rig, pero DESPUES de RegisterHit en vez de antes: el suelo se pinta en el
            // mapa y no se cuenta como objeto mirado.
            // Hasta hoy, un golpe en algo sin InteractableComponent cerraba la fijacion y
            // no abria ninguna: el suelo se pintaba en el mapa y no se contaba como
            // mirado. Desde ahora SI abre, con su superficie marcada, porque una mirada
            // larga al suelo o al edificio dice algo aunque no sea accionable. El criterio
            // de cuanto es -mucho- NO vive aqui: aqui solo se mide y se manda.
            //
            // El umbral y la deriva son los MISMOS que para un objeto a proposito: si
            // algun dia el suelo necesita otros, que sea una decision escrita, no un
            // efecto lateral de haberlos duplicado.
            var superficie = ClasificarSuperficie(hit);

            var golpeaOtro = hit.collider.gameObject != currentObject;
            var seFueDelSitio = !golpeaOtro && currentObject != null &&
                (Vector3.Distance(hit.point, fixationAnchorPoint) > fixationMaxDriftMeters ||
                 Vector3.Angle(gazeRay.direction, fixationAnchorDir) > fixationMaxDriftDegrees);

            if (golpeaOtro || seFueDelSitio)
            {
                TryEmitFixation();
                currentObject = hit.collider.gameObject;
                fixationTimer = 0f;
                fixationAnchorPoint = hit.point;
                fixationAnchorDir = gazeRay.direction;
            }

            fixationTimer += Time.deltaTime;
            pendingHit = hit;
            pendingGazeRay = gazeRay;
            pendingSource = source;
            pendingSurface = superficie;

            if (heatmapTimer >= heatmapFlushInterval)
            {
                FlushHeatmap();
                heatmapTimer = 0f;
            }
        }

        private void TryEmitFixation()
        {
            if (currentObject != null && fixationTimer >= fixationThreshold)
                ProcessFixation(pendingHit, pendingGazeRay, pendingSource);
        }

        private void ProcessFixation(RaycastHit hit, Ray gazeRay, string source)
        {
            SendFixation(hit, gazeRay, fixationTimer, source);

            // La FOTO sigue siendo solo de objetos. El suelo y el escenario son el 53 % y
            // el 84 % de la mirada segun la version -medido el 29-11-2026 en App VR-, asi
            // que capturarles imagen multiplicaria el volumen de fotos sin anadir nada:
            // una foto del suelo no se lee. Si algun dia se quiere, que sea una decision
            // suya, no una herencia de esta.
            if (pendingSurface != SURFACE_OBJECT)
                return;

            if (!ShouldSendImage(hit, source))
                return;

            if (Gossip.Instance?.Settings?.ImageCaptureAllowed == true)
            {
                EyeGazeImageTracker.Track(gazeRay, hit, fixationTimer, source);
                CacheImageState(hit);
            }
        }

        private bool ShouldSendImage(RaycastHit hit, string source)
        {
            float cooldown = source == SOURCE_HEAD
                ? minTimeBetweenImages * headFallbackCooldownMultiplier
                : minTimeBetweenImages;

            if (Time.time - lastImageTime < cooldown)
                return false;

            if (hit.collider.gameObject != lastImageObject)
                return true;

            float dist = Vector3.Distance(cam.position, lastCamPos);
            float angle = Quaternion.Angle(cam.rotation, lastCamRot);

            float mul = source == SOURCE_HEAD ? headFallbackThresholdMultiplier : 1f;

            return dist > minDistanceDelta * mul
                || angle > minRotationDelta * mul;
        }

        private void CacheImageState(RaycastHit hit)
        {
            lastImageTime = Time.time;
            lastImageObject = hit.collider.gameObject;
            lastCamPos = cam.position;
            lastCamRot = cam.rotation;
        }

        private void SendFixation(RaycastHit hit, Ray gazeRay, float duration, string source)
        {
            var tracker = Gossip.Instance?.EyeTrackingTracker;
            if (tracker == null)
                return;

            var go = hit.collider.gameObject;

            tracker.Capture(new Tracking.GameplayMetrics.EyeTrackingTracker.EntityData
            {
                HitObjectName = go.name,
                HitObjectTag = go.tag,
                HitSurface = pendingSurface,
                HitX = hit.point.x,
                HitY = hit.point.y,
                HitZ = hit.point.z,
                FixationDurationSeconds = duration,
                SceneName = sceneName,
                TrackingSource = source,
                OriginX = gazeRay.origin.x,
                OriginY = gazeRay.origin.y,
                OriginZ = gazeRay.origin.z,
                DirX = gazeRay.direction.x,
                DirY = gazeRay.direction.y,
                DirZ = gazeRay.direction.z,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            });
        }

        // La clase de superficie del golpe. Lo instrumentado manda: si lleva
        // InteractableComponent es object, aunque ademas se llame Ground.
        private static string ClasificarSuperficie(RaycastHit hit)
        {
            var go = hit.collider.gameObject;
            if (go.GetComponentInParent<InteractableComponent>() != null)
                return SURFACE_OBJECT;
            return EsSuelo(go) ? SURFACE_GROUND : SURFACE_SCENERY;
        }

        // La misma regla que HeatmapOccluderUtility.IsGroundLike, adaptada: alli se parte
        // de un Renderer y aqui de un collider, asi que el tamano se pide al Renderer si
        // lo hay y si no se decide solo por el nombre.
        private static bool EsSuelo(GameObject go)
        {
            string n = go.name.ToLowerInvariant();
            if (n.Contains("ground") || n.Contains("floor") || n.Contains("plane") || n.Contains("terrain"))
                return true;

            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                Vector3 s = r.bounds.size;
                if (s.y < 0.5f && (s.x > 20f || s.z > 20f))
                    return true;
            }
            return false;
        }

        // Cierra el tramo de mirada sin golpe, si llego al umbral.
        private void CerrarSinGolpe(string source)
        {
            if (!sinGolpeAbierto)
                return;

            if (sinGolpeTimer >= fixationThreshold)
                SendFixationSinGolpe(sinGolpeTimer, source);

            sinGolpeAbierto = false;
            sinGolpeTimer = 0f;
        }

        // Sin golpe no hay punto de impacto. Se manda el extremo del rayo, a maxDistance
        // del origen: no es donde choco -no choco-, pero conserva HACIA DONDE miraba, y
        // eso es lo que permite que dos tramos de cielo en direcciones distintas no se
        // amontonen en el mismo sitio al agregarse por posicion.
        private void SendFixationSinGolpe(float duration, string source)
        {
            var tracker = Gossip.Instance?.EyeTrackingTracker;
            if (tracker == null)
                return;

            Vector3 p = sinGolpeAnchorOrigin + sinGolpeAnchorDir * maxDistance;

            tracker.Capture(new Tracking.GameplayMetrics.EyeTrackingTracker.EntityData
            {
                HitObjectName = string.Empty,
                HitObjectTag = string.Empty,
                HitSurface = SURFACE_NONE,
                HitX = p.x,
                HitY = p.y,
                HitZ = p.z,
                FixationDurationSeconds = duration,
                SceneName = sceneName,
                TrackingSource = source,
                OriginX = sinGolpeAnchorOrigin.x,
                OriginY = sinGolpeAnchorOrigin.y,
                OriginZ = sinGolpeAnchorOrigin.z,
                DirX = sinGolpeAnchorDir.x,
                DirY = sinGolpeAnchorDir.y,
                DirZ = sinGolpeAnchorDir.z,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            });
        }

        private void FlushHeatmap()
        {
            if (heatmap == null) return;
            Gossip.Instance?.HeatmapTracker?
                .CapFromHeatmap(heatmap, "eye_gaze", true);
        }

        // El rayo de mirada podia chocar con el propio rig del jugador. Medido el
        // 26-09-2026 en Hospital Zone sobre 2.067 fijaciones: 155 de ellas y 206,64 s
        // (el 4,28 % del tiempo de mirada) quedaron atribuidas a "XR Origin (XR Rig)".
        // Nadie mira su propio rig: es un oclusor, no un objeto mirado, y ademas tapa
        // lo que hay detras. Se descartan esos impactos y se sigue con el mas cercano
        // que no cuelgue de la raiz de la camara.
        //
        // NO se toca raycastLayers. Excluir el suelo aqui apagaria tambien el
        // heatmap de mirada: sin impacto no hay RegisterHit, y el suelo es el 81,33 %
        // de las fijaciones. Que capas entran es una decision de escena, no de codigo.
        private bool RaycastIgnoringSelf(Ray ray, out RaycastHit hit)
        {
            hit = default(RaycastHit);

            Transform selfRoot = cam != null ? cam.root : null;

            // QueryTriggerInteraction.Ignore: un trigger es un volumen de interaccion,
            // no una superficie que se mira. Medido el 30-nov en el visor con la 2.0.73:
            // la mirada al cerebro golpeaba Socket -SphereCollider de 20 a 30 cm, con
            // m_IsTrigger a 1- que lo envuelve, y salia como scenery en vez de object.
            // Sin esto, la fijacion de objeto no puede existir en una escena que use
            // sockets de XRI, que son triggers por construccion.
            int count = Physics.RaycastNonAlloc(ray, gazeHits, maxDistance, raycastLayers,
                QueryTriggerInteraction.Ignore);
            diagFrames++;
            if (count > diagDevueltosMax)
                diagDevueltosMax = count;
            if (count >= gazeHits.Length)
                diagBufferLleno++;

            if (count <= 0)
            {
                diagSinImpacto++;
                DiagResumen();
                return false;
            }

            int diagDescartados = 0;

            float bestDistance = float.MaxValue;
            bool found = false;

            for (int i = 0; i < count; i++)
            {
                Collider candidate = gazeHits[i].collider;
                if ((UnityEngine.Object)candidate == null)
                    continue;

                if (selfRoot != null && candidate.transform.IsChildOf(selfRoot))
                {
                    if (diagDescartados < 3)
                        diagNombresRig[diagDescartados] = candidate.name;
                    diagDescartados++;
                    continue;
                }

                if (gazeHits[i].distance < bestDistance)
                {
                    bestDistance = gazeHits[i].distance;
                    hit = gazeHits[i];
                    found = true;
                }
            }

            if (found)
            {
                diagConSuperviviente++;
                diagUltimoNombre = hit.collider.name;
            }
            else
            {
                diagTodosDelRig++;
            }

            if (diagDescartados > diagDescartadosMax)
                diagDescartadosMax = diagDescartados;

            DiagResumen();
            return found;
        }

        // Un log por fotograma a 72 Hz no se puede leer y falsearia la medida por el
        // coste de escribir, asi que esto resume una vez por segundo.
        private void DiagResumen()
        {
            diagTimer += Time.deltaTime;
            if (diagTimer < 1f)
                return;
            diagTimer = 0f;

            Debug.Log(string.Format(
                "[Gossip][diag-raycast] fotogramas={0} sinImpacto={1} todosDelRig={2}"
                + " conSuperviviente={3} buferLleno={4} devueltosMax={5}"
                + " descartadosMax={6} ultimoGolpe={7} rig=[{8} | {9} | {10}]",
                diagFrames, diagSinImpacto, diagTodosDelRig, diagConSuperviviente,
                diagBufferLleno, diagDevueltosMax, diagDescartadosMax, diagUltimoNombre,
                diagNombresRig[0], diagNombresRig[1], diagNombresRig[2]));

            diagFrames = 0;
            diagSinImpacto = 0;
            diagTodosDelRig = 0;
            diagConSuperviviente = 0;
            diagBufferLleno = 0;
            diagDevueltosMax = 0;
            diagDescartadosMax = 0;
        }

        private void OnDisable()
        {
            TryEmitFixation();
            FlushHeatmap();
        }
    }
}
