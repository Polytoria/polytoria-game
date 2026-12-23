shader_type spatial;
render_mode blend_mix, depth_prepass_alpha, cull_back, diffuse_burley, specular_schlick_ggx;

uniform vec4 albedo : source_color = vec4(1.0);
uniform sampler2D albedo_texture : source_color, filter_linear_mipmap, hint_default_transparent;
uniform sampler2D cloth_layer_1 : source_color, filter_linear, hint_default_transparent;
uniform sampler2D cloth_layer_2 : source_color, filter_linear, hint_default_transparent;
uniform sampler2D cloth_layer_3 : source_color, filter_linear, hint_default_transparent;
uniform sampler2D cloth_layer_4 : source_color, filter_linear, hint_default_transparent;

vec3 blend_layer(vec3 below, vec4 layer) {
	return mix(below, layer.rgb, layer.a);
}

void fragment() {
	vec3 color = blend_layer(albedo.rgb, texture(albedo_texture, UV));
	color = blend_layer(color, texture(cloth_layer_1, UV));
	color = blend_layer(color, texture(cloth_layer_2, UV));
	color = blend_layer(color, texture(cloth_layer_3, UV));
	ALBEDO = blend_layer(color, texture(cloth_layer_4, UV));
	ALPHA = albedo.a;
}
