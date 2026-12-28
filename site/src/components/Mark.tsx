// Tavlane's logo: two slanted tiles that link.
const TILE =
  'M108 0H310C326 0 335 14 328 28L281 122Q270 144 246 144H180Q145 144 129 176L111 212H23C6 212 -3 197 5 181L84 16Q92 0 108 0Z'
export function Mark({ size = 22 }: { size?: number }) {
  return (
    <svg width={size} height={size * 0.76} viewBox="0 0 420 316" fill="currentColor" aria-hidden>
      <path d={TILE} />
      <path d={TILE} transform="rotate(180 210 158)" />
    </svg>
  )
}
