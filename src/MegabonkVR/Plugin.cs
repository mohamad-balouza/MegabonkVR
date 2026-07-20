using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using MegabonkVR.Spike;
using MegabonkVR.Xr;
using UnityEngine;

namespace MegabonkVR;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BasePlugin
{
    public const string PluginGuid = "com.mohamad.megabonkvr";
    public const string PluginName = "MegabonkVR";
    public const string PluginVersion = "0.1.0";

    // Load() runs extremely early in engine lifetime; all engine/interop work is deferred
    // to VrSpikeBehaviour (first Update) — interop calls at Load-time hard-crashed the player.
    public override void Load()
    {
        var enabled = Config.Bind("General", "Enabled", true, "Master switch. When false the plugin does nothing.");
        var autoStart = Config.Bind("General", "AutoStartXR", true, "Initialize XR automatically a few seconds after boot. F9 always toggles.");
        var autoStartDelay = Config.Bind("General", "AutoStartDelaySeconds", 5f, "Delay before auto-initializing XR.");
        var runtimeJsonOverride = Config.Bind("General", "XrRuntimeJson", "",
            "Absolute path to an OpenXR runtime json (e.g. Virtual Desktop's virtualdesktop-openxr.json, SteamVR's steamxr_win64.json, or Unity's mock runtime for headless tests). Empty = system default.");
        var yawFollowSpeed = Config.Bind("Camera", "YawFollowSpeed", 8f,
            "How quickly the VR view follows the game camera's yaw. 0 = instant snap; higher = tighter follow, lower = lazier (more comfortable).");
        var panelDistance = Config.Bind("UI", "PanelDistance", 1.8f, "Distance (meters) of the floating HUD panel in front of you.");
        var panelWidth = Config.Bind("UI", "PanelWidth", 2.4f, "Width (meters) of the floating HUD panel.");
        var hideObjects = Config.Bind("UI", "HideObjects", "Particles_UI,ColorFilter,GoldFilter,WaterFilter,LowHpFilter",
            "Comma-separated GameObject names (under UI canvases) force-hidden in VR. Defaults: additive level-up burst particles that composite as opaque blobs, and fullscreen tint overlays that look like a grey card on the panel.");

        if (!enabled.Value)
        {
            Log.LogInfo("MegabonkVR disabled via config.");
            return;
        }

        OpenXrNative.RegisterResolver();

        VrSpikeBehaviour.Log = Log;
        VrSpikeBehaviour.Bootstrap = new OpenXrBootstrap(Log);
        VrSpikeBehaviour.AutoStart = autoStart.Value;
        VrSpikeBehaviour.AutoStartDelaySeconds = autoStartDelay.Value;
        VrSpikeBehaviour.RuntimeJsonOverride = runtimeJsonOverride.Value;

        CameraRig.VrCameraRig.Log = Log;
        CameraRig.VrCameraRig.YawFollowSpeed = yawFollowSpeed.Value;
        Ui.VrUiManager.Log = Log;
        Ui.VrUiManager.PanelDistance = panelDistance.Value;
        Ui.VrUiManager.PanelWidth = panelWidth.Value;
        Ui.VrUiManager.HideObjects = hideObjects.Value;

        ClassInjector.RegisterTypeInIl2Cpp<VrSpikeBehaviour>();
        ClassInjector.RegisterTypeInIl2Cpp<CameraRig.VrCameraRig>();
        ClassInjector.RegisterTypeInIl2Cpp<Ui.VrUiManager>();
        var go = new GameObject("MegabonkVR");
        Object.DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<VrSpikeBehaviour>();

        Log.LogInfo($"{PluginName} {PluginVersion} loaded (XR work deferred to first frame).");
    }
}
