shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, specular_schlick_ggx;

// Realistic BD water (pond / river / lake / sea): depth-based colour
// (shallow muddy-green -> deep dark green-brown, no cyan), animated
// two-layer normals, fresnel sky reflection, shoreline foam from the
// depth buffer, flow direction + speed, depth fog, wave intensity.
// Quality: wave_detail 0 = cheap (Low), 1 = full (Medium/High).
uniform vec4 shallow_color : source_color = vec4(0.22, 0.34, 0.24, 0.85);
uniform vec4 deep_color : source_color = vec4(0.05, 0.16, 0.13, 0.94);
uniform vec4 foam_color : source_color = vec4(0.9, 0.93, 0.9, 1.0);
uniform float wave_speed = 1.0;
uniform float wave_height = 0.06;
uniform float wave_scale = 0.35;
uniform float wave_intensity = 1.0;
uniform float wave_detail = 1.0;
uniform vec2 flow_direction = vec2(1.0, 0.35);
uniform float flow_speed = 0.25;
uniform float depth_fade = 2.2;
uniform float foam_width = 0.55;
uniform float roughness_value = 0.55;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
varying vec3 world_pos;
float hash(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
float noise(vec2 p){vec2 i=floor(p);vec2 f=fract(p);f=f*f*(3.0-2.0*f);
 return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y);}
float wave(vec2 p,float t){return sin(p.x*1.7+t*1.6)*0.5+sin(p.y*2.3-t*1.2)*0.35+sin((p.x+p.y)*1.1+t*0.8)*0.45;}
void vertex(){
 vec4 wp=MODEL_MATRIX*vec4(VERTEX,1.0); world_pos=wp.xyz;
 float t=TIME*wave_speed;
 VERTEX.y+=wave(wp.xz*wave_scale,t)*wave_height*wave_intensity;
}
void fragment(){
 float t=TIME*wave_speed;
 vec2 flow=normalize(flow_direction+vec2(0.0001))*flow_speed;
 vec2 p=world_pos.xz*wave_scale+flow*t;
 float e=0.35;
 float h=wave(p,t); float hx=wave(p+vec2(e,0.0),t); float hz=wave(p+vec2(0.0,e),t);
 vec3 n=normalize(vec3((h-hx)*0.85,1.0,(h-hz)*0.85));
 if(wave_detail>0.5){
  vec2 p2=world_pos.xz*wave_scale*3.1-flow*t*1.7;
  float g=noise(p2+t*0.35);
  float gx=noise(p2+vec2(0.4,0.0)+t*0.35);
  float gz=noise(p2+vec2(0.0,0.4)+t*0.35);
  n=normalize(n+vec3((g-gx)*0.55,0.0,(g-gz)*0.55)*wave_intensity);
 }
 NORMAL=normalize((VIEW_MATRIX*vec4(n,0.0)).xyz);
 float raw_depth=texture(depth_texture,SCREEN_UV).r;
 vec4 view_pos=INV_PROJECTION_MATRIX*vec4(SCREEN_UV*2.0-1.0,raw_depth,1.0);
 view_pos.xyz/=view_pos.w;
 float water_depth=max((-view_pos.z)-(-VERTEX.z),0.0);
 float ndv=clamp(dot(n,normalize(CAMERA_POSITION_WORLD-world_pos)),0.15,1.0);
 water_depth*=ndv;
 float depth_mix=max(pow(clamp(water_depth/max(depth_fade,0.01),0.0,1.0),0.65),0.55);
 vec4 col=mix(shallow_color,deep_color,depth_mix);
 float fresnel=pow(1.0-clamp(dot(NORMAL,VIEW),0.0,1.0),4.0);
 col.rgb=mix(col.rgb,vec3(0.45,0.55,0.62),fresnel*0.3);
 col.a=mix(col.a,0.97,fresnel*0.6);
 float foam_band=1.0-smoothstep(0.0,foam_width,water_depth);
 float lace=noise(world_pos.xz*2.4+flow*t*3.0);
 float foam=foam_band*smoothstep(0.35,0.75,lace+foam_band*0.45+sin(t*1.8+water_depth*9.0)*0.12);
 col.rgb=mix(col.rgb,foam_color.rgb,clamp(foam,0.0,1.0)*0.12);
 col.a=max(col.a,0.88);
 float sparkle=smoothstep(0.95,1.3,h)*0.1*wave_intensity;
 ALBEDO=col.rgb+sparkle; ALPHA=col.a;
 ROUGHNESS=roughness_value; METALLIC=0.0; SPECULAR=0.15;
}
