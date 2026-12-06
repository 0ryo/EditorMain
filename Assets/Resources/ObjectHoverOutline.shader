Shader "Hidden/EditorMain/ObjectHoverOutline"
{
    Properties
    {
        _MainTex ("Mask", 2D) = "black" {}
        _OutlineColor ("Outline color", Color) = (1, 0.48, 0.04, 1)
        _Fill ("Fill opacity", Range(0, 1)) = 0
        _Width ("Outline width (px)", Range(1, 8)) = 2
    }
    SubShader
    {
        Tags { "Queue"="Overlay" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float4 _OutlineColor;
            float _Fill;
            float _Width;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 vertex : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata v) { v2f o; o.vertex = UnityObjectToClipPos(v.vertex); o.uv = v.uv; return o; }
            float4 frag(v2f i) : SV_Target
            {
                float center = tex2D(_MainTex, i.uv).r;
                float edge = 0;
                // Two rings (half and full width) so a wide line does not skip over thin parts.
                [unroll] for (int x = -2; x <= 2; x++)
                [unroll] for (int y = -2; y <= 2; y++)
                    edge = max(edge, tex2D(_MainTex, i.uv + float2(x,y) * _MainTex_TexelSize.xy * _Width * 0.5).r);
                // The mask has no depth, so the fill also shows a part hidden behind others.
                float alpha = max(saturate(edge-center), center * _Fill);
                return float4(_OutlineColor.rgb, _OutlineColor.a * alpha);
            }
            ENDHLSL
        }
    }
}
