using BSFR.Native;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using CommonUsages = UnityEngine.XR.CommonUsages;
using InputDevice = UnityEngine.XR.InputDevice;

namespace BSFR
{
    // Each frame: finds the headset's camera, works out where the gaze falls in each eye's image, and hands that to
    // the render thread. The pipeline hook draws the mask and fill around the camera's scene passes.
    internal sealed class Foveation : MonoBehaviour
    {
        private const string GameScene = "GameCore";
        private const float ReportInterval = 5f;
        private const float SweepPeriod = 6f;
        private const float SweepYaw = 15f;
        private const float SweepPitch = 10f;

        private readonly Vector3[] _panelCorners = new Vector3[8];
        private IPipelineHook? _hook;
        private bool _inSong;
        private float _nextReport;
        private bool _hadGaze;

        private void Start()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                Log.Warn($"Needs Direct3D 11; the game runs on {SystemInfo.graphicsDeviceType}.");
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
            Log.Info("Ready. Both thumbsticks: panel");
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
            DebugPanel? panel = DebugPanel.Instance;
            Camera camera = Camera.main;
            bool headset = camera != null && camera.stereoEnabled;
            bool active = config.Mode != FoveationMode.Off && (_inSong || config.InMenus) && headset;
            RenderEvents.Active = active;
            if (headset)
            {
                // Attached even while off, so the camera's GPU time can be compared.
                _hook!.Attach(camera!);
                if (active)
                {
                    RenderEvents.SetFrame(Frame(camera!, config, panel));
                }
            }

            if (panel != null && panel.IsOpen)
            {
                panel.StateDescription = DescribeState(config, headset, active);
                if (!active)
                {
                    panel.GazeDescription = "";
                }
            }

            if (Time.unscaledTime >= _nextReport)
            {
                _nextReport = Time.unscaledTime + ReportInterval;
                RenderEvents.ReportProblems();
            }
        }

        private string DescribeState(PluginConfig config, bool headset, bool active)
        {
            if (RenderEvents.Failed)
            {
                return "<color=#ff6050>Failed: see the log below</color>";
            }

            if (!headset)
            {
                return "Off: no headset camera";
            }

            if (config.Mode == FoveationMode.Off)
            {
                return "Off: mode is off";
            }

            if (!active)
            {
                return "Off: not in a song (In menus is off)";
            }

            DensityMask.Status status = RenderEvents.Status;
            if (status.problem != DensityMask.Problem.None)
            {
                return $"<color=#ffd040>Not foveating: {RenderEvents.Describe(status.problem)}</color>";
            }

            return $"Foveating {status.width}x{status.height} per eye, {status.samples}x MSAA";
        }

        private DensityMask.Frame Frame(Camera camera, PluginConfig config, DebugPanel? panel)
        {
            bool describe = panel != null && panel.IsOpen;
            bool tracked = Gaze(config, describe, out Vector3 gaze, out string description);
            if (tracked != _hadGaze && DebugPanel.Gaze == GazeSource.EyeTracking && config.Mode == FoveationMode.EyeTracked)
            {
                _hadGaze = tracked;
                Log.Info(tracked ? "Following the gaze" : "No gaze data: centered");
            }

            if (describe)
            {
                panel!.GazeDescription = description;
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
            var frame = new DensityMask.Frame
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
                overlay = DebugPanel.Overlay,
                reversedZ = SystemInfo.usesReversedZBuffer,
            };

            // The panel is always drawn in full, to stay readable.
            if (panel != null && panel.TryGetCorners(_panelCorners))
            {
                frame.keep = true;
                Bounds(camera, Camera.StereoscopicEye.Left, out frame.leftKeepMinX, out frame.leftKeepMinY, out frame.leftKeepMaxX, out frame.leftKeepMaxY);
                Bounds(camera, Camera.StereoscopicEye.Right, out frame.rightKeepMinX, out frame.rightKeepMinY, out frame.rightKeepMaxX, out frame.rightKeepMaxY);
            }

            return frame;
        }

        // The gaze direction relative to the head (+z forward); false when it falls back to the center. The description
        // is only built for the panel: the game turns garbage collection off during songs.
        private static bool Gaze(PluginConfig config, bool describe, out Vector3 direction, out string description)
        {
            direction = Vector3.forward;
            if (config.Mode == FoveationMode.Fixed)
            {
                description = "Gaze: fixed, centered";
                return false;
            }

            switch (DebugPanel.Gaze)
            {
                case GazeSource.Center:
                    description = "Gaze: overridden, centered";
                    return true;
                case GazeSource.Sweep:
                    float angle = Time.unscaledTime * 2 * Mathf.PI / SweepPeriod;
                    direction = new Vector3(Mathf.Tan(SweepYaw * Mathf.Deg2Rad) * Mathf.Cos(angle), Mathf.Tan(SweepPitch * Mathf.Deg2Rad) * Mathf.Sin(angle), 1).normalized;
                    description = "Gaze: overridden, sweeping";
                    return true;
                case GazeSource.Controller:
                    if (ControllerDirection(out direction))
                    {
                        description = describe ? $"Gaze: right controller, {Angles(direction)}" : "";
                        return true;
                    }

                    description = "<color=#ffd040>Gaze: right controller not tracked, centered</color>";
                    return false;
            }

            if (EyeGaze.TryGetDirection(out direction))
            {
                description = describe ? $"Gaze: eye tracking, {Angles(direction)}" : "";
                return true;
            }

            description = "<color=#ffd040>Gaze: no eye tracking data, centered. Is eye tracking shared with the PC?</color>";
            return false;
        }

        private static bool ControllerDirection(out Vector3 direction)
        {
            direction = Vector3.forward;
            InputDevice controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            InputDevice head = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            if (!controller.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion rotation)
                || (!head.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion headRotation) && !head.TryGetFeatureValue(CommonUsages.deviceRotation, out headRotation)))
            {
                return false;
            }

            direction = Quaternion.Inverse(headRotation) * (rotation * Vector3.forward);
            return direction.z > 0.1f;
        }

        private static string Angles(Vector3 direction)
        {
            float yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            float pitch = Mathf.Atan2(direction.y, direction.z) * Mathf.Rad2Deg;
            return $"{Mathf.Abs(yaw):0}° {(yaw >= 0 ? "right" : "left")}, {Mathf.Abs(pitch):0}° {(pitch >= 0 ? "up" : "down")}";
        }

        // The panel's rectangle in one eye's image, in normalized device coordinates.
        private void Bounds(Camera camera, Camera.StereoscopicEye eye, out float minX, out float minY, out float maxX, out float maxY)
        {
            minX = minY = float.MaxValue;
            maxX = maxY = float.MinValue;
            for (int i = 0; i < _panelCorners.Length; i++)
            {
                Vector2 p = ProjectToEye(camera, eye, _panelCorners[i], out _);
                minX = Mathf.Min(minX, p.x);
                minY = Mathf.Min(minY, p.y);
                maxX = Mathf.Max(maxX, p.x);
                maxY = Mathf.Max(maxY, p.y);
            }
        }

        // Normalized device coordinates (-1 to 1, y up) of a world position in one eye's image.
        private static Vector2 ProjectToEye(Camera camera, Camera.StereoscopicEye eye, Vector3 position, out Matrix4x4 projection)
        {
            projection = camera.GetStereoProjectionMatrix(eye);
            Vector4 clip = projection * (camera.GetStereoViewMatrix(eye) * new Vector4(position.x, position.y, position.z, 1));
            return clip.w > 0 ? new Vector2(Mathf.Clamp(clip.x / clip.w, -1, 1), Mathf.Clamp(clip.y / clip.w, -1, 1)) : Vector2.zero;
        }
    }

    // Draws the mask before a camera's scene passes and the fill after them, and marks its frame for GPU timing.
    internal interface IPipelineHook : System.IDisposable
    {
        void Attach(Camera camera);
    }
}
