using BSFR.Native;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace BSFR
{
    // Each frame: finds the headset's camera, works out where the gaze falls in each eye's image, and hands that to
    // the render thread. The pipeline hook draws the mask and fill around the camera's scene passes.
    internal sealed class Foveation : MonoBehaviour
    {
        private const string GameScene = "GameCore";
        private const float ReportInterval = 10f;

        private IPipelineHook? _hook;
        private bool _inSong;
        private float _nextReport;
        private bool _hadGaze;

        private void Start()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                Plugin.Log.Warn($"Foveated rendering needs Direct3D 11; the game runs on {SystemInfo.graphicsDeviceType}.");
                enabled = false;
                return;
            }

            if (!RenderEvents.Initialize())
            {
                enabled = false;
                return;
            }

#if URP
            _hook = new UrpHook();
#else
            _hook = new BuiltInHook();
#endif
            SceneManager.activeSceneChanged += OnActiveSceneChanged;
            _inSong = SceneManager.GetActiveScene().name == GameScene;
            Plugin.Log.Info("Ready");
        }

        private void OnDestroy()
        {
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            RenderEvents.Active = false;
            _hook?.Dispose();
        }

        private void OnActiveSceneChanged(Scene previous, Scene next) => _inSong = next.name == GameScene;

        private void LateUpdate()
        {
            PluginConfig config = Plugin.Config;
            Camera camera = Camera.main;
            bool active = config.Mode != FoveationMode.Off && (_inSong || config.InMenus) && camera != null && camera.stereoEnabled;
            RenderEvents.Active = active;
            if (active)
            {
                _hook!.Attach(camera!);
                RenderEvents.SetFrame(Frame(camera!, config));
            }

            if (Time.unscaledTime >= _nextReport)
            {
                _nextReport = Time.unscaledTime + ReportInterval;
                RenderEvents.ReportProblems();
            }
        }

        private DensityMask.Frame Frame(Camera camera, PluginConfig config)
        {
            Vector3 gaze = Vector3.forward;
            bool tracked = config.Mode == FoveationMode.EyeTracked && EyeGaze.TryGetDirection(out gaze);

            if (tracked != _hadGaze)
            {
                _hadGaze = tracked;
                Plugin.Log.Info(tracked ? "Following the gaze" : "No gaze data: centered");
            }

            float inner = (tracked ? config.InnerRadiusDegrees : config.FixedInnerRadiusDegrees) * Mathf.Deg2Rad;
            float outer = (tracked ? config.OuterRadiusDegrees : config.FixedOuterRadiusDegrees) * Mathf.Deg2Rad;
            Transform head = camera.transform;
            Vector3 target = head.position + head.rotation * gaze * 10f;

            Vector2 left = ProjectToEye(camera, Camera.StereoscopicEye.Left, target, out Matrix4x4 leftProjection);
            Vector2 right = ProjectToEye(camera, Camera.StereoscopicEye.Right, target, out Matrix4x4 rightProjection);

            // Angles to normalized device coordinates, as the projection scales them near the gaze.
            float scaleX = (leftProjection.m00 + rightProjection.m00) * 0.5f;
            float scaleY = (leftProjection.m11 + rightProjection.m11) * 0.5f;
            return new DensityMask.Frame
            {
                leftX = left.x,
                leftY = left.y,
                rightX = right.x,
                rightY = right.y,
                innerRadiusX = Mathf.Tan(inner) * scaleX,
                innerRadiusY = Mathf.Tan(inner) * scaleY,
                outerRadiusX = Mathf.Tan(outer) * scaleX,
                outerRadiusY = Mathf.Tan(outer) * scaleY,
                quarterOutside = config.SkipMoreOutside,
                showSkipped = config.ShowSkipped,
                reversedZ = SystemInfo.usesReversedZBuffer,
            };
        }

        // Normalized device coordinates (-1 to 1, y up) of a world position in one eye's image.
        private static Vector2 ProjectToEye(Camera camera, Camera.StereoscopicEye eye, Vector3 position, out Matrix4x4 projection)
        {
            projection = camera.GetStereoProjectionMatrix(eye);
            Vector4 clip = projection * (camera.GetStereoViewMatrix(eye) * new Vector4(position.x, position.y, position.z, 1));
            return clip.w > 0 ? new Vector2(Mathf.Clamp(clip.x / clip.w, -1, 1), Mathf.Clamp(clip.y / clip.w, -1, 1)) : Vector2.zero;
        }
    }

    // Draws the mask before a camera's scene passes and the fill after them.
    internal interface IPipelineHook : System.IDisposable
    {
        void Attach(Camera camera);
    }
}
