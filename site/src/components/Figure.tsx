import { useEffect, useRef } from 'react'
import * as THREE from 'three'

export type FigureKind = 'mark' | 'ribbons' | 'stairs' | 'ring' | 'knot'

const VERTEX = `
uniform float time;
uniform float wave;
varying vec3 vN;
varying vec3 vP;
void main() {
  vec3 p = position;
  p.y += wave * (sin(p.x * 1.15 + time * 1.1) * 0.55 + sin(p.x * 2.6 - time * 0.7) * 0.12);
  p.z += wave * cos(p.x * 0.9 - time * 0.8) * 0.4;
  vP = p;
  vN = normalMatrix * normal;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`

// Striped glass in the theme's three colors, lit along its edges.
const FRAGMENT = `
uniform float time;
uniform vec3 a;
uniform vec3 b;
uniform vec3 c;
uniform float pale;
varying vec3 vN;
varying vec3 vP;
vec3 shade(float x) {
  x = fract(x);
  vec3 col = mix(a, b, smoothstep(0.0, 0.34, x));
  col = mix(col, c, smoothstep(0.34, 0.67, x));
  return mix(col, a, smoothstep(0.67, 1.0, x));
}
void main() {
  vec3 n = normalize(vN);
  float s = vP.y * 0.9 + vP.x * 0.35 + vP.z * 0.5 + n.z * 0.2;
  float stripe = fract(s * 5.0 + time * 0.15);
  float lit = 0.5 + 0.5 * smoothstep(0.0, 0.5, stripe) * smoothstep(1.0, 0.7, stripe);
  vec3 col = shade(s * 0.45 + time * 0.05) * lit;
  // One light from the upper right, a bright edge, and a hard glint.
  vec3 light = normalize(vec3(0.45, 0.65, 0.6));
  col *= 0.6 + 0.5 * max(dot(n, light), 0.0);
  col = mix(col, vec3(1.0), pale);
  col += 0.6 * pow(1.0 - abs(n.z), 2.5);
  col += 0.3 * pow(smoothstep(0.85, 1.0, stripe), 2.0);
  col += 0.7 * pow(max(dot(n, light), 0.0), 28.0);
  gl_FragColor = vec4(col, 1.0);
}`

// One of the logo's two tiles, as its outline in assets/icons/Tavlane-Black.svg.
function tile() {
  const s = new THREE.Shape()
  s.moveTo(108, 0)
  s.lineTo(310, 0)
  s.bezierCurveTo(326, 0, 335, 14, 328, 28)
  s.lineTo(281, 122)
  s.quadraticCurveTo(270, 144, 246, 144)
  s.lineTo(180, 144)
  s.quadraticCurveTo(145, 144, 129, 176)
  s.lineTo(111, 212)
  s.lineTo(23, 212)
  s.bezierCurveTo(6, 212, -3, 197, 5, 181)
  s.lineTo(84, 16)
  s.quadraticCurveTo(92, 0, 108, 0)
  return new THREE.ExtrudeGeometry(s, { depth: 60, bevelEnabled: true, bevelSize: 6, bevelThickness: 6, bevelSegments: 3 })
    .translate(-210, -158, -30)
    .rotateX(Math.PI)
    .scale(1 / 150, 1 / 150, 1 / 150)
}

// The lines of a room behind a figure: a back wall and a floor.
function room(wall: THREE.LineBasicMaterial, floor: THREE.LineBasicMaterial) {
  const back = new THREE.GridHelper(16, 10)
  back.material = wall
  back.rotation.x = Math.PI / 2
  back.position.z = -3.2
  const ground = new THREE.GridHelper(16, 10)
  ground.material = floor
  ground.position.y = -2
  return new THREE.Group().add(back, ground)
}

function build(kind: FigureKind, glass: THREE.Material, line: THREE.Material) {
  const group = new THREE.Group()
  const add = (geometry: THREE.BufferGeometry) => {
    const mesh = new THREE.Mesh(geometry, glass)
    group.add(mesh)
    return mesh
  }
  if (kind === 'mark') {
    const half = tile()
    add(half)
    add(half).rotation.z = Math.PI
  } else if (kind === 'ribbons') {
    // A bundle of nine tubes that wave together.
    const tube = new THREE.CylinderGeometry(0.085, 0.085, 9, 12, 140, true).rotateZ(Math.PI / 2)
    for (let n = 0; n < 9; n++) add(tube).position.set(0, ((n % 3) - 1) * 0.2, (Math.floor(n / 3) - 1) * 0.24)
    group.rotation.set(0.3, -0.65, 0.12)
  } else if (kind === 'stairs') {
    const step = new THREE.BoxGeometry(1.3, 0.3, 0.64).translate(1.2, 0, 0)
    for (let n = 0; n < 20; n++) {
      const mesh = add(step)
      mesh.rotation.y = n * 0.42
      mesh.position.y = n * 0.2 - 1.9
    }
    // The shaft the stair turns in.
    group.add(new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.CylinderGeometry(2.05, 2.05, 4.6, 8, 1, true)), line))
  } else if (kind === 'knot') {
    add(new THREE.TorusKnotGeometry(1, 0.34, 220, 28, 2, 3))
  } else {
    // Three rings, one inside the other, each turning its own way, in a wire shell.
    for (const [radius, thick] of [[1.3, 0.15], [0.86, 0.19], [0.44, 0.15]]) add(new THREE.TorusGeometry(radius, thick, 24, 96))
    group.add(new THREE.LineSegments(new THREE.WireframeGeometry(new THREE.TorusGeometry(1.3, 0.34, 6, 36)), line))
  }
  return group
}

// A small 3D figure that turns by itself and leans toward the pointer.
export default function Figure({ kind, colors, className }: { kind: FigureKind; colors: string[]; className?: string }) {
  const ref = useRef<HTMLCanvasElement>(null)
  const palette = useRef(colors)
  palette.current = colors

  useEffect(() => {
    const canvas = ref.current!
    let renderer: THREE.WebGLRenderer
    try {
      renderer = new THREE.WebGLRenderer({ canvas, alpha: true, antialias: true })
    } catch {
      return // no WebGL: the card keeps its words
    }
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2))
    const uniforms = {
      time: { value: 0 },
      wave: { value: kind === 'ribbons' ? 1 : 0 },
      pale: { value: kind === 'ring' ? 0.72 : 0.12 },
      a: { value: new THREE.Color() },
      b: { value: new THREE.Color() },
      c: { value: new THREE.Color() },
    }
    const glass = new THREE.ShaderMaterial({ uniforms, vertexShader: VERTEX, fragmentShader: FRAGMENT })
    const line = new THREE.LineBasicMaterial({ transparent: true, opacity: kind === 'ring' ? 0.55 : 0.5 })
    const far = new THREE.LineBasicMaterial({ transparent: true, opacity: 0.4 })
    const figure = build(kind, glass, line)
    const base = figure.rotation.clone()
    const scene = new THREE.Scene().add(figure)
    if (kind === 'ribbons' || kind === 'stairs') scene.add(room(line, far))
    const goal = new THREE.Color()
    ;(['a', 'b', 'c'] as const).forEach((name, i) => uniforms[name].value.set(palette.current[i]))
    const camera = new THREE.PerspectiveCamera(32, 1, 0.1, 50)
    // How far the eye is: near enough that the figure fills its card.
    const away = { mark: 6, ribbons: 4.3, stairs: 6.4, ring: 4.9, knot: 4.6 }[kind]

    // Where the pointer is from the figure's middle, in parts of the window.
    const aim = [0, 0]
    const lean = [0, 0]
    const moved = (e: PointerEvent) => {
      const box = canvas.getBoundingClientRect()
      aim[0] = (e.clientX - box.left - box.width / 2) / innerWidth
      aim[1] = (e.clientY - box.top - box.height / 2) / innerHeight
    }
    addEventListener('pointermove', moved, { passive: true })

    let frame = 0
    let seen = true
    const still = matchMedia('(prefers-reduced-motion: reduce)').matches
    const draw = (ms: number) => {
      const width = canvas.clientWidth
      const height = canvas.clientHeight
      if (!width || !height) return
      if (canvas.width !== Math.round(width * renderer.getPixelRatio()) || canvas.height !== Math.round(height * renderer.getPixelRatio())) {
        renderer.setSize(width, height, false)
        camera.aspect = width / height
        camera.updateProjectionMatrix()
      }
      const t = still ? 4 : ms / 1000
      lean[0] += (aim[0] - lean[0]) * 0.07
      lean[1] += (aim[1] - lean[1]) * 0.07
      // The logo sways so it stays readable; the others turn all the way round.
      const turn = kind === 'mark' ? Math.sin(t * 0.7) * 0.55 : kind === 'ribbons' ? Math.sin(t * 0.4) * 0.25 : t * 0.45
      figure.rotation.set(base.x + lean[1] * 1.6 + (kind === 'ring' ? 0.5 : kind === 'stairs' ? 0.3 : 0), base.y + turn + lean[0] * 2, base.z)
      if (kind === 'ring') {
        figure.children.forEach((ring, n) => ring.rotation.set(t * 0.5 * (n + 1) * (n % 2 ? -1 : 1), t * 0.3 * (n + 1), 0))
      }
      // The eye moves with the pointer too, so the figure stands out from its room.
      camera.position.set(-lean[0] * 2.4, lean[1] * 2, away)
      camera.lookAt(0, 0, 0)
      line.color.set(kind === 'ring' ? '#ffffff' : palette.current[2])
      far.color.set(palette.current[0])
      uniforms.time.value = t
      ;(['a', 'b', 'c'] as const).forEach((name, i) => uniforms[name].value.lerp(goal.set(palette.current[i]), still ? 1 : 0.09))
      renderer.render(scene, camera)
    }
    const loop = (ms: number) => {
      frame = requestAnimationFrame(loop)
      if (seen) draw(ms)
    }
    const watched = new IntersectionObserver(([entry]) => (seen = entry.isIntersecting))
    watched.observe(canvas)
    if (still) draw(0)
    else frame = requestAnimationFrame(loop)
    return () => {
      cancelAnimationFrame(frame)
      watched.disconnect()
      removeEventListener('pointermove', moved)
      renderer.dispose()
    }
  }, [kind])

  return <canvas ref={ref} className={className} aria-hidden />
}
