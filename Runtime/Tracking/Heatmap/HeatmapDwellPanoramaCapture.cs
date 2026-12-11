using System.Collections.Generic;
using UnityEngine;
using GossipSDK.Core;
using Cysharp.Threading.Tasks;
using UnityEngine.SceneManagement;

namespace GossipSDK.Heatmaps
{
    // Auto-detects "zones of heat" (dwell = user stands still) and captures a 360 panorama
    // at each one, trickled across several frames so no single frame pays the full 6-face
    // render+readback cost. No dev configuration, no markers -- positions are discovered at
    // runtime from user behavior. This component is additive: it does not touch
    // HeatmapPanoramaAutoCapture (the setup-baseline capture keeps working unchanged).
    //
    // FPS guardrail (the whole point of this component): never render during locomotion,
    // only while the user is holding still (dwell); at most one cube face per frame while
    // trickling; the equirect assembly runs on the threadpool; upload reuses the existing
    // pipeline. If the user moves away mid-trickle, the partial capture is discarded.
    public class HeatmapDwellPanoramaCapture : MonoBehaviour
    {
        [Header("Dwell detection")]
        [SerializeField] private float dwellSeconds = 2.0f;
        [SerializeField] private float dwellStillRadius = 0.5f;
        [SerializeField] private float newZoneRadius = 1.5f;
        [SerializeField] private float abortRadius = 0.75f;
        [SerializeField] private int maxZonesPerSession = 10;

        [Header("Capture quality (dwell captures; the setup baseline uses its own settings)")]
        // Medido el 14-10-2026 contra lo que sirve el dashboard: de 53 panoramicas de
        // Hospital Zone 1.1.4, 44 (el 83 %) son de dwell a 2048x1024, o sea 5,69 pixeles
        // por grado. El visor del dashboard pide 20,23 px/grado -- lienzo WebGL de 1416 px
        // de alto con DPR 2 y fov vertical de 70 --, asi que la imagen se ampliaba 3,56x, y
        // hasta 8,9x con el zoom al maximo. A 4096x2048 son 11,38 px/grado: 1,78x.
        //
        // No es un pico de memoria nuevo: HeatmapPanoramaAutoCapture ya captura a
        // faceSize 2048 y 4096x2048 una vez por sesion. Los dos captadores sacan sus
        // seis caras dentro del mismo fotograma: ver el comentario de TickCapture.
        //
        // Coste de guardado medido sobre los ficheros reales: 145 KB -> 408 KB por captura.
        // Las 53 panoramicas de esa escena en tres semanas pasan de ~10,0 MB a ~21,6 MB.
        // maxZonesPerSession se queda en 10 a proposito: no es un regulador, es el corte
        // duro de la linea 79, y bajarlo solo quitaria el 16 % de las capturas sesgando la
        // galeria hacia el principio de la sesion (mediana real: 2 dwell por sesion).
        [SerializeField] private int faceSize = 2048;
        [SerializeField] private int equirectW = 4096;
        [SerializeField] private int equirectH = 2048;
        [SerializeField] private int jpgQuality = 85;

        // Lo que no debe salir en la panoramica es el propio jugador: manos, mandos y
        // cuerpo. Hasta la 2.0.74 eso se decidia por DISTANCIA -todo renderer a menos de
        // 0,8 m del punto de captura-, y esa regla no distingue una mano de un objeto de
        // la escena.
        //
        // Medido el 30-11-2026 en Hospital 1.1.9: el cerebro, quieto en su pedestal en
        // (0.516, 1.209, 2.756), quedo a 0,783 m de la captura de las 06:58:51 y
        // desaparecio de la foto; en la de las 21:16:54, con la cabeza 49 cm mas alta,
        // quedo a 0,824 m y salio. Contrastado con las cuatro capturas de esa escena en
        // las que se ven los pedestales: 4 de 4. Lo que la regla borraba no eran manos,
        // era el objeto que el usuario tenia mas cerca, o sea justo el que miraba.
        //
        // Ahora se decide por PERTENENCIA: manos, mandos, cuerpo y la camara del jugador
        // cuelgan del mismo rig de tracking; la escena no. Ese arbol es el discriminante
        // y no depende de donde se ponga el usuario. Si una app cuelga sus manos fuera
        // del rig de la camara, saldran en la foto: eso es cosmetico y se arregla en la
        // app; borrar contenido medido no se arregla en ningun sitio.

        private readonly List<Vector3> capturedZones = new List<Vector3>();
        // Read-only view for HeatmapPanoramaAutoCapture. It needs this component's dwell
        // timing and zone radius to derive its own grace period, and it needs to know
        // whether a dwell capture already covered the spot it is about to shoot. Nothing
        // mutable is exposed: capturedZones stays private and owned here.
        public float DwellSeconds { get { return dwellSeconds; } }
        public float NewZoneRadius { get { return newZoneRadius; } }

        public bool HasCapturedZoneNear(Vector3 point, float radius)
        {
            for (int i = 0; i < capturedZones.Count; i++)
            {
                if (Vector3.Distance(point, capturedZones[i]) < radius) return true;
            }
            return false;
        }

        // Cached main camera; refreshed only when null (e.g. after a scene reload) to avoid
        // paying a Camera.main lookup every single frame.
        private Camera cachedMainCamera;

        // Dwell accumulator (only relevant while NOT trickling a capture).
        private bool hasDwellAnchor;
        private Vector3 dwellAnchor;
        private float dwellTimer;

        // Trickle capture state machine (only relevant while isCapturing).
        private bool isCapturing;
        private Vector3 captureAnchor;
        private GameObject camObj;
        private Camera cam;
        private RenderTexture faceRT;
        private Texture2D faceTex;
        private GossipEquirect.FaceBasis[] faceBases;
        private Color32[][] faceColors;
        private int nextFace;
        private System.DateTime captureStartedUtc;
        private List<Renderer> hiddenRenderers;

        private void Update()
        {
            var gossip = Gossip.Instance;
            if (gossip == null || gossip.Settings == null || !gossip.Settings.EnableHeatmaps) return;

            if (cachedMainCamera == null) cachedMainCamera = Camera.main;
            if (cachedMainCamera == null) return;
            Vector3 headPos = cachedMainCamera.transform.position;

            if (isCapturing) TickCapture(headPos);
            else TickDwellDetection(headPos);
        }

        private void TickDwellDetection(Vector3 headPos)
        {
            if (capturedZones.Count >= maxZonesPerSession) return;

            if (!hasDwellAnchor)
            {
                dwellAnchor = headPos;
                dwellTimer = 0f;
                hasDwellAnchor = true;
                return;
            }

            if (Vector3.Distance(headPos, dwellAnchor) > dwellStillRadius)
            {
                // Moved outside the still-radius: restart the anchor at the new spot.
                dwellAnchor = headPos;
                dwellTimer = 0f;
                return;
            }

            dwellTimer += Time.deltaTime;
            if (dwellTimer < dwellSeconds) return;

            // Confirmed dwell (zone-of-heat candidate). Dedup against zones already
            // captured this session before starting a new trickle.
            for (int i = 0; i < capturedZones.Count; i++)
            {
                if (Vector3.Distance(dwellAnchor, capturedZones[i]) < newZoneRadius)
                {
                    // Not a new zone -- reset and wait for the user to dwell elsewhere.
                    hasDwellAnchor = false;
                    return;
                }
            }

            StartCapture(dwellAnchor);
        }

        private void StartCapture(Vector3 anchor)
        {
            isCapturing = true;
            hasDwellAnchor = false;
            captureAnchor = anchor;
            nextFace = 0;
            faceColors = new Color32[6][];
            faceBases = GossipEquirect.BuildFaceBases(0f);

            camObj = new GameObject("HeatmapDwellPanoramaCaptureCamera");
            cam = camObj.AddComponent<Camera>();
            cam.enabled = false;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 90f;
            cam.aspect = 1f;
            cam.nearClipPlane = 0.03f;
            cam.farClipPlane = 1000f;
            cam.transform.position = captureAnchor;

            faceRT = new RenderTexture(faceSize, faceSize, 24, RenderTextureFormat.ARGB32);
            faceTex = new Texture2D(faceSize, faceSize, TextureFormat.RGB24, false);

            // Solo se oculta lo que cuelga del rig del jugador. Ver la nota de la cabecera.
            hiddenRenderers = new List<Renderer>();
            var playerRoot = cachedMainCamera != null ? cachedMainCamera.transform.root : null;
            if (playerRoot != null)
            {
                var sceneRenderers = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
                foreach (var rend in sceneRenderers)
                {
                    if (rend == null || !rend.enabled) continue;
                    // IsChildOf devuelve true tambien para el propio transform, asi que un
                    // renderer colgado de la camara tampoco sale.
                    if (rend.transform.IsChildOf(playerRoot))
                    {
                        hiddenRenderers.Add(rend);
                    }
                }
            }
        }

        private void TickCapture(Vector3 headPos)
        {
            if (Vector3.Distance(headPos, captureAnchor) > abortRadius)
            {
                AbortCapture();
                return;
            }

            // Las seis caras salen del MISMO fotograma. Entre la primera y la sexta no
            // corre un Update, asi que la escena no avanza y no hay nada que pueda
            // desalinearse en las cuatro fronteras de cara.
            //
            // Antes se repartian a faceInterval, 0,5 s por defecto: tres segundos de
            // escena metidos en una sola foto. Medido el 24-oct-2026 sobre la captura de
            // las 15:24:10 a las 15:24:13, cuya ventana de 3,101 s declara el propio
            // sobre desde la 2.0.44: en la columna de la frontera 1536, 148 filas de
            // 1.060 con salto de color mayor que 40, y las 148 dentro del organo que
            // gira, filas 851 a 999. En una columna de control a 135 px, 0 de 1.060. El
            // pedestal, quieto, cercano y cruzando esa misma columna, sale entero. Lo
            // que se partia era lo que se movia, no la geometria.
            //
            // La ventana que queda ya no es tiempo de escena: es solo lo que tardan los
            // seis Render y sus ReadPixels, con cero Update entre medias.
            captureStartedUtc = System.DateTime.UtcNow;
            while (nextFace < 6)
            {
                RenderFace(nextFace);
                nextFace++;
            }

            FinishCapture();
        }

private void RenderFace(int f)
{
// Hide near renderers ONLY for this face, saving each one's enabled-state right now
// and restoring exactly that -- so if an owner (e.g. XR tracking) disabled one between
// faces, we don't force it back on.
int n = hiddenRenderers != null ? hiddenRenderers.Count : 0;
bool[] prevEnabled = n > 0 ? new bool[n] : null;
for (int i = 0; i < n; i++)
{
var r = hiddenRenderers[i];
if ((UnityEngine.Object)r == null) continue;
prevEnabled[i] = r.enabled;
r.enabled = false;
}

cam.transform.rotation = Quaternion.LookRotation(faceBases[f].forward, faceBases[f].up);
cam.targetTexture = faceRT;
cam.Render();

RenderTexture.active = faceRT;
faceTex.ReadPixels(new Rect(0, 0, faceSize, faceSize), 0, 0);
faceTex.Apply();
faceColors[f] = faceTex.GetPixels32();
RenderTexture.active = null;

for (int i = 0; i < n; i++)
{
var r = hiddenRenderers[i];
if ((UnityEngine.Object)r == null) continue;
r.enabled = prevEnabled[i];
}
}

        private void RestoreHiddenRenderers()
        {
            if (hiddenRenderers == null) return;
            foreach (var rend in hiddenRenderers)
            {
                if ((UnityEngine.Object)rend != null) rend.enabled = true;
            }
            hiddenRenderers = null;
        }

        private void CleanupCameraResources()
        {
            if (cam != null) cam.targetTexture = null;
            if (faceTex != null) { Object.Destroy(faceTex); faceTex = null; }
            if (faceRT != null) { Object.Destroy(faceRT); faceRT = null; }
            if (camObj != null) { Object.Destroy(camObj); camObj = null; }
            cam = null;
        }

        private void AbortCapture()
        {
            RestoreHiddenRenderers();
            CleanupCameraResources();
            isCapturing = false;

            var gossip = Gossip.Instance;
            if (gossip != null && gossip.Settings != null && gossip.Settings.EnableDebug)
                Debug.Log("[HeatmapDwellPanorama] trickle aborted -- user moved beyond AbortRadius");
        }

private void FinishCapture()
        {
            RestoreHiddenRenderers();
            CleanupCameraResources();
            isCapturing = false;

            var capturedPos = captureAnchor;
            var bases = faceBases;
            var colors = faceColors;
            capturedZones.Add(capturedPos);

            var gossip = Gossip.Instance;
            if (gossip == null) return;

            // Bind scene metadata NOW (synchronously), before the threadpool assembly, so a
            // scene change during BuildAndUploadAsync cannot mislabel this capture's scene.
            var spec = HeatmapPanoramaSpec.CreateForCurrentScene(capturedPos, 0f, equirectW, equirectH);
            spec.PlayerID = gossip.CurrentPlayerId;
            spec.SessionID = gossip.CurrentSessionId;
            // La ventana ya no es tiempo de escena: las seis caras salen de un unico
            // fotograma. Se sella igual porque el dato dice que componente la tomo, y
            // porque una ventana larga significaria que alguien volvio a repartirlas.
            spec.CaptureSource = "dwell";
            spec.CaptureStartUtc = captureStartedUtc.ToString("o");
            spec.CaptureEndUtc = System.DateTime.UtcNow.ToString("o");

            BuildAndUploadAsync(spec, bases, colors, gossip).Forget();
        }

        private async UniTaskVoid BuildAndUploadAsync(HeatmapPanoramaSpec spec, GossipEquirect.FaceBasis[] bases, Color32[][] colors, Gossip gossip)
        {
            int w = equirectW;
            int h = equirectH;
            int fs = faceSize;

            var pixels = await UniTask.RunOnThreadPool(() => GossipEquirect.BuildEquirect(colors, bases, w, h, fs));

            var outTex = new Texture2D(w, h, TextureFormat.RGB24, false);
            outTex.SetPixels32(pixels);
            outTex.Apply();
            byte[] jpg = outTex.EncodeToJPG(jpgQuality);
            Object.Destroy(outTex);

            if (gossip.Settings != null && gossip.Settings.EnableDebug)
                Debug.Log("[HeatmapDwellPanorama] captured dwell zone position=(" + spec.PositionX.ToString("F4") + ", " + spec.PositionY.ToString("F4") + ", " + spec.PositionZ.ToString("F4") + ") width=" + w + " height=" + h + " zonesThisSession=" + capturedZones.Count);

            HeatmapPanoramaUploader.Enqueue(spec, jpg);
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // New scene: abort any in-flight trickle (the temp capture camera lived in the
            // old scene and is now gone), and reset per-scene dedup + zone budget so each
            // scene gets its own set of dwell captures with no cross-scene XZ dedup.
            if (isCapturing)
            {
                RestoreHiddenRenderers();
                CleanupCameraResources();
                isCapturing = false;
            }
            capturedZones.Clear();
            hasDwellAnchor = false;
            dwellTimer = 0f;
            cachedMainCamera = null;
        }

        private void OnDestroy()
        {
            RestoreHiddenRenderers();
            CleanupCameraResources();
        }
    }
}
