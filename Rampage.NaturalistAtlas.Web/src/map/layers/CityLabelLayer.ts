import type { FeatureCollection, Point } from 'geojson'
import type { GeoJSONSource, Map as MlMap, MapLayerMouseEvent } from 'maplibre-gl'
import type { CityItem } from '@/api/types'
import type { AppLocale } from '@/i18n'
import { getThemeMeta, type ThemeId } from '@/theme/themes'
import { placeLabelPaint } from '../basemaps'
import type { AtlasLayer } from '../MapEngine'

const LAYER_ID = 'atlas-city-labels'

interface CityLabel {
  slug: string
  name: string
  selected: boolean
}

/** Labels for the selectable city catalog, independent of the basemap provider. */
export class CityLabelLayer implements AtlasLayer {
  readonly id = 'city-labels'

  private map: MlMap | null = null
  private theme: ThemeId = 'night'
  private data: FeatureCollection<Point, CityLabel> = { type: 'FeatureCollection', features: [] }

  constructor(private readonly selectCity: (slug: string) => void) {}

  setCities(cities: CityItem[], selectedSlug: string, locale: AppLocale): void {
    this.data = {
      type: 'FeatureCollection',
      features: cities.map((city) => ({
        type: 'Feature',
        geometry: { type: 'Point', coordinates: city.center },
        properties: {
          slug: city.slug,
          name: locale === 'en-US' ? city.nameEn || city.name : city.name,
          selected: city.slug === selectedSlug
        }
      }))
    }
    this.map?.getSource<GeoJSONSource>(LAYER_ID)?.setData(this.data)
  }

  setTheme(theme: ThemeId): void {
    this.theme = theme
  }

  mount(map: MlMap): void {
    if (this.map !== map) {
      map.on('click', LAYER_ID, this.onClick)
      map.on('mouseenter', LAYER_ID, this.onEnter)
      map.on('mouseleave', LAYER_ID, this.onLeave)
      this.map = map
    }
    if (map.getLayer(LAYER_ID)) return

    const accent = getThemeMeta(this.theme).swatch[2]
    const labelPaint = placeLabelPaint(this.theme)
    map.addSource(LAYER_ID, { type: 'geojson', data: this.data })
    map.addLayer({
      id: LAYER_ID,
      source: LAYER_ID,
      type: 'symbol',
      layout: {
        'symbol-sort-key': ['case', ['get', 'selected'], 0, 1],
        'text-field': ['format', '● ', { 'font-scale': 0.7, 'text-color': accent }, ['get', 'name'], {}],
        'text-font': [map.getGlyphs() ? 'Noto Sans Regular' : 'sans-serif'],
        'text-size': ['interpolate', ['linear'], ['zoom'], 1, 12, 7, 16, 11, 18],
        'text-padding': 5
      },
      paint: {
        ...labelPaint,
        'text-color': ['case', ['get', 'selected'], accent, labelPaint['text-color']],
        'text-halo-width': 2
      }
    })
  }

  unmount(map: MlMap): void {
    map.off('click', LAYER_ID, this.onClick)
    map.off('mouseenter', LAYER_ID, this.onEnter)
    map.off('mouseleave', LAYER_ID, this.onLeave)
    if (map.getLayer(LAYER_ID)) map.removeLayer(LAYER_ID)
    if (map.getSource(LAYER_ID)) map.removeSource(LAYER_ID)
    map.getCanvas().style.cursor = ''
    this.map = null
  }

  private readonly onClick = (event: MapLayerMouseEvent): void => {
    const slug: unknown = event.features?.[0]?.properties.slug
    if (typeof slug === 'string') this.selectCity(slug)
  }

  private readonly onEnter = (event: MapLayerMouseEvent): void => {
    event.target.getCanvas().style.cursor = 'pointer'
  }

  private readonly onLeave = (event: MapLayerMouseEvent): void => {
    event.target.getCanvas().style.cursor = ''
  }
}
