import { mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createPinia } from 'pinia'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { observationApi } from '@/api/atlas'
import { useMapViewStore } from '@/stores/mapView'
import { useUiStore } from '@/stores/ui'
import { pointViewport } from '@/utils/viewportBounds'
import { useObservationPoints } from '../queries'

describe('地图点位补查', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    vi.useRealTimers()
  })

  it('保留聚合边距，支持跨日界线，全城无需补查', () => {
    const city: [number, number, number, number] = [115, 39, 118, 42]
    expect(pointViewport([113, 38, 119, 43], city)).toBeUndefined()
    expect(pointViewport([116, 40, 117, 41], city)).toBe('115.94,39.94,117.06,41.06')
    const [w,,, e] = pointViewport([179, -4, -179, 1], city)!.split(',').map(Number)
    expect(w).toBeGreaterThan(e!)
  })

  it.each([false, true])('仅截断结果在视口停稳后补查，进入全球视角取消请求 %s', async (truncated) => {
    vi.useFakeTimers()
    const pinia = createPinia()
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    const view = useMapViewStore(pinia)
    useUiStore(pinia).publicRevision = 1
    view.bounds = [114, 38, 120, 44]
    const fetch = vi.spyOn(observationApi, 'points')
      .mockResolvedValueOnce({ truncated, points: [], total: truncated ? 8001 : 10 })
      .mockImplementation(() => new Promise(() => {}))
    const wrapper = mount({
      setup() { useObservationPoints({ cityId: 1 }); return () => null }
    }, { global: { plugins: [pinia, [VueQueryPlugin, { queryClient: client }]] } })
    try {
      await vi.advanceTimersByTimeAsync(600)
      expect(fetch).toHaveBeenCalledOnce()
      view.bounds = [116, 40, 116.5, 40.5]
      await vi.advanceTimersByTimeAsync(200)
      view.bounds = [116, 40, 116.2, 40.2]
      await vi.advanceTimersByTimeAsync(260)
      expect(fetch).toHaveBeenCalledOnce()
      await vi.advanceTimersByTimeAsync(220)
      expect(fetch).toHaveBeenCalledTimes(truncated ? 2 : 1)
      view.inGlobalView = true
      await vi.advanceTimersByTimeAsync(500)
      if (truncated) {
        expect(fetch.mock.calls[1]![0].bbox).toBeTruthy()
        expect(fetch.mock.calls[1]![2]?.aborted).toBe(true)
      }
    } finally {
      wrapper.unmount()
      client.clear()
    }
  })
})
