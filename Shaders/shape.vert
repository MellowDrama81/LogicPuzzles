#version 450

layout(location = 0) in vec2 inPos;     // position in logical window pixels (origin top-left)
layout(location = 1) in vec4 inColor;

layout(push_constant) uniform PushConstants {
    vec2 screenSize;
} pc;

layout(location = 0) out vec4 vColor;

void main() {
    vColor = inColor;
    gl_Position = vec4(inPos / pc.screenSize * 2.0 - 1.0, 0.0, 1.0);
}
