Shader "UIDataRender/Cache As Mesh"
{
    Properties
    {
        [PerRendererData] _MainTex("TMP Atlas", 2D) = "white" {}
        _MainTex0("Legacy Font Atlas", 2D) = "white" {}
        _MainTex1("Image 1", 2D) = "white" {}
        _MainTex2("Image 2", 2D) = "white" {}
        _MainTex3("Image 3", 2D) = "white" {}
        _MainTex4("Image 4", 2D) = "white" {}
        _MainTex5("Image 5", 2D) = "white" {}
        _MainTex6("Image 6", 2D) = "white" {}
        _MainTex7("Image 7", 2D) = "white" {}
        _SampleAdd0To3("Alpha-only slots 0-3", Vector) = (0, 0, 0, 0)
        _SampleAdd4To7("Alpha-only slots 4-7", Vector) = (0, 0, 0, 0)

        [HDR] _FaceColor("Face Color", Color) = (1, 1, 1, 1)
        [HDR] _OutlineColor("Outline Color", Color) = (0, 0, 0, 1)
        _FaceTex("Face Texture", 2D) = "white" {}
        _OutlineTex("Outline Texture", 2D) = "white" {}
        _FaceUVSpeedX("Face UV Speed X", Float) = 0
        _FaceUVSpeedY("Face UV Speed Y", Float) = 0
        _OutlineUVSpeedX("Outline UV Speed X", Float) = 0
        _OutlineUVSpeedY("Outline UV Speed Y", Float) = 0
        _FaceDilate("Face Dilate", Float) = 0
        _OutlineWidth("Outline Width", Float) = 0
        _OutlineSoftness("Outline Softness", Float) = 0
        _WeightNormal("Normal Weight", Float) = 0
        _WeightBold("Bold Weight", Float) = 0.5
        _GradientScale("Gradient Scale", Float) = 5
        _ScaleRatioA("Scale Ratio", Float) = 1
        _ScaleX("Scale X", Float) = 1
        _ScaleY("Scale Y", Float) = 1
        _Sharpness("Sharpness", Float) = 0
        _PerspectiveFilter("Perspective Filter", Float) = 0.875
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Pass
        {
            Cull Off
            Lighting Off
            ZWrite Off
            ZTest [unity_GUIZTestMode]
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ HUD_8_TEX_SLOTS
            #pragma multi_compile_local _ HUD_CACHE_TMP_MOBILE HUD_CACHE_TMP_FULL
            #pragma multi_compile_local _ HUD_CACHE_TMP_OUTLINE
            #include "UnityCG.cginc"

            sampler2D _MainTex, _MainTex0, _MainTex1, _MainTex2, _MainTex3;
            #if defined(HUD_8_TEX_SLOTS)
            sampler2D _MainTex4, _MainTex5, _MainTex6, _MainTex7;
            #endif
            sampler2D _FaceTex, _OutlineTex;
            float4 _SampleAdd0To3, _SampleAdd4To7;
            float4 _FaceTex_ST, _OutlineTex_ST;
            float _FaceUVSpeedX, _FaceUVSpeedY, _OutlineUVSpeedX, _OutlineUVSpeedY;
            fixed4 _FaceColor, _OutlineColor;
            float _FaceDilate, _OutlineWidth, _OutlineSoftness;
            float _WeightNormal, _WeightBold, _GradientScale, _ScaleRatioA;
            float _ScaleX, _ScaleY, _Sharpness, _PerspectiveFilter;

            struct Vertex
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 sdf : TEXCOORD1;
                float2 slot : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Fragment
            {
                float4 position : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 slot : TEXCOORD1;
                #if defined(HUD_CACHE_TMP_MOBILE)
                half4 sdf : TEXCOORD2;
                fixed4 face : COLOR1;
                fixed4 outline : TEXCOORD3;
                #elif defined(HUD_CACHE_TMP_FULL)
                float3 sdf : TEXCOORD2;
                float4 textures : TEXCOORD3;
                #endif
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Fragment Vert(Vertex input)
            {
                Fragment output;
                UNITY_INITIALIZE_OUTPUT(Fragment, output);
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.position);
                output.uv = input.uv;
                output.slot = input.slot;
                output.color = input.color;

                #if defined(HUD_CACHE_TMP_MOBILE) || defined(HUD_CACHE_TMP_FULL)
                if (input.slot.y == 1)
                {
                    // Match the scale and weight used by the source TMP distance-field pass.
                    float2 pixelSize = output.position.w;
                    pixelSize /= float2(_ScaleX, _ScaleY) *
                        abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
                    float scale = rsqrt(dot(pixelSize, pixelSize));
                    scale *= abs(input.sdf.y) * _GradientScale * (_Sharpness + 1);
                    if (UNITY_MATRIX_P[3][3] == 0)
                        scale = lerp(abs(scale) * (1 - _PerspectiveFilter), scale,
                            abs(dot(UnityObjectToWorldNormal(input.normal), normalize(WorldSpaceViewDir(input.position)))));
                    float weight = lerp(_WeightNormal, _WeightBold, step(input.sdf.y, 0)) / 4.0;
                    weight = (weight + _FaceDilate) * _ScaleRatioA * 0.5;
                    #if defined(HUD_CACHE_TMP_MOBILE)
                    scale /= 1 + (_OutlineSoftness * _ScaleRatioA * scale);
                    float bias = (0.5 - weight) * scale - 0.5;
                    float outline = _OutlineWidth * _ScaleRatioA * 0.5 * scale;
                    output.sdf = half4(scale, bias - outline, bias + outline, bias);
                    fixed4 face = input.color * _FaceColor;
                    face.rgb *= face.a;
                    fixed4 outlineColor = _OutlineColor;
                    outlineColor.a *= input.color.a;
                    outlineColor.rgb *= outlineColor.a;
                    output.face = face;
                    output.outline = lerp(face, outlineColor, sqrt(min(1.0, outline * 2)));
                    #else
                    float bias = (0.5 - weight) + (0.5 / scale);
                    float alphaClip = (1.0 - _OutlineWidth * _ScaleRatioA - _OutlineSoftness * _ScaleRatioA);
                    alphaClip = alphaClip / 2.0 - (0.5 / scale) - weight;
                    output.sdf = float3(alphaClip, scale, bias);
                    float2 mapped = float2(floor(input.sdf.x / 4096), 0);
                    mapped.y = input.sdf.x - 4096 * mapped.x;
                    mapped *= 0.001953125;
                    output.textures = float4(TRANSFORM_TEX(mapped, _FaceTex), TRANSFORM_TEX(mapped, _OutlineTex));
                    #endif
                }
                #endif
                return output;
            }

            fixed4 SampleSlot(float2 uv, int slot)
            {
                switch (slot)
                {
                    case 0: return tex2D(_MainTex0, uv);
                    case 1: return tex2D(_MainTex1, uv);
                    case 2: return tex2D(_MainTex2, uv);
                    case 3: return tex2D(_MainTex3, uv);
                    #if defined(HUD_8_TEX_SLOTS)
                    case 4: return tex2D(_MainTex4, uv);
                    case 5: return tex2D(_MainTex5, uv);
                    case 6: return tex2D(_MainTex6, uv);
                    case 7: return tex2D(_MainTex7, uv);
                    #endif
                }
                return 0;
            }

            fixed4 Frag(Fragment input) : SV_Target
            {
                #if defined(HUD_CACHE_TMP_MOBILE) || defined(HUD_CACHE_TMP_FULL)
                if (input.slot.y < 0.5)
                #endif
                {
                    int slot = (int)round(input.slot.x);
                    fixed4 texel = SampleSlot(input.uv, slot);
                    texel.rgb += slot < 4 ? _SampleAdd0To3[slot] : _SampleAdd4To7[slot - 4];
                    fixed4 color = texel * input.color;
                    color.rgb *= color.a;
                    return color;
                }

                #if defined(HUD_CACHE_TMP_MOBILE)
                half distance = tex2D(_MainTex, input.uv).a * input.sdf.x;
                #if defined(HUD_CACHE_TMP_OUTLINE)
                half4 color = lerp(input.outline, input.face, saturate(distance - input.sdf.z));
                return color * saturate(distance - input.sdf.y);
                #else
                return input.face * saturate(distance - input.sdf.w);
                #endif
                #elif defined(HUD_CACHE_TMP_FULL)
                float sample = tex2D(_MainTex, input.uv).a;
                clip(sample - input.sdf.x);
                half distance = (input.sdf.z - sample) * input.sdf.y;
                half outline = (_OutlineWidth * _ScaleRatioA) * input.sdf.y;
                half softness = (_OutlineSoftness * _ScaleRatioA) * input.sdf.y;
                half faceAlpha = 1 - saturate((distance - outline * 0.5 + softness * 0.5) / (1.0 + softness));
                half outlineAlpha = saturate(distance + outline * 0.5) * sqrt(min(1.0, outline));
                half4 face = _FaceColor;
                face.rgb *= input.color.rgb;
                face *= tex2D(_FaceTex, input.textures.xy + float2(_FaceUVSpeedX, _FaceUVSpeedY) * _Time.y);
                half4 outlineColor = _OutlineColor * tex2D(_OutlineTex,
                    input.textures.zw + float2(_OutlineUVSpeedX, _OutlineUVSpeedY) * _Time.y);
                face.rgb *= face.a;
                outlineColor.rgb *= outlineColor.a;
                return (lerp(face, outlineColor, outlineAlpha) * faceAlpha) * input.color.a;
                #endif
            }
            ENDCG
        }
    }
    Fallback Off
}
