shader_type sky;

// Natural BD daytime sky: soft blue gradient, warm horizon haze,
// sun disc + glow from the directional light, slow fbm clouds.
// Replaces the flat procedural sky that read cartoonish.
uniform vec4 zenith_color : source_color = vec4(0.16, 0.34, 0.64, 1.0);
uniform vec4 horizon_color : source_color = vec4(0.64, 0.73, 0.83, 1.0);
uniform vec4 ground_color : source_color = vec4(0.32, 0.36, 0.28, 1.0);
uniform vec4 sun_color : source_color = vec4(1.0, 0.92, 0.78, 1.0);
uniform float cloud_amount = 0.45;
uniform float cloud_speed = 0.004;
uniform float haze = 0.55;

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
	return noise(p) * 0.55 + noise(p * 2.2 + 4.7) * 0.3
		+ noise(p * 4.9 + 9.3) * 0.15;
}

void sky() {
	vec3 dir = EYEDIR;
	float h = clamp(dir.y, -1.0, 1.0);
	vec3 col = mix(horizon_color.rgb, zenith_color.rgb,
		pow(clamp(h, 0.0, 1.0), 0.55));
	col = mix(col, ground_color.rgb, smoothstep(0.0, -0.25, h));
	// Warm haze band at the horizon (humid BD air).
	col = mix(col, vec3(0.88, 0.86, 0.8),
		exp(-abs(h) * 9.0) * haze * 0.45);

	// Sun disc + glow from light 0.
	float sun_dot = clamp(dot(dir, LIGHT0_DIRECTION), 0.0, 1.0);
	col += sun_color.rgb * pow(sun_dot, 350.0) * 3.2;   // disc
	col += sun_color.rgb * pow(sun_dot, 24.0) * 0.28;   // inner glow
	col += sun_color.rgb * pow(sun_dot, 4.0) * 0.08;    // wide scatter

	// Clouds: projected fbm, faded near horizon, lit warm near sun.
	if (h > 0.015 && cloud_amount > 0.01) {
		vec2 cuv = dir.xz / (h + 0.18);
		cuv = cuv * 1.4 + vec2(TIME * cloud_speed, TIME * cloud_speed * 0.35);
		float c = fbm(cuv);
		float cover = smoothstep(1.0 - cloud_amount, 1.05 - cloud_amount * 0.4, c);
		float fade = smoothstep(0.015, 0.22, h);
		vec3 cloud_col = mix(vec3(0.82, 0.84, 0.87), vec3(1.02, 1.0, 0.97),
			clamp(c * 1.4 - 0.25, 0.0, 1.0));
		cloud_col += sun_color.rgb * pow(sun_dot, 6.0) * 0.12;
		col = mix(col, cloud_col, cover * fade * 0.85);
	}
	COLOR = col;
}
