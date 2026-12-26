<script setup lang="ts">
/**
 * 探索（首页面板）：此刻视野内的最新记录（US-01） / Explore (home panel): the latest records in the current view (US-01)
 *
 * - 列表查询 = 组合筛选 + 当前地图视野 bbox（地图停止移动 400ms 后刷新）； / - List query = combined filters + current map-view bbox (refreshes 400ms after the map stops moving);
 * - 无限滚动：列表底部哨兵进入面板滚动区前沿 200px 即取下一页； / - Infinite scroll: the bottom sentinel triggers the next page 200px before entering the panel's scroll area;
 *   视野/筛选变化时 queryKey 变化，自动重置到第 1 页； / when the view/filters change the queryKey changes and paging auto-resets to page 1;
 * - "按距离排序"为纯前端开关：以当前视野中心 Haversine 升序重排已加载记录，不改接口； / - "Sort by distance" is a pure front-end toggle: re-sorts loaded records ascending by Haversine distance from the view center, no API change;
 * - 卡片悬停联动地图高亮，点击打开大图； / - Card hover highlights on the map; click opens the lightbox;
 * - 全球视角按视野跨城市查询站内记录。 / - In global view, list indexed observations across cities in the viewport.
 */
import { computed, ref } from 'vue'
import { refDebounced } from '@vueuse/core'
import { useI18n } from 'vue-i18n'
import { NCheckbox } from 'naive-ui'
import PanelHeader from '@/components/common/PanelHeader.vue'
import QueryState from '@/components/common/QueryState.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import PhotoCard from '@/components/observation/PhotoCard.vue'
import { useObservationList } from '@/composables/queries'
import { useInfiniteSentinel } from '@/composables/useInfiniteSentinel'
import { useFilterStore } from '@/stores/filter'
import { useMapViewStore } from '@/stores/mapView'
import { useCityStore } from '@/stores/city'
import { formatNumber, cityName } from '@/utils/format'
import { normalizeViewportBounds } from '@/utils/viewportBounds'
import type { ObservationCard, ObservationQuery } from '@/api/types'

const { t } = useI18n()
const filter = useFilterStore()
const mapView = useMapViewStore()
const city = useCityStore()

const bounds = computed(() => normalizeViewportBounds(mapView.bounds))
const viewport = computed(() => ({
  bbox: bounds.value?.join(','),
  cityId: mapView.inGlobalView ? undefined : city.currentId
}))
const settledViewport = refDebounced(viewport, 400)

const query = computed<ObservationQuery | null>(() => {
  const { bbox, cityId } = settledViewport.value
  if (!mapView.ready || !city.loaded || city.offline || !bbox || bbox !== viewport.value.bbox || cityId !== viewport.value.cityId) {
    return null
  }
  return { ...filter.query, cityId, bbox }
})

const coordinateRange = computed(() => {
  if (!bounds.value) return null
  const [west, south, east, north] = bounds.value
  return {
    longitude: t(west > east ? 'explore.wrappedLongitude' : 'explore.longitude', {
      from: formatCoordinate(west, 'E', 'W'), to: formatCoordinate(east, 'E', 'W')
    }),
    latitude: t('explore.latitude', {
      from: formatCoordinate(south, 'N', 'S'), to: formatCoordinate(north, 'N', 'S')
    })
  }
})

function formatCoordinate(value: number, positive: string, negative: string): string {
  const degrees = Math.abs(value)
  return `${degrees}°${degrees === 0 ? '' : value < 0 ? negative : positive}`
}

/** 面板滚动容器（哨兵的 IntersectionObserver root；侧栏与移动抽屉 provide） / Panel scroll container (the sentinel's IntersectionObserver root; provided by the sidebar and mobile drawer) */
const { data, flat, isLoading, error, refetch, fetchNextPage, hasNextPage, isFetchingNextPage } =
  useObservationList(query, 30)

/** 视野内总记录数（取第 1 页的分页头） / Total records in view (from page 1's pager header) */
const total = computed(() => data.value?.pages[0]?.pager?.recordCount ?? null)

/** 列表底部哨兵（公共 composable：进入滚动区前沿 200px 即取下一页） / Bottom sentinel (shared composable: fetch the next page 200px before entering the scroll area) */
const sentinel = ref<HTMLElement | null>(null)
useInfiniteSentinel(sentinel, () => {
  if (hasNextPage.value && !isFetchingNextPage.value) {
    fetchNextPage()
  }
})

/** 距离排序开关 / Sort-by-distance toggle */
const sortByDistance = ref(false)

/** 展示列表：开关开启时按距当前视野中心 Haversine 升序重排已加载记录 / Displayed list: with the toggle on, loaded records are re-sorted by ascending Haversine distance from the current view center */
const items = computed<ObservationCard[]>(() => {
  const list = flat.value
  if (!sortByDistance.value || !bounds.value) {
    return list
  }
  const [w, s, e, n] = bounds.value
  const cx = (w + e + (w > e ? 360 : 0)) / 2
  const cy = (s + n) / 2
  return [...list].sort((a, b) => haversineKm(a.lng, a.lat, cx, cy) - haversineKm(b.lng, b.lat, cx, cy))
})

/** 大图键盘切换的列表上下文 / List context for lightbox keyboard navigation */
const ids = computed(() => items.value.map((o) => o.id))

/** Haversine 球面距离（km，仅用于排序，不必精确到米） / Haversine great-circle distance (km; sorting only, no need for meter precision) */
function haversineKm(lng1: number, lat1: number, lng2: number, lat2: number): number {
  const rad = Math.PI / 180
  const dLat = (lat2 - lat1) * rad
  const dLng = (lng2 - lng1) * rad
  const a =
    Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * rad) * Math.cos(lat2 * rad) * Math.sin(dLng / 2) ** 2
  return 6371 * 2 * Math.asin(Math.sqrt(Math.min(1, a)))
}
</script>

<template>
  <div>
    <PanelHeader
      :title="mapView.inGlobalView ? t('map.global') : cityName(city.current)"
      :subtitle="mapView.inGlobalView ? undefined : t('app.slogan')"
    >
      <template v-if="mapView.inGlobalView && coordinateRange" #subtitle>
        <div class="mt-1 space-y-0.5 text-xs tabular-nums text-ink-3">
          <p>{{ coordinateRange.longitude }}</p>
          <p>{{ coordinateRange.latitude }}</p>
        </div>
      </template>
    </PanelHeader>
    <div class="px-5 pt-4 pb-2">
      <div class="flex items-baseline justify-between">
        <h2 class="font-display text-sm font-semibold text-ink">{{ t('explore.latest') }}</h2>
        <span v-if="total != null" class="text-xs text-ink-3">
          {{ t('explore.inView', { n: formatNumber(total) }) }}
        </span>
      </div>
      <div class="mt-1 flex min-h-6 flex-wrap items-center justify-between gap-x-2 gap-y-1">
        <NCheckbox v-model:checked="filter.photoOnly" size="small" class="text-xs">
          {{ t('explore.photoOnly') }}
        </NCheckbox>
        <NCheckbox v-model:checked="sortByDistance" size="small" class="text-xs">
          {{ t('explore.sortByDistance') }}
        </NCheckbox>
        <span v-if="isFetchingNextPage" class="text-xs text-ink-3">{{ t('common.loading') }}</span>
      </div>
    </div>
    <QueryState :loading="!query || isLoading" :error="error" :empty="items.length === 0" @retry="refetch()">
      <template v-if="mapView.inGlobalView" #empty>
        <EmptyState :title="t('explore.viewportEmpty')" :desc="t('explore.viewportEmptyHint')" :show-join="false" />
      </template>
      <div class="grid grid-cols-2 gap-3 px-5 pb-4">
        <PhotoCard v-for="o in items" :key="o.id" :obs="o" :ids="ids" />
      </div>
      <!-- 无限滚动哨兵 / Infinite-scroll sentinel -->
      <div ref="sentinel" class="h-px w-full" />
    </QueryState>
  </div>
</template>
