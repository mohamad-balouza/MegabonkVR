using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.XR;

namespace MegabonkVR.Xr;

/// <summary>
/// Hand-rolled replacement for OpenXRLoaderBase.Initialize()/Start() (com.unity.xr.openxr 1.17.1),
/// driving UnityOpenXR.dll directly instead of going through XR Management + ScriptableObjects.
/// Feature-less: no OpenXRFeature chain, no input action layouts — just display + input subsystems.
///
/// Sequence (mirrors OpenXRLoaderBase.InitializeInternal / StartInternal):
///   Initialize: SetSuccessfullyInitialized(false) → LoadOpenXRLibrary → proc-addr hook (pass-through)
///               → InitializeSession → SetCallbacks → SetRenderMode(MultiPass) → SetApplicationInfo
///               → create display+input subsystems from boot-registered descriptors
///   Start:      CreateSessionIfNeeded → (wait XrReady via pump) → display.Start → BeginSession → input.Start
/// </summary>
internal class OpenXrBootstrap
{
    internal enum State { Uninitialized, Initialized, WaitingForReady, Started, Failed }

    internal State CurrentState { get; private set; } = State.Uninitialized;
    internal XRDisplaySubsystem? Display { get; private set; }
    internal XRInputSubsystem? Input { get; private set; }

    private readonly ManualLogSource _log;
    private OpenXrNative.NativeEvent _lastEvent;

    // Rooted so the native → managed callback thunk never gets GC'd.
    private static OpenXrNative.ReceiveNativeEventDelegate? s_callback;
    private static OpenXrBootstrap? s_instance;

    internal OpenXrBootstrap(ManualLogSource log) => _log = log;

    internal bool Initialize()
    {
        if (CurrentState != State.Uninitialized && CurrentState != State.Failed)
            return true;

        s_instance = this;

        try
        {
            OpenXrNative.SetSuccessfullyInitialized(false);

            var loaderPath = Path.Combine(Application.dataPath, "Plugins", "x86_64", "openxr_loader.dll");
            _log.LogInfo($"[XR] Loading OpenXR loader: {loaderPath}");
            if (!OpenXrNative.LoadOpenXRLibrary(OpenXrNative.ToWchar(loaderPath)))
            {
                // Native side may prefer the bare library name (it appends .dll / searches itself).
                _log.LogWarning("[XR] Absolute-path load failed, retrying with bare name 'openxr_loader'");
                if (!OpenXrNative.LoadOpenXRLibrary(OpenXrNative.ToWchar("openxr_loader")))
                {
                    Fail("main_LoadOpenXRLibrary failed — openxr_loader.dll not loadable");
                    return false;
                }
            }

            // Feature hook chain with zero features = pass-through, but LoadStage1 is mandatory.
            var procAddr = OpenXrNative.GetProcAddressPtr(true);
            OpenXrNative.SetProcAddressPtrAndLoadStage1(procAddr);

            if (!OpenXrNative.InitializeSession())
            {
                Fail("session_InitializeSession failed — no OpenXR runtime reachable? (check XR_RUNTIME_JSON / Virtual Desktop / SteamVR)");
                return false;
            }

            s_callback = ReceiveNativeEvent;
            OpenXrNative.SetCallbacks(s_callback);

            OpenXrNative.SetRenderMode(0); // MultiPass — this build has no stereo-instanced shader variants
            _log.LogInfo($"[XR] Render mode set, native reports: {(OpenXrNative.GetRenderMode() == 0 ? "MultiPass" : "SinglePassInstanced")}");

            SetApplicationInfo();

            if (!CreateSubsystems())
                return false;

            _log.LogInfo("[XR] CHECKPOINT B PASSED: loader initialized (session created, subsystems exist)");
            CurrentState = State.Initialized;
            return true;
        }
        catch (Exception e)
        {
            Fail($"Initialize threw: {e}");
            return false;
        }
    }

    internal bool Start()
    {
        if (CurrentState == State.Started || CurrentState == State.WaitingForReady)
            return true;
        if (CurrentState != State.Initialized)
            return false;

        if (!OpenXrNative.CreateSessionIfNeeded())
        {
            Fail("session_CreateSessionIfNeeded failed");
            return false;
        }

        // If the runtime is already ready, start now; otherwise the XrReady native event
        // (delivered via PumpMessageLoop) completes startup asynchronously.
        if (_lastEvent == OpenXrNative.NativeEvent.XrReady)
        {
            StartSubsystems();
        }
        else
        {
            CurrentState = State.WaitingForReady;
            _log.LogInfo("[XR] Session created, waiting for XrReady...");
        }
        return true;
    }

    /// <summary>Call once per frame while active (replaces Application.onBeforeRender hook).</summary>
    internal void Pump()
    {
        if (CurrentState is State.Initialized or State.WaitingForReady or State.Started)
            OpenXrNative.PumpMessageLoop();
    }

    internal void Shutdown()
    {
        try
        {
            OpenXrNative.RequestExitSession();
            OpenXrNative.PumpMessageLoop();

            if (Display != null && Display.running) Display.Stop();
            if (Input != null && Input.running) Input.Stop();
            OpenXrNative.EndSession();

            Display?.Destroy();
            Input?.Destroy();
            Display = null;
            Input = null;

            OpenXrNative.DestroySession();
            OpenXrNative.PumpMessageLoop();
            OpenXrNative.UnloadOpenXRLibrary();
        }
        catch (Exception e)
        {
            _log.LogWarning($"[XR] Shutdown exception (continuing): {e.Message}");
        }
        finally
        {
            CurrentState = State.Uninitialized;
            _lastEvent = default;
        }
        _log.LogInfo("[XR] Shut down.");
    }

    private void StartSubsystems()
    {
        // Order matters: display first so input can access the session (per OpenXRLoaderBase).
        Display!.Start();
        if (!Display.running)
        {
            Fail("XRDisplaySubsystem.Start() did not result in running == true");
            return;
        }

        OpenXrNative.BeginSession();

        if (Input != null && !Input.running)
            Input.Start();

        _log.LogInfo($"[XR] CHECKPOINT C PASSED: display running={Display.running}, input running={Input?.running}");
        CurrentState = State.Started;
    }

    private bool CreateSubsystems()
    {
        Display = SubsystemDescriptors.Create<XRDisplaySubsystem>(_log, "OpenXR Display");
        if (Display == null)
        {
            Fail("Could not create 'OpenXR Display' subsystem (descriptor missing or Create() returned null)");
            return false;
        }

        Input = SubsystemDescriptors.Create<XRInputSubsystem>(_log, "OpenXR Input");
        if (Input == null)
            _log.LogWarning("[XR] 'OpenXR Input' subsystem not created — stereo can still work, head tracking may not");

        return true;
    }

    private static void SetApplicationInfo()
    {
        using var md5 = MD5.Create();
        var data = md5.ComputeHash(Encoding.UTF8.GetBytes(Application.version));
        if (BitConverter.IsLittleEndian)
            Array.Reverse(data);
        var hash = BitConverter.ToUInt32(data, 0);
        OpenXrNative.SetApplicationInfo(Application.productName, Application.version, hash, Application.unityVersion);
    }

    private void Fail(string why)
    {
        _log.LogError($"[XR] FAILED: {why}");
        CurrentState = State.Failed;
    }

    private static void ReceiveNativeEvent(OpenXrNative.NativeEvent e, ulong payload)
    {
        var self = s_instance;
        if (self == null)
            return;

        self._lastEvent = e;
        self._log.LogInfo($"[XR] native event: {e}");

        switch (e)
        {
            case OpenXrNative.NativeEvent.XrReady:
                if (self.CurrentState == State.WaitingForReady)
                    self.StartSubsystems();
                break;
            case OpenXrNative.NativeEvent.XrStopping:
                if (self.Display is { running: true }) self.Display.Stop();
                if (self.Input is { running: true }) self.Input.Stop();
                OpenXrNative.EndSession();
                break;
        }
    }
}
