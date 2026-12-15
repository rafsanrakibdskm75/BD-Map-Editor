shader_type spatial;
render_mode cull_disabled;
// Procedural surface (legacy general-purpose; terrain/asphalt/concrete
// have dedicated realistic shaders). Uniform names unchanged for
// NoiseMat() callers. Detail grain + noise bump + roughness variation.
uniform vec4 base_color : source_color = vec4(0.13, 0.13, 0.15, 1.0);
uniform vec4 variation_color : source_color = vec4(0.2, 0.2, 0.22, 1.0);
uniform float noise_scale = 0.35;
uniform float variation_strength = 0.45;
uniform float roughness_value = 0.95;
uniform float bump_strength = 0.25;
varying vec3 world_pos;
varying vec3 world_normal;
float hash(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
float noise(vec2 p){vec2 i=floor(p);vec2 f=fract(p);f=f*f*(3.0-2.0*f);
 return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p){return noise(p)*0.6+noise(p*3.7)*0.3+noise(p*11.0)*0.1;}
void vertex(){
 world_pos=(MODEL_MATRIX*vec4(VERTEX,1.0)).xyz;
 world_normal=normalize((MODEL_MATRIX*vec4(NORMAL,0.0)).xyz);
}
void fragment(){
 vec2 p=world_pos.xz*noise_scale;
 float n=fbm(p);
 vec3 col=mix(base_color.rgb,variation_color.rgb,clamp(n*variation_strength*2.0-variation_strength+0.5,0.0,1.0));
 float grain=noise(world_pos.xz*noise_scale*18.0);
 col*=0.93+grain*0.14;
 float e=0.3;
 float h0=fbm(p*2.0);
 float hx=fbm((world_pos.xz+vec2(e,0.0))*noise_scale*2.0);
 float hz=fbm((world_pos.xz+vec2(0.0,e))*noise_scale*2.0);
 vec3 wn=normalize(world_normal+vec3((h0-hx)*bump_strength,0.0,(h0-hz)*bump_strength));
 NORMAL=normalize((VIEW_MATRIX*vec4(wn,0.0)).xyz);
 ALBEDO=col;
 ROUGHNESS=clamp(roughness_value+(grain-0.5)*0.1,0.6,1.0);
 SPECULAR=0.25;
}
