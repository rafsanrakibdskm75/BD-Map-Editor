shader_type spatial;
render_mode cull_disabled;

// Realistic procedural asphalt for road ribbons.
// UV contract: u 0..1 across carriageway, v = spline distance / 10 m.
// Grain, hairline cracks, repair-patch rectangles, darker tyre bands
// where wheels run, dirt wear at the edges, roughness variation and
// noise bump. World noise keeps detail stable on curves.
uniform vec4 base_color : source_color = vec4(0.145, 0.145, 0.155, 1.0);
uniform vec4 worn_color : source_color = vec4(0.23, 0.23, 0.24, 1.0);
uniform vec4 dirt_color : source_color = vec4(0.38, 0.31, 0.22, 1.0);
uniform float grain_scale = 6.0;
uniform float crack_amount = 0.55;
uniform float patch_amount = 0.5;
uniform float tyre_darkening = 0.32;
uniform float edge_dirt = 0.65;
uniform float bump_strength = 0.3;
uniform float roughness_base = 0.93;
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
	return noise(p) * 0.55 + noise(p * 2.3 + 5.2) * 0.3
		+ noise(p * 5.1 + 11.7) * 0.15;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec2 p = world_pos.xz;
	float u = UV.x;
	float dist_m = UV.y * 10.0;

	// Aggregate grain: fine stones in bitumen.
	float grain = noise(p * grain_scale * 4.0);
	float micro = noise(p * grain_scale * 14.0);
	vec3 col = mix(base_color.rgb, worn_color.rgb,
		clamp(fbm(p * 0.22) * 1.2 - 0.1, 0.0, 1.0));
	col *= 0.88 + grain * 0.24;
	col *= 0.95 + micro * 0.1;
	// Large-scale world variation: no two stretches identical.
	float macro = fbm(p * 0.012 + 41.0);
	col *= 0.85 + macro * 0.3;
	// Pale stone flecks.
	col += vec3(0.05) * smoothstep(0.82, 0.97, micro);

	// Hairline cracks: thin dark lines where a ridged noise crosses 0.5.
	float ridge = abs(fbm(p * 0.85 + 3.7) - 0.5);
	float crack = (1.0 - smoothstep(0.0, 0.018, ridge)) * crack_amount;
	float ridge2 = abs(fbm(p * 0.32 + 17.9) - 0.5);
	crack = max(crack, (1.0 - smoothstep(0.0, 0.012, ridge2)) * crack_amount * 0.8);
	col *= 1.0 - crack * 0.55;

	// Repair patches: darker rectangles in a coarse cell grid along road.
	vec2 cell = vec2(floor(u * 3.0), floor(dist_m / 14.0));
	float cell_hash = hash(cell + 4.2);
	float in_patch = step(1.0 - patch_amount * 0.35, cell_hash);
	vec2 cell_uv = vec2(fract(u * 3.0), fract(dist_m / 14.0));
	float patch_edge = smoothstep(0.03, 0.09, cell_uv.x)
		* smoothstep(0.97, 0.91, cell_uv.x)
		* smoothstep(0.02, 0.06, cell_uv.y)
		* smoothstep(0.98, 0.94, cell_uv.y);
	col = mix(col, col * 0.72, in_patch * patch_edge);
	col *= 1.0 - in_patch * (1.0 - patch_edge) * 0.25; // tar seam

	// Tyre bands: polished darker strips where wheels run (both dirs).
	float band = exp(-pow((u - 0.27) * 7.0, 2.0))
		+ exp(-pow((u - 0.73) * 7.0, 2.0));
	band *= 0.75 + 0.25 * noise(vec2(dist_m * 0.08, u * 2.0));
	col *= 1.0 - clamp(band, 0.0, 1.0) * tyre_darkening;

	// Edge dirt wear: dust/soil creeping in from both shoulders.
	float edge = smoothstep(0.16, 0.0, u) + smoothstep(0.84, 1.0, u);
	float dirt_n = fbm(p * 0.9 + 23.4);
	col = mix(col, dirt_color.rgb * (0.85 + grain * 0.3),
		clamp(edge, 0.0, 1.0) * edge_dirt * (0.35 + dirt_n * 0.65));
	// Centre dust between wheel paths.
	col = mix(col, dirt_color.rgb, exp(-pow((u - 0.5) * 5.0, 2.0)) * 0.08);

	float e = 0.22;
	float h0 = fbm(p * grain_scale);
	float hx = fbm((p + vec2(e, 0.0)) * grain_scale);
	float hz = fbm((p + vec2(0.0, e)) * grain_scale);
	NORMAL = normalize(NORMAL + vec3((h0 - hx), (h0 - hz), 0.0) * bump_strength * 0.6);

	// Wet asphalt: much darker, puddle-smooth in wheel bands.
	col *= 1.0 - wet * 0.42;
	ALBEDO = col * tint.rgb;
	float rough_n = fbm(p * 0.5 + 97.0); // independent of albedo
	ROUGHNESS = clamp(roughness_base - band * 0.14 + (rough_n - 0.5) * 0.16
		- wet * (0.38 + band * 0.22), 0.18, 0.98);
	SPECULAR = mix(0.28, 0.65, wet);
}
