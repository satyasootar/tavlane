import { useEffect, useRef } from 'react'
import { REDUCED } from './bits'

const VERTEX = 'attribute vec2 p; void main() { gl_Position = vec4(p, 0.0, 1.0); }'

// Striped, iridescent glass that flows: as ribbons over nothing (look 0), as
// a whole field (look 1). Look 2 is something else: a bank of heaped cloud
// that rises from the bottom, lit from above, in the same colors.
const FRAGMENT = `
precision mediump float;
uniform vec2 size;
uniform float time;
uniform float look;
uniform vec2 mouse;
uniform vec3 a;
uniform vec3 b;
uniform vec3 c;

float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }

vec3 shade(float x) {
  x = fract(x);
  vec3 col = mix(a, b, smoothstep(0.0, 0.34, x));
  col = mix(col, c, smoothstep(0.34, 0.67, x));
  return mix(col, a, smoothstep(0.67, 1.0, x));
}

vec2 hash2(vec2 p) {
  return fract(sin(vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)))) * 43758.5453);
}
float smooth2(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x), f.y);
}
// Round lumps: how near the nearest of a scatter of points is.
float lumps(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  float d = 1.0;
  for (int y = -1; y <= 1; y++) {
    for (int x = -1; x <= 1; x++) {
      vec2 g = vec2(float(x), float(y));
      vec2 o = g + hash2(i + g) - f;
      d = min(d, dot(o, o));
    }
  }
  return 1.0 - sqrt(d);
}
// A cloud is lumps on lumps on lumps, with their edges frayed.
float heap(vec2 p) {
  p += 0.12 * vec2(smooth2(p * 3.0), smooth2(p * 3.0 + 7.3));
  return lumps(p) * 0.55 + lumps(p * 2.1 + 3.7) * 0.28 + lumps(p * 4.3 + 9.1) * 0.13 + smooth2(p * 9.0) * 0.06;
}
float cloud(vec2 p, float h) {
  return heap(p) + 0.42 - h * 1.25;
}

void main() {
  vec2 uv = gl_FragCoord.xy / size;
  if (look > 1.5) {
    vec2 p = vec2(uv.x * size.x / size.y, uv.y) * 1.9 + vec2(time * 0.012, 0.0);
    float d = cloud(p, uv.y);
    // Lit where the cloud thins toward the light, up and to the left.
    float toward = cloud(p + vec2(-0.05, 0.09), uv.y + 0.047);
    float lit = clamp(0.42 + (d - toward) * 5.0, 0.0, 1.0);
    float cover = smoothstep(0.5, 0.6, d);
    // The folds between lumps are in shade.
    float fold = smoothstep(0.25, 0.75, heap(p));
    // Dusk on the tops, the theme's color in full below.
    vec3 dusk = mix(vec3(0.16, 0.15, 0.17), a, 0.22);
    vec3 glow = mix(mix(a, b, 0.55), c, 0.18);
    vec3 col = mix(glow, dusk, smoothstep(0.15, 0.8, uv.y));
    col *= (0.32 + 0.95 * lit) * (0.6 + 0.5 * fold);
    col += mix(glow, vec3(1.0), 0.35) * 0.3 * lit * lit;
    col += glow * 0.3 * smoothstep(0.45, 0.0, uv.y);
    col += (hash(gl_FragCoord.xy) - 0.5) * 0.03;
    gl_FragColor = vec4(col * cover, cover);
    return;
  }
  vec2 p = vec2(uv.x * size.x / size.y, uv.y) * 2.2;
  float t = time * 0.12;
  // The surface bulges and swirls around the pointer.
  vec2 away = (uv - mouse) * vec2(size.x / size.y, 1.0);
  float near = exp(-dot(away, away) * 5.0);
  float turn = near * 1.6;
  p += mat2(cos(turn), -sin(turn), sin(turn), cos(turn)) * away * near * 1.5;
  // The surface is bent twice, so the stripes never run straight.
  vec2 q = p + 0.42 * vec2(sin(p.y * 1.7 + t * 2.1), cos(p.x * 1.3 - t * 1.7));
  q += 0.24 * vec2(sin(q.y * 3.1 - t * 1.3), cos(q.x * 2.7 + t * 1.9));
  float s = q.x * 0.7 + q.y * 1.5 + 0.5 * sin(q.x * 1.4 + t);
  // Many thin stripes, each lit on one edge.
  float stripe = fract(s * 7.0);
  float lit = 0.55 + 0.45 * smoothstep(0.0, 0.5, stripe) * smoothstep(1.0, 0.7, stripe);
  vec3 col = shade(s * 0.32 + stripe * 0.06 + t * 0.4) * lit;
  col += 0.35 * pow(smoothstep(0.82, 1.0, stripe), 2.0);

  float cover = 1.0;
  if (look < 0.5) {
    float line = 1.1 + 0.45 * sin(q.x * 1.1 + t * 1.6) + 0.18 * sin(q.x * 2.9 - t);
    cover = smoothstep(0.5, 0.12, abs(p.y - line));
  }
  col += near * 0.14;
  col += (hash(gl_FragCoord.xy + time) - 0.5) * 0.09;
  gl_FragColor = vec4(col * cover, cover);
}`

const rgb = (hex: string) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)

export function Shader({
  colors,
  look = 0,
  className,
}: {
  colors: [string, string, string]
  look?: 0 | 1 | 2
  className?: string
}) {
  const ref = useRef<HTMLCanvasElement>(null)
  const palette = useRef(colors)
  palette.current = colors
  const redraw = useRef<(() => void) | null>(null)

  useEffect(() => {
    const canvas = ref.current!
    const gl = canvas.getContext('webgl', { premultipliedAlpha: true, antialias: false })
    // Without WebGL the canvas stays empty: the page is whole without it.
    if (!gl) return
    const program = gl.createProgram()!
    for (const [kind, source] of [
      [gl.VERTEX_SHADER, VERTEX],
      [gl.FRAGMENT_SHADER, FRAGMENT],
    ] as const) {
      const shader = gl.createShader(kind)!
      gl.shaderSource(shader, source)
      gl.compileShader(shader)
      gl.attachShader(program, shader)
    }
    gl.linkProgram(program)
    gl.useProgram(program)
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer())
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW)
    gl.enableVertexAttribArray(0)
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0)
    const at = (name: string) => gl.getUniformLocation(program, name)

    // Where the pointer is over the canvas, 0 to 1 from its bottom left; it
    // may be outside. The drawing follows it with a little lag.
    const aim = [-2, -2]
    const at2 = [-2, -2]
    const moved = (e: PointerEvent) => {
      const box = canvas.getBoundingClientRect()
      aim[0] = (e.clientX - box.left) / box.width
      aim[1] = 1 - (e.clientY - box.top) / box.height
    }
    addEventListener('pointermove', moved, { passive: true })
    // A new theme flows in: each color goes a part of the way every frame.
    const now = palette.current.map(rgb)
    let frame = 0
    let seen = true
    const draw = (ms: number) => {
      // Half the pixels are enough for something this soft.
      const scale = Math.min(1, devicePixelRatio || 1) * 0.75
      const width = Math.max(1, Math.round(canvas.clientWidth * scale))
      const height = Math.max(1, Math.round(canvas.clientHeight * scale))
      if (canvas.width !== width || canvas.height !== height) {
        canvas.width = width
        canvas.height = height
        gl.viewport(0, 0, width, height)
      }
      gl.uniform2f(at('size'), width, height)
      gl.uniform1f(at('time'), ms / 1000)
      gl.uniform1f(at('look'), look)
      at2[0] += (aim[0] - at2[0]) * 0.08
      at2[1] += (aim[1] - at2[1]) * 0.08
      gl.uniform2f(at('mouse'), at2[0], at2[1])
      ;(['a', 'b', 'c'] as const).forEach((name, i) => {
        rgb(palette.current[i]).forEach((to, n) => (now[i][n] += (to - now[i][n]) * (REDUCED ? 1 : 0.09)))
        gl.uniform3fv(at(name), now[i])
      })
      gl.drawArrays(gl.TRIANGLES, 0, 3)
    }
    const loop = (ms: number) => {
      frame = requestAnimationFrame(loop)
      if (seen) draw(ms)
    }
    const watched = new IntersectionObserver(([entry]) => (seen = entry.isIntersecting))
    watched.observe(canvas)
    if (REDUCED) {
      draw(4000)
      redraw.current = () => draw(4000)
      const resized = new ResizeObserver(() => draw(4000))
      resized.observe(canvas)
      return () => (resized.disconnect(), watched.disconnect(), removeEventListener('pointermove', moved))
    }
    frame = requestAnimationFrame(loop)
    return () => (cancelAnimationFrame(frame), watched.disconnect(), removeEventListener('pointermove', moved))
  }, [look])
  useEffect(() => redraw.current?.(), [colors])

  return <canvas ref={ref} className={className} aria-hidden />
}
