shader_type spatial;
render_mode cull_disabled;
// Road marking paint: white/yellow thermoplastic with worn chips,
// dirt darkening, opacity and optional reflective (glass-bead) sheen.
// Geometry sits MarkingSurfaceOffset above asphalt (anti z-fight);
// this shader only handles surface response.
uniform vec4 base_color : source_color = vec4(0.85, 0.86, 0.87, 1.0);
uniform float opacity = 1.0;
uniform float worn_amount = 0.25;   // 0 fresh paint .. 1 heavily worn
uniform float reflective = 0.0;     // 0 matte .. 1 glass-bead reflective
uniform float roughness_value = 0.75;
varying vec3 world_pos;
float hash(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
float noise(vec2 p){vec2 i=floor(p);vec2 f=fract(p);f=f*f*(3.0-2.0*f);
 return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p){return noise(p)*0.55+noise(p*3.1)*0.3+noise(p*9.7)*0.15;}
void vertex(){
 world_pos=(MODEL_MATRIX*vec4(VERTEX,1.0)).xyz;
}
void fragment(){
 float chip=fbm(world_pos.xz*2.6);
 float grain=noise(world_pos.xz*38.0);
 // worn paint: dark asphalt shows through chipped areas
 float wear=clamp(worn_amount*1.4-0.15,0.0,1.0);
 float chip_mask=smoothstep(0.72-wear*0.45,0.95-wear*0.45,chip);
 vec3 asphalt=vec3(0.16,0.16,0.17);
 vec3 col=mix(base_color.rgb,asphalt,chip_mask*wear*0.85);
 col*=0.92+grain*0.13;
 // dirt accumulation in low-frequency patches
 float dirt=fbm(world_pos.xz*0.35+7.0);
 col=mix(col,col*vec3(0.82,0.76,0.66),dirt*0.35);
 ALBEDO=col;
 ALPHA=opacity*(1.0-chip_mask*wear*0.35);
 ROUGHNESS=clamp(roughness_value-reflective*0.45+(grain-0.5)*0.12,0.25,1.0);
 SPECULAR=0.25+reflective*0.55;
 EMISSION=base_color.rgb*reflective*0.06;
}
