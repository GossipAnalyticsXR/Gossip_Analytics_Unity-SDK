using System.Collections;
using UnityEngine;
using GossipSDK.Core;
using Cysharp.Threading.Tasks;

namespace GossipSDK.Heatmaps
{
public class HeatmapPanoramaAutoCapture : MonoBehaviour
{
[SerializeField] private float captureDelay = 0.5f;
[SerializeField] private int faceSize = 2048;
[SerializeField] private int equirectW = 4096;
[SerializeField] private int equirectH = 2048;
[SerializeField] private int jpgQuality = 85;
private System.DateTime captureStartedUtc;
private System.DateTime captureEndedUtc;

private static bool s_captured;

private IEnumerator Start()
{
yield return new WaitForSeconds(captureDelay);

var gossip = GossipSDK.Core.Gossip.Instance;

if (gossip == null || gossip.Settings == null)
{
Debug.LogWarning("[HeatmapPanorama] skip: gossip/Settings null");
yield break;
}

if (gossip.Settings.EnableDebug) Debug.Log("[HeatmapPanorama] Start");

if (!gossip.Settings.EnableHeatmaps)
{
if (gossip.Settings.EnableDebug) Debug.Log("[HeatmapPanorama] skip: EnableHeatmaps false");
yield break;
}

if (s_captured)
{
if (gossip.Settings.EnableDebug) Debug.Log("[HeatmapPanorama] skip: already captured this session");
yield break;
}
s_captured = true;

Vector3 capturePos;
var marker = FindObjectOfType<GossipPanoramaCapturePoint>();
if ((UnityEngine.Object)marker != null)
{
capturePos = marker.transform.position;
Debug.Log("[HeatmapPanorama] using GossipPanoramaCapturePoint position=" + capturePos.ToString("F3"));
}
else if (Camera.main != null)
{
capturePos = Camera.main.transform.position;
Debug.Log("[HeatmapPanorama] using Camera.main position=" + capturePos.ToString("F3"));
}
else
{
capturePos = transform.position;
Debug.Log("[HeatmapPanorama] using rig start position=" + capturePos.ToString("F3"));
}

if (gossip.Settings.EnableDebug) Debug.Log("[HeatmapPanorama] capturing...");

var faceColors = new Color32[6][];
var bases = GossipEquirect.BuildFaceBases(0f);

captureStartedUtc = System.DateTime.UtcNow;
yield return CaptureFaces(capturePos, bases, faceColors);
captureEndedUtc = System.DateTime.UtcNow;

CaptureAndUploadAsync(capturePos, bases, faceColors, gossip).Forget();
}

private IEnumerator CaptureFaces(Vector3 capturePos, GossipEquirect.FaceBasis[] bases, Color32[][] faceColors)
{
GameObject camObj = new GameObject("HeatmapPanoramaCaptureCamera");
Camera cam = camObj.AddComponent<Camera>();
cam.enabled = false;
cam.clearFlags = CameraClearFlags.Skybox;
cam.fieldOfView = 90f;
cam.aspect = 1f;
cam.nearClipPlane = 0.03f;
cam.farClipPlane = 1000f;
cam.transform.position = capturePos;

RenderTexture faceRT = new RenderTexture(faceSize, faceSize, 24, RenderTextureFormat.ARGB32);
Texture2D faceTex = new Texture2D(faceSize, faceSize, TextureFormat.RGB24, false);
// Lo que no debe salir en la panoramica es el propio jugador: manos, mandos y cuerpo.
// Hasta la 2.0.74 se decidia por DISTANCIA -todo renderer a menos de 0,8 m del punto
// de captura-, y esa regla no distingue una mano de un objeto de la escena: medido el
// 30-11-2026 en Hospital 1.1.9, el cerebro quieto en su pedestal quedo a 0,783 m de la
// captura de las 06:58:51 y desaparecio de la foto; con la cabeza 49 cm mas alta quedo
// a 0,824 m y salio. Ahora se decide por PERTENENCIA al rig de tracking, que es lo que
// de verdad separa al jugador de la escena. La nota larga esta en
// HeatmapDwellPanoramaCapture, que llevaba la misma regla.
var hidden = new System.Collections.Generic.List<Renderer>();
var playerCam = Camera.main;
var playerRoot = playerCam != null ? playerCam.transform.root : transform.root;
if (playerRoot != null)
{
    var sceneRenderers = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
    foreach (var rend in sceneRenderers)
    {
        if (rend == null || !rend.enabled) continue;
        // IsChildOf devuelve true tambien para el propio transform.
        if (rend.transform.IsChildOf(playerRoot))
        {
            hidden.Add(rend);
        }
    }
}
// Las seis caras, dentro del mismo fotograma: no hay yield en el bucle, asi que
// entre la primera y la sexta no corre un Update y la escena no avanza. Repartirlas
// una por fotograma dejaba 67 ms de escena a 90 Hz dentro de una sola foto, y en el
// captador por goteo, que repartia a 0,5 s, eso se midio el 24-oct-2026 partiendo un
// organo en la frontera 1536: 148 filas de 1.060 contra 0 en la columna de control.
// El unico yield de este metodo esta al final, fuera del bucle.
bool[] prevEnabled = new bool[hidden.Count];
for (int f = 0; f < 6; f++)
{
for (int i = 0; i < hidden.Count; i++)
{
var rend = hidden[i];
if ((UnityEngine.Object)rend == null) continue;
prevEnabled[i] = rend.enabled;
rend.enabled = false;
}

cam.transform.rotation = Quaternion.LookRotation(bases[f].forward, bases[f].up);
cam.targetTexture = faceRT;
cam.Render();

RenderTexture.active = faceRT;
faceTex.ReadPixels(new Rect(0, 0, faceSize, faceSize), 0, 0);
faceTex.Apply();
faceColors[f] = faceTex.GetPixels32();
RenderTexture.active = null;

for (int i = 0; i < hidden.Count; i++)
{
var rend = hidden[i];
if ((UnityEngine.Object)rend == null) continue;
rend.enabled = prevEnabled[i];
}

}
cam.targetTexture = null;
Object.Destroy(faceTex);
Object.Destroy(faceRT);
Object.Destroy(camObj);
yield break;
}

private async UniTaskVoid CaptureAndUploadAsync(Vector3 capturePos, GossipEquirect.FaceBasis[] bases, Color32[][] faceColors, GossipSDK.Core.Gossip gossip)
{
int w = equirectW;
int h = equirectH;
int fs = faceSize;

var pixels = await UniTask.RunOnThreadPool(() => GossipEquirect.BuildEquirect(faceColors, bases, w, h, fs));

var outTex = new Texture2D(w, h, TextureFormat.RGB24, false);
outTex.SetPixels32(pixels);
outTex.Apply();
byte[] jpg = outTex.EncodeToJPG(jpgQuality);
Object.Destroy(outTex);

var spec = HeatmapPanoramaSpec.CreateForCurrentScene(capturePos, 0f, w, h);
spec.PlayerID = gossip.CurrentPlayerId;
spec.SessionID = gossip.CurrentSessionId;
// Aqui las seis caras salen en el mismo fotograma, asi que inicio y fin
// quedan practicamente iguales. Se sellan igual que en el dwell para que
// la diferencia entre los dos captadores sea medible en el dato.
spec.CaptureSource = "auto";
spec.CaptureStartUtc = captureStartedUtc.ToString("o");
spec.CaptureEndUtc = captureEndedUtc.ToString("o");

Debug.Log("[HeatmapPanorama] captured position=" + capturePos.ToString("F4") + " yawOffsetDeg=0.00 width=" + w + " height=" + h);

HeatmapPanoramaUploader.Enqueue(spec, jpg);
}
}
}
