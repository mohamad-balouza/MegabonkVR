using System;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.XR;

namespace MegabonkVR.CameraRig;

/// <summary>
/// Decoupled VR camera rig (IL2CPP class-injected). Lives on its own DontDestroyOnLoad
/// GameObject, created when the XR session starts and destroyed on shutdown.
///
/// Design (comfort-first, per plan M2):
///  - The rig transform follows the game camera's POSITION and YAW only — pitch/roll from
///    the game's third-person camera never reach the player's head.
///  - A dedicated VR camera (child of the rig) gets the full 6DoF HMD pose as its local
///    pose every LateUpdate, so the world stays anchored while the head moves freely.
///  - The game camera keeps running and rendering the flat mirror window
///    (stereoTargetEye = None): game logic that reads Camera.main stays untouched and the
///    desktop window keeps showing the normal game incl. screen-space UI.
/// </summary>
public class VrCameraRig : MonoBehaviour
{
    internal static ManualLogSource? Log;
    /// <summary>0 = snap to game camera yaw instantly; larger = smoothed follow (deg-ish lerp rate).</summary>
    internal static float YawFollowSpeed = 8f;
    internal static KeyCode RecenterKey = KeyCode.F10;

    private Camera? _gameCam;
    private Camera? _vrCam;
    private GameObject? _vrCamGo;
    private int _origStereoMask = 3; // StereoTargetEyeMask.Both

    private Vector3 _recenterPos;
    private float _recenterYaw;
    private bool _loggedOnce;

    public VrCameraRig(IntPtr ptr) : base(ptr) { }

    private void LateUpdate()
    {
        try
        {
            if (!ResolveGameCamera())
                return;

            if (Input.GetKeyDown(RecenterKey))
                Recenter();

            FollowGameCamera();
            ApplyHeadPose();
            ApplyUiLayerMasks();
        }
        catch (Exception e)
        {
            if (!_loggedOnce)
            {
                _loggedOnce = true;
                Log?.LogError($"[Rig] LateUpdate failed (logged once): {e}");
            }
        }
    }

    private bool ResolveGameCamera()
    {
        // Cameras are recreated on scene changes; re-resolve when ours dies.
        if (_gameCam != null && _gameCam.gameObject != null)
            return true;

        var main = Camera.main;
        if (main == null)
        {
            // Fallback: any enabled camera that isn't ours (menus may use an untagged camera).
            foreach (var cam in Camera.allCameras)
            {
                if (cam != null && _vrCamGo != null && cam.gameObject != _vrCamGo)
                {
                    main = cam;
                    break;
                }
            }
        }
        if (main == null)
            return false;

        _gameCam = main;
        SetupVrCamera(main);
        Log?.LogInfo($"[Rig] tracking game camera '{main.name}' (depth {main.depth})");
        return true;
    }

    private void SetupVrCamera(Camera gameCam)
    {
        if (_vrCamGo == null)
        {
            _vrCamGo = new GameObject("MegabonkVR Camera");
            _vrCamGo.transform.SetParent(transform, false);
            _vrCam = _vrCamGo.AddComponent<Camera>();
        }

        // Copy the render-relevant settings; transform and stereo targeting stay ours.
        _vrCam!.cullingMask = gameCam.cullingMask;
        _vrCam.clearFlags = gameCam.clearFlags;
        _vrCam.backgroundColor = gameCam.backgroundColor;
        _vrCam.nearClipPlane = gameCam.nearClipPlane;
        _vrCam.farClipPlane = gameCam.farClipPlane;
        _vrCam.depth = gameCam.depth + 1;
        _vrCam.allowHDR = gameCam.allowHDR;
        _vrCam.allowMSAA = gameCam.allowMSAA;
        _vrCam.useOcclusionCulling = gameCam.useOcclusionCulling;

        // Never let the engine auto-drive our camera — we apply the pose ourselves.
        XRDevice.DisableAutoXRCameraTracking(_vrCam, true);

        // Game camera renders the flat window only; VR camera owns the HMD.
        _origStereoMask = (int)gameCam.stereoTargetEye;
        gameCam.stereoTargetEye = StereoTargetEyeMask.None;

        // Snap the rig to the camera immediately so the first frame isn't a teleport.
        transform.SetPositionAndRotation(gameCam.transform.position, YawOnly(gameCam.transform.rotation));
    }

    private void FollowGameCamera()
    {
        var target = _gameCam!.transform;
        var targetYawRot = YawOnly(target.rotation);

        var rot = YawFollowSpeed <= 0f
            ? targetYawRot
            : Quaternion.Slerp(transform.rotation, targetYawRot, 1f - Mathf.Exp(-YawFollowSpeed * Time.deltaTime));

        transform.SetPositionAndRotation(target.position, rot);
    }

    private void ApplyHeadPose()
    {
        if (_vrCam == null)
            return;

        var headPos = InputTracking.GetLocalPosition(XRNode.CenterEye);
        var headRot = InputTracking.GetLocalRotation(XRNode.CenterEye);

        var correction = Quaternion.Euler(0f, -_recenterYaw, 0f);
        _vrCam.transform.localPosition = correction * (headPos - _recenterPos);
        _vrCam.transform.localRotation = correction * headRot;
    }

    /// <summary>
    /// Idempotent per-frame culling fixup once VrUiManager picked its layers:
    /// game camera must not see the floating UI panel (desktop mirror stays clean);
    /// VR camera sees the panel but not the off-screen UI capture space.
    /// </summary>
    private void ApplyUiLayerMasks()
    {
        var panelBit = Ui.VrUiManager.PanelBit;
        var captureBit = Ui.VrUiManager.CaptureBit;
        if (panelBit == 0 || _vrCam == null || _gameCam == null)
            return;

        if ((_gameCam.cullingMask & panelBit) != 0)
            _gameCam.cullingMask &= ~panelBit;

        var wanted = (_gameCam.cullingMask | panelBit) & ~captureBit;
        if (_vrCam.cullingMask != wanted)
            _vrCam.cullingMask = wanted;
    }

    internal void Recenter()
    {
        _recenterPos = InputTracking.GetLocalPosition(XRNode.CenterEye);
        _recenterYaw = InputTracking.GetLocalRotation(XRNode.CenterEye).eulerAngles.y;
        Log?.LogInfo($"[Rig] recentered (pos {_recenterPos.ToString("F3")}, yaw {_recenterYaw:F1})");
    }

    internal void Teardown()
    {
        try
        {
            if (_gameCam != null)
                _gameCam.stereoTargetEye = (StereoTargetEyeMask)_origStereoMask;
        }
        catch { /* camera may already be destroyed */ }

        if (_vrCamGo != null)
            Destroy(_vrCamGo);
        _vrCamGo = null;
        _vrCam = null;
        _gameCam = null;
        Log?.LogInfo("[Rig] torn down.");
    }

    private static Quaternion YawOnly(Quaternion q) => Quaternion.Euler(0f, q.eulerAngles.y, 0f);
}
