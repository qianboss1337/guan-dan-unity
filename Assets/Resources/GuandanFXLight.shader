Shader "Guandan/FXLight" {
 Properties { [PerRendererData] _MainTex("Sprite",2D)="white"{} }
 SubShader {
 Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "CanUseSpriteAtlas"="True" }
 Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
 Blend SrcAlpha One
 ColorMask RGB
 Pass {
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct V { float4 pos:POSITION; float2 uv:TEXCOORD0; fixed4 tint:COLOR; };
 struct O { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; fixed4 tint:COLOR; };
 sampler2D _MainTex;
 O vert(V v){O o;o.pos=UnityObjectToClipPos(v.pos);o.uv=v.uv;o.tint=v.tint;return o;}
 fixed4 frag(O i):SV_Target{return tex2D(_MainTex,i.uv)*i.tint;}
 ENDCG
 }
 }
}
