using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 为旧版 Unity UI Text 创建 SDF 渲染层。
/// 原 Text 仍负责保存文本和兼容现有业务代码，TMP 层只负责更清晰地显示。
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(Text))]
public class CrispTextOverlay : MonoBehaviour
{
    private const string OverlayName = "__CrispSdfText";

    private static TMP_FontAsset cachedEnglishFont;
    private static TMP_FontAsset cachedCjkFont;
    private Text source;
    private TextMeshProUGUI overlay;
    private Material abnormalCardMaterial;
    private TMP_FontAsset abnormalCardMaterialFont;

    private void OnEnable()
    {
        source = GetComponent<Text>();
        EnsureOverlay();
        Synchronize();
    }

    private void LateUpdate()
    {
        EnsureOverlay();
        Synchronize();
    }

    private void OnDisable()
    {
        if (source != null) source.enabled = true;
        if (overlay != null) overlay.enabled = false;
    }

    private void OnDestroy()
    {
        if (source != null) source.enabled = true;
        ReleaseAbnormalCardMaterial();
    }

    private void EnsureOverlay()
    {
        if (source == null) source = GetComponent<Text>();
        if (source == null || overlay != null) return;

        Transform existing = transform.Find(OverlayName);
        if (existing != null) overlay = existing.GetComponent<TextMeshProUGUI>();

        if (overlay == null)
        {
            GameObject go = new GameObject(OverlayName, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            go.transform.SetParent(transform, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            overlay = go.GetComponent<TextMeshProUGUI>();
            overlay.raycastTarget = false;
        }

        overlay.font = ResolveSdfFont(source != null ? source.text : string.Empty);
    }

    private void Synchronize()
    {
        if (source == null || overlay == null) return;

        TMP_FontAsset font = ResolveSdfFont(source.text);
        if (overlay.font != font) overlay.font = font;
        ApplyAbnormalCardSharpness(font);
        bool canRender = font != null && CanRenderAll(font, source.text);
        source.enabled = !canRender;
        overlay.enabled = canRender;
        if (!canRender) return;

        overlay.text = source.text;
        bool englishText = !ContainsCjk(source.text);
        overlay.fontSize = source.fontSize;
        overlay.color = englishText ? GetDeeperEnglishColor(source.color) : source.color;
        overlay.alignment = ConvertAlignment(source.alignment);
        overlay.fontStyle = ConvertStyle(source.fontStyle);
        overlay.enableWordWrapping = source.horizontalOverflow != HorizontalWrapMode.Overflow;
        overlay.overflowMode = source.verticalOverflow == VerticalWrapMode.Overflow
            ? TextOverflowModes.Overflow
            : TextOverflowModes.Truncate;
        overlay.richText = source.supportRichText;
    }

    private void ApplyAbnormalCardSharpness(TMP_FontAsset font)
    {
        Canvas canvas = GetComponentInParent<Canvas>();
        bool isAbnormalWorldCard = canvas != null &&
                                   canvas.renderMode == RenderMode.WorldSpace &&
                                   canvas.name == "AbnormalInfoPanel";
        if (!isAbnormalWorldCard || font == null || font.material == null)
        {
            return;
        }

        if (abnormalCardMaterial != null && abnormalCardMaterialFont == font)
        {
            if (overlay.fontSharedMaterial != abnormalCardMaterial)
            {
                overlay.fontSharedMaterial = abnormalCardMaterial;
            }
            return;
        }

        ReleaseAbnormalCardMaterial();
        abnormalCardMaterial = new Material(font.material)
        {
            name = font.material.name + " (Abnormal Card Sharp)"
        };
        abnormalCardMaterialFont = font;

        if (abnormalCardMaterial.HasProperty("_Sharpness"))
        {
            abnormalCardMaterial.SetFloat("_Sharpness", 0.75f);
        }
        if (abnormalCardMaterial.HasProperty("_FaceDilate"))
        {
            abnormalCardMaterial.SetFloat("_FaceDilate", 0.06f);
        }
        if (abnormalCardMaterial.HasProperty("_OutlineSoftness"))
        {
            abnormalCardMaterial.SetFloat("_OutlineSoftness", 0f);
        }

        overlay.fontSharedMaterial = abnormalCardMaterial;
    }

    private void ReleaseAbnormalCardMaterial()
    {
        if (abnormalCardMaterial == null)
        {
            abnormalCardMaterialFont = null;
            return;
        }

        if (Application.isPlaying)
        {
            Destroy(abnormalCardMaterial);
        }
        else
        {
            DestroyImmediate(abnormalCardMaterial);
        }

        abnormalCardMaterial = null;
        abnormalCardMaterialFont = null;
    }

    private static Color GetDeeperEnglishColor(Color sourceColor)
    {
        Color.RGBToHSV(sourceColor, out float hue, out float saturation, out float value);

        // 保留按钮、深色卡片上的白色/浅色文字，避免降低反差。
        if (value >= 0.82f && sourceColor.a >= 0.95f)
        {
            return sourceColor;
        }

        // 普通英文标签和值使用纯黑色；高饱和度的红/绿/青状态色继续保留。
        if (saturation < 0.60f)
        {
            return Color.black;
        }

        const float darkenFactor = 0.82f;
        Color result = new Color(
            sourceColor.r * darkenFactor,
            sourceColor.g * darkenFactor,
            sourceColor.b * darkenFactor,
            1f
        );

        return result;
    }

    private static TMP_FontAsset ResolveSdfFont(string value)
    {
        if (!ContainsCjk(value))
        {
            if (cachedEnglishFont != null) return cachedEnglishFont;

            cachedEnglishFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            if (cachedEnglishFont == null) cachedEnglishFont = TMP_Settings.defaultFontAsset;
            return cachedEnglishFont;
        }

        if (cachedCjkFont != null) return cachedCjkFont;

#if UNITY_EDITOR
        cachedCjkFont = UnityEditor.AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/msyh SDF.asset");
        if (cachedCjkFont != null) return cachedCjkFont;
#endif

        cachedCjkFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
        if (cachedCjkFont == null) cachedCjkFont = TMP_Settings.defaultFontAsset;
        return cachedCjkFont;
    }

    private static bool ContainsCjk(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;

        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            if ((character >= '\u3400' && character <= '\u9fff') ||
                (character >= '\uf900' && character <= '\ufaff'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanRenderAll(TMP_FontAsset font, string value)
    {
        if (font == null || string.IsNullOrEmpty(value)) return font != null;

        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            if (char.IsWhiteSpace(character) || char.IsControl(character)) continue;
            if (!font.HasCharacter(character, true, false)) return false;
        }

        return true;
    }

    private static TextAlignmentOptions ConvertAlignment(TextAnchor alignment)
    {
        switch (alignment)
        {
            case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
            case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
            case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
            case TextAnchor.MiddleLeft: return TextAlignmentOptions.Left;
            case TextAnchor.MiddleCenter: return TextAlignmentOptions.Center;
            case TextAnchor.MiddleRight: return TextAlignmentOptions.Right;
            case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
            case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
            case TextAnchor.LowerRight: return TextAlignmentOptions.BottomRight;
            default: return TextAlignmentOptions.Center;
        }
    }

    private static FontStyles ConvertStyle(FontStyle style)
    {
        switch (style)
        {
            case FontStyle.Bold: return FontStyles.Bold;
            case FontStyle.Italic: return FontStyles.Italic;
            case FontStyle.BoldAndItalic: return FontStyles.Bold | FontStyles.Italic;
            default: return FontStyles.Normal;
        }
    }
}
