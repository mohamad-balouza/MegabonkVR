using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Logging;
using Microsoft.Win32;

namespace MegabonkVR.Xr;

/// <summary>
/// Picks which OpenXR runtime the loader will connect to, by setting XR_RUNTIME_JSON
/// before xrCreateInstance. Same approach as LCVR's runtime enumeration.
/// </summary>
internal static class XrRuntimeSelector
{
    internal record Candidate(string Name, string JsonPath);

    private static readonly (string Name, string Path)[] KnownRuntimes =
    {
        ("VDXR (Virtual Desktop)", @"C:\Program Files\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json"),
        ("VDXR (Virtual Desktop, x86)", @"C:\Program Files (x86)\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json"),
        ("SteamVR", @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json"),
        ("Oculus", @"C:\Program Files\Oculus\Support\oculus-runtime\oculus_openxr_64.json"),
    };

    /// <summary>
    /// Decide the runtime. Priority: explicit config override path > system default (registry)
    /// > first known runtime found on disk. Returns the human-readable choice for logging.
    /// </summary>
    internal static string Apply(ManualLogSource log, string configOverride)
    {
        var candidates = Enumerate(log);

        if (!string.IsNullOrWhiteSpace(configOverride))
        {
            if (File.Exists(configOverride))
            {
                Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", configOverride);
                return $"config override: {configOverride}";
            }
            log.LogWarning($"Configured runtime json does not exist, ignoring: {configOverride}");
        }

        var systemDefault = GetSystemDefaultRuntime();
        if (systemDefault != null && File.Exists(systemDefault))
        {
            // Leave env untouched — the loader will use the registry default on its own.
            return $"system default: {systemDefault}";
        }

        foreach (var c in candidates)
        {
            Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", c.JsonPath);
            return $"fallback to {c.Name}: {c.JsonPath}";
        }

        return "NONE FOUND — OpenXR session creation will fail (is Virtual Desktop / SteamVR installed?)";
    }

    private static List<Candidate> Enumerate(ManualLogSource log)
    {
        var found = new List<Candidate>();
        foreach (var (name, path) in KnownRuntimes)
        {
            if (File.Exists(path))
            {
                found.Add(new Candidate(name, path));
                log.LogInfo($"  runtime available: {name} ({path})");
            }
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes");
            if (key != null)
            {
                foreach (var valueName in key.GetValueNames())
                {
                    if (File.Exists(valueName) && found.FindIndex(c => string.Equals(c.JsonPath, valueName, StringComparison.OrdinalIgnoreCase)) < 0)
                    {
                        found.Add(new Candidate(Path.GetFileNameWithoutExtension(valueName), valueName));
                        log.LogInfo($"  runtime available (registry): {valueName}");
                    }
                }
            }
        }
        catch (Exception e)
        {
            log.LogWarning($"Could not read AvailableRuntimes registry: {e.Message}");
        }

        return found;
    }

    private static string? GetSystemDefaultRuntime()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1");
            return key?.GetValue("ActiveRuntime") as string;
        }
        catch
        {
            return null;
        }
    }
}
