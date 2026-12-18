#version 450

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec3 vWorld;

layout(push_constant) uniform PushConstants {
    mat4 viewProj;
    vec4 light;
    vec4 eye;
} pc;

layout(location = 0) out vec4 outColor;

void main() {
    float len = length(vNormal);
    if (len < 0.5) {            // unlit: lit wires and glowing ports keep their color
        outColor = vColor;
        return;
    }
    vec3 n = vNormal / len;
    vec3 l = normalize(pc.light.xyz);
    float key = max(dot(n, l), 0.0);
    float fill = max(dot(n, normalize(vec3(-0.5, 0.25, -0.6))), 0.0);
    vec3 v = normalize(pc.eye.xyz - vWorld);
    float rim = pow(1.0 - max(dot(n, v), 0.0), 3.0);
    vec3 c = vColor.rgb * (0.36 + 0.58 * key + 0.18 * fill) + rim * 0.06;
    outColor = vec4(c, vColor.a);
}
