Shader "Seamstress/Cloth Transparent"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Albedo", 2D) = "white" {}
        _NormalMap ("Normal", 2D) = "bump" {}
        _MetallicMap ("Metallic", 2D) = "white" {}
        _RoughnessMap ("Roughness", 2D) = "white" {}
        _OpacityMap ("Opacity", 2D) = "white" {}
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _OpacityMapChannel ("Opacity Map Channel", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        LOD 200
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        CGPROGRAM
        #pragma surface surf Standard alpha:fade
        #pragma target 3.0

        sampler2D _MainTex;
        sampler2D _NormalMap;
        sampler2D _MetallicMap;
        sampler2D _RoughnessMap;
        sampler2D _OpacityMap;
        fixed4 _Color;
        half _Metallic;
        half _Glossiness;
        half _OpacityMapChannel;

        struct Input
        {
            float2 uv_MainTex;
            float2 uv_NormalMap;
            float2 uv_MetallicMap;
            float2 uv_RoughnessMap;
            float2 uv_OpacityMap;
        };

        half OpacityMapValue(fixed4 sample)
        {
            return _OpacityMapChannel < 0.5 ? sample.r
                 : _OpacityMapChannel < 1.5 ? sample.g
                 : _OpacityMapChannel < 2.5 ? sample.b : sample.a;
        }

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            half roughness = saturate((1.0 - _Glossiness) * tex2D(_RoughnessMap, IN.uv_RoughnessMap).g);
            fixed4 opacity = tex2D(_OpacityMap, IN.uv_OpacityMap);
            o.Albedo = c.rgb;
            o.Normal = UnpackNormal(tex2D(_NormalMap, IN.uv_NormalMap));
            o.Metallic = saturate(_Metallic * tex2D(_MetallicMap, IN.uv_MetallicMap).b);
            o.Smoothness = 1.0 - roughness;
            o.Alpha = c.a * OpacityMapValue(opacity);
        }
        ENDCG
    }
    FallBack "Transparent/Diffuse"
}
