using System;
using System.Collections.Generic;
using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/// <summary>Caches an eligible display subtree as a single draw in its original Canvas.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
public sealed partial class UICacheAsMesh : MonoBehaviour
{
    public enum RenderPath
    {
        Off,
        Cached,
        Fallback
    }

    [SerializeField] private bool _cacheAsMesh;

    private static readonly ProfilerMarker PreflightMarker = new ProfilerMarker("UIData.CacheAsMesh.Preflight");
    private readonly List<Component> _components = new List<Component>();
    private readonly List<Transform> _pending = new List<Transform>();
    private readonly List<Source> _sources = new List<Source>();
    private readonly List<Source> _verifiedSources = new List<Source>();
    private readonly List<Source> _publishedSources = new List<Source>();
    private readonly List<Shadow> _effects = new List<Shadow>();
    private readonly List<Shadow> _verifiedEffects = new List<Shadow>();
    private readonly List<Shadow> _publishedEffects = new List<Shadow>();
    private readonly HashSet<Graphic> _suppressed = new HashSet<Graphic>();
    private readonly List<Graphic> _release = new List<Graphic>();

    private Canvas _publishedCanvas;
    private UnityAction _markDirty;
    private uint _inputVersion;
    private uint _publishedVersion;
    private bool _refreshing;

    public bool CacheAsMesh
    {
        get => _cacheAsMesh;
        set
        {
            if (_cacheAsMesh == value) return;
            _cacheAsMesh = value;
            Invalidate();
            if (!value) StopCaching();
        }
    }

    public RenderPath CurrentPath { get; private set; }
    public string FallbackReason { get; private set; }
    public Object BlockingObject { get; private set; }

    /// <summary>Marks an in-place resource change that does not raise a UI notification.</summary>
    public void Invalidate() => _inputVersion++;

    private void OnEnable()
    {
        if (!Application.isPlaying) return;
        _markDirty = Invalidate;
        // Register after the UGUI registry so layout and source geometry are evaluated first.
        _ = CanvasUpdateRegistry.instance;
        Canvas.willRenderCanvases += Refresh;
        Font.textureRebuilt += OnFontTextureRebuilt;
        TMPro_EventManager.FONT_PROPERTY_EVENT.Add(OnTmpFontChanged);
    }

    private void OnDisable()
    {
        Canvas.willRenderCanvases -= Refresh;
        Font.textureRebuilt -= OnFontTextureRebuilt;
        TMPro_EventManager.FONT_PROPERTY_EVENT.Remove(OnTmpFontChanged);
        StopCaching();
    }

    private void OnDestroy()
    {
        StopCaching();
        DisposeGeometry();
    }

    private void StopCaching()
    {
        Withdraw();
        ReleaseOutput();
        CurrentPath = RenderPath.Off;
        FallbackReason = null;
        BlockingObject = null;
    }

    private void Refresh()
    {
        if (_refreshing) return;
        if (!_cacheAsMesh || !isActiveAndEnabled)
        {
            if (CurrentPath != RenderPath.Off) StopCaching();
            return;
        }

        _refreshing = true;
        try
        {
            Canvas canvas;
            using (PreflightMarker.Auto())
            {
                if (!Collect(_sources, _effects, out canvas)) return;
            }
            if (CurrentPath == RenderPath.Cached && _publishedCanvas == canvas &&
                _publishedVersion == _inputVersion && OutputIsReady(canvas) &&
                SameInputs(_sources, _publishedSources, _effects, _publishedEffects))
            {
                foreach (var source in _suppressed)
                    if (!source.canvasRenderer.cull) source.canvasRenderer.cull = true;
                return;
            }

            uint version = _inputVersion;
            if (!BuildGeometry(_sources, _effects)) return;
            if (!isActiveAndEnabled || !_cacheAsMesh) return;
            if (!Collect(_verifiedSources, _verifiedEffects, out var verifiedCanvas)) return;
            if (version != _inputVersion || verifiedCanvas != canvas ||
                !SameInputs(_sources, _verifiedSources, _effects, _verifiedEffects))
            {
                FallBack("Inputs changed while capturing geometry.", this);
                return;
            }

            if (!PublishOutput(canvas)) return;
            SynchronizeSuppression();
            _publishedSources.Clear();
            _publishedSources.AddRange(_sources);
            _publishedEffects.Clear();
            _publishedEffects.AddRange(_effects);
            _publishedCanvas = canvas;
            _publishedVersion = version;
            CurrentPath = RenderPath.Cached;
            BlockingObject = null;
            FallbackReason = null;
        }
        catch (Exception exception)
        {
            if (isActiveAndEnabled && _cacheAsMesh)
                FallBack("Cache capture or submission failed: " + exception.Message, this);
            else
                StopCaching();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private bool Collect(List<Source> sources, List<Shadow> effects, out Canvas canvas)
    {
        sources.Clear();
        effects.Clear();
        canvas = null;
        if (GraphicsSettings.currentRenderPipeline != null)
            return FallBack("The active render pipeline is not Built-in.", this);

        for (var node = transform; node != null; node = node.parent)
        {
            node.GetComponents(_components);
            int rootGroupCount = 0;
            foreach (var component in _components)
            {
                if (component is Canvas candidate && candidate.isActiveAndEnabled && canvas == null)
                    canvas = candidate;
                if (component is CanvasGroup group && group.isActiveAndEnabled &&
                    (node != transform || ++rootGroupCount > 1))
                    return FallBack("Only one CanvasGroup on the cache root is supported.", group);
                if (IsMask(component) || IsOtherCache(component) ||
                    component is UIPrefabHolder holder && holder.isActiveAndEnabled)
                    return FallBack("An ancestor masks or already caches the subtree.", component);
            }
        }
        if (canvas == null || !canvas.isRootCanvas || canvas.renderMode != RenderMode.ScreenSpaceCamera ||
            canvas.pixelPerfect || canvas.worldCamera == null || !canvas.worldCamera.isActiveAndEnabled)
            return FallBack("An active, non-Pixel Perfect Screen Space - Camera root Canvas is required.", canvas != null ? (Object)canvas : this);

        var toRoot = transform.worldToLocalMatrix;
        var rootInCanvas = canvas.transform.worldToLocalMatrix * transform.localToWorldMatrix;
        if (!IsPlanar(rootInCanvas))
            return FallBack("The cache root is outside the Canvas plane.", transform);

        _pending.Clear();
        _pending.Add(transform);
        while (_pending.Count > 0)
        {
            int index = _pending.Count - 1;
            var node = _pending[index];
            _pending.RemoveAt(index);
            node.GetComponents(_components);
            Graphic graphic = null;
            CanvasRenderer renderer = null;
            int firstEffect = effects.Count;
            foreach (var component in _components)
            {
                if (component is CanvasRenderer canvasRenderer)
                    renderer = canvasRenderer;
                if (component is Renderer otherRenderer && otherRenderer.enabled)
                    return FallBack("Another renderer draws within the subtree.", otherRenderer);
                if (!(component is Behaviour behaviour) || !behaviour.isActiveAndEnabled) continue;

                if (IsMask(component) || IsOtherCache(component) ||
                    component is Canvas childCanvas && childCanvas != canvas ||
                    component is CanvasGroup && node != transform)
                    return FallBack("A mask, nested Canvas, CanvasGroup or cache owns part of the subtree.", component);
                if (component is Selectable || component is IEventSystemHandler || component is UIPrefabHolder)
                    return FallBack("An interaction component or prefab holder owns part of the subtree.", component);
                if (component is Graphic candidate)
                {
                    if (graphic != null)
                        return FallBack("Multiple Graphics share a CanvasRenderer.", candidate);
                    graphic = candidate;
                }
                if (component is IMeshModifier)
                {
                    var type = component.GetType();
                    if (type != typeof(Shadow) && type != typeof(Outline) && type != typeof(UIOutline))
                        return FallBack("A mesh effect is outside the supported set.", component);
                    effects.Add((Shadow)component);
                }
                if (component is IMaterialModifier && !(component is Graphic))
                    return FallBack("A material modifier changes the source draw.", component);
            }

            if (graphic != null)
            {
                if (!CollectGraphic(graphic, canvas, toRoot, firstEffect, effects.Count - firstEffect, sources))
                    return false;
            }
            else if (renderer != null && renderer.materialCount > 0 && !renderer.cull)
            {
                var submittedMesh = renderer.GetMesh();
                if (submittedMesh != null && submittedMesh.vertexCount > 0)
                    return FallBack("A CanvasRenderer draws without a supported Graphic.", renderer);
            }

            for (int i = node.childCount - 1; i >= 0; i--)
            {
                var child = node.GetChild(i);
                if (child != OutputTransform && child.gameObject.activeInHierarchy) _pending.Add(child);
            }
        }
        return true;
    }

    private bool CollectGraphic(Graphic graphic, Canvas canvas, Matrix4x4 toRoot, int firstEffect, int effectCount,
        List<Source> sources)
    {
        var type = graphic.GetType();
        if (type != typeof(UIImage) && type != typeof(UIText) && type != typeof(UITMPText))
            return FallBack("The Graphic type is outside the supported set.", graphic);
        if (graphic.raycastTarget)
            return FallBack("The Graphic has Raycast Target enabled.", graphic);

        var renderer = graphic.canvasRenderer;
        var matrix = toRoot * graphic.rectTransform.localToWorldMatrix;
        if (graphic.canvas != canvas || !IsPlanar(matrix) || renderer.hasRectClipping ||
            renderer.hasPopInstruction || renderer.GetColor() != Color.white ||
            renderer.cull && !_suppressed.Contains(graphic))
            return FallBack("The Graphic has independent transform, clipping, tint or culling state.", graphic);

        var source = new Source(graphic, matrix, firstEffect, effectCount);
        if (graphic is UIImage image)
        {
            var sprite = image.overrideSprite;
            if (sprite == null || sprite.associatedAlphaSplitTexture != null || image.useSpriteMesh ||
                image.preserveAspect || image.material != image.defaultMaterial)
                return FallBack("The image sprite, sampling or material is unsupported.", image);
            source.Sprite = sprite;
            source.Texture = sprite.texture;
        }
        else if (graphic is UIText text)
        {
            if (text.font == null || text.material != text.defaultMaterial ||
                text.supportRichText && ContainsRichText(text.text))
                return FallBack("The UIText font, material or rich text is unsupported.", text);
            source.Font = text.font;
            source.Texture = text.mainTexture;
        }
        else if (graphic is UITMPText tmp)
        {
            var material = tmp.fontSharedMaterial;
            if (effectCount != 0 || tmp.font == null || tmp.font.atlasTextureCount != 1 ||
                material == null || material != tmp.font.material || !IsSupportedTmpMaterial(material) ||
                tmp.richText && ContainsRichText(tmp.text) ||
                (tmp.fontStyle & (FontStyles.Underline | FontStyles.Strikethrough | FontStyles.Highlight)) != 0)
                return FallBack("The TMP atlas, material, style or mesh effect is unsupported.", tmp);
            source.Font = tmp.font;
            source.Texture = material.mainTexture;
            source.Material = material;
            source.SdfScale = tmp.rectTransform.lossyScale.y;
        }

        if (source.Texture == null)
            return FallBack("The source texture is unavailable.", graphic);
        if (source.Font != null) source.AtlasVersion = source.Texture.updateCount;
        sources.Add(source);
        return true;
    }

    private static bool IsMask(Component component)
    {
        return component is Behaviour behaviour && behaviour.isActiveAndEnabled &&
            (component is Mask || component is RectMask2D || component is ScrollRect);
    }

    private bool IsOtherCache(Component component)
    {
        return component is UICacheAsMesh other && other != this && other.isActiveAndEnabled && other.CacheAsMesh;
    }

    private static bool IsPlanar(Matrix4x4 matrix)
    {
        const float tolerance = 0.0001f;
        return Mathf.Abs(matrix.m20) < tolerance && Mathf.Abs(matrix.m21) < tolerance &&
            Mathf.Abs(matrix.m23) < tolerance && matrix.m22 > 0;
    }

    private static bool ContainsRichText(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        int start = value.IndexOf('<');
        return start >= 0 && value.IndexOf('>', start + 1) > start + 1;
    }

    private static bool SameInputs(List<Source> left, List<Source> right, List<Shadow> leftEffects,
        List<Shadow> rightEffects)
    {
        if (left.Count != right.Count || leftEffects.Count != rightEffects.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (!left[i].Matches(right[i])) return false;
        for (int i = 0; i < leftEffects.Count; i++)
            if (leftEffects[i] != rightEffects[i]) return false;
        return true;
    }

    private void SynchronizeSuppression()
    {
        _release.Clear();
        foreach (var graphic in _suppressed)
        {
            if (!_buildingGraphics.Contains(graphic))
                _release.Add(graphic);
        }
        foreach (var graphic in _release)
        {
            _suppressed.Remove(graphic);
            RestoreSource(graphic);
        }
        foreach (var graphic in _buildingGraphics)
        {
            if (_suppressed.Add(graphic))
            {
                graphic.RegisterDirtyVerticesCallback(_markDirty);
                graphic.RegisterDirtyMaterialCallback(_markDirty);
                graphic.RegisterDirtyLayoutCallback(_markDirty);
            }
            graphic.canvasRenderer.cull = true;
        }
    }

    private bool FallBack(string reason, Object blocker)
    {
        Withdraw();
        ReleaseOutput();
        CurrentPath = RenderPath.Fallback;
        FallbackReason = reason;
        BlockingObject = blocker;
        return false;
    }

    private void Withdraw()
    {
        ClearOutput();
        if (_suppressed.Count > 0)
        {
            // Detach ownership before source rebuild callbacks can invalidate this cache.
            _release.Clear();
            _release.AddRange(_suppressed);
            _suppressed.Clear();
            foreach (var graphic in _release) RestoreSource(graphic);
        }
        _publishedSources.Clear();
        _publishedEffects.Clear();
        _publishedCanvas = null;
    }

    private void RestoreSource(Graphic graphic)
    {
        if (graphic == null) return;
        graphic.UnregisterDirtyVerticesCallback(_markDirty);
        graphic.UnregisterDirtyMaterialCallback(_markDirty);
        graphic.UnregisterDirtyLayoutCallback(_markDirty);
        graphic.canvasRenderer.cull = false;
        if (!graphic.isActiveAndEnabled) return;

        if (graphic is MaskableGraphic maskable)
        {
            var mask = MaskUtilities.GetRectMaskForClippable(maskable);
            if (mask != null) mask.PerformClipping();
        }
        graphic.Rebuild(CanvasUpdate.PreRender);
    }

    private void OnFontTextureRebuilt(Font font) => InvalidateFont(font);

    private void OnTmpFontChanged(bool changed, Object font)
    {
        if (changed) InvalidateFont(font);
    }

    private void InvalidateFont(Object font)
    {
        var sources = _refreshing ? _sources : _publishedSources;
        foreach (var source in sources)
        {
            if (source.Font != font) continue;
            Invalidate();
            return;
        }
    }

    private struct Source
    {
        public readonly Graphic Graphic;
        public readonly Matrix4x4 Matrix;
        public readonly int FirstEffect;
        public readonly int EffectCount;
        public Sprite Sprite;
        public Texture Texture;
        public Material Material;
        public Object Font;
        public uint AtlasVersion;
        public float SdfScale;

        public Source(Graphic graphic, Matrix4x4 matrix, int firstEffect, int effectCount)
        {
            this = default;
            Graphic = graphic;
            Matrix = matrix;
            FirstEffect = firstEffect;
            EffectCount = effectCount;
        }

        public bool Matches(Source other)
        {
            return Graphic == other.Graphic && Matrix.Equals(other.Matrix) &&
                FirstEffect == other.FirstEffect && EffectCount == other.EffectCount &&
                Sprite == other.Sprite && Texture == other.Texture && Material == other.Material &&
                Font == other.Font && AtlasVersion == other.AtlasVersion && SdfScale == other.SdfScale;
        }
    }
}
