shader_type spatial;
render_mode cull_disabled;
// Leaf-cluster canopy: muted natural greens (no neon), per-instance
// tint, world leaf-detail noise, dark interior / sunlit tips, wind sway.
uniform vec4 base_color : source_color = vec4(0.14, 0.3, 0.13, 1.0);
uniform vec4 tip_color : source_color = vec4(0.34, 0.5, 0.2, 1.0);
uniform float wind_strength = 0.08;
uniform float wind_speed = 1.4;
uniform float leaf_detail = 1.0;
uniform float leaf_cards = 0.0; // 1 = alpha-scissor leaf-card texture
uniform sampler2D leaf_texture : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
varying float height_factor;
varying vec3 instance_color;
varying vec3 world_pos;
float hash(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
float noise(vec2 p){vec2 i=floor(p);vec2 f=fract(p);f=f*f*(3.0-2.0*f);
 return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y);}
void vertex(){
 instance_color=COLOR.rgb;
 world_pos=(MODEL_MATRIX*vec4(VERTEX,1.0)).xyz;
 height_factor=clamp(VERTEX.y*0.5+0.5,0.0,1.0);
 float phase=world_pos.x*0.15+world_pos.z*0.11;
 float sway=sin(TIME*wind_speed+phase)*wind_strength*height_factor;
 float flutter=sin(TIME*wind_speed*3.1+phase*4.0)*wind_strength*0.25*height_factor;
 VERTEX.x+=sway+flutter; VERTEX.z+=sway*0.6;
}
void fragment(){
 vec3 tint=mix(vec3(1.0),instance_color/max(base_color.rgb,vec3(0.05)),step(0.01,length(instance_color)));
 vec3 col=mix(base_color.rgb,tip_color.rgb,height_factor)*clamp(tint,0.5,1.5);
 if(leaf_detail>0.5){
  float clump=noise(world_pos.xz*2.6+world_pos.y*1.7);
  float leaf=noise(world_pos.xz*9.0+world_pos.y*6.0);
  col*=0.78+clump*0.44;
  col*=0.9+leaf*0.2;
  col*=1.0-smoothstep(0.72,0.95,noise(world_pos.xz*4.2-world_pos.y*2.0))*0.35;
 }
 if(leaf_cards>0.5){
  vec4 tex=texture(leaf_texture,UV);
  ALPHA=tex.a; ALPHA_SCISSOR_THRESHOLD=0.45;
  col=tex.rgb*clamp(tint,0.5,1.5)*(0.62+height_factor*0.42);
 }
 ALBEDO=col; ROUGHNESS=0.92; SPECULAR=0.18;
 BACKLIGHT=vec3(0.05,0.09,0.03);
}
