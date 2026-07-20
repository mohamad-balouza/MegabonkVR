using System;
using BepInEx.Logging;
using MegabonkVR.CameraRig;
using MegabonkVR.Xr;
using UnityEngine;
using UnityEngine.XR;

namespace MegabonkVR.Spike;

/// <summary>
/// Spike driver MonoBehaviour (IL2CPP class-injected). All engine/interop work happens here,
/// from the first Update onward — doing it at plugin Load() time crashes the player.
/// - first frame: checkpoint A (descriptor enumeration) + OpenXR runtime selection
/// - auto-initializes XR after a configurable delay; F9 toggles on/off
/// - pumps the OpenXR message loop every frame
/// - checkpoint D: logs the HMD pose once per second so head tracking is provable from logs
/// </summary>
public class VrSpikeBehaviour : MonoBehaviour
{
    internal static ManualLogSource? Log;
    internal static OpenXrBootstrap? Bootstrap;
    internal static bool AutoStart = true;
    internal static float AutoStartDelaySeconds = 5f;
    internal static string RuntimeJsonOverride = "";

    private bool _firstFrameDone;
    private bool _checkpointAPassed;
    private float _startAt = -1f;
    private float _nextPoseLog;
    private bool _poseSeen;
    private GameObject? _rigGo;
    private VrCameraRig? _rig;
    private Ui.VrUiManager? _uiManager;

    public VrSpikeBehaviour(IntPtr ptr) : base(ptr) { }

    private void Update()
    {
        var bootstrap = Bootstrap;
        if (bootstrap == null)
            return;

        if (!_firstFrameDone)
        {
            _firstFrameDone = true;
            FirstFrame();
        }

        if (_startAt > 0 && Time.realtimeSinceStartup >= _startAt)
        {
            _startAt = -1f;
            EnableXr();
        }

        if (Input.GetKeyDown(KeyCode.F9))
        {
            if (bootstrap.CurrentState == OpenXrBootstrap.State.Uninitialized ||
                bootstrap.CurrentState == OpenXrBootstrap.State.Failed)
            {
                EnableXr();
            }
            else
            {
                TearDownRig();
                bootstrap.Shutdown();
            }
        }

        bootstrap.Pump();

        if (bootstrap.CurrentState == OpenXrBootstrap.State.Started)
        {
            EnsureRig();
            LogHeadPose();
        }
    }

    private void EnsureRig()
    {
        if (_rigGo != null)
            return;
        _rigGo = new GameObject("MegabonkVR Rig");
        UnityEngine.Object.DontDestroyOnLoad(_rigGo);
        _rig = _rigGo.AddComponent<VrCameraRig>();
        _uiManager = _rigGo.AddComponent<Ui.VrUiManager>();
        Log?.LogInfo("[Spike] VR camera rig + UI manager created (F10 recenters).");
    }

    private void TearDownRig()
    {
        if (_uiManager != null)
            _uiManager.Teardown();
        if (_rig != null)
            _rig.Teardown();
        if (_rigGo != null)
            Destroy(_rigGo);
        _uiManager = null;
        _rig = null;
        _rigGo = null;
    }

    private void FirstFrame()
    {
        try
        {
            // ---- Checkpoint A: did boot-time discovery register the OpenXR descriptors? ----
            var descriptors = SubsystemDescriptors.All(Log!);
            Log?.LogInfo($"[XR] {descriptors.Count} subsystem descriptor(s) visible:");
            foreach (var d in descriptors)
            {
                Log?.LogInfo($"[XR]   - {d.Id}");
                if (d.Id == "OpenXR Display") _checkpointAPassed = true;
            }
            Log?.LogInfo(_checkpointAPassed
                ? "[XR] CHECKPOINT A PASSED: 'OpenXR Display' descriptor registered at boot"
                : "[XR] CHECKPOINT A FAILED: no 'OpenXR Display' descriptor — manifest/native lib not picked up by engine boot scan");

            var runtimeChoice = XrRuntimeSelector.Apply(Log!, RuntimeJsonOverride);
            Log?.LogInfo($"[XR] OpenXR runtime: {runtimeChoice}");

            if (AutoStart && _checkpointAPassed)
            {
                _startAt = Time.realtimeSinceStartup + AutoStartDelaySeconds;
                Log?.LogInfo($"[Spike] XR auto-start in {AutoStartDelaySeconds}s (F9 toggles).");
            }
        }
        catch (Exception e)
        {
            Log?.LogError($"[Spike] first-frame setup failed: {e}");
        }
    }

    private void EnableXr()
    {
        var bootstrap = Bootstrap!;
        Log?.LogInfo("[Spike] enabling XR...");
        try
        {
            if (bootstrap.Initialize())
                bootstrap.Start();
        }
        catch (Exception e)
        {
            Log?.LogError($"[Spike] EnableXr threw: {e}");
        }
    }

    private void LogHeadPose()
    {
        var now = Time.realtimeSinceStartup;
        if (now < _nextPoseLog)
            return;
        _nextPoseLog = now + 10f;

        try
        {
            // InputTracking statics survived IL2CPP stripping in this build (confirmed via interop dump);
            // CommonUsages/TryGetFeatureValue<T> did not.
            var pos = InputTracking.GetLocalPosition(XRNode.CenterEye);
            var rot = InputTracking.GetLocalRotation(XRNode.CenterEye);

            if (!_poseSeen && (pos.sqrMagnitude > 1e-6f || rot != Quaternion.identity))
            {
                _poseSeen = true;
                Log?.LogInfo("[Spike] CHECKPOINT D DATA FLOWING: HMD pose is being tracked");
            }
            Log?.LogInfo($"[Spike] head pos={pos.ToString("F3")} rotEuler={rot.eulerAngles.ToString("F1")} | XRSettings.isDeviceActive={XRSettings.isDeviceActive} eye={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}");
        }
        catch (Exception e)
        {
            Log?.LogWarning($"[Spike] pose read failed: {e.Message}");
        }
    }
}
