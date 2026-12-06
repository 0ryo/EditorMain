using TMPro;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

// Shared shape outlines for candidate previews and editor selection. Does not mutate model data.
public sealed class ObjectCandidatePreview : MonoBehaviour
{
    PlacedObject target;
    Renderer[] renderers;
    Canvas outlineCanvas;
    Canvas labelCanvas;
    RawImage outline;
    TMP_Text label;
    RenderTexture mask;
    RenderTexture selectionTexture;
    bool selectionMode;
    readonly List<PlacedObject> selection = new();
    readonly List<Renderer[]> selectionRenderers = new();
    Material maskMaterial;
    Material outlineMaterial;
    CommandBuffer commands;
    readonly Dictionary<SkinnedMeshRenderer, Mesh> bakedMeshes = new();
    MaterialPropertyBlock properties;
    float clearedAt;
    string measuredLabel;
    float measuredWidth = -1;
    // Emphasis (target list hover): pulsing fill, thick line, a frame around the part on screen and its name beside it,
    // or an arrow at the edge of the 3D view when the part is outside it.
    bool emphasized;
    RectTransform marker, markerTag, offscreen;
    TMP_Text markerText, offscreenText;

    void Awake() { properties = new MaterialPropertyBlock(); }

    void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += BeforeCamera;
        Camera.onPreRender += BeforeBuiltinCamera;
    }

    void BeforeCamera(ScriptableRenderContext context, Camera camera) { RenderOutline(camera); }
    void BeforeBuiltinCamera(Camera camera) { if (GraphicsSettings.currentRenderPipeline == null) RenderOutline(camera); }

    public void Show(PlacedObject candidate, string fullName, TMP_FontAsset font)
    {
        selectionMode = false;
        emphasized = false;
        if (!outlineCanvas) Build(font);
        SetMarkerActive(false);
        outline.material = outlineMaterial;
        outlineCanvas.sortingOrder = -30000;
        if (outlineMaterial)
        {
            outlineMaterial.SetColor("_OutlineColor", new Color(1, 0.48f, 0.04f, 1));
            outlineMaterial.SetFloat("_Fill", 0);
            outlineMaterial.SetFloat("_Width", 2);
        }
        if (mask) outline.texture = mask;
        if (target != candidate)
        {
            target = candidate;
            renderers = target ? target.GetComponentsInChildren<Renderer>(true) : null;
        }
        label.text = fullName;
        labelCanvas.gameObject.SetActive(true);
        outlineCanvas.gameObject.SetActive(target != null);
    }

    // For a list row: the part must be found at a glance in the 3D view, however small, hidden or off screen.
    public void ShowEmphasized(PlacedObject candidate, string fullName, TMP_FontAsset font)
    {
        Show(candidate, fullName, font);
        emphasized = candidate != null;
        if (!emphasized) return;
        labelCanvas.gameObject.SetActive(false); // the name goes beside the part instead of the pointer
        EnsureMarker(font);
        markerText.text = fullName;
        offscreenText.font = markerText.font;
        if (outlineMaterial) outlineMaterial.SetFloat("_Width", 4);
    }

    // One shared pair of textures for the entire selection, not one per object.
    public void ShowSelection(IReadOnlyList<PlacedObject> selected)
    {
        if (selected.Count == 0) { Clear(); return; }
        if (!outlineCanvas) Build(TMP_Settings.defaultFontAsset);
        bool changed = !selectionMode || selection.Count != selected.Count;
        for (int i = 0; !changed && i < selected.Count; i++) changed = selection[i] != selected[i];
        selectionMode = true;
        emphasized = false;
        SetMarkerActive(false);
        if (outlineMaterial) { outlineMaterial.SetFloat("_Fill", 0); outlineMaterial.SetFloat("_Width", 2); }
        if (changed)
        {
            selection.Clear();
            selectionRenderers.Clear();
            foreach (var item in selected)
            {
                selection.Add(item);
                selectionRenderers.Add(item ? item.GetComponentsInChildren<Renderer>(true) : System.Array.Empty<Renderer>());
            }
        }
        target = selected[0];
        renderers = selectionRenderers[0];
        outlineCanvas.sortingOrder = -30001; // Orange candidate preview stays above the blue selection.
        outlineCanvas.gameObject.SetActive(true);
        labelCanvas.gameObject.SetActive(false);
        outline.material = null;
        if (outlineMaterial) outlineMaterial.SetColor("_OutlineColor", DesignTokens.Accent);
    }

    public void Clear()
    {
        if (target) clearedAt = Time.unscaledTime;
        target = null;
        renderers = null;
        emphasized = false;
        SetMarkerActive(false);
        selection.Clear();
        selectionRenderers.Clear();
        if (outlineCanvas) outlineCanvas.gameObject.SetActive(false);
        if (labelCanvas) labelCanvas.gameObject.SetActive(false);
    }

    void Build(TMP_FontAsset font)
    {
        outlineCanvas = MakeCanvas("Candidate outline", -30000);
        outline = new GameObject("Outline", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        outline.transform.SetParent(outlineCanvas.transform, false);
        outline.raycastTarget = false;
        var maskShader = Resources.Load<Shader>("ObjectHoverMask");
        var borderShader = Resources.Load<Shader>("ObjectHoverOutline");
        if (maskShader && borderShader)
        {
            maskMaterial = new Material(maskShader) { hideFlags = HideFlags.HideAndDontSave };
            outlineMaterial = new Material(borderShader) { hideFlags = HideFlags.HideAndDontSave };
            outline.material = outlineMaterial;
            commands = new CommandBuffer { name = "Object candidate silhouette" };
        }
        labelCanvas = MakeCanvas("Candidate full name", 32000);
        var panel = new GameObject("Full name", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(labelCanvas.transform, false);
        panel.GetComponent<Image>().color = new Color(0.08f, 0.08f, 0.08f, 0.97f);
        panel.GetComponent<Image>().raycastTarget = false;
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = new Vector2(0f, 1f);
        label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        label.transform.SetParent(panel.transform, false);
        label.font = font;
        label.fontSize = 18;
        label.richText = false;
        label.color = Color.white;
        label.textWrappingMode = TMPro.TextWrappingModes.Normal;
        label.raycastTarget = false;
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = new Vector2(12, 8);
        label.rectTransform.offsetMax = new Vector2(-12, -8);
    }

    void EnsureMarker(TMP_FontAsset font)
    {
        if (marker) return;
        var orange = new Color(1, 0.48f, 0.04f, 1);
        // Under the rest of the UI (same canvas as the outline), so it never covers the panels.
        marker = new GameObject("Candidate frame", typeof(RectTransform)).GetComponent<RectTransform>();
        marker.SetParent(outlineCanvas.transform, false);
        marker.anchorMin = marker.anchorMax = Vector2.zero;
        marker.pivot = Vector2.zero;
        for (int i = 0; i < 4; i++)
        {
            var bar = new GameObject("Edge", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            bar.SetParent(marker, false);
            bool horizontal = i < 2;
            float side = i % 2 == 0 ? 0 : 1;
            bar.anchorMin = horizontal ? new Vector2(0, side) : new Vector2(side, 0);
            bar.anchorMax = horizontal ? new Vector2(1, side) : new Vector2(side, 1);
            bar.pivot = horizontal ? new Vector2(0.5f, side) : new Vector2(side, 0.5f);
            bar.sizeDelta = horizontal ? new Vector2(0, 3) : new Vector2(3, 0);
            var image = bar.GetComponent<Image>();
            image.color = orange;
            image.raycastTarget = false;
        }
        markerTag = Tag("Candidate name", marker, font, out markerText);
        markerTag.anchorMin = markerTag.anchorMax = new Vector2(0, 1);
        markerTag.pivot = new Vector2(0, 0);
        markerTag.anchoredPosition = new Vector2(0, 4);
        offscreen = Tag("Candidate off screen", outlineCanvas.transform, font, out offscreenText);
        offscreen.anchorMin = offscreen.anchorMax = Vector2.zero;
        offscreen.pivot = new Vector2(0.5f, 0.5f);
        SetMarkerActive(false);
    }

    static RectTransform Tag(string name, Transform parent, TMP_FontAsset font, out TMP_Text text)
    {
        var rect = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        var image = rect.GetComponent<Image>();
        image.color = new Color(1, 0.48f, 0.04f, 1);
        image.raycastTarget = false;
        text = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        text.transform.SetParent(rect, false);
        text.font = font ? font : TMP_Settings.defaultFontAsset;
        text.fontSize = 15;
        text.fontStyle = FontStyles.Bold;
        text.color = Color.white;
        text.richText = false;
        text.raycastTarget = false;
        text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
        text.alignment = TextAlignmentOptions.Midline;
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.offsetMin = new Vector2(8, 2);
        text.rectTransform.offsetMax = new Vector2(-8, -2);
        return rect;
    }

    void SetMarkerActive(bool frame, bool away = false)
    {
        if (marker && marker.gameObject.activeSelf != frame) marker.gameObject.SetActive(frame);
        if (offscreen && offscreen.gameObject.activeSelf != away) offscreen.gameObject.SetActive(away);
    }

    // Screen rectangle of the part from its renderer bounds, in pixels of the overlay canvas.
    void UpdateMarker()
    {
        var camera = EditWorkspace.ResolveCamera();
        if (!emphasized || !target || !target.gameObject.activeInHierarchy || renderers == null || !camera) { SetMarkerActive(false); return; }
        if (outlineMaterial) outlineMaterial.SetFloat("_Fill", 0.22f + 0.14f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f)));
        Bounds bounds = default;
        bool found = false;
        foreach (var renderer in renderers)
        {
            if (!renderer || !renderer.gameObject.activeInHierarchy) continue;
            if (!found) bounds = renderer.bounds; else bounds.Encapsulate(renderer.bounds);
            found = true;
        }
        if (!found) { SetMarkerActive(false); return; }
        var view = camera.pixelRect;
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
        bool behind = false;
        for (int i = 0; i < 8; i++)
        {
            var corner = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            var point = camera.WorldToScreenPoint(corner);
            if (point.z <= camera.nearClipPlane) { behind = true; continue; }
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        var centerPoint = camera.WorldToScreenPoint(bounds.center);
        bool inView = !behind && max.x >= view.xMin && min.x <= view.xMax && max.y >= view.yMin && min.y <= view.yMax;
        if (!inView)
        {
            // Point from the middle of the 3D view towards the part (mirrored when it is behind the camera).
            Vector2 middle = view.center, direction = (Vector2)centerPoint - middle;
            if (centerPoint.z < 0) direction = -direction;
            if (direction.sqrMagnitude < 1) direction = Vector2.down;
            string arrow = Mathf.Abs(direction.x) > Mathf.Abs(direction.y) ? direction.x > 0 ? "→" : "←" : direction.y > 0 ? "↑" : "↓";
            offscreenText.text = arrow + " 画面の外にあります（「見る」で表示）";
            float width = offscreenText.GetPreferredValues(offscreenText.text).x + 16, height = 28;
            offscreen.sizeDelta = new Vector2(width, height);
            float scale = Mathf.Min((view.width * 0.5f - width * 0.5f - 12) / Mathf.Max(1, Mathf.Abs(direction.x)),
                (view.height * 0.5f - height * 0.5f - 12) / Mathf.Max(1, Mathf.Abs(direction.y)));
            offscreen.anchoredPosition = middle + direction * Mathf.Max(0, scale);
            SetMarkerActive(false, true);
            return;
        }
        // Small parts (a nut seen from afar) still get a frame large enough to notice.
        const float padding = 8, minimum = 36;
        min -= Vector2.one * padding; max += Vector2.one * padding;
        var size = max - min;
        if (size.x < minimum) { min.x -= (minimum - size.x) * 0.5f; size.x = minimum; }
        if (size.y < minimum) { min.y -= (minimum - size.y) * 0.5f; size.y = minimum; }
        marker.anchoredPosition = min;
        marker.sizeDelta = size;
        markerTag.sizeDelta = new Vector2(Mathf.Min(560, markerText.GetPreferredValues(markerText.text).x + 16), 26);
        // Keep the name inside the 3D view: below the frame when there is no room above it.
        float tagTop = min.y + size.y + 4 + 26;
        markerTag.anchorMin = markerTag.anchorMax = new Vector2(0, tagTop > view.yMax ? 0 : 1);
        markerTag.pivot = new Vector2(0, tagTop > view.yMax ? 1 : 0);
        markerTag.anchoredPosition = new Vector2(Mathf.Clamp(0, view.xMin - min.x, Mathf.Max(view.xMin - min.x, view.xMax - min.x - markerTag.sizeDelta.x)), tagTop > view.yMax ? -4 : 4);
        SetMarkerActive(true);
    }

    static Canvas MakeCanvas(string name, int order)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Canvas));
        go.hideFlags = HideFlags.DontSave;
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = order;
        return canvas;
    }

    void LateUpdate()
    {
        if (labelCanvas && labelCanvas.gameObject.activeSelf)
        {
            float width = Mathf.Min(760, Screen.width - 24);
            var panel = (RectTransform)label.transform.parent;
            if (measuredLabel != label.text || measuredWidth != width)
            {
                measuredLabel = label.text;
                measuredWidth = width;
                float fitted = Mathf.Min(width, label.GetPreferredValues(label.text).x + 24);
                panel.sizeDelta = new Vector2(fitted, label.GetPreferredValues(label.text, fitted - 24, 0).y + 16);
            }
            // Beside the pointer (the row being hovered), kept on screen; the top edge of the screen is outside the app in full screen.
            Vector2 pointer = EditInput.MousePosition, size = panel.sizeDelta;
            float x = Mathf.Clamp(pointer.x + 16, 12, Mathf.Max(12, Screen.width - size.x - 12));
            float y = pointer.y - 20;
            if (y - size.y < 12) y = pointer.y + size.y + 12;
            panel.anchoredPosition = new Vector2(x, Mathf.Min(y, Screen.height - 12));
        }
        if (emphasized || (marker && (marker.gameObject.activeSelf || offscreen.gameObject.activeSelf))) UpdateMarker();
        // Reuse the texture while the pointer crosses adjacent rows during scrolling.
        if (!target && Time.unscaledTime - clearedAt > 0.5f) ReleaseMask();
    }

    void RenderOutline(Camera camera)
    {
        if (!target || !target.gameObject.activeInHierarchy || !camera || commands == null || properties == null || renderers == null)
        { if (outline) outline.enabled = false; return; }
        if (camera != EditWorkspace.ResolveCamera()) return;
        outline.enabled = true;
        int widthPixels = Mathf.Max(1, camera.pixelWidth), heightPixels = Mathf.Max(1, camera.pixelHeight);
        if (!mask || mask.width != widthPixels || mask.height != heightPixels)
        {
            if (mask) { mask.Release(); Destroy(mask); }
            mask = new RenderTexture(widthPixels, heightPixels, 0, RenderTextureFormat.ARGB32)
            { name = "Candidate mask", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp };
            mask.Create();
            outline.texture = mask;
        }
        outline.rectTransform.anchorMin = camera.rect.min;
        outline.rectTransform.anchorMax = camera.rect.max;
        outline.rectTransform.offsetMin = outline.rectTransform.offsetMax = Vector2.zero;
        commands.Clear();
        var viewProjection = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;
        if (selectionMode)
        {
            if (!selectionTexture || selectionTexture.width != widthPixels || selectionTexture.height != heightPixels)
            {
                if (selectionTexture) { selectionTexture.Release(); Destroy(selectionTexture); }
                selectionTexture = new RenderTexture(widthPixels, heightPixels, 0, RenderTextureFormat.ARGB32)
                { name = "Selection silhouettes", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                selectionTexture.Create();
            }
            outline.texture = selectionTexture;
            commands.SetRenderTarget(selectionTexture);
            commands.ClearRenderTarget(false, true, Color.clear);
            for (int i = 0; i < selection.Count; i++)
            {
                if (!SelectionService.CanEdit(selection[i])) continue;
                DrawMask(selectionRenderers[i], viewProjection, widthPixels, heightPixels);
                // Composite each silhouette separately, so another selected object cannot hide it.
                commands.Blit(mask, selectionTexture, outlineMaterial);
            }
        }
        else DrawMask(renderers, viewProjection, widthPixels, heightPixels);
        var previousTarget = RenderTexture.active;
        try { Graphics.ExecuteCommandBuffer(commands); }
        finally { RenderTexture.active = previousTarget; }
    }

    void DrawMask(Renderer[] targets, Matrix4x4 viewProjection, int widthPixels, int heightPixels)
    {
        commands.SetRenderTarget(mask);
        commands.SetViewport(new Rect(0, 0, widthPixels, heightPixels));
        commands.ClearRenderTarget(false, true, Color.clear);
        foreach (var renderer in targets)
        {
            if (!renderer || !renderer.gameObject.activeInHierarchy) continue;
            if (selectionMode && !renderer.enabled) continue;
            Mesh mesh = null;
            if (renderer is SkinnedMeshRenderer skin)
            {
                if (!bakedMeshes.TryGetValue(skin, out mesh))
                {
                    mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    bakedMeshes.Add(skin, mesh);
                }
                skin.BakeMesh(mesh);
            }
            else if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter) mesh = filter.sharedMesh;
            }
            if (!mesh) continue;
            // Explicit matrices avoid SRP per-draw camera/object globals from another draw.
            properties.SetMatrix("_HoverMVP", viewProjection * renderer.localToWorldMatrix);
            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                commands.DrawMesh(mesh, Matrix4x4.identity, maskMaterial, submesh, 0, properties);
        }
    }

    void ReleaseMask()
    {
        if (outline) outline.texture = null;
        if (mask) { mask.Release(); Destroy(mask); mask = null; }
        if (selectionTexture) { selectionTexture.Release(); Destroy(selectionTexture); selectionTexture = null; }
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= BeforeCamera;
        Camera.onPreRender -= BeforeBuiltinCamera;
        Clear(); ReleaseMask();
    }
    void OnDestroy()
    {
        if (outlineCanvas) Destroy(outlineCanvas.gameObject);
        if (labelCanvas) Destroy(labelCanvas.gameObject);
        ReleaseMask();
        if (maskMaterial) Destroy(maskMaterial);
        if (outlineMaterial) Destroy(outlineMaterial);
        commands?.Release();
        foreach (var mesh in bakedMeshes.Values) if (mesh) Destroy(mesh);
    }
}
