using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.SubsystemsImplementation;

namespace MegabonkVR.Xr;

/// <summary>
/// Access to the engine's boot-registered subsystem descriptors through IL2CPP interop.
///
/// Interop minefield notes (learned the hard way on this build):
///  - SubsystemManager.GetSubsystemDescriptors&lt;T&gt; wrappers throw VerificationException
///    (Il2CppInterop generic-constraint codegen bug with interface-constrained TQueryType).
///  - SubsystemManager.GetAllSubsystemDescriptors(List&lt;ISubsystemDescriptor&gt;) crashes the
///    player natively.
/// So instead we read SubsystemDescriptorStore.s_IntegratedDescriptors (plain static field,
/// populated by the engine's boot-time manifest scan) and create subsystems through the
/// non-generic native bindings — the same calls Unity's own ISubsystemDescriptor.Create() makes.
/// </summary>
internal static class SubsystemDescriptors
{
    internal record Entry(string Id, IntegratedSubsystemDescriptor Descriptor);

    private static bool s_classInitDone;

    /// <summary>
    /// s_IntegratedDescriptors is filled by native code calling InitializeManagedDescriptor,
    /// which only happens once SubsystemManager's static constructor has run
    /// (cctor → native StaticConstructScriptingClassMap → per-descriptor managed wrapper).
    /// Force that class init explicitly — nothing in this game ever touches SubsystemManager.
    /// </summary>
    private static void EnsureClassInit(ManualLogSource log)
    {
        if (s_classInitDone)
            return;
        s_classInitDone = true;
        var klass = Il2CppInterop.Runtime.IL2CPP.GetIl2CppClass("UnityEngine.SubsystemsModule.dll", "UnityEngine", "SubsystemManager");
        log.LogInfo($"[XR] forcing SubsystemManager il2cpp class init (klass=0x{klass.ToInt64():X})");
        Il2CppInterop.Runtime.IL2CPP.il2cpp_runtime_class_init(klass);
    }

    /// <summary>Enumerate registered integrated subsystem descriptors (checkpoint A diagnostic).</summary>
    internal static List<Entry> All(ManualLogSource log)
    {
        var result = new List<Entry>();
        try
        {
            EnsureClassInit(log);
            var store = SubsystemDescriptorStore.s_IntegratedDescriptors;
            if (store == null)
            {
                log.LogWarning("[XR] SubsystemDescriptorStore.s_IntegratedDescriptors is null");
                return result;
            }

            for (var i = 0; i < store.Count; i++)
            {
                var d = store[i];
                if (d != null)
                    result.Add(new Entry(d.id, d));
            }
        }
        catch (Exception e)
        {
            log.LogError($"[XR] descriptor store read failed: {e}");
        }
        return result;
    }

    internal static TSubsystem? Create<TSubsystem>(ManualLogSource log, string id)
        where TSubsystem : Il2CppObjectBase
    {
        foreach (var entry in All(log))
        {
            if (!string.Equals(entry.Id, id, StringComparison.Ordinal))
                continue;

            try
            {
                var descriptorPtr = entry.Descriptor.m_Ptr;
                log.LogInfo($"[XR] creating subsystem '{id}' (descriptor ptr 0x{descriptorPtr.ToInt64():X})...");
                var subsystemPtr = SubsystemDescriptorBindings.Create(descriptorPtr);
                if (subsystemPtr == IntPtr.Zero)
                {
                    log.LogError($"[XR] SubsystemDescriptorBindings.Create('{id}') returned null ptr");
                    return null;
                }

                var subsystem = SubsystemManager.GetIntegratedSubsystemByPtr(subsystemPtr);
                if (subsystem == null)
                {
                    log.LogError($"[XR] GetIntegratedSubsystemByPtr found no managed instance for '{id}'");
                    return null;
                }

                return subsystem.TryCast<TSubsystem>();
            }
            catch (Exception e)
            {
                log.LogError($"[XR] Create('{id}') failed: {e}");
                return null;
            }
        }
        log.LogWarning($"[XR] descriptor '{id}' not found");
        return null;
    }
}
