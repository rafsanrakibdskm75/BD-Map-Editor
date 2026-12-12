shader_type spatial;

// Vegetation canopy shader with gentle wind sway (world-space phase).
uniform vec4 base_color : source_color = vec4(0.16, 0.42, 0.18, 1.0);
uniform vec4 tip_color : source_color = vec4(0.35, 0.65, 0.25, 1.0);
uniform float wind_strength = 0.08;
uniform float wind_speed = 1.4;

varying float height_factor;
varying vec3 instance_color;

void vertex() {
	instance_color = COLOR.rgb;
	vec3 world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	height_factor = clamp(VERTEX.y * 0.5 + 0.5, 0.0, 1.0);
	float sway = sin(TIME * wind_speed + world.x * 0.15 + world.z * 0.11) * wind_strength * height_factor;
	VERTEX.x += sway;
	VERTEX.z += sway * 0.6;
}

void fragment() {
	vec3 tint = mix(vec3(1.0), instance_color / max(base_color.rgb, vec3(0.05)), step(0.01, length(instance_color)));
	ALBEDO = mix(base_color.rgb, tip_color.rgb, height_factor) * clamp(tint, 0.55, 1.45);
	ROUGHNESS = 1.0;
}
