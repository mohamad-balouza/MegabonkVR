using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace MegabonkVR.Ui;

/// <summary>
/// HUD/menu reprojection for VR (IL2CPP class-injected; lives on the rig GameObject).
///
/// Screen-space overlay canvases render straight to the desktop backbuffer and never reach
/// the XR eye textures. Fix (UUVR "canvas redirect" pattern):
///  1. Every screen-space root canvas is redirected to ScreenSpaceCamera targeting a hidden
///     capture camera that renders only a dedicated "UI capture" layer into a screen-sized RT.
///  2. A world-space canvas with a RawImage (guaranteed-present UI/Default shader) shows that
///     RT on a panel parented to the VR rig, on its own "panel" layer.
///  3. The VR camera sees the panel layer but not the capture layer; the game camera is
///     excluded from the panel layer so the desktop mirror stays untouched.
/// Mouse input on menus keeps working: redirected canvases raycast through the capture camera,
/// whose RT matches the screen resolution 1:1.
/// </summary>
public class VrUiManager : MonoBehaviour
{
    internal static ManualLogSource? Log;
    internal static float PanelDistance = 1.8f;
    internal static float PanelWidth = 2.4f;

    /// <summary>
    /// UI objects (by GameObject name, under redirected canvases) force-hidden while VR is on.
    /// Defaults, identified via F11 dumps on this game:
    ///  - Particles_UI: level-up burst/confetti using additive "BasicGlowUI" shaders — additive
    ///    blending saturates the capture RT's alpha and composites as opaque blobs over the cards.
    ///  - *Filter: fullscreen screen-tint overlays (menu dim, gold rush, water, low HP) that
    ///    read as a floating grey card on the panel instead of dimming the world.
    /// </summary>
    internal static string HideObjects = "Particles_UI,ColorFilter,GoldFilter,WaterFilter,LowHpFilter";

    private const float ScanInterval = 1.0f;

    private int _captureLayer = 31;
    private int _panelLayer = 30;

    private Camera? _captureCam;
    private GameObject? _captureCamGo;
    private RenderTexture? _rt;
    private GameObject? _panelGo;
    private float _nextScan;
    private bool _setupDone;
    private bool _loggedError;

    private sealed record CanvasState(Canvas Canvas, RenderMode OrigMode, Camera? OrigCam, float OrigPlaneDistance, int OrigLayer);
    private readonly Dictionary<int, CanvasState> _redirected = new();

    private HashSet<string> _hideNames = new(StringComparer.Ordinal);
    private readonly List<GameObject> _hideTargets = new();
    private readonly List<GameObject> _weDisabled = new();
    private readonly HashSet<int> _weDisabledIds = new();

    public VrUiManager(IntPtr ptr) : base(ptr) { }

    /// <summary>Layer bits for camera culling (0 until Setup ran): the VR camera must render
    /// the panel bit and must not render the capture bit; the game camera must not render
    /// the panel bit. Consumed by VrCameraRig each frame.</summary>
    internal static int PanelBit;
    internal static int CaptureBit;

    private void LateUpdate()
    {
        try
        {
            if (!_setupDone)
            {
                _setupDone = true;
                Setup();
            }

            if (Time.realtimeSinceStartup >= _nextScan)
            {
                _nextScan = Time.realtimeSinceStartup + ScanInterval;
                ScanAndRedirectCanvases();
                CollectHideTargets();
            }

            EnforceHideList();

            if (Input.GetKeyDown(KeyCode.F11))
                DumpDiagnostics();
        }
        catch (Exception e)
        {
            if (!_loggedError)
            {
                _loggedError = true;
                Log?.LogError($"[UI] update failed (logged once): {e}");
            }
        }
    }

    /// <summary>
    /// F11: snapshot of everything on the redirected canvases that can cause sorting/overlay
    /// artifacts — nested canvases (sorting overrides), particle systems (z + sorting), and
    /// large translucent graphics (fullscreen dims/fades). Bounded output; read from LogOutput.log.
    /// </summary>
    private void DumpDiagnostics()
    {
        Log?.LogInfo("[UIDUMP] ===== F11 UI diagnostic snapshot =====");
        var lines = 0;
        foreach (var state in _redirected.Values)
        {
            var canvas = state.Canvas;
            if (canvas == null || canvas.gameObject == null || !canvas.gameObject.activeInHierarchy)
                continue;

            Log?.LogInfo($"[UIDUMP] ROOT '{canvas.name}' mode={canvas.renderMode} plane={canvas.planeDistance:F1} sortOrder={canvas.sortingOrder} canvasRect={canvas.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>()).TryCast<RectTransform>()!.rect.size.ToString("F0")}");
            var canvasArea = canvas.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>()).TryCast<RectTransform>()!.rect.size;

            var stack = new Stack<Transform>();
            stack.Push(canvas.transform);
            while (stack.Count > 0 && lines < 220)
            {
                var t = stack.Pop();
                for (var i = 0; i < t.childCount; i++)
                    stack.Push(t.GetChild(i));

                var go = t.gameObject;
                if (!go.activeInHierarchy)
                    continue;

                var nested = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<Canvas>())?.TryCast<Canvas>();
                if (nested != null && nested.GetInstanceID() != canvas.GetInstanceID())
                {
                    Log?.LogInfo($"[UIDUMP]  CANVAS {Path(t)} overrideSorting={nested.overrideSorting} sortOrder={nested.sortingOrder}");
                    lines++;
                }

                var ps = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<ParticleSystem>());
                if (ps != null)
                {
                    var renderer = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<Renderer>())?.TryCast<Renderer>();
                    Log?.LogInfo($"[UIDUMP]  PARTICLES {Path(t)} localZ={t.localPosition.z:F1} sortLayer={renderer?.sortingLayerName} sortOrder={renderer?.sortingOrder} mat={renderer?.sharedMaterial?.shader?.name}");
                    lines++;
                    continue;
                }

                var graphic = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<UnityEngine.UI.Graphic>())?.TryCast<UnityEngine.UI.Graphic>();
                if (graphic != null)
                {
                    var rect = graphic.rectTransform.rect;
                    var large = rect.width >= canvasArea.x * 0.7f && rect.height >= canvasArea.y * 0.7f;
                    var translucent = graphic.color.a > 0.01f && graphic.color.a < 0.99f;
                    if (large && (translucent || graphic.color.a >= 0.99f && (graphic.color.r + graphic.color.g + graphic.color.b) < 1.5f))
                    {
                        Log?.LogInfo($"[UIDUMP]  BIGGRAPHIC {Path(t)} type={graphic.GetIl2CppType().Name} color={graphic.color.ToString("F2")} rect={rect.size.ToString("F0")} localZ={t.localPosition.z:F1} siblingIdx={t.GetSiblingIndex()}");
                        lines++;
                    }
                }
            }
        }
        Log?.LogInfo($"[UIDUMP] ===== end snapshot ({lines} lines) =====");
    }

    private static string Path(Transform t)
    {
        var s = t.name;
        var depth = 0;
        while (t.parent != null && depth++ < 6)
        {
            t = t.parent;
            s = t.name + "/" + s;
        }
        return s;
    }

    private void Setup()
    {
        PickLayers();

        _rt = new RenderTexture(Screen.width, Screen.height, 24, RenderTextureFormat.ARGB32);
        _rt.Create();

        _captureCamGo = new GameObject("MegabonkVR UI Capture Camera");
        UnityEngine.Object.DontDestroyOnLoad(_captureCamGo);
        _captureCamGo.transform.position = new Vector3(0f, -3000f, 0f);
        _captureCam = _captureCamGo.AddComponent<Camera>();
        _captureCam.clearFlags = CameraClearFlags.SolidColor;
        _captureCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        _captureCam.cullingMask = 1 << _captureLayer;
        _captureCam.targetTexture = _rt;
        // Orthographic at half the screen height ⇒ redirected canvases keep scaleFactor 1,
        // i.e. exactly the world-units-per-pixel of their original Overlay mode. Without this,
        // Coffee.UIParticle effects (upgrade-reveal glows etc.) simulate in world units and
        // render ~100x oversized on top of the UI.
        _captureCam.orthographic = true;
        _captureCam.orthographicSize = Screen.height / 2f;
        _captureCam.nearClipPlane = 0.1f;
        _captureCam.farClipPlane = 200f;
        _captureCam.depth = 100f;

        // World-space panel showing the captured UI, parented to the rig (this GameObject).
        _panelGo = new GameObject("MegabonkVR UI Panel");
        _panelGo.layer = _panelLayer;
        _panelGo.transform.SetParent(transform, false);
        _panelGo.transform.localPosition = new Vector3(0f, 0f, PanelDistance);
        _panelGo.transform.localRotation = Quaternion.identity;

        var canvas = _panelGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rectTransform = canvas.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>()).TryCast<RectTransform>()!;
        var panelHeight = PanelWidth * Screen.height / Screen.width;
        rectTransform.sizeDelta = new Vector2(PanelWidth, panelHeight);

        var imageGo = new GameObject("MegabonkVR UI Image");
        imageGo.layer = _panelLayer;
        imageGo.transform.SetParent(_panelGo.transform, false);
        var image = imageGo.AddComponent<RawImage>();
        image.texture = _rt;
        var imageRect = image.rectTransform;
        imageRect.anchorMin = Vector2.zero;
        imageRect.anchorMax = Vector2.one;
        imageRect.offsetMin = Vector2.zero;
        imageRect.offsetMax = Vector2.zero;

        PanelBit = 1 << _panelLayer;
        CaptureBit = 1 << _captureLayer;

        Log?.LogInfo($"[UI] set up: RT {_rt.width}x{_rt.height}, capture layer {_captureLayer}, panel layer {_panelLayer}, panel {PanelWidth:F2}x{panelHeight:F2}m at {PanelDistance:F2}m");
    }

    /// <summary>Prefer unnamed (unused) layers from the top so we don't collide with game physics/culling layers.</summary>
    private void PickLayers()
    {
        var picked = new List<int>();
        for (var i = 31; i >= 8 && picked.Count < 2; i--)
        {
            if (string.IsNullOrEmpty(LayerMask.LayerToName(i)))
                picked.Add(i);
        }
        if (picked.Count >= 2)
        {
            _captureLayer = picked[0];
            _panelLayer = picked[1];
        }
        else
        {
            Log?.LogWarning("[UI] fewer than two unnamed layers available, using 31/30 anyway");
        }
    }

    private void ScanAndRedirectCanvases()
    {
        var found = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<Canvas>());
        foreach (var obj in found)
        {
            var canvas = obj.TryCast<Canvas>();
            if (canvas == null || !canvas.isRootCanvas)
                continue;
            if (_panelGo != null && canvas.gameObject == _panelGo)
                continue;

            var id = canvas.GetInstanceID();
            if (_redirected.ContainsKey(id))
            {
                // Keep late-spawned children (damage numbers, tooltips) on the capture layer.
                SetLayerRecursive(canvas.transform, _captureLayer);
                continue;
            }

            if (canvas.renderMode != RenderMode.ScreenSpaceOverlay && canvas.renderMode != RenderMode.ScreenSpaceCamera)
                continue;

            var origMode = canvas.renderMode;
            var origPlane = canvas.planeDistance;
            _redirected[id] = new CanvasState(canvas, origMode, canvas.worldCamera, origPlane, canvas.gameObject.layer);
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _captureCam;
            // A canvas that was already camera-space has children laid out in 3D around its
            // plane (tilted panels, particle bursts at z offsets); changing planeDistance
            // re-sorts them against the plane. Keep it. Overlay canvases get a mid-frustum plane.
            canvas.planeDistance = origMode == RenderMode.ScreenSpaceCamera ? origPlane : 100f;
            SetLayerRecursive(canvas.transform, _captureLayer);
            Log?.LogInfo($"[UI] redirected canvas '{canvas.name}' (was {origMode}, planeDistance {origPlane:F1} -> {canvas.planeDistance:F1})");
        }
    }

    /// <summary>Re-locate hide-list objects under the redirected canvases (names change per scene).</summary>
    private void CollectHideTargets()
    {
        if (_hideNames.Count == 0)
        {
            foreach (var name in HideObjects.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                _hideNames.Add(name);
            if (_hideNames.Count == 0)
                return;
        }

        _hideTargets.RemoveAll(go => go == null);
        foreach (var state in _redirected.Values)
        {
            var canvas = state.Canvas;
            if (canvas == null || canvas.gameObject == null)
                continue;

            var stack = new Stack<Transform>();
            stack.Push(canvas.transform);
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                if (_hideNames.Contains(t.name))
                {
                    if (!_hideTargets.Contains(t.gameObject))
                        _hideTargets.Add(t.gameObject);
                    continue; // no need to descend into a subtree we hide whole
                }
                for (var i = 0; i < t.childCount; i++)
                    stack.Push(t.GetChild(i));
            }
        }
    }

    /// <summary>Per-frame so a game-side re-activation never survives to render.</summary>
    private void EnforceHideList()
    {
        foreach (var go in _hideTargets)
        {
            if (go == null || !go.activeSelf)
                continue;
            go.SetActive(false);
            if (_weDisabledIds.Add(go.GetInstanceID()))
            {
                _weDisabled.Add(go);
                Log?.LogInfo($"[UI] hid '{go.name}' (VR hide list)");
            }
        }
    }

    private void SetLayerRecursive(Transform t, int layer)
    {
        if (t.gameObject.layer != layer)
            t.gameObject.layer = layer;
        for (var i = 0; i < t.childCount; i++)
            SetLayerRecursive(t.GetChild(i), layer);
    }

    internal void Teardown()
    {
        foreach (var go in _weDisabled)
        {
            try { if (go != null) go.SetActive(true); }
            catch { /* destroyed */ }
        }
        _weDisabled.Clear();
        _weDisabledIds.Clear();
        _hideTargets.Clear();

        foreach (var state in _redirected.Values)
        {
            try
            {
                if (state.Canvas == null)
                    continue;
                state.Canvas.renderMode = state.OrigMode;
                state.Canvas.worldCamera = state.OrigCam;
                state.Canvas.planeDistance = state.OrigPlaneDistance;
                SetLayerRecursive(state.Canvas.transform, state.OrigLayer);
            }
            catch { /* canvas may be destroyed */ }
        }
        _redirected.Clear();

        if (_captureCamGo != null) Destroy(_captureCamGo);
        if (_panelGo != null) Destroy(_panelGo);
        if (_rt != null) { _rt.Release(); _rt = null; }
        _captureCamGo = null;
        _captureCam = null;
        _panelGo = null;
        PanelBit = 0;
        CaptureBit = 0;
        Log?.LogInfo("[UI] torn down.");
    }
}
