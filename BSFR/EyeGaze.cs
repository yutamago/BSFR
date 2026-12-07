using OpenXRFeatureManager;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR.Features.Interactions;
using CommonUsages = UnityEngine.XR.CommonUsages;
using InputDevice = UnityEngine.XR.InputDevice;

namespace BSFR
{
    // The gaze from XR_EXT_eye_gaze_interaction, which the game doesn't enable: Unity's own feature for it is added
    // through OpenXR Feature Manager. Over Steam Link, the PC only gets it with Steam Link's "share eye tracking data".
    internal static class EyeGaze
    {
        private const float DeviceSearchInterval = 2f;
        private static EyeGazeInteraction.EyeGazeDevice? s_device;
        private static float s_nextSearch;

        internal static void Register()
        {
            FeatureManager.instance.RegisterFeature(FeatureManager.CreateOpenXRFeature<EyeGazeInteraction>(
                EyeGazeInteraction.featureId, "Eye Gaze Interaction Profile", "1.0.0", "Unity", EyeGazeInteraction.extensionString));
        }

        // The gaze direction relative to the head (+z forward), when the headset reports one. A valid rotation counts
        // even if the runtime doesn't mark it as tracked, which OpenXR allows.
        internal static bool TryGetDirection(out Vector3 direction)
        {
            direction = Vector3.forward;
            EyeGazeInteraction.EyeGazeDevice? device = Device();
            if (device == null)
            {
                return false;
            }

            PoseControl pose = device.pose;
            var tracking = (InputTrackingState)pose.trackingState.ReadValue();
            Quaternion rotation = pose.rotation.ReadValue();
            if ((!pose.isTracked.isPressed && (tracking & InputTrackingState.Rotation) == 0) || rotation == default || !TryGetHeadRotation(out Quaternion head))
            {
                return false;
            }

            direction = Quaternion.Inverse(head) * (rotation * Vector3.forward);
            return true;
        }

        // What the eye gaze device reports, for the panel.
        internal static string Describe()
        {
            EyeGazeInteraction.EyeGazeDevice? device = Device();
            if (device == null)
            {
                return "Eye gaze device: not created (is XR_EXT_eye_gaze_interaction enabled?)";
            }

            PoseControl pose = device.pose;
            var tracking = (InputTrackingState)pose.trackingState.ReadValue();
            Quaternion rotation = pose.rotation.ReadValue();
            Vector3 forward = rotation * Vector3.forward;
            double age = InputState.currentTime - device.lastUpdateTime;
            string updated = device.lastUpdateTime <= 0 ? "never updated" : $"updated {age:0.0} s ago";
            return $"Eye gaze device: tracked {(pose.isTracked.isPressed ? "yes" : "no")}, state {tracking}, {updated}, "
                + $"raw yaw {Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg:0} pitch {Mathf.Atan2(forward.y, forward.z) * Mathf.Rad2Deg:0}, "
                + $"head {(TryGetHeadRotation(out _) ? "ok" : "missing")}";
        }

        private static bool TryGetHeadRotation(out Quaternion rotation)
        {
            InputDevice head = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            return head.TryGetFeatureValue(CommonUsages.centerEyeRotation, out rotation) || head.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation);
        }

        private static EyeGazeInteraction.EyeGazeDevice? Device()
        {
            if (s_device != null && s_device.added)
            {
                return s_device;
            }

            if (Time.unscaledTime < s_nextSearch)
            {
                return null;
            }

            s_nextSearch = Time.unscaledTime + DeviceSearchInterval;
            s_device = InputSystem.GetDevice<EyeGazeInteraction.EyeGazeDevice>();
            if (s_device != null)
            {
                Plugin.Log.Info("Eye gaze device found");
            }

            return s_device;
        }
    }
}
