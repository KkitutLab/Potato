// Hidden/BlendModes/VisualDeco/Grab without its first pass, which copies the screen. An image without a blend mode never reads that copy.
// BuildPortable.py compiles this file with Unity.
Shader "Hidden/Potato/DecoImage" {
    Properties {
        _MainTex ("_MainTex", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _Opacity ("Opacity", Float) = 1
        _Tile ("Tile", Vector) = (1,1,0,0)
    }
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "PreviewType"="Plane" }
        Pass {
            Cull Back
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma only_renderers d3d11 metal
#include "UnityCG.cginc"
struct Varyings {
    float2 uv : TEXCOORD0;
    float4 position : SV_Position;
};
Texture2D _MainTex;
SamplerState sampler_MainTex;
float4 _Color, _Tile;
float _Opacity;
Varyings vert(float3 position : POSITION, float2 uv : TEXCOORD0) {
    Varyings o;
    o.uv = uv;
    o.position = UnityObjectToClipPos(position);
    return o;
}
float4 frag(Varyings i) : SV_Target0 {
    float4 color = _MainTex.Sample(sampler_MainTex, frac(i.uv * _Tile.xy));
    float alpha = color.w * _Color.w;
    return float4(color.xyz * _Color.xyz, alpha * _Opacity);
}
            ENDHLSL
        }
    }
}
