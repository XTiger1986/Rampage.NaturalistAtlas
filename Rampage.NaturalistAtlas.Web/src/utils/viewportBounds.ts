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

/** Add a small clustering margin, without creating additional full-city requests. */
export function pointViewport(bounds: BBox | null, city: BBox): string | undefined {
  const viewport = normalizeViewportBounds(bounds)
  if (!viewport) return
  const [west, south, east, north] = viewport
  const dx = (east - west + (west > east ? 360 : 0)) * 0.06
  const dy = (north - south) * 0.06
  const box = normalizeViewportBounds([west - dx, south - dy, east + (west > east ? 360 : 0) + dx, north + dy])
  if (!box) return
  if (box[0] <= box[2] && city[0] <= city[2] && box[0] <= city[0] && box[2] >= city[2] &&
      box[1] <= city[1] && box[3] >= city[3]) return
  return box.join(',')
}
