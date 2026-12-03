using System;
using System.Collections.Generic;
using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

public sealed partial class UICacheAsMesh
{
    private const int VertexLimit = 65000;
    private const int ImageSlotCount = 7;
    private const AdditionalCanvasShaderChannels SlotChannel = AdditionalCanvasShaderChannels.TexCoord2;
    private static readonly int SampleAddLow = Shader.PropertyToID("_SampleAdd0To3");
    private static readonly int SampleAddHigh = Shader.PropertyToID("_SampleAdd4To7");
    private static readonly ProfilerMarker CaptureMarker = new ProfilerMarker(ProfilerCategory.Scripts, "UIData.CacheAsMesh.Capture");
    private static readonly ProfilerMarker MergeMarker = new ProfilerMarker(ProfilerCategory.Scripts, "UIData.CacheAsMesh.Merge");
    private static readonly ProfilerMarker UploadMarker = new ProfilerMarker(ProfilerCategory.Scripts, "UIData.CacheAsMesh.MeshUpload");
    private static readonly Dictionary<Canvas, ChannelUse> CanvasChannels = new Dictionary<Canvas, ChannelUse>();
    private static Shader _mobileSdfShader;
    private static Shader _fullSdfShader;

    private readonly HashSet<Graphic> _buildingGraphics = new HashSet<Graphic>();
    private readonly List<Texture> _imageTextures = new List<Texture>(ImageSlotCount);
    private readonly List<Vector3> _vertices = new List<Vector3>();
    private readonly List<Color32> _colors = new List<Color32>();
    private readonly List<Vector2> _uvs = new List<Vector2>();
    private readonly List<Vector2> _sdfUvs = new List<Vector2>();
    private readonly List<Vector2> _slots = new List<Vector2>();
    private readonly List<Vector3> _normals = new List<Vector3>();
    private readonly List<int> _triangles = new List<int>();
    private VertexHelper _vertexHelper;
    private int[] _sourceIndices = Array.Empty<int>();
    private Texture _textAtlas;
    private Material _tmpMaterial;
    private CanvasRenderer _output;
    private Canvas _channelCanvas;
    private Mesh _mesh;
    private Material _material;

    private Transform OutputTransform => _output != null ? _output.transform : null;

    private bool BuildGeometry(List<Source> sources, List<Shadow> effects)
    {
        using (CaptureMarker.Auto())
        {
            _buildingGraphics.Clear();
            _imageTextures.Clear();
            _vertices.Clear();
            _colors.Clear();
            _uvs.Clear();
            _sdfUvs.Clear();
            _slots.Clear();
            _normals.Clear();
            _triangles.Clear();
            _textAtlas = null;
            _tmpMaterial = null;
            _vertexHelper ??= new VertexHelper();

            foreach (var source in sources)
            {
                _buildingGraphics.Add(source.Graphic);
                if (source.Graphic is UITMPText tmp)
                {
                    if (!AppendTmp(source, tmp)) return false;
                }
                else if (!AppendUgui(source, effects))
                    return false;
            }
            return true;
        }
    }

    private bool AppendUgui(Source source, List<Shadow> effects)
    {
        _vertexHelper.Clear();
        var rect = source.Graphic.rectTransform.rect;
        if (rect.width < 0 || rect.height < 0) return true;
        bool isText = source.Graphic is UIText;
        if (source.Graphic is UIImage image) image.PopulateCacheMesh(_vertexHelper);
        else ((UIText)source.Graphic).PopulateCacheMesh(_vertexHelper);

        for (int i = 0; i < source.EffectCount; i++)
            effects[source.FirstEffect + i].ModifyMesh(_vertexHelper);

        int indexCount = _vertexHelper.currentIndexCount;
        if (indexCount == 0) return true;
        int vertexCount = _vertexHelper.currentVertCount;
        if (_vertices.Count + vertexCount >= VertexLimit)
            return FallBack("The combined geometry reaches the 65,000 vertex limit.", source.Graphic);

        int slot = 0;
        if (isText)
        {
            if (!SetTextAtlas(source)) return false;
        }
        else
        {
            slot = _imageTextures.IndexOf(source.Texture) + 1;
            if (slot == 0)
            {
                if (_imageTextures.Count == ImageSlotCount)
                    return FallBack("The subtree needs an eighth image texture.", source.Graphic);
                _imageTextures.Add(source.Texture);
                slot = _imageTextures.Count;
            }
        }

        using (MergeMarker.Auto())
        {
            int offset = _vertices.Count;
            var vertex = default(UIVertex);
            for (int i = 0; i < vertexCount; i++)
            {
                _vertexHelper.PopulateUIVertex(ref vertex, i);
                AppendVertex(source.Matrix.MultiplyPoint3x4(vertex.position), vertex.color, vertex.uv0,
                    Vector2.zero, Vector3.back, slot, isText);
            }
            if (_sourceIndices.Length < indexCount)
                Array.Resize(ref _sourceIndices, Mathf.NextPowerOfTwo(indexCount));
            _vertexHelper.CopyIndices(_sourceIndices, 0, offset);
            for (int i = 0; i < indexCount; i++) _triangles.Add(_sourceIndices[i]);
        }
        return true;
    }

    private bool AppendTmp(Source source, UITMPText tmp)
    {
        if (string.IsNullOrEmpty(tmp.text)) return true;
        tmp.ForceMeshUpdate();

        var info = tmp.textInfo;
        if (info.materialCount != 1)
            return FallBack("TMP generates multiple materials or submeshes.", tmp);
        for (int i = 0; i < info.characterCount; i++)
        {
            var character = info.characterInfo[i];
            if (character.elementType != TMP_TextElementType.Character ||
                character.isVisible && (character.fontAsset != tmp.font ||
                (character.textElement is TMP_Character glyph && glyph.glyph.atlasIndex != 0)))
                return FallBack("TMP generates a fallback glyph, a separate atlas or an inline sprite.", tmp);
        }

        var mesh = info.meshInfo[0];
        int vertexCount = mesh.vertexCount;
        if (vertexCount == 0) return true;
        if (_vertices.Count + vertexCount >= VertexLimit)
            return FallBack("The combined geometry reaches the 65,000 vertex limit.", tmp);
        if (!SetTextAtlas(source)) return false;

        using (MergeMarker.Auto())
        {
            int offset = _vertices.Count;
            var normal = source.Matrix.inverse.transpose.MultiplyVector(Vector3.back).normalized;
            for (int i = 0; i < vertexCount; i++)
                AppendVertex(source.Matrix.MultiplyPoint3x4(mesh.vertices[i]), mesh.colors32[i],
                    mesh.uvs0[i], mesh.uvs2[i], normal, 0, true);
            int indexCount = vertexCount / 4 * 6;
            for (int i = 0; i < indexCount; i++) _triangles.Add(mesh.triangles[i] + offset);
        }
        return true;
    }

    private bool SetTextAtlas(Source source)
    {
        if (_textAtlas != null && (_textAtlas != source.Texture || _tmpMaterial != source.Material))
            return FallBack("The subtree mixes text renderers, text atlases or TMP materials.", source.Graphic);
        _textAtlas = source.Texture;
        _tmpMaterial = source.Material;
        return true;
    }

    private void AppendVertex(Vector3 position, Color32 color, Vector2 uv, Vector2 sdfUv, Vector3 normal,
        int slot, bool isText)
    {
        _vertices.Add(position);
        _colors.Add(color);
        _uvs.Add(uv);
        _sdfUvs.Add(sdfUv);
        _normals.Add(normal);
        // Canvas can batch UV0 as two components. Carry the same slot and text marker in UV2.
        _slots.Add(new Vector2(slot, isText ? 1 : 0));
    }

    private static bool IsSupportedTmpMaterial(Material material)
    {
        if (_mobileSdfShader == null) _mobileSdfShader = Shader.Find("TextMeshPro/Mobile/Distance Field");
        if (_fullSdfShader == null) _fullSdfShader = Shader.Find("TextMeshPro/Distance Field");
        var shader = material.shader;
        return (shader == _mobileSdfShader || shader == _fullSdfShader) &&
            !material.IsKeywordEnabled("UNDERLAY_ON") && !material.IsKeywordEnabled("UNDERLAY_INNER") &&
            !material.IsKeywordEnabled("GLOW_ON") && !material.IsKeywordEnabled("BEVEL_ON") &&
            !material.IsKeywordEnabled("UNITY_UI_CLIP_RECT") && !material.IsKeywordEnabled("UNITY_UI_ALPHACLIP") &&
            material.GetFloat("_VertexOffsetX") == 0 && material.GetFloat("_VertexOffsetY") == 0 &&
            material.GetFloat("_StencilComp") == (float)CompareFunction.Always &&
            material.GetFloat("_StencilOp") == (float)StencilOp.Keep &&
            material.GetFloat("_ColorMask") == (float)ColorWriteMask.All;
    }

    private bool OutputIsReady(Canvas canvas)
    {
        return _output != null && _output.gameObject.activeInHierarchy && _output.transform.parent == transform &&
            (_triangles.Count == 0 || (canvas.additionalShaderChannels & SlotChannel) != 0);
    }

    private bool PublishOutput(Canvas canvas)
    {
        if (_output == null)
        {
            var output = new GameObject("Cache As Mesh Output", typeof(RectTransform), typeof(CanvasRenderer),
                typeof(LayoutElement)) { hideFlags = HideFlags.HideAndDontSave };
            output.GetComponent<LayoutElement>().ignoreLayout = true;
            output.transform.SetParent(transform, false);
            output.transform.SetAsFirstSibling();
            var rect = (RectTransform)output.transform;
            rect.anchorMin = rect.anchorMax = ((RectTransform)transform).pivot;
            rect.sizeDelta = Vector2.zero;
            _output = output.GetComponent<CanvasRenderer>();
            _output.cullTransparentMesh = true;
        }
        _output.transform.localPosition = Vector3.zero;
        _output.transform.localRotation = Quaternion.identity;
        _output.transform.localScale = Vector3.one;
        if (_triangles.Count == 0)
        {
            ClearOutput();
            return true;
        }

        if (_material == null)
        {
            var shader = Resources.Load<Shader>("UIE-CacheAsMesh");
            if (shader == null || !shader.isSupported)
                return FallBack("The Canvas cache shader is unavailable.", this);
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        if (_tmpMaterial != null) _material.CopyPropertiesFromMaterial(_tmpMaterial);
        _material.renderQueue = -1;
        _material.EnableKeyword("HUD_8_TEX_SLOTS");
        SetKeyword("HUD_CACHE_TMP_MOBILE", _tmpMaterial != null && _tmpMaterial.shader == _mobileSdfShader);
        SetKeyword("HUD_CACHE_TMP_FULL", _tmpMaterial != null && _tmpMaterial.shader == _fullSdfShader);
        SetKeyword("HUD_CACHE_TMP_OUTLINE", _tmpMaterial != null && _tmpMaterial.IsKeywordEnabled("OUTLINE_ON"));
        MaterialBinder.Bind(_material, _imageTextures);
        if (_tmpMaterial != null) MaterialBinder.BindTmpSdf(_material, _textAtlas, _tmpMaterial);
        else MaterialBinder.BindText(_material, _textAtlas);
        var sampleAddLow = new Vector4(IsAlphaOnly(_textAtlas) ? 1 : 0, 0, 0, 0);
        var sampleAddHigh = Vector4.zero;
        for (int i = 0; i < _imageTextures.Count; i++)
        {
            if (!IsAlphaOnly(_imageTextures[i])) continue;
            int slot = i + 1;
            if (slot < 4) sampleAddLow[slot] = 1;
            else sampleAddHigh[slot - 4] = 1;
        }
        _material.SetVector(SampleAddLow, sampleAddLow);
        _material.SetVector(SampleAddHigh, sampleAddHigh);

        using (UploadMarker.Auto())
        {
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "UI Subtree Cache", hideFlags = HideFlags.HideAndDontSave };
                _mesh.MarkDynamic();
            }
            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetUVs(1, _sdfUvs);
            _mesh.SetUVs(2, _slots);
            _mesh.SetNormals(_normals);
            _mesh.SetTriangles(_triangles, 0);
            AcquireSlotChannel(canvas);
            _output.materialCount = 1;
            _output.SetMaterial(_material, 0);
            _output.SetTexture(_tmpMaterial != null ? _textAtlas : Texture2D.whiteTexture);
            _output.SetMesh(_mesh);
            _output.cull = false;
        }
        return true;
    }

    private void SetKeyword(string keyword, bool enabled)
    {
        if (enabled) _material.EnableKeyword(keyword);
        else _material.DisableKeyword(keyword);
    }

    private static bool IsAlphaOnly(Texture texture)
    {
        return texture is Texture2D texture2D && texture2D.format == TextureFormat.Alpha8;
    }

    private void AcquireSlotChannel(Canvas canvas)
    {
        if (_channelCanvas != canvas)
        {
            ReleaseSlotChannel();
            if (!CanvasChannels.TryGetValue(canvas, out var use))
            {
                use = new ChannelUse { OriginallyEnabled = (canvas.additionalShaderChannels & SlotChannel) != 0 };
                CanvasChannels.Add(canvas, use);
            }
            use.Count++;
            _channelCanvas = canvas;
        }
        canvas.additionalShaderChannels |= SlotChannel;
    }

    private void ReleaseSlotChannel()
    {
        if (ReferenceEquals(_channelCanvas, null)) return;
        if (CanvasChannels.TryGetValue(_channelCanvas, out var use) && --use.Count == 0)
        {
            if (_channelCanvas != null && !use.OriginallyEnabled)
                _channelCanvas.additionalShaderChannels &= ~SlotChannel;
            CanvasChannels.Remove(_channelCanvas);
        }
        _channelCanvas = null;
    }

    private void ClearOutput()
    {
        if (_output != null)
        {
            _output.cull = true;
            _output.Clear();
        }
        ReleaseSlotChannel();
    }

    private void ReleaseOutput()
    {
        if (_output != null)
        {
            _output.gameObject.SetActive(false);
            Destroy(_output.gameObject);
        }
        if (_mesh != null) Destroy(_mesh);
        if (_material != null) Destroy(_material);
        _output = null;
        _mesh = null;
        _material = null;
    }

    private void DisposeGeometry()
    {
        _vertexHelper?.Dispose();
        _vertexHelper = null;
    }

    private sealed class ChannelUse
    {
        public bool OriginallyEnabled;
        public int Count;
    }
}
