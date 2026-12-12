shader_type spatial;
render_mode cull_disabled;

// Procedural surface shader: asphalt / grass / concrete / soil / sand
// World-space value noise so texture does not stretch on ribbons/patches.
uniform vec4 base_color : source_color = vec4(0.13, 0.13, 0.15, 1.0);
uniform vec4 variation_color : source_color = vec4(0.2, 0.2, 0.22, 1.0);
uniform float noise_scale = 0.35;
uniform float variation_strength = 0.45;
uniform float roughness_value = 0.95;

varying vec3 world_pos;

float hash(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}
float noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x),
		mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec2 p = world_pos.xz * noise_scale;
	float n = noise(p) * 0.6 + noise(p * 3.7) * 0.3 + noise(p * 11.0) * 0.1;
	vec3 col = mix(base_color.rgb, variation_color.rgb, clamp(n * variation_strength * 2.0 - variation_strength + 0.5, 0.0, 1.0));
	ALBEDO = col;
	ROUGHNESS = roughness_value;
	SPECULAR = 0.25;
}
