import type { LineLayerSpecification, StyleSpecification } from 'maplibre-gl'
import type { ThemeId } from '@/theme/themes'
import countriesUrl from './data/world-national-boundaries.json?url'
import regionsUrl from './data/world-region-boundaries.json?url'
import citiesUrl from './data/world-city-boundaries.json?url'

export const FIRST_OFFLINE_BOUNDARY_LAYER = 'offline-city-boundary-casing'

export const offlineBoundarySources: StyleSpecification['sources'] = {
  'offline-national-boundaries': { type: 'geojson', data: countriesUrl, maxzoom: 9 },
  'offline-region-boundaries': { type: 'geojson', data: regionsUrl, maxzoom: 10 },
  'offline-city-boundaries': {
    type: 'geojson', data: citiesUrl, maxzoom: 12,
    attribution: '<a href="https://www.openstreetmap.org/copyright">© OpenStreetMap contributors</a> · ' +
      '<a href="https://www.geoboundaries.org/">geoBoundaries</a> · ' +
      '<a href="https://docs.overturemaps.org/attribution/">Overture Maps</a>'
  }
}

export function offlineBoundaryLayers(theme: ThemeId): LineLayerSpecification[] {
  const night = theme === 'night'
  const casing = night ? '#101b17' : '#fffdf4'
  const city = night ? '#80a99a' : '#698b83'
  const region = night ? '#a8bcae' : '#777d83'
  const country = night ? '#e1e9d4' : '#48575e'
  const national = 'offline-national-boundaries'

  const definitions: { layer: LineLayerSpecification; color: string; width: [number, number] }[] = [
    { layer: { id: 'offline-city-boundary', type: 'line', source: 'offline-city-boundaries', minzoom: 6 }, color: city, width: [0.55, 1.2] },
    { layer: { id: 'offline-region-boundary', type: 'line', source: 'offline-region-boundaries', minzoom: 3.5 }, color: region, width: [0.65, 1.45] },
    {
      layer: { id: 'offline-country-boundary', type: 'line', source: national, filter: ['==', ['get', 'kind'], 'international'] },
      color: country, width: [0.85, 1.9]
    },
    {
      layer: {
        id: 'offline-disputed-boundary', type: 'line', source: national, filter: ['==', ['get', 'kind'], 'disputed'],
        paint: { 'line-dasharray': [2.5, 2] }
      },
      color: country, width: [0.75, 1.7]
    }
  ]

  return definitions.flatMap(({ layer, color, width: [lowWidth, highWidth] }) => [
    {
      ...layer,
      id: `${layer.id}-casing`,
      layout: { 'line-join': 'round' },
      paint: {
        ...layer.paint,
        'line-color': casing,
        'line-opacity': 0.7,
        'line-width': ['interpolate', ['linear'], ['zoom'], 2, lowWidth + 0.85, 9, highWidth + 0.85]
      }
    },
    {
      ...layer,
      layout: { 'line-join': 'round' },
      paint: {
        ...layer.paint,
        'line-color': color,
        'line-opacity': 0.94,
        'line-width': ['interpolate', ['linear'], ['zoom'], 2, lowWidth, 9, highWidth]
      }
    }
  ])
}
