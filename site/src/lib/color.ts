// Colors as the app's theme editor has them: a hue (0 to 1), how strong it is
// (0 to 1), and how bright.
export type Hsb = [hue: number, strength: number, bright: number]

export function toHsb(hex: string): Hsb {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)
  const max = Math.max(r, g, b)
  const delta = max - Math.min(r, g, b)
  const turn = !delta ? 0 : max === r ? (g - b) / delta : max === g ? (b - r) / delta + 2 : (r - g) / delta + 4
  return [(turn / 6 + 1) % 1, max ? delta / max : 0, max]
}

export function toHex([hue, strength, bright]: Hsb) {
  const part = (n: number) => {
    const k = (n + hue * 6) % 6
    return Math.round((bright - bright * strength * Math.max(0, Math.min(k, 4 - k, 1))) * 255)
  }
  return '#' + [5, 3, 1].map((n) => part(n).toString(16).padStart(2, '0')).join('')
}
