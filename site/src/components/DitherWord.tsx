import { useEffect, useRef } from 'react'

const BAYER = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5].map((n) => (n + 0.5) / 16)

// A word as wide as its box, made of small squares that thin out toward the top.
export function DitherWord({ text, colors, className }: { text: string; colors: string[]; className?: string }) {
  const ref = useRef<HTMLCanvasElement>(null)

  useEffect(() => {
    const canvas = ref.current!
    const draw = () => {
      const width = canvas.clientWidth
      if (!width) return
      const cell = Math.max(4, Math.round(width / 190))
      const cols = Math.floor(width / cell)
      // The word is drawn small, a pixel a square, and read back.
      const small = document.createElement('canvas')
      const pen = small.getContext('2d', { willReadFrequently: true })!
      pen.font = '800 100px "Geist Variable", sans-serif'
      const measured = pen.measureText(text)
      const size = (100 * cols) / measured.width
      const rows = Math.ceil(size * 0.76)
      small.width = cols
      small.height = rows
      pen.font = `800 ${size}px "Geist Variable", sans-serif`
      pen.textBaseline = 'alphabetic'
      pen.fillText(text, 0, rows - 1)
      const alpha = pen.getImageData(0, 0, cols, rows).data

      const ratio = devicePixelRatio || 1
      canvas.width = cols * cell * ratio
      canvas.height = rows * cell * ratio
      canvas.style.height = `${rows * cell}px`
      const ctx = canvas.getContext('2d')!
      ctx.scale(ratio, ratio)
      const paint = ctx.createLinearGradient(0, 0, cols * cell, 0)
      colors.forEach((color, i) => paint.addColorStop(i / (colors.length - 1), color))
      ctx.fillStyle = paint
      for (let y = 0; y < rows; y++) {
        for (let x = 0; x < cols; x++) {
          if (alpha[(y * cols + x) * 4 + 3] < 128) continue
          const full = (y / rows) * 1.2 + 0.2 * Math.sin(x / 9) + 0.3
          if (full > BAYER[(y & 3) * 4 + (x & 3)]) ctx.fillRect(x * cell, y * cell, cell - 1, cell - 1)
        }
      }
    }
    document.fonts.ready.then(draw)
    const resized = new ResizeObserver(draw)
    resized.observe(canvas)
    return () => resized.disconnect()
  }, [text, colors.join()])

  return <canvas ref={ref} className={className} role="img" aria-label={text} />
}
