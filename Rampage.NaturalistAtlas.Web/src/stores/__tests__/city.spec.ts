import { createPinia } from 'pinia'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { geoApi } from '@/api/atlas'
import { useCityStore } from '../city'

describe('启动城市选择', () => {
  afterEach(() => vi.restoreAllMocks())

  it.each([
    ['beijing', 2, 'beijing'],
    ['missing', 2, 'shanghai'],
    [undefined, 2, 'shanghai'],
    [undefined, 999, 'beijing']
  ] as const)('分享 %s / 默认 %d → %s', async (slug, defaultId, expected) => {
    const store = useCityStore(createPinia())
    const cities = store.cities.slice(0, 2).map((city, index) => ({ ...city, id: index + 1 }))
    const getCities = vi.spyOn(geoApi, 'cities').mockResolvedValue(cities)
    store.requestedSlug = slug
    await Promise.all([store.load(), store.load()])
    expect(getCities).toHaveBeenCalledOnce()
    expect(store.urlSlug).toBe(slug)
    store.setDefaultCityId(defaultId)
    expect(store.currentSlug).toBe(expected)
    expect(store.urlSlug).toBe(expected)
  })

  it('离线重试保留分享城市，默认值可先于目录返回', async () => {
    const store = useCityStore(createPinia())
    const cities = store.cities.slice(0, 2).map((city, index) => ({ ...city, id: index + 1 }))
    vi.spyOn(geoApi, 'cities').mockRejectedValueOnce(new Error('offline')).mockResolvedValue(cities)
    store.setDefaultCityId(1)
    store.requestedSlug = 'shanghai'
    const pending = store.load()
    expect(store.loading).toBe(true)
    await pending
    expect(store.offline).toBe(true)
    expect(store.urlSlug).toBe('shanghai')
    await store.load()
    expect(store.currentId).toBe(2)
    expect(store.loading).toBe(false)
  })
})
