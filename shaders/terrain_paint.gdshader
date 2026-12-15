shader_type spatial;
render_mode cull_disabled;

// Phase 4 Terrain Pro: vertex colours carry the painted layer blend
// (grass / soil / mud / sand / dirt weights baked per-vertex on CPU),
// this shader adds world-space grain, clump variation and noise bump
// so painted areas still read as natural BD ground, not flat colour.
uniform float detail_scale = 1.4;
uniform float variation = 0.12;
uniform float bump_strength = 0.3;
uniform float roughness_min = 0.85;
uniform float roughness_max = 0.96;
uniform vec4 tint : source_color = vec4(1.0);

varying vec3 world_pos;
varying vec4 paint_color;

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
float fbm(vec2 p) {
	return noise(p) * 0.55 + noise(p * 2.13 + 7.3) * 0.28
		+ noise(p * 4.7 + 13.1) * 0.17;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	paint_color = COLOR;
}

void fragment() {
	vec2 p = world_pos.xz;
	vec3 col = paint_color.rgb;
	float clump = fbm(p * 0.55);
	float grain = noise(p * detail_scale * 6.0);
	float micro = noise(p * detail_scale * 22.0);
	col *= 1.0 + (clump - 0.5) * variation * 2.0;
	col *= 0.92 + grain * 0.16;
	col *= 0.96 + micro * 0.08;
	// Slight yellowing on sun-dried high spots.
	col = mix(col, col * vec3(1.06, 1.02, 0.82),
		smoothstep(0.6, 0.95, clump) * 0.3);

	float e = 0.35;
	float h0 = fbm(p * detail_scale);
	float hx = fbm((p + vec2(e, 0.0)) * detail_scale);
	float hz = fbm((p + vec2(0.0, e)) * detail_scale);
	NORMAL = normalize(NORMAL +
		vec3((h0 - hx), (h0 - hz), 0.0) * bump_strength * 0.6);

	ALBEDO = col * tint.rgb;
	ROUGHNESS = mix(roughness_min, roughness_max,
		clamp(0.5 + (grain - 0.5), 0.0, 1.0));
	SPECULAR = 0.22;
}
