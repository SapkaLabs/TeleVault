precision mediump float;

/** @resolution */
uniform vec2 u_resolution;

/** @time */
uniform float u_time;

/**
 * @label Pulse amount
 * @default 1
 * @range 0, 1
 */
uniform float u_motion;

void main() {
    vec2 uv = gl_FragCoord.xy / u_resolution;
    vec2 offset = uv - vec2(0.50, 0.55);
    offset.x *= u_resolution.x / u_resolution.y;

    float cycle = 0.5 - 0.5 * cos(6.2831853 * u_time / 8.4);
    float phase = mix(0.5, cycle, u_motion);
    float radius = mix(0.45, 0.51, phase);
    float intensity = mix(0.30, 0.43, phase);
    float falloff = 1.0 - smoothstep(0.04, radius, length(offset));
    float alpha = pow(falloff, 1.55) * intensity;
    vec3 amber = vec3(0.93, 0.61, 0.29);

    gl_FragColor = vec4(amber * alpha, alpha);
}
