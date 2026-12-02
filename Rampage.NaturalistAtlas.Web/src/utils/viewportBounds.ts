import type { BBox } from '@/api/types'

/** Convert MapLibre world copies to a WGS-84 query box. West > east crosses the antimeridian. */
export function normalizeViewportBounds(bounds: BBox | null): BBox | null {
  if (!bounds || !bounds.every(Number.isFinite)) return null

  const [rawWest, rawSouth, rawEast, rawNorth] = bounds
  const south = Math.max(-90, Math.floor(rawSouth * 10_000) / 10_000)
  const north = Math.min(90, Math.ceil(rawNorth * 10_000) / 10_000)
  const span = rawEast - rawWest
  if (rawSouth >= rawNorth || south >= north || span === 0) return null
  if (Math.abs(span) >= 360) return [-180, south, 180, north]

  const west = rawWest >= -180 && rawWest < 180 ? rawWest : (((rawWest + 180) % 360 + 360) % 360) - 180
  const east = west + (span < 0 ? span + 360 : span)
  // Round outward so a rounded boundary never drops a visible record.
  const roundedWest = Math.floor(west * 10_000) / 10_000
  const roundedEast = Math.ceil(east * 10_000) / 10_000
  if (roundedEast - roundedWest >= 360) return [-180, south, 180, north]
  return [roundedWest, south, roundedEast > 180 ? Number((roundedEast - 360).toFixed(4)) : roundedEast, north]
}
