import { describe, expect, it } from 'vitest'
import { normalizeViewportBounds } from '../viewportBounds'

describe('normalizeViewportBounds', () => {
  it('rounds visible edges outward for the observation query', () => {
    expect(normalizeViewportBounds([113.72123, 36.11009, 116.55321, 37.99101]))
      .toEqual([113.7212, 36.11, 116.5533, 37.9911])
  })

  it('normalizes repeated worlds and preserves a date-line crossing', () => {
    expect(normalizeViewportBounds([530, -20, 550, 5])).toEqual([170, -20, -170, 5])
    expect(normalizeViewportBounds([170, -20, -170, 5])).toEqual([170, -20, -170, 5])
    expect(normalizeViewportBounds([181, -20, 190, 5])).toEqual([-179, -20, -170, 5])
  })

  it('keeps the visible latitudes when every longitude is in view', () => {
    expect(normalizeViewportBounds([-230, -95, 250, 80])).toEqual([-180, -90, 180, 80])
  })

  it('requires a nonempty finite viewport', () => {
    expect(normalizeViewportBounds(null)).toBeNull()
    expect(normalizeViewportBounds([0, 10, 5, -10])).toBeNull()
    expect(normalizeViewportBounds([0, -10, Infinity, 10])).toBeNull()
    expect(normalizeViewportBounds([0, -10, 0, 10])).toBeNull()
  })
})
