shader_type spatial;
render_mode blend_mix, depth_prepass_alpha, cull_disabled, specular_schlick_ggx;

// BD Map water: procedural waves + fresnel, no texture needed.
uniform vec4 shallow_color : source_color = vec4(0.15, 0.45, 0.55, 0.75);
uniform vec4 deep_color : source_color = vec4(0.02, 0.18, 0.32, 0.92);
uniform float wave_speed = 1.0;
uniform float wave_height = 0.06;
uniform float wave_scale = 0.35;
uniform vec2 flow_direction = vec2(1.0, 0.35);

varying vec3 world_pos;

float wave(vec2 p, float t) {
	return sin(p.x * 1.7 + t * 1.6) * 0.5
		+ sin(p.y * 2.3 - t * 1.2) * 0.35
		+ sin((p.x + p.y) * 1.1 + t * 0.8) * 0.45;
}

void vertex() {
	vec4 wp = MODEL_MATRIX * vec4(VERTEX, 1.0);
	world_pos = wp.xyz;
	float t = TIME * wave_speed;
	VERTEX.y += wave(wp.xz * wave_scale, t) * wave_height;
}

void fragment() {
	float t = TIME * wave_speed;
	vec2 p = world_pos.xz * wave_scale + flow_direction * t * 0.25;
	// procedural normal from wave gradient
	float e = 0.35;
	float h = wave(p, t);
	float hx = wave(p + vec2(e, 0.0), t);
	float hz = wave(p + vec2(0.0, e), t);
	vec3 n = normalize(vec3((h - hx) * 0.9, 1.0, (h - hz) * 0.9));
	NORMAL = n;

	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.0);
	vec4 col = mix(shallow_color, deep_color, clamp(fresnel + 0.25, 0.0, 1.0));
	// sparkle highlights on wave crests
	float sparkle = smoothstep(0.85, 1.25, h) * 0.25;
	ALBEDO = col.rgb + sparkle;
	ALPHA = col.a;
	ROUGHNESS = 0.12;
	METALLIC = 0.0;
	SPECULAR = 0.65;
}
