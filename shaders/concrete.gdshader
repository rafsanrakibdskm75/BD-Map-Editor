shader_type spatial;
render_mode cull_disabled;

// Weathered concrete for bridge decks, pillars, beams, sidewalks,
// dividers. Colour variation, formwork/expansion joint lines,
// rain-weathering streaks, grime near the ground, darker underside
// (down-facing surfaces), noise bump, roughness variation.
uniform vec4 base_color : source_color = vec4(0.34, 0.34, 0.325, 1.0); // anti-cartoon: not white
uniform vec4 dark_color : source_color = vec4(0.23, 0.23, 0.22, 1.0);
uniform float joint_spacing = 6.0;   // metres between joint lines
uniform float streak_amount = 0.4;
uniform float grime_amount = 0.45;
uniform float bump_strength = 0.25;
uniform float roughness_base = 0.9;
uniform vec4 tint : source_color = vec4(1.0);
uniform float wet = 0.0; // monsoon: darken + roughness drop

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
	return noise(p) * 0.55 + noise(p * 2.4 + 9.1) * 0.3
		+ noise(p * 5.3 + 19.3) * 0.15;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec2 p = world_pos.xz;
	float grain = noise(p * 9.0 + world_pos.y * 3.0);
	vec3 col = mix(base_color.rgb, dark_color.rgb,
		clamp(fbm(p * 0.3 + world_pos.y * 0.15) * 1.25 - 0.12, 0.0, 1.0));
	col *= 0.93 + grain * 0.14;
	float macro = fbm(p * 0.015 + 53.0); // large-scale weathering
	col *= 0.84 + macro * 0.3;
	// Aggregate flecks + pinholes.
	col += vec3(0.04) * smoothstep(0.85, 0.98, noise(p * 26.0));
	col *= 1.0 - smoothstep(0.9, 0.99, noise(p * 34.0 + 8.0)) * 0.3;

	// Expansion / formwork joints: dark lines on a world grid
	// (deck UV v also honoured when present: v*10 = metres along road).
	float jx = abs(fract(world_pos.x / joint_spacing) - 0.5);
	float jz = abs(fract(world_pos.z / joint_spacing) - 0.5);
	float joint = max(1.0 - smoothstep(0.0, 0.012, jx),
		1.0 - smoothstep(0.0, 0.012, jz));
	float deck_joint = 1.0 - smoothstep(0.0, 0.008,
		abs(fract(UV.y * 10.0 / joint_spacing) - 0.5));
	joint = max(joint * step(0.5, abs(world_normal.y)) , deck_joint);
	col *= 1.0 - joint * 0.4;

	// Rain streaks running down vertical faces.
	float vertical = 1.0 - abs(world_normal.y);
	float streak = noise(vec2((world_pos.x + world_pos.z) * 2.6, world_pos.y * 0.12));
	streak = smoothstep(0.55, 0.9, streak) * vertical * streak_amount;
	col *= 1.0 - streak * 0.45;
	// Algae tint in damp streaks (BD monsoon concrete).
	col = mix(col, col * vec3(0.82, 0.95, 0.78), streak * 0.5);

	// Grime near ground + darker underside.
	float grime = smoothstep(2.2, 0.0, world_pos.y) * grime_amount
		* (0.5 + fbm(p * 0.8) * 0.5);
	col *= 1.0 - grime * 0.5;
	col *= mix(1.0, 0.62, smoothstep(0.1, -0.7, world_normal.y));

	float e = 0.25;
	float h0 = fbm(p * 3.0 + world_pos.y);
	float hx = fbm((p + vec2(e, 0.0)) * 3.0 + world_pos.y);
	float hz = fbm((p + vec2(0.0, e)) * 3.0 + world_pos.y);
	NORMAL = normalize(NORMAL + vec3((h0 - hx), (h0 - hz), 0.0) * bump_strength * 0.6);

	col *= 1.0 - wet * 0.34; // wet concrete darkens strongly
	ALBEDO = col * tint.rgb;
	ROUGHNESS = clamp(roughness_base + (grain - 0.5) * 0.1 - streak * 0.15
		- wet * 0.42, 0.25, 0.98);
	SPECULAR = mix(0.3, 0.6, wet);
}
