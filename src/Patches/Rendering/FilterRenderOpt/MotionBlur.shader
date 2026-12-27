// Direct3D 11. The motion blur of the game after its velocity pass, bit for bit, with fewer reads.
// 1. The longest velocity of a tile is searched along its columns, then over the columns.
// 2. In every chart so far nothing stands in the depth texture. Then all depth terms are 1 and need no reads.
// 3. While nothing moves by half a pixel, every sample would read the velocity of the pixel itself.
// Target 4.0 on purpose: with 5.0 a driver may reorder the arithmetic, and single pixels change by 1.
Shader "Hidden/Potato/MotionBlur" {
    Properties { _MainTex ("", 2D) = "white" {} }
    SubShader {
        Cull Off
        ZWrite Off
        ZTest Always
        HLSLINCLUDE
#include "UnityCG.cginc"
Texture2D _MainTex;
Texture2D _VelTex;
Texture2D _NeighbourMaxTex;
Texture2D _CameraDepthTexture;
Texture2D _NoiseTex;
Texture2D _PotatoSeen;
Texture2D _PotatoCenters;
Texture2D _PotatoColumns;
Texture2D _PotatoTiles;
SamplerState sampler_MainTex;
SamplerState sampler_VelTex;
SamplerState sampler_NeighbourMaxTex;
SamplerState sampler_CameraDepthTexture;
SamplerState sampler_NoiseTex;
float4 _MainTex_TexelSize, _VelTex_TexelSize;
float _MaxRadiusOrKInPaper, _Jitter, _SoftZDistance, _Stamp;

// At the far plane.
float4 cover(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, UNITY_NEAR_CLIP_VALUE == 1.0 ? 0.0 : 1.0, 1.0); }

float2 Longest(float2 best, float2 v) { return dot(v, v) < dot(best, best) ? best : v; }

struct Pixel { float4 position : SV_Position; float2 uv : TEXCOORD0; };

// Either program draws nothing in the frames of the other one.
Pixel Blit(appdata_img v, bool deep) {
    Pixel o;
    o.position = UnityObjectToClipPos(v.vertex);
    o.uv = v.texcoord;
    bool seen = _PotatoSeen.Load(int3(0, 0, 0)).x == _Stamp || _MainTex_TexelSize.y < 0.0;
    if (seen != deep) o.position = float4(2.0, 2.0, 2.0, 1.0);
    return o;
}
Pixel shallow(appdata_img v) { return Blit(v, false); }
Pixel deep(appdata_img v) { return Blit(v, true); }

float Distance(float2 uv) { return 1.0 / (_ZBufferParams.x * _CameraDepthTexture.SampleLevel(sampler_CameraDepthTexture, uv, 0).x + _ZBufferParams.y); }

// The first sum must stay a product of its own. Otherwise the compiler joins it with the first sample, unlike in the game's loop.
#define SAMPLES(ATTRIBUTE, VELOCITY, DEPTH) \
    float2 vn = _NeighbourMaxTex.SampleLevel(sampler_NeighbourMaxTex, at, 0).xy; \
    float2 vx = _VelTex.SampleLevel(sampler_VelTex, at, 0).xy; \
    float noise = _NoiseTex.SampleLevel(sampler_NoiseTex, x * 11.0, 0).r * 2.0 - 1.0; \
    float weight = 0.75, lx = length(vx); \
    float4 sum = max(_MainTex.SampleLevel(sampler_MainTex, x, 0) * weight, -3e38); \
    ATTRIBUTE for (int l = 0; l < 11; l++) { \
        if (l == 5) continue; \
        float t = lerp(-1.0, 1.0, (l + noise * _Jitter) / (_Jitter + 10.0)); \
        float2 y = x + vn * t; \
        float2 vy = VELOCITY; \
        float front = 1.0, behind = 1.0; \
        DEPTH \
        float moved = length(vn * t), away = length(x - y), ly = length(vy); \
        float a = front * max(1.0 - moved / ly, 0.0) + behind * max(1.0 - away / lx, 0.0) + \
            (1.0 - smoothstep(0.95 * ly, 1.05 * ly, moved)) * (1.0 - smoothstep(0.95 * lx, 1.05 * lx, away)) * 2.0; \
        sum = mad(_MainTex.SampleLevel(sampler_MainTex, y, 0), a, sum); \
        weight += a; \
    } \
    return sum / weight;
        ENDHLSL

        // 0: The coordinate that the game's tile pass gets for each tile. It lies between texels, so its rounding decides which ones are read.
        Pass {
            HLSLPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float2 frag(v2f_img i) : SV_Target0 { return i.uv; }
            ENDHLSL
        }
        // 1: Whether anything stands in the depth texture, which is the depth buffer here.
        Pass {
            ZTest NotEqual
            ColorMask 0
            HLSLPROGRAM
#pragma vertex cover
#pragma fragment frag
#pragma target 5.0
#pragma only_renderers d3d11
RWTexture2D<float> _Seen : register(u1);
[earlydepthstencil] float4 frag() : SV_Target0 {
    _Seen[uint2(0, 0)] = _Stamp;
    return 0.0;
}
            ENDHLSL
        }
        // 2
        Pass {
            HLSLPROGRAM
#pragma vertex cover
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float2 frag(float4 position : SV_Position) : SV_Target0 {
    int n = int(_MaxRadiusOrKInPaper);
    int2 at = int2(position.xy);
    float2 corner = _PotatoCenters.Load(int3(at.x / uint(n), at.y, 0)).xy - _VelTex_TexelSize.xy * (_MaxRadiusOrKInPaper * 0.5);
    float x = float(at.x % uint(n));
    float2 best = 0.0;
    [loop] for (int y = 0; y < n; y++)
        best = Longest(best, _VelTex.SampleLevel(sampler_VelTex, float2(x, float(y)) * _VelTex_TexelSize.xy + corner, 0).xy);
    return best;
}
            ENDHLSL
        }
        // 3
        Pass {
            HLSLPROGRAM
#pragma vertex cover
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float2 frag(float4 position : SV_Position) : SV_Target0 {
    int n = int(_MaxRadiusOrKInPaper);
    int2 tile = int2(position.xy);
    float2 best = 0.0;
    [loop] for (int x = 0; x < n; x++) best = Longest(best, _PotatoColumns.Load(int3(tile.x * n + x, tile.y, 0)).xy);
    return best;
}
            ENDHLSL
        }
        // 4: The longest of a tile and its neighbours, in the game's order.
        Pass {
            HLSLPROGRAM
#pragma vertex cover
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float2 frag(float4 position : SV_Position) : SV_Target0 {
    int2 size;
    _PotatoTiles.GetDimensions(size.x, size.y);
    float2 best = 0.0;
    [unroll] for (int x = 1; x >= -1; x--)
        [unroll] for (int y = 1; y >= -1; y--)
            best = Longest(best, _PotatoTiles.Load(int3(clamp(int2(position.xy) + int2(x, y), 0, size - 1), 0)).xy);
    return best;
}
            ENDHLSL
        }
        // 5: Nothing in the depth texture.
        Pass {
            HLSLPROGRAM
#pragma vertex shallow
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float4 frag(Pixel i) : SV_Target0 {
    float2 x = i.uv, at = x;
    SAMPLES([unroll], _VelTex.SampleLevel(sampler_VelTex, y, 0).xy, behind = 1.0;)
}
            ENDHLSL
        }
        // 6: Also, nothing moves by half a pixel.
        Pass {
            HLSLPROGRAM
#pragma vertex shallow
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float4 frag(Pixel i) : SV_Target0 {
    float2 x = i.uv, at = x;
    SAMPLES([unroll], vx, behind = 1.0;)
}
            ENDHLSL
        }
        // 7: The game's own pass.
        Pass {
            HLSLPROGRAM
#pragma vertex deep
#pragma fragment frag
#pragma target 4.0
#pragma only_renderers d3d11
float4 frag(Pixel i) : SV_Target0 {
    float2 x = i.uv, at = x;
    bool flip = _MainTex_TexelSize.y < 0.0;
    if (flip) at.y = 1.0 - at.y;
    float zx = Distance(x);
    SAMPLES([loop], _VelTex.SampleLevel(sampler_VelTex, flip ? float2(y.x, 1.0 - y.y) : y, 0).xy,
        float zy = Distance(y);
        front = saturate(1.0 - (zy - zx) / _SoftZDistance);
        behind = saturate(1.0 - (zx - zy) / _SoftZDistance);)
}
            ENDHLSL
        }
    }
}
