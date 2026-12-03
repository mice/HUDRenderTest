using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

public sealed class TestUICacheAsMesh
{
    private const int Width = 256;
    private const int Height = 160;
    private const int TestLayer = 30;
    private readonly List<Object> _owned = new List<Object>();
    private Camera _camera;
    private Canvas _canvas;
    private RectTransform _root;
    private CanvasGroup _alpha;
    private RenderTexture _target;
    private Texture2D _readback;
    private UICacheAsMesh _cache;

    [SetUp]
    public void SetUp()
    {
        Assert.AreNotEqual(GraphicsDeviceType.Null, SystemInfo.graphicsDeviceType, "A graphics device is required.");
        _target = Own(new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.Default) { antiAliasing = 1, useMipMap = false, name = "Cache comparison target" });
        _target.Create();
        _readback = Own(new Texture2D(Width, Height, TextureFormat.RGBA32, false));
        _camera = Own(new GameObject("Cache comparison camera")).AddComponent<Camera>();
        _camera.orthographic = true;
        _camera.orthographicSize = Height * 0.5f;
        _camera.transform.position = new Vector3(0, 0, -20);
        _camera.clearFlags = CameraClearFlags.SolidColor;
        _camera.backgroundColor = new Color32(21, 40, 75, 255);
        _camera.cullingMask = 1 << TestLayer;
        _camera.targetTexture = _target;
        _camera.allowHDR = false;
        _camera.allowMSAA = false;

        var canvasObject = Own(new GameObject("Cache comparison Canvas", typeof(RectTransform), typeof(Canvas)));
        canvasObject.layer = TestLayer;
        _canvas = canvasObject.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceCamera;
        _canvas.worldCamera = _camera;
        _canvas.planeDistance = 10;
        _root = Node("Cache root", _canvas.transform, Vector2.zero, new Vector2(Width, Height));
        _alpha = _root.gameObject.AddComponent<CanvasGroup>();
        _cache = _root.gameObject.AddComponent<UICacheAsMesh>();
    }

    [TearDown]
    public void TearDown()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
            if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
        _owned.Clear();
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_005.md
    [UnityTest]
    [Category("UT_SCENE_005")]
    public IEnumerator LegacyEightSlots_PreservePixelsAndRootAlpha()
    {
        PopulateEightSlots(false);
        yield return null;
        CompareEightSlots();
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_006.md
    [UnityTest]
    [Category("UT_SCENE_006")]
    public IEnumerator TmpEightSlots_PreservePixelsAndRootAlpha()
    {
        PopulateEightSlots(true);
        yield return null;
        CompareEightSlots();
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_012.md
    [UnityTest]
    [Category("UT_SCENE_012")]
    public IEnumerator FullTmpDistanceField_PreservesPixelsAndRootAlpha()
    {
        PopulateEightSlots(true);
        var text = _root.GetComponentInChildren<UITMPText>();
        var font = Own(Object.Instantiate(text.font));
        var shader = Shader.Find("TextMeshPro/Distance Field");
        Assert.NotNull(shader);
        var material = Own(new Material(shader));
        material.CopyPropertiesFromMaterial(text.fontSharedMaterial);
        font.material = material;
        text.font = font;
        text.fontSharedMaterial = material;
        yield return null;
        CompareEightSlots();
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_007.md
    [UnityTest]
    [Category("UT_SCENE_007")]
    public IEnumerator LifecycleAndDynamicComponents_RestoreTheWholeSubtree()
    {
        var source = Image("Source", _root, MakeSprite(0), Vector2.zero, new Vector2(64, 48));
        var disabled = Image("Disabled source", _root, MakeSprite(1), Vector2.zero, new Vector2(40, 36));
        disabled.enabled = false;
        var existingContainer = Node("Existing layout container", _root, Vector2.zero, new Vector2(96, 80));
        source.transform.SetParent(existingContainer, false);
        var unknown = Node("Unknown Graphic", _root, new Vector2(8, 8), new Vector2(30, 22))
            .gameObject.AddComponent<Image>();
        unknown.sprite = MakeSprite(2);
        unknown.raycastTarget = false;
        unknown.gameObject.SetActive(false);

        yield return null;
        var baseline = Capture();
        Assert.AreEqual(UICacheAsMesh.RenderPath.Off, _cache.CurrentPath);

        _cache.CacheAsMesh = true;
        AssertPixels(baseline, Capture(), "enable");
        AssertCached();
        Assert.IsTrue(source.canvasRenderer.cull);

        unknown.gameObject.SetActive(true);
        AssertFallback(source, unknown);
        unknown.gameObject.SetActive(false);
        AssertCached();

        source.raycastTarget = true;
        AssertFallback(source, source);
        Assert.IsTrue(source.raycastTarget);
        source.raycastTarget = false;
        AssertCached();

        var mask = source.gameObject.AddComponent<Mask>();
        AssertFallback(source, mask);
        Object.DestroyImmediate(mask);
        AssertCached();

        var group = existingContainer.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0.5f;
        AssertFallback(source, group);
        Object.DestroyImmediate(group);
        AssertCached();

        _cache.CacheAsMesh = false;
        AssertPixels(baseline, Capture(), "switch off");
        _cache.CacheAsMesh = true;
        AssertCached();
        _cache.enabled = false;
        AssertPixels(baseline, Capture(), "disable component");
        Assert.AreEqual(UICacheAsMesh.RenderPath.Off, _cache.CurrentPath);
        _cache.enabled = true;
        AssertCached();
        Object.DestroyImmediate(_cache);
        AssertPixels(baseline, Capture(), "destroy component");
        Assert.IsFalse(disabled.enabled);
        Assert.IsFalse(source.canvasRenderer.cull);
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_008.md
    [UnityTest]
    [Category("UT_SCENE_008")]
    public IEnumerator ResourceBudgets_FallBackBeforePublishingAnExtraBatch()
    {
        var source = PopulateEightSlots(false);
        yield return null;
        _cache.CacheAsMesh = true;
        AssertCached();

        var duplicate = Image("Shared texture", _root, source.sprite, Vector2.zero, new Vector2(17, 17));
        AssertCached();
        var extra = Image("Eighth image texture", _root, MakeSprite(7), Vector2.zero, new Vector2(17, 17));
        AssertFallback(source, extra);
        extra.gameObject.SetActive(false);
        AssertCached();

        var secondFont = Own(Font.CreateDynamicFontFromOSFont("Tahoma", 24));
        var foreignText = LegacyText("Second text atlas");
        foreignText.font = secondFont;
        AssertFallback(source, foreignText);
        foreignText.gameObject.SetActive(false);
        AssertCached();

        var tmp = TmpText();
        AssertFallback(source, tmp);
        tmp.gameObject.SetActive(false);
        AssertCached();

        var tile = Image("Large tiled source", _root, source.sprite, Vector2.zero, new Vector2(384, 384));
        tile.type = UnityEngine.UI.Image.Type.Tiled;
        AssertCached();
        duplicate.rectTransform.sizeDelta = tile.rectTransform.sizeDelta;
        duplicate.type = tile.type;
        duplicate.transform.SetAsLastSibling();
        AssertFallback(source, duplicate);
        StringAssert.Contains("65,000", _cache.FallbackReason);
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_009.md
    [UnityTest]
    [Category("UT_SCENE_009")]
    public IEnumerator SupportedChanges_AppearOnTheFirstCachedFrame()
    {
        var image = PopulateEightSlots(false);
        var text = _root.GetComponentInChildren<UIText>();
        var shared = _root.GetComponentsInChildren<UIImage>()[1].sprite;
        yield return null;
        _cache.CacheAsMesh = true;
        var stable = Capture();
        AssertCached();
        yield return null;
        AssertPixels(stable, Capture(), "stable");

        Action[] changes =
        {
            () => text.text = "New line\n24",
            () => image.sprite = shared,
            () => image.overrideSprite = MakeSprite(8),
            () => image.type = UnityEngine.UI.Image.Type.Filled,
            () => image.fillAmount = 0.33f,
            () => image.rectTransform.anchoredPosition += new Vector2(12, 9),
            () => image.transform.SetAsLastSibling(),
            () => text.enabled = false
        };
        for (int i = 0; i < changes.Length; i++)
        {
            changes[i]();
            var cached = Capture();
            RequireCached();
            _cache.CacheAsMesh = false;
            AssertPixels(Capture(), cached, "change " + i);
            _cache.CacheAsMesh = true;
            AssertCached();
        }
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_011.md
    [UnityTest]
    [Category("UT_SCENE_011")]
    public IEnumerator StableFrames_DoNotCaptureMergeOrUploadGeometry()
    {
        PopulateEightSlots(true);
        yield return null;
        _cache.CacheAsMesh = true;
        AssertCached();
        yield return null;

        using var capture = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "UIData.CacheAsMesh.Capture", 32,
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
        using var merge = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "UIData.CacheAsMesh.Merge", 32,
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
        using var upload = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "UIData.CacheAsMesh.MeshUpload", 32,
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
        Assert.IsTrue(capture.Valid && merge.Valid && upload.Valid);

        _cache.Invalidate();
        AssertCached();
        Assert.Greater(capture.Count, 0, "Positive control for geometry capture");
        Assert.Greater(merge.Count, 0, "Positive control for geometry merge");
        Assert.Greater(upload.Count, 0, "Positive control for mesh upload");
        capture.Reset();
        merge.Reset();
        upload.Reset();

        for (int i = 0; i < 3; i++)
        {
            yield return null;
            AssertCached();
        }
        Assert.Zero(capture.Count);
        Assert.Zero(merge.Count);
        Assert.Zero(upload.Count);
    }

    // TestRecord: Documentation~/Testing/Unit/Scenes/UT_SCENE_010.md
    [UnityTest]
    [Category("UT_SCENE_010")]
    public IEnumerator FontAtlasChangeDuringCapture_WithdrawsAndRetries()
    {
        var source = Image("Image", _root, MakeSprite(0), Vector2.zero, new Vector2(40, 24));
        var tmp = TmpText();
        Font sourceFont;
#if UNITY_EDITOR
        sourceFont = UnityEditor.AssetDatabase.LoadAssetAtPath<Font>("Assets/TextMesh Pro/Fonts/LiberationSans.ttf");
#else
        sourceFont = Own(Font.CreateDynamicFontFromOSFont("Arial", 21));
#endif
        Assert.NotNull(sourceFont);
        var font = Own(TMP_FontAsset.CreateFontAsset(sourceFont));
        Assert.NotNull(font);
        Own(font.material);
        Own(font.atlasTexture);
        tmp.font = font;
        tmp.fontSharedMaterial = font.material;
        yield return null;
        _cache.CacheAsMesh = true;
        AssertCached();

        bool changed = false;
        void ChangeAtlas(TMP_TextInfo _)
        {
            if (changed) return;
            changed = true;
            var atlas = font.atlasTexture;
            atlas.SetPixel(0, 0, Color.white);
            atlas.Apply();
            TMPro_EventManager.ON_FONT_PROPERTY_CHANGED(true, font);
        }

        tmp.OnPreRenderText += ChangeAtlas;
        try
        {
            _cache.Invalidate();
            AssertFallback(source, _cache);
            Assert.That(changed);
            AssertCached();
        }
        finally
        {
            tmp.OnPreRenderText -= ChangeAtlas;
        }
    }

    private UIImage PopulateEightSlots(bool useTmp)
    {
        var background = Node("Transparent preceding sibling", _canvas.transform, new Vector2(-14, -3),
            new Vector2(138, 98)).gameObject.AddComponent<Image>();
        background.color = new Color32(84, 189, 209, 142);
        background.raycastTarget = false;
        background.transform.SetAsFirstSibling();

        UIImage first = null;
        for (int i = 0; i < 7; i++)
        {
            var image = Image("Image texture " + (i + 1), _root, MakeSprite(i),
                new Vector2(-69 + i * 23, (i % 3 - 1) * 14), new Vector2(57, 43));
            image.type = (UnityEngine.UI.Image.Type)(i % 4);
            image.fillAmount = 0.72f;
            image.color = new Color32(241, (byte)(192 + i * 7), 224, (byte)(116 + i * 15));
            if (i == 0)
            {
                first = image;
                image.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(2, -2);
                image.gameObject.AddComponent<Outline>().effectDistance = new Vector2(1, 1);
            }
            if (i == 1) image.gameObject.AddComponent<UIOutline>().effectDistance = new Vector2(1, -1);
        }

        if (useTmp) TmpText();
        else
        {
            var text = LegacyText("Legacy text");
            text.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(2, -2);
            text.gameObject.AddComponent<UIOutline>().effectDistance = new Vector2(1, 1);
        }

        var foreground = Node("Transparent following sibling", _canvas.transform, new Vector2(17, 6),
            new Vector2(31, 112)).gameObject.AddComponent<Image>();
        foreground.color = new Color32(185, 96, 41, 92);
        foreground.raycastTarget = false;
        return first;
    }

    private void CompareEightSlots()
    {
        float[] variants = { 1f, 0.5f, 0f, 1f };
        var baselines = new Color32[variants.Length][];
        for (int i = 0; i < variants.Length; i++)
        {
            _alpha.alpha = variants[i];
            baselines[i] = Capture();
        }
        Assert.That(CountChangedPixels(baselines[0], baselines[2], out _, out _), Is.GreaterThan(100),
            "The reference frame must contain visible subtree pixels.");
        var text = _root.GetComponentInChildren<UITMPText>() as Graphic ?? _root.GetComponentInChildren<UIText>();
        text.enabled = false;
        Assert.That(CountChangedPixels(baselines[0], Capture(), out _, out _), Is.GreaterThan(25),
            "The reference frame must contain visible text pixels.");
        text.enabled = true;

        _cache.CacheAsMesh = true;
        for (int i = 0; i < variants.Length; i++)
        {
            _alpha.alpha = variants[i];
            var result = Capture();
            var output = RequireCached();
            Assert.That(output.GetMesh().subMeshCount, Is.EqualTo(1));
            AssertPixels(baselines[i], result, "root alpha " + variants[i]);
        }
    }

    private CanvasRenderer AssertCached()
    {
        Canvas.ForceUpdateCanvases();
        return RequireCached();
    }

    private CanvasRenderer RequireCached()
    {
        Assert.AreEqual(UICacheAsMesh.RenderPath.Cached, _cache.CurrentPath, _cache.FallbackReason);
        var output = Output();
        Assert.That(output, Is.Not.Null, "No Canvas output exists.");
        Assert.That(output.GetMesh(), Is.Not.Null, "The Canvas output has no mesh.");
        return output;
    }

    private void AssertFallback(Graphic source, Object blocker)
    {
        Canvas.ForceUpdateCanvases();
        Assert.AreEqual(UICacheAsMesh.RenderPath.Fallback, _cache.CurrentPath, _cache.FallbackReason);
        Assert.AreEqual(blocker, _cache.BlockingObject, _cache.FallbackReason);
        Assert.IsNotEmpty(_cache.FallbackReason);
        Assert.IsTrue(source.enabled);
        Assert.IsFalse(source.canvasRenderer.cull);
        var output = Output();
        Assert.IsTrue(output == null || output.cull);
    }

    private CanvasRenderer Output()
    {
        var output = _root.Find("Cache As Mesh Output");
        return output != null ? output.GetComponent<CanvasRenderer>() : null;
    }

    private Color32[] Capture()
    {
        Canvas.ForceUpdateCanvases();
        _camera.Render();
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = _target;
            _readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
            return _readback.GetPixels32();
        }
        finally
        {
            RenderTexture.active = previous;
        }
    }

    private static void AssertPixels(Color32[] expected, Color32[] actual, string scenario)
    {
        int changes = CountChangedPixels(expected, actual, out int first, out int maximumDelta);
        if (first >= 0)
            Assert.Fail($"{scenario} changed {changes} RGB pixels, max channel delta {maximumDelta}. " +
                $"First pixel ({first % Width}, {first / Width}) was {expected[first]} and became {actual[first]}.");
    }

    private static int CountChangedPixels(Color32[] expected, Color32[] actual, out int first, out int maximumDelta)
    {
        int changes = 0;
        first = -1;
        maximumDelta = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            var a = expected[i];
            var b = actual[i];
            int delta = Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
            if (delta == 0) continue;
            if (first < 0) first = i;
            changes++;
            maximumDelta = Math.Max(maximumDelta, delta);
        }
        return changes;
    }

    private static RectTransform Node(string name, Transform parent, Vector2 position, Vector2 size)
    {
        var gameObject = new GameObject(name, typeof(RectTransform)) { layer = TestLayer };
        var rect = (RectTransform)gameObject.transform;
        rect.SetParent(parent, false);
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        return rect;
    }

    private static UIImage Image(string name, Transform parent, Sprite sprite, Vector2 position, Vector2 size)
    {
        var image = Node(name, parent, position, size).gameObject.AddComponent<UIImage>();
        image.sprite = sprite;
        image.raycastTarget = false;
        return image;
    }

    private UIText LegacyText(string name)
    {
        var text = Node(name, _root, new Vector2(1, 9), new Vector2(136, 60)).gameObject.AddComponent<UIText>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.text = "Cache 26\nHUD";
        text.fontSize = 21;
        text.color = new Color32(247, 231, 181, 203);
        text.alignment = TextAnchor.MiddleCenter;
        text.raycastTarget = false;
        return text;
    }

    private UITMPText TmpText()
    {
        var text = Node("TMP text", _root, new Vector2(1, 9), new Vector2(136, 60))
            .gameObject.AddComponent<UITMPText>();
        text.font = TMP_Settings.defaultFontAsset;
        Assert.NotNull(text.font, "The Sample default TMP font asset is required.");
        text.text = "Cache 26\nHUD";
        text.fontSize = 21;
        text.color = new Color32(247, 231, 181, 203);
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
        return text;
    }

    private Sprite MakeSprite(int seed)
    {
        const int side = 8;
        bool alphaOnly = seed == 6;
        var texture = Own(new Texture2D(side, side, alphaOnly ? TextureFormat.Alpha8 : TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
            name = "Cache fixture texture " + seed
        });
        var colors = new Color32[side * side];
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
            colors[y * side + x] = new Color32((byte)(30 + seed * 23), (byte)(60 + x * 22),
                (byte)(34 + y * 25), (byte)(130 + (x + y + seed) % 4 * 31));
        if (alphaOnly) texture.LoadRawTextureData(Array.ConvertAll(colors, color => color.a));
        else texture.SetPixels32(colors);
        texture.Apply();
        return Own(Sprite.Create(texture, new Rect(0, 0, side, side), Vector2.one * 0.5f, 100, 0,
            SpriteMeshType.FullRect, Vector4.one * 2));
    }

    private T Own<T>(T asset) where T : Object
    {
        _owned.Add(asset);
        return asset;
    }
}
