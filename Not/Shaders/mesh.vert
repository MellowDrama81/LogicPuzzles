#version 450

layout(location = 0) in vec3 inPos;      // world position
layout(location = 1) in vec3 inNormal;   // zero for unlit (glowing) geometry
layout(location = 2) in vec4 inColor;

layout(push_constant) uniform PushConstants {
    mat4 viewProj;
    vec4 light;     // xyz: direction toward the light
    vec4 eye;       // xyz: camera position
} pc;

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec3 vWorld;

void main() {
    vColor = inColor;
    vNormal = inNormal;
    vWorld = inPos;
    gl_Position = pc.viewProj * vec4(inPos, 1.0);
}
