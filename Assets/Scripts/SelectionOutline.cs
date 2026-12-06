using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public class SelectionOutline : MonoBehaviour
{
    const float OutlineLineWidth = 0.012f;

    [SerializeField] Material lineMat;
    [SerializeField] float handlePickRadiusPixels = 18f;
    [SerializeField] float minScaleAxis = 0.1f;
    [SerializeField] bool enableDiagnostics = true;

    readonly List<LineRenderer> lines = new();
    readonly Vector3[] corners = new Vector3[8];
    bool scaleHandlesVisible;

    GameObject target;
    Camera cachedCamera;
    bool isScaling;
    bool scaleCursorActive;
    Vector3 dragStartScale;
    Vector3 dragStartPosition;
    Vector3 dragStartCenterWorld;
    float dragStartScreenDistance;
    int targetChangedFrame = -1;
    Material runtimeLineMaterial;
    Texture2D scaleCursorTexture;
    Bounds cachedLocalBounds;
    bool localBoundsDirty = true;
    bool outlineDirty = true;
    bool transformSnapshotValid;
    Vector3 lastWorldPosition;
    Quaternion lastWorldRotation;
    Vector3 lastWorldScale;

    void Update()
    {
        if (ObjectScreenPicker.Capturing) { EnsureLines(0); CancelScaleDrag(); SetScaleCursor(false); outlineDirty = true; return; }
        if (target == null)
        {
            EnsureLines(0);
            ResetScaleState();
            SetScaleCursor(false);
            transformSnapshotValid = false;
            return;
        }

        UpdateOutline();
        HandleScaleDrag();
        UpdateOutline();
        UpdateScaleCursor();
    }

    void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus) return;
        CancelScaleDrag();
        SetScaleCursor(false);
    }

    public void ShowFor(GameObject t)
    {
        if (target != t) targetChangedFrame = Time.frameCount;
        target = t;
        ResetScaleState();
        localBoundsDirty = true;
        outlineDirty = true;
        transformSnapshotValid = false;

        if (target == null)
        {
            EnsureLines(0);
            SetScaleCursor(false);
            return;
        }

        UpdateOutline(force: true);
    }

    public bool ShouldConsumeSelectionClick()
    {
        if (target == null || !IsScaleMode()) return false;
        if (!EditInput.LeftPressedThisFrame()) return false;
        if (PlacementController.IsScreenPositionOverBlockingUi(EditInput.MousePosition)) return false;

        var cam = ResolveCamera();
        if (cam == null) return false;

        UpdateOutline();
        return TryGetClosestCornerScreen(cam, EditInput.MousePosition, out _, out var distance) &&
               distance <= handlePickRadiusPixels;
    }

    public void ApplyAccessibilityTheme()
    {
        var color = DesignTokens.Accent;
        foreach (var line in lines)
        {
            if (line == null) continue;
            line.startColor = color;
            line.endColor = color;
        }
    }

    void HandleScaleDrag()
    {
        if (!Application.isFocused || EditWorkspace.IsTypingIntoInputField() ||
            PlacementController.IsScreenPositionOverBlockingUi(EditInput.MousePosition))
        {
            if (isScaling) CancelScaleDrag();
            return;
        }

        if (!IsScaleMode())
        {
            if (isScaling)
            {
                CommitScaleIfNeeded();
            }
            return;
        }

        if (!isScaling)
        {
            if (!EditInput.LeftPressedThisFrame()) return;
            if (PlacementController.IsScreenPositionOverBlockingUi(EditInput.MousePosition)) return;
            if (Time.frameCount == targetChangedFrame) return;
            TryBeginScaleDrag(EditInput.MousePosition);
            return;
        }

        if (!EditInput.LeftPressed())
        {
            CommitScaleIfNeeded();
            return;
        }

        ApplyScaleFromPointer(EditInput.MousePosition);
    }

    void CancelScaleDrag()
    {
        if (selectionGesture != null)
        {
            selectionGesture.Cancel();
        }
        else if (isScaling && target != null)
        {
            target.transform.localScale = dragStartScale;
            target.transform.position = dragStartPosition;
        }
        selectionGesture = null;
        isScaling = false;
        dragStartScale = Vector3.one;
        dragStartPosition = Vector3.zero;
        dragStartCenterWorld = Vector3.zero;
        dragStartScreenDistance = 0f;
        localBoundsDirty = true;
        outlineDirty = true;
        transformSnapshotValid = false;
    }

    void UpdateScaleCursor()
    {
        bool shouldShow = isScaling;
        if (!shouldShow && Application.isFocused && !EditWorkspace.IsTypingIntoInputField() && IsScaleMode() &&
            !PlacementController.IsScreenPositionOverBlockingUi(EditInput.MousePosition))
        {
            var cam = ResolveCamera();
            shouldShow = cam != null &&
                         TryGetClosestCornerScreen(cam, EditInput.MousePosition, out _, out var distance) &&
                         distance <= handlePickRadiusPixels;
        }

        SetScaleCursor(shouldShow);
    }

    SelectionTransformSession selectionGesture;

    void TryBeginScaleDrag(Vector2 pointer)
    {
        var cam = ResolveCamera();
        if (cam == null) return;

        if (!TryGetCenterScreen(cam, out var centerScreen)) return;
        if (!TryGetClosestCornerScreen(cam, pointer, out var nearestCorner, out var nearestDistance)) return;
        if (nearestDistance > handlePickRadiusPixels) return;

        dragStartScale = target.transform.localScale;
        dragStartPosition = target.transform.position;
        dragStartCenterWorld = target.transform.TransformPoint(GetTargetLocalBounds().center);
        dragStartScreenDistance = Vector2.Distance(centerScreen, pointer);
        if (dragStartScreenDistance <= 0.001f) dragStartScreenDistance = Vector2.Distance(centerScreen, nearestCorner);
        if (dragStartScreenDistance <= 0.001f) return;

        var selection = FindFirstObjectByType<SelectionService>();
        if (selection != null && selection.Current != null && selection.Current.gameObject == target)
            selectionGesture = new SelectionTransformSession(selection);
        isScaling = true;
        LogDebug($"Scale drag started. target={target.name}, pointer={pointer}");
    }

    void ApplyScaleFromPointer(Vector2 pointer)
    {
        var cam = ResolveCamera();
        if (cam == null) return;
        if (!TryGetCenterScreen(cam, out var centerScreen)) return;

        float currentDistance = Vector2.Distance(centerScreen, pointer);
        float ratio = currentDistance / dragStartScreenDistance;
        if (!float.IsFinite(ratio)) return;

        float minRatio = CalculateMinScaleRatio(dragStartScale, minScaleAxis);
        ratio = Mathf.Max(ratio, minRatio);

        var scaled = dragStartScale * ratio;
        target.transform.localScale = ClampScale(scaled, minScaleAxis);
        if (!TransformToolSettings.PivotsAtOrigin(target.transform))
        {
            Vector3 currentCenterWorld = target.transform.TransformPoint(GetTargetLocalBounds().center);
            target.transform.position += dragStartCenterWorld - currentCenterWorld;
        }
        selectionGesture?.Apply();
        outlineDirty = true;
    }

    void CommitScaleIfNeeded()
    {
        if (!isScaling)
        {
            ResetScaleState();
            return;
        }

        if (selectionGesture != null)
        {
            selectionGesture.Commit("Scale selection");
            selectionGesture = null;
            ResetScaleState();
            return;
        }

        var endScale = ClampScale(target.transform.localScale, minScaleAxis);
        target.transform.localScale = endScale;
        var endPosition = target.transform.position;

        bool scaleChanged = (endScale - dragStartScale).sqrMagnitude > 0.000001f;
        bool positionChanged = (endPosition - dragStartPosition).sqrMagnitude > 0.000001f;
        if (scaleChanged || positionChanged)
        {
            if (CommandService.I != null && CommandService.I.Stack != null)
            {
                var scaleCommand = new ScaleObjectCommand(target, dragStartScale, endScale);
                if (scaleChanged && positionChanged)
                {
                    CommandService.I.Stack.ExecuteTransaction(
                        "Scale around center",
                        new MoveObjectCommand(target, dragStartPosition, endPosition),
                        scaleCommand);
                }
                else if (positionChanged)
                {
                    CommandService.I.Stack.Execute(new MoveObjectCommand(target, dragStartPosition, endPosition));
                }
                else
                {
                    CommandService.I.Stack.Execute(scaleCommand);
                }
            }

            LogDebug($"Scale drag committed. target={target.name}, from={dragStartScale}, to={endScale}");
        }

        ResetScaleState();
    }

    void ResetScaleState()
    {
        selectionGesture?.Cancel();
        selectionGesture = null;
        isScaling = false;
        dragStartScale = Vector3.one;
        dragStartPosition = Vector3.zero;
        dragStartCenterWorld = Vector3.zero;
        dragStartScreenDistance = 0f;
    }

    void EnsureLines(int count)
    {
        while (lines.Count < count)
        {
            var go = new GameObject("OutlineLine");
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.material = GetRuntimeLineMaterial();
            lr.positionCount = 2;
            lr.useWorldSpace = true;
            lr.widthMultiplier = OutlineLineWidth;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.textureMode = LineTextureMode.Stretch;
            lr.sortingOrder = short.MaxValue;
            lr.startColor = DesignTokens.Accent;
            lr.endColor = DesignTokens.Accent;
            lines.Add(lr);
        }

        for (int i = 0; i < lines.Count; i++)
        {
            lines[i].gameObject.SetActive(i < count);
        }
    }

    void UpdateOutline(bool force = false)
    {
        if (target == null) return;
        bool showHandles = IsScaleMode();
        if (scaleHandlesVisible != showHandles) { scaleHandlesVisible = showHandles; force = true; }

        var targetTransform = target.transform;
        bool transformChanged = !transformSnapshotValid ||
                                targetTransform.position != lastWorldPosition ||
                                targetTransform.rotation != lastWorldRotation ||
                                targetTransform.lossyScale != lastWorldScale;
        if (!force && !outlineDirty && !transformChanged && !showHandles) return;

        var bounds = GetTargetLocalBounds();
        Vector3 min = bounds.min;
        Vector3 max = bounds.max;

        corners[0] = targetTransform.TransformPoint(new Vector3(min.x, min.y, min.z));
        corners[1] = targetTransform.TransformPoint(new Vector3(max.x, min.y, min.z));
        corners[2] = targetTransform.TransformPoint(new Vector3(max.x, min.y, max.z));
        corners[3] = targetTransform.TransformPoint(new Vector3(min.x, min.y, max.z));
        corners[4] = targetTransform.TransformPoint(new Vector3(min.x, max.y, min.z));
        corners[5] = targetTransform.TransformPoint(new Vector3(max.x, max.y, min.z));
        corners[6] = targetTransform.TransformPoint(new Vector3(max.x, max.y, max.z));
        corners[7] = targetTransform.TransformPoint(new Vector3(min.x, max.y, max.z));

        // The silhouette is drawn by SelectionHighlightSet. Keep only the existing
        // corner affordances for scaling; do not draw a rectangular selection cage.
        EnsureLines(showHandles ? 8 : 0);
        for (int i = 0; showHandles && i < 8; i++)
        {
            TransformGizmoUtility.SetScreenCircle(lines[i], ResolveCamera(), corners[i], 4f);
        }

        lastWorldPosition = targetTransform.position;
        lastWorldRotation = targetTransform.rotation;
        lastWorldScale = targetTransform.lossyScale;
        transformSnapshotValid = true;
        outlineDirty = false;
    }

    Bounds GetTargetLocalBounds()
    {
        if (!localBoundsDirty) return cachedLocalBounds;

        cachedLocalBounds = CalculateTargetLocalBounds();
        localBoundsDirty = false;
        return cachedLocalBounds;
    }

    Bounds CalculateTargetLocalBounds()
    {
        var bounds = new Bounds(Vector3.zero, Vector3.one * 0.5f);
        var renderers = target.GetComponentsInChildren<Renderer>(true);
        bool hasPoint = false;

        for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
        {
            var renderer = renderers[rendererIndex];
            var rendererBounds = renderer.localBounds;
            Vector3 min = rendererBounds.min;
            Vector3 max = rendererBounds.max;

            for (int cornerIndex = 0; cornerIndex < 8; cornerIndex++)
            {
                var rendererLocalPoint = new Vector3(
                    (cornerIndex & 1) == 0 ? min.x : max.x,
                    (cornerIndex & 2) == 0 ? min.y : max.y,
                    (cornerIndex & 4) == 0 ? min.z : max.z);
                Vector3 worldPoint = renderer.transform.TransformPoint(rendererLocalPoint);
                Vector3 targetLocalPoint = target.transform.InverseTransformPoint(worldPoint);

                if (!hasPoint)
                {
                    bounds = new Bounds(targetLocalPoint, Vector3.zero);
                    hasPoint = true;
                }
                else
                {
                    bounds.Encapsulate(targetLocalPoint);
                }
            }
        }

        return bounds;
    }

    bool TryGetCenterScreen(Camera cam, out Vector2 centerScreen)
    {
        centerScreen = default;
        if (target == null) return false;

        var centerWorld = TransformToolSettings.PivotsAtOrigin(target.transform)
            ? target.transform.position
            : target.transform.TransformPoint(GetTargetLocalBounds().center);
        var screen = cam.WorldToScreenPoint(centerWorld);
        if (screen.z <= 0f) return false;

        centerScreen = screen;
        return true;
    }

    bool TryGetClosestCornerScreen(Camera cam, Vector2 pointer, out Vector2 nearestCorner, out float nearestDistance)
    {
        nearestCorner = default;
        nearestDistance = float.MaxValue;
        bool found = false;

        for (int i = 0; i < corners.Length; i++)
        {
            var screen = cam.WorldToScreenPoint(corners[i]);
            if (screen.z <= 0f) continue;

            float distance = Vector2.Distance(pointer, screen);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestCorner = screen;
                found = true;
            }
        }

        return found;
    }

    Camera ResolveCamera()
    {
        if (cachedCamera != null) return cachedCamera;

        cachedCamera = Camera.main;
        if (cachedCamera == null)
        {
            cachedCamera = FindFirstObjectByType<Camera>();
        }
        return cachedCamera;
    }

    SelectionService selectionService;

    // Corner handles appear only where scaling is allowed (whole units, outside the step editor; SelectionService.TransformBlockReason).
    bool IsScaleMode()
    {
        if (EditModeService.I == null || EditModeService.I.Mode != EditMode.Scale) return false;
        if (selectionService == null) selectionService = FindFirstObjectByType<SelectionService>();
        return selectionService == null || selectionService.CanTransformSelection;
    }

    public Material GetRuntimeLineMaterial()
    {
        if (runtimeLineMaterial != null) return runtimeLineMaterial;

        if (lineMat != null)
        {
            runtimeLineMaterial = new Material(lineMat);
        }
        else
        {
            var shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            runtimeLineMaterial = new Material(shader);
        }

        runtimeLineMaterial.name = "SelectionOutline_Runtime";
        runtimeLineMaterial.hideFlags = HideFlags.HideAndDontSave;
        if (runtimeLineMaterial.HasProperty("_Color")) runtimeLineMaterial.SetColor("_Color", Color.white);
        if (runtimeLineMaterial.HasProperty("_BaseColor")) runtimeLineMaterial.SetColor("_BaseColor", Color.white);
        runtimeLineMaterial.renderQueue = (int)RenderQueue.Transparent;
        return runtimeLineMaterial;
    }

    void SetScaleCursor(bool active)
    {
        if (scaleCursorActive == active) return;

        scaleCursorActive = active;
        Cursor.SetCursor(active ? GetScaleCursorTexture() : null, active ? new Vector2(16f, 16f) : Vector2.zero, CursorMode.Auto);
    }

    Texture2D GetScaleCursorTexture()
    {
        if (scaleCursorTexture != null) return scaleCursorTexture;

        const int size = 32;
        scaleCursorTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "ScaleHorizontalCursor_Runtime",
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };
        scaleCursorTexture.SetPixels(new Color[size * size]);

        var segments = new[]
        {
            new[] { new Vector2Int(5, 16), new Vector2Int(26, 16) },
            new[] { new Vector2Int(5, 16), new Vector2Int(11, 10) },
            new[] { new Vector2Int(5, 16), new Vector2Int(11, 22) },
            new[] { new Vector2Int(26, 16), new Vector2Int(20, 10) },
            new[] { new Vector2Int(26, 16), new Vector2Int(20, 22) },
        };

        for (int i = 0; i < segments.Length; i++)
        {
            DrawCursorLine(scaleCursorTexture, segments[i][0], segments[i][1], Color.black, 1);
        }
        for (int i = 0; i < segments.Length; i++)
        {
            DrawCursorLine(scaleCursorTexture, segments[i][0], segments[i][1], Color.white, 0);
        }

        scaleCursorTexture.Apply(false, false);
        return scaleCursorTexture;
    }

    static void DrawCursorLine(Texture2D texture, Vector2Int from, Vector2Int to, Color color, int radius)
    {
        int steps = Mathf.Max(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y));
        for (int step = 0; step <= steps; step++)
        {
            float t = steps == 0 ? 0f : (float)step / steps;
            int x = Mathf.RoundToInt(Mathf.Lerp(from.x, to.x, t));
            int y = Mathf.RoundToInt(Mathf.Lerp(from.y, to.y, t));

            for (int offsetY = -radius; offsetY <= radius; offsetY++)
            {
                for (int offsetX = -radius; offsetX <= radius; offsetX++)
                {
                    int pixelX = x + offsetX;
                    int pixelY = y + offsetY;
                    if (pixelX < 0 || pixelX >= texture.width || pixelY < 0 || pixelY >= texture.height) continue;
                    texture.SetPixel(pixelX, pixelY, color);
                }
            }
        }
    }

    void OnDisable()
    {
        EnsureLines(0);
        outlineDirty = true;
        SetScaleCursor(false);
    }

    void OnDestroy()
    {
        SetScaleCursor(false);
        if (runtimeLineMaterial != null)
        {
            Destroy(runtimeLineMaterial);
        }

        if (scaleCursorTexture != null)
        {
            Destroy(scaleCursorTexture);
        }
    }

    void LogDebug(string message)
    {
        if (!enableDiagnostics) return;
        Debug.Log("[SelectionOutline] " + message);
    }

    static float CalculateMinScaleRatio(Vector3 baseScale, float minAxis)
    {
        const float epsilon = 0.0001f;
        float minRatio = 0f;

        float x = Mathf.Abs(baseScale.x);
        float y = Mathf.Abs(baseScale.y);
        float z = Mathf.Abs(baseScale.z);

        if (x > epsilon) minRatio = Mathf.Max(minRatio, minAxis / x);
        if (y > epsilon) minRatio = Mathf.Max(minRatio, minAxis / y);
        if (z > epsilon) minRatio = Mathf.Max(minRatio, minAxis / z);

        return Mathf.Max(minRatio, 0f);
    }

    static Vector3 ClampScale(Vector3 scale, float minAxis)
    {
        return new Vector3(
            ClampScaleAxis(scale.x, minAxis),
            ClampScaleAxis(scale.y, minAxis),
            ClampScaleAxis(scale.z, minAxis));
    }

    static float ClampScaleAxis(float value, float minAxis)
    {
        float sign = value < 0f ? -1f : 1f;
        float abs = Mathf.Abs(value);
        if (abs < minAxis) abs = minAxis;
        return abs * sign;
    }
}
