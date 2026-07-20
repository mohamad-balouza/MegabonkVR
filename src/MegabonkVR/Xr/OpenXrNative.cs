using System;
using System.Runtime.InteropServices;

namespace MegabonkVR.Xr;

/// <summary>
/// P/Invoke surface of UnityOpenXR.dll (Unity OpenXR plugin 1.17.1 native side).
/// Mirrors OpenXRLoaderBase.cs / OpenXRFeatureInternal.cs / OpenXRRenderSettings.cs
/// from com.unity.xr.openxr. The DLL is already loaded into the process by the
/// engine's boot-time subsystem discovery; DllImport resolves to the loaded module.
/// </summary>
internal static class OpenXrNative
{
    private const string Lib = "UnityOpenXR";

    /// <summary>
    /// The engine only loads UnityOpenXR.dll when a subsystem instance is created, and
    /// Megabonk_Data\Plugins\x86_64 is not on the default DLL search path — so resolve
    /// our P/Invokes to the absolute path (idempotent with the engine's own LoadLibrary:
    /// same path → same module handle, ref-counted).
    /// </summary>
    internal static void RegisterResolver()
    {
        NativeLibrary.SetDllImportResolver(typeof(OpenXrNative).Assembly, (name, _, _) =>
        {
            if (name != Lib)
                return IntPtr.Zero;
            var gameRoot = System.IO.Path.GetDirectoryName(Environment.ProcessPath)!;
            var dll = System.IO.Path.Combine(gameRoot, "Megabonk_Data", "Plugins", "x86_64", "UnityOpenXR.dll");
            return NativeLibrary.Load(dll);
        });
    }

    internal enum NativeEvent
    {
        XrSetupConfigValues,
        XrSystemIdChanged,
        XrInstanceChanged,
        XrSessionChanged,
        XrBeginSession,
        XrSessionStateChanged,
        XrChangedSpaceApp,
        XrEndSession,
        XrDestroySession,
        XrDestroyInstance,
        XrIdle,
        XrReady,
        XrSynchronized,
        XrVisible,
        XrFocused,
        XrStopping,
        XrExiting,
        XrLossPending,
        XrInstanceLossPending,
        XrRestartRequested,
        XrRequestRestartLoop,
        XrRequestGetSystemLoop,
    }

    internal delegate void ReceiveNativeEventDelegate(NativeEvent e, ulong payload);

    [DllImport(Lib, EntryPoint = "main_LoadOpenXRLibrary")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool LoadOpenXRLibrary(byte[] loaderPath);

    [DllImport(Lib, EntryPoint = "main_UnloadOpenXRLibrary")]
    internal static extern void UnloadOpenXRLibrary();

    [DllImport(Lib, EntryPoint = "NativeConfig_SetCallbacks")]
    internal static extern void SetCallbacks(ReceiveNativeEventDelegate callback);

    [DllImport(Lib, EntryPoint = "NativeConfig_SetApplicationInfo", CharSet = CharSet.Ansi)]
    internal static extern void SetApplicationInfo(string applicationName, string applicationVersion, uint applicationVersionHash, string engineVersion);

    [DllImport(Lib, EntryPoint = "NativeConfig_SetRenderMode")]
    internal static extern void SetRenderMode(int renderMode); // 0 = MultiPass, 1 = SinglePassInstanced

    [DllImport(Lib, EntryPoint = "NativeConfig_GetRenderMode")]
    internal static extern int GetRenderMode();

    [DllImport(Lib, EntryPoint = "NativeConfig_GetProcAddressPtr")]
    internal static extern IntPtr GetProcAddressPtr([MarshalAs(UnmanagedType.I1)] bool loaderDefault);

    [DllImport(Lib, EntryPoint = "NativeConfig_SetProcAddressPtrAndLoadStage1")]
    internal static extern void SetProcAddressPtrAndLoadStage1(IntPtr func);

    [DllImport(Lib, EntryPoint = "session_SetSuccessfullyInitialized")]
    internal static extern void SetSuccessfullyInitialized([MarshalAs(UnmanagedType.I1)] bool value);

    [DllImport(Lib, EntryPoint = "session_InitializeSession")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool InitializeSession();

    [DllImport(Lib, EntryPoint = "session_CreateSessionIfNeeded")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CreateSessionIfNeeded();

    [DllImport(Lib, EntryPoint = "session_BeginSession")]
    internal static extern void BeginSession();

    [DllImport(Lib, EntryPoint = "session_EndSession")]
    internal static extern void EndSession();

    [DllImport(Lib, EntryPoint = "session_DestroySession")]
    internal static extern void DestroySession();

    [DllImport(Lib, EntryPoint = "session_RequestExitSession")]
    internal static extern void RequestExitSession();

    [DllImport(Lib, EntryPoint = "messagepump_PumpMessageLoop")]
    internal static extern void PumpMessageLoop();

    /// <summary>UTF-16 null-terminated bytes, as the native side expects wchar_t* on Windows.</summary>
    internal static byte[] ToWchar(string s) => System.Text.Encoding.Unicode.GetBytes(s + '\0');
}
