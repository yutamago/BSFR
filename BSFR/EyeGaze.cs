using OpenXRFeatureManager;
using UnityEngine;
using UnityEngine.InputSystem;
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

        // The gaze direction relative to the head (+z forward), when the headset is tracking it.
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
            if (!pose.isTracked.isPressed || (tracking & InputTrackingState.Rotation) == 0)
            {
                return false;
            }

            InputDevice head = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            if (!head.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion headRotation) && !head.TryGetFeatureValue(CommonUsages.deviceRotation, out headRotation))
            {
                return false;
            }

            direction = Quaternion.Inverse(headRotation) * (pose.rotation.ReadValue() * Vector3.forward);
            return true;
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
