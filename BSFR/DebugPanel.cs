using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BSFR.Native;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
using CommonUsages = UnityEngine.XR.CommonUsages;
using InputDevice = UnityEngine.XR.InputDevice;

namespace BSFR
{
    // Where the foveated area's center comes from. Anything but EyeTracking is for checking BSFR in the headset.
    internal enum GazeSource
    {
        EyeTracking,

        // The right controller points it.
        Controller,

        // It circles around the center on its own.
        Sweep,

        // It stays centered, with the eye-tracking radii.
        Center,
    }

    // A panel in the headset, opened and closed by clicking both thumbsticks: status, GPU times, settings changed with
    // the right thumbstick, and BSFR's last log lines. It stays where it opened, and is never foveated itself.
    internal sealed class DebugPanel : MonoBehaviour
    {
        private const float Distance = 1.2f;
        private const float RefreshInterval = 0.25f;
        private const float StickThreshold = 0.6f;
        private const float RepeatDelay = 0.45f;
        private const float RepeatInterval = 0.12f;

        private readonly StringBuilder _text = new(2048);
        private Row[] _rows = Array.Empty<Row>();
        private readonly List<Vector2> _flat = new();
        private TextMeshPro? _label;
        private int _selected;
        private bool _bothClickedBefore;
        private bool _aBefore;
        private int _heldDirection;
        private float _nextRepeat;
        private float _nextRefresh;
        private FoveationMode _lastOnMode = FoveationMode.EyeTracked;

        internal static DebugPanel? Instance { get; private set; }

        internal static GazeSource Gaze { get; private set; } = GazeSource.EyeTracking;

        internal static DensityMask.Overlay Overlay { get; private set; } = DensityMask.Overlay.Off;

        internal bool IsOpen => _label != null && _label.gameObject.activeSelf;

        // Filled each frame by Foveation for the status lines.
        internal string GazeDescription { get; set; } = "";

        internal string StateDescription { get; set; } = "";

        // The panel's corners in world space, to keep it out of the mask.
        internal bool TryGetCorners(Vector3[] corners)
        {
            if (!IsOpen)
            {
                return false;
            }

            Bounds bounds = _label!.bounds;
            Vector3 min = bounds.min, max = bounds.max;
            int i = 0;
            for (int x = 0; x < 2; x++)
            {
                for (int y = 0; y < 2; y++)
                {
                    for (int z = 0; z < 2; z++)
                    {
                        corners[i++] = _label.transform.TransformPoint(new Vector3(x == 0 ? min.x : max.x, y == 0 ? min.y : max.y, z == 0 ? min.z : max.z));
                    }
                }
            }

            return true;
        }

        private void Awake()
        {
            Instance = this;
            PluginConfig config = Plugin.Config;
            _rows = new[]
            {
                new Row("Mode", () => Name(config.Mode), d => config.Mode = Cycle(config.Mode, d)),
                new Row("Gaze", () => Name(Gaze), d => Gaze = Cycle(Gaze, d)),
                new Row("Overlay", () => Name(Overlay), d => Overlay = Cycle(Overlay, d)),
                new Row("Inner radius", () => $"{config.InnerRadiusDegrees:0}°", d => config.InnerRadiusDegrees = Mathf.Clamp(config.InnerRadiusDegrees + d, 2, 60)),
                new Row("Outer radius", () => $"{config.OuterRadiusDegrees:0}°", d => config.OuterRadiusDegrees = Mathf.Clamp(config.OuterRadiusDegrees + d, 2, 80)),
                new Row("Fixed inner radius", () => $"{config.FixedInnerRadiusDegrees:0}°", d => config.FixedInnerRadiusDegrees = Mathf.Clamp(config.FixedInnerRadiusDegrees + d, 2, 60)),
                new Row("Fixed outer radius", () => $"{config.FixedOuterRadiusDegrees:0}°", d => config.FixedOuterRadiusDegrees = Mathf.Clamp(config.FixedOuterRadiusDegrees + d, 2, 80)),
                new Row("Skip more outside", () => OnOff(config.SkipMoreOutside), _ => config.SkipMoreOutside = !config.SkipMoreOutside),
                new Row("In menus", () => OnOff(config.InMenus), _ => config.InMenus = !config.InMenus),
                new Row("Orientation", () => Name(config.Orientation), d => config.Orientation = Cycle(config.Orientation, d)),
            };
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            InputDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            bool both = Pressed(left, CommonUsages.primary2DAxisClick) && Pressed(right, CommonUsages.primary2DAxisClick);
            if (both && !_bothClickedBefore)
            {
                Toggle();
            }

            _bothClickedBefore = both;
            if (!IsOpen)
            {
                return;
            }

            HandleStick(right);
            bool a = Pressed(right, CommonUsages.primaryButton);
            if (a && !_aBefore)
            {
                ToggleFoveation();
            }

            _aBefore = a;
            if (Time.unscaledTime >= _nextRefresh)
            {
                _nextRefresh = Time.unscaledTime + RefreshInterval;
                Refresh();
            }
        }

        private void Toggle()
        {
            if (IsOpen)
            {
                _label!.gameObject.SetActive(false);
                return;
            }

            Camera camera = Camera.main;
            if (camera == null || !CreateLabel(camera))
            {
                return;
            }

            // In front of the head, level, a little below eye height.
            Transform head = camera.transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            forward = forward.sqrMagnitude > 0.01f ? forward.normalized : Vector3.forward;
            Transform panel = _label!.transform;
            panel.position = head.position + forward * Distance + Vector3.down * 0.1f;
            panel.rotation = Quaternion.LookRotation(forward, Vector3.up);
            _label.gameObject.SetActive(true);
            _nextRefresh = 0;
        }

        private bool CreateLabel(Camera camera)
        {
            if (_label != null)
            {
                _label.gameObject.layer = VisibleLayer(camera);
                return true;
            }

            TMP_FontAsset? font = TMP_Settings.defaultFontAsset;
            if (font == null)
            {
                TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                font = fonts.FirstOrDefault(f => f.name.IndexOf("Teko", StringComparison.OrdinalIgnoreCase) >= 0) ?? fonts.FirstOrDefault();
            }

            if (font == null)
            {
                Log.Warn("No font found for the panel");
                return false;
            }

            var go = new GameObject("BSFR panel") { layer = VisibleLayer(camera) };
            go.transform.SetParent(transform, false);
            _label = go.AddComponent<TextMeshPro>();
            _label.font = font;
            _label.fontSize = 0.3f;
            _label.color = Color.white;
            _label.alignment = TextAlignmentOptions.TopLeft;
            _label.richText = true;
            _label.rectTransform.sizeDelta = new Vector2(1.1f, 1.1f);
            _label.textWrappingMode = TextWrappingModes.NoWrap;
            _label.overflowMode = TextOverflowModes.Overflow;

            // The game's font materials bend text for its curved menus; the plain TextMeshPro shader, which BSML uses
            // too, keeps it flat.
            Shader? flat = Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(s => s.name == "TextMeshPro/Mobile/Distance Field");
            if (flat != null && font.material != null)
            {
                _label.fontSharedMaterial = new Material(font.material) { name = "BSFR panel", shader = flat };
            }

            Material material = _label.fontSharedMaterial;
            Log.Info($"Panel font: {font.name}, shader {(material != null && material.shader != null ? material.shader.name : "none")}");
            return true;
        }

        // A layer the headset camera draws: UI if it does, otherwise its lowest one.
        private static int VisibleLayer(Camera camera)
        {
            const int ui = 5;
            int mask = camera.cullingMask;
            if ((mask & (1 << ui)) != 0)
            {
                return ui;
            }

            for (int layer = 0; layer < 32; layer++)
            {
                if ((mask & (1 << layer)) != 0)
                {
                    return layer;
                }
            }

            return 0;
        }

        private void HandleStick(InputDevice right)
        {
            right.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            int direction = stick.y > StickThreshold ? 1 : stick.y < -StickThreshold ? 2 : stick.x > StickThreshold ? 3 : stick.x < -StickThreshold ? 4 : 0;
            if (direction == 0)
            {
                _heldDirection = 0;
                return;
            }

            if (direction == _heldDirection && Time.unscaledTime < _nextRepeat)
            {
                return;
            }

            _nextRepeat = Time.unscaledTime + (direction == _heldDirection ? RepeatInterval : RepeatDelay);
            _heldDirection = direction;
            switch (direction)
            {
                case 1:
                    _selected = (_selected + _rows.Length - 1) % _rows.Length;
                    break;
                case 2:
                    _selected = (_selected + 1) % _rows.Length;
                    break;
                default:
                    _rows[_selected].Change(direction == 3 ? 1 : -1);
                    break;
            }

            _nextRefresh = 0;
        }

        // A: foveation off, and back to the mode it had.
        private void ToggleFoveation()
        {
            PluginConfig config = Plugin.Config;
            if (config.Mode == FoveationMode.Off)
            {
                config.Mode = _lastOnMode;
            }
            else
            {
                _lastOnMode = config.Mode;
                config.Mode = FoveationMode.Off;
            }

            Log.Info($"Mode: {Name(config.Mode)}");
            _nextRefresh = 0;
        }

        private void Refresh()
        {
            StringBuilder t = _text.Clear();
            t.Append("<mark=#000000d0><b>BSFR</b> foveated rendering    <size=70%>both thumbsticks: close</size>\n");
            t.Append(StateDescription).Append('\n');
            t.Append(GazeDescription).Append('\n');
            t.Append("<size=70%>").Append(EyeGaze.Describe()).Append("</size>\n");
            GpuTimer? timer = RenderEvents.Timer;
            if (timer != null)
            {
                float bsfr = timer.MaskMilliseconds + timer.FillMilliseconds;
                t.Append("GPU: camera ").Append(timer.CameraMilliseconds.ToString("0.00")).Append(" ms, BSFR ").Append(bsfr.ToString("0.00"))
                    .Append(" ms (mask ").Append(timer.MaskMilliseconds.ToString("0.00")).Append(", fill ").Append(timer.FillMilliseconds.ToString("0.00")).Append(")\n");
            }

            t.Append('\n');
            for (int i = 0; i < _rows.Length; i++)
            {
                t.Append(i == _selected ? "<color=#60d0ff>> " : "   ").Append(_rows[i].Name).Append(": ").Append(_rows[i].Value());
                t.Append(i == _selected ? "</color>\n" : "\n");
            }

            t.Append("<size=70%>Right thumbstick: up/down select, left/right change. A: foveation on/off</size>\n\n");
            Log.AppendTo(t);
            t.Append("</mark>");
            _label!.SetText(t);
            Flatten(_label);
        }

        // In case the game's curved font shader is used after all: it reads the bend radius from the mesh's uv3 channel,
        // which the game's curved text fills and plain TextMeshPro doesn't. A radius of 0 keeps it flat.
        private void Flatten(TextMeshPro label)
        {
            label.ForceMeshUpdate();
            TMP_MeshInfo[] meshes = label.textInfo.meshInfo;
            for (int i = 0; i < meshes.Length; i++)
            {
                Mesh? mesh = i == 0 ? label.mesh : meshes[i].mesh;
                if (mesh == null)
                {
                    continue;
                }

                int count = mesh.vertexCount;
                while (_flat.Count < count)
                {
                    _flat.Add(Vector2.zero);
                }

                if (_flat.Count > count)
                {
                    _flat.RemoveRange(count, _flat.Count - count);
                }

                mesh.SetUVs(2, _flat);
            }
        }

        private static bool Pressed(InputDevice device, InputFeatureUsage<bool> usage) => device.TryGetFeatureValue(usage, out bool value) && value;

        private static T Cycle<T>(T value, int direction)
            where T : struct, Enum
        {
            var values = (T[])Enum.GetValues(typeof(T));
            int index = Array.IndexOf(values, value);
            return values[(index + direction + values.Length) % values.Length];
        }

        private static string OnOff(bool value) => value ? "on" : "off";

        private static string Name(FoveationMode mode) => mode switch
        {
            FoveationMode.EyeTracked => "eye tracked",
            FoveationMode.Fixed => "fixed (centered)",
            _ => "off",
        };

        private static string Name(GazeSource gaze) => gaze switch
        {
            GazeSource.Controller => "right controller",
            GazeSource.Sweep => "sweep",
            GazeSource.Center => "center",
            _ => "eye tracking",
        };

        private static string Name(DensityMask.Overlay overlay) => overlay switch
        {
            DensityMask.Overlay.Regions => "regions",
            DensityMask.Overlay.Skipped => "skipped pixels",
            _ => "off",
        };

        private static string Name(VerticalOrientation orientation) => orientation switch
        {
            VerticalOrientation.Flipped => "flipped",
            VerticalOrientation.NotFlipped => "not flipped",
            _ => "auto",
        };

        private readonly struct Row
        {
            internal Row(string name, Func<string> value, Action<int> change)
            {
                Name = name;
                Value = value;
                Change = change;
            }

            internal string Name { get; }

            internal Func<string> Value { get; }

            internal Action<int> Change { get; }
        }
    }
}
