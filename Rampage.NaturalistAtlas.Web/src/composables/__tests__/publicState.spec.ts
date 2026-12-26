import { mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { geoApi, observationApi } from '@/api/atlas'
import type { ObservationPointResult, PublicState } from '@/api/types'
import { useUiStore } from '@/stores/ui'
import { useObservationPoints } from '../queries'
import { usePublicState } from '../usePublicState'

const initial: PublicState = { version: 'v1', hiddenObservationCacheTtlSeconds: 30, defaultCityId: 1 }
const points: ObservationPointResult = { points: [], truncated: false, total: 2 }
let hidden = false
let unmount: () => void

async function setup() {
  const pinia = createPinia()
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const version = vi.spyOn(geoApi, 'publicState').mockResolvedValue(initial)
  const loadPoints = vi.spyOn(observationApi, 'points').mockResolvedValue(points)
  const ui = useUiStore(pinia)
  const wrapper = mount({
    setup() {
      usePublicState()
      const data = useObservationPoints({ cityId: 1 }).data
      return () => String(data.value?.total ?? 'empty')
    }
  }, { global: { plugins: [pinia, [VueQueryPlugin, { queryClient: client }]] } })
  unmount = () => wrapper.unmount()
  await vi.advanceTimersByTimeAsync(0)
  return { wrapper, version, loadPoints, ui, client }
}

describe('公开内容复核', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    hidden = false
    vi.spyOn(document, 'hidden', 'get').mockImplementation(() => hidden)
  })
  afterEach(() => {
    unmount()
    vi.restoreAllMocks()
    vi.useRealTimers()
  })

  it('同版本只查版本号，版本变化先移除旧点位、详情、预取数据和面板缓存', async () => {
    const { wrapper, version, loadPoints, client, ui } = await setup()
    expect(wrapper.text()).toBe('2')
    await vi.advanceTimersByTimeAsync(15_000)
    expect(version).toHaveBeenCalledTimes(2)
    expect(loadPoints).toHaveBeenCalledOnce()
    ui.openObservation('A', ['A'])
    ui.openReport('A')
    const stale = [['observation', 'points', { cityId: 2 }], ['species', 'rank'], ['stats', 'overview']]
    for (const key of stale) client.setQueryData(key, 'old')
    client.setQueryData(['geo', 'search'], 'city')
    version.mockResolvedValue({ ...initial, version: 'v2' })
    loadPoints.mockImplementation(() => new Promise(() => {}))
    await vi.advanceTimersByTimeAsync(15_000)
    expect(ui.lightboxId).toBeNull()
    expect(ui.reportId).toBeNull()
    expect(ui.publicRevision).toBe(2)
    expect(wrapper.text()).toBe('empty')
    expect(loadPoints).toHaveBeenCalledTimes(2)
    for (const key of stale) expect(client.getQueryData(key)).toBeUndefined()
    expect(client.getQueryData(['geo', 'search'])).toBe('city')
  })

  it('复核失败不延长原有效期，同版本恢复时也从空白刷新', async () => {
    const { wrapper, ui, version, loadPoints } = await setup()
    version.mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce({
      ...initial, hiddenObservationCacheTtlSeconds: 301
    })
    await vi.advanceTimersByTimeAsync(29_999)
    expect(wrapper.text()).toBe('2')
    await vi.advanceTimersByTimeAsync(1)
    expect(ui.publicRevision).toBeNull()
    expect(wrapper.text()).toBe('empty')
    loadPoints.mockResolvedValue({ ...points, total: 1 })
    window.dispatchEvent(new Event('online'))
    await vi.advanceTimersByTimeAsync(0)
    expect(wrapper.text()).toBe('1')
    expect(ui.publicRevision).toBe(2)
  })

  it('后台不轮询，恢复可见立即复核，超期内容在等待网络时已撤下', async () => {
    const { version, ui, wrapper } = await setup()
    hidden = true
    document.dispatchEvent(new Event('visibilitychange'))
    await vi.advanceTimersByTimeAsync(20_000)
    expect(version).toHaveBeenCalledOnce()
    vi.setSystemTime(Date.now() + 30_000)
    let resolve!: (s: PublicState) => void
    version.mockImplementationOnce(() => new Promise((done) => { resolve = done }))
    hidden = false
    document.dispatchEvent(new Event('visibilitychange'))
    expect(version).toHaveBeenCalledTimes(2)
    await vi.advanceTimersByTimeAsync(0)
    expect(ui.publicRevision).toBeNull()
    expect(wrapper.text()).toBe('empty')
    resolve(initial)
    await vi.advanceTimersByTimeAsync(0)
    expect(wrapper.text()).toBe('2')
  })
})
