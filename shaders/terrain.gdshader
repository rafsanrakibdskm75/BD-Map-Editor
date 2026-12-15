shader_type spatial;
render_mode cull_disabled;

// Realistic BD terrain: multi-layer procedural blend of natural grass,
// dry grass, soil, mud and dirt patches. World-space so it never
// stretches on ribbons/patches/ground. No neon green: muted, slightly
// desaturated palette with 8-15% large-scale colour variation,
// fine grain detail, noise bump and roughness variation 0.85-0.95.
uniform vec4 grass_color : source_color = vec4(0.19, 0.29, 0.14, 1.0); // anti-cartoon muted
uniform vec4 dry_color : source_color = vec4(0.4, 0.39, 0.23, 1.0);
uniform vec4 soil_color : source_color = vec4(0.36, 0.27, 0.18, 1.0);
uniform vec4 mud_color : source_color = vec4(0.24, 0.19, 0.13, 1.0);
uniform vec4 dirt_color : source_color = vec4(0.5, 0.4, 0.27, 1.0);
uniform float blend_scale = 0.045;      // large patches
uniform float detail_scale = 1.4;       // fine grain
uniform float dry_amount = 0.35;
uniform float soil_amount = 0.3;
uniform float mud_amount = 0.18;
uniform float variation = 0.12;         // 8-15% colour variation
uniform float bump_strength = 0.35;
uniform float roughness_min = 0.85;
uniform float roughness_max = 0.95;
uniform vec4 tint : source_color = vec4(1.0);

varying vec3 world_pos;
varying vec3 world_normal;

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
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec2 p = world_pos.xz;
	// Large patch structure decides which ground type dominates here.
	float patch = fbm(p * blend_scale);
	float patch2 = fbm(p * blend_scale * 2.7 + 31.7);
	float dry_m = smoothstep(0.55, 0.85, patch) * dry_amount * 2.0;
	float soil_m = smoothstep(0.62, 0.9, patch2) * soil_amount * 2.0;
	float mud_m = smoothstep(0.7, 0.95, fbm(p * blend_scale * 1.6 + 57.3))
		* mud_amount * 2.0;
	float dirt_m = smoothstep(0.78, 0.97, noise(p * blend_scale * 5.0 + 91.0)) * 0.5;

	vec3 col = grass_color.rgb;
	col = mix(col, dry_color.rgb, clamp(dry_m, 0.0, 1.0));
	col = mix(col, soil_color.rgb, clamp(soil_m, 0.0, 1.0));
	col = mix(col, mud_color.rgb, clamp(mud_m, 0.0, 1.0));
	col = mix(col, dirt_color.rgb, clamp(dirt_m, 0.0, 1.0));

	// Medium clumps + fine grain (grass blades / soil crumbs read).
	float clump = fbm(p * 0.55);
	float grain = noise(p * detail_scale * 6.0);
	float micro = noise(p * detail_scale * 22.0);
	col *= 1.0 + (clump - 0.5) * variation * 2.0;
	col *= 0.92 + grain * 0.16;
	col *= 0.96 + micro * 0.08;
	// Macro variation (100m scale) breaks tiling/repetition read.
	float macro = fbm(p * 0.008 + 71.0);
	col *= 0.86 + macro * 0.28;
	col = mix(col, col * vec3(1.05, 1.0, 0.88), smoothstep(0.62, 0.9, macro) * 0.4);
	// Slight yellowing on high, sun-dried spots; darker in dips.
	col = mix(col, col * vec3(1.06, 1.02, 0.82), smoothstep(0.6, 0.95, clump) * 0.35);

	// Noise bump: perturb the normal with the grain gradient.
	float e = 0.35;
	float h0 = fbm(p * detail_scale);
	float hx = fbm((p + vec2(e, 0.0)) * detail_scale);
	float hz = fbm((p + vec2(0.0, e)) * detail_scale);
	NORMAL = normalize(NORMAL + vec3((h0 - hx), (h0 - hz), 0.0) * bump_strength * 0.6);

	ALBEDO = col * tint.rgb;
	// Roughness varies independently of albedo (own noise field).
	float rough_n = fbm(p * 0.35 + 113.0);
	ROUGHNESS = mix(roughness_min, roughness_max,
		clamp(rough_n + mud_m * -0.6, 0.0, 1.0));
	SPECULAR = 0.22;
}
