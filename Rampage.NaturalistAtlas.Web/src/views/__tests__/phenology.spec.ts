import { mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { VueQueryPlugin } from '@tanstack/vue-query'
import { createMemoryHistory, createRouter } from 'vue-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { testI18n } from '@/__tests__/setup'
import { phenologyApi } from '@/api/atlas'
import type { PhenologyRow } from '@/api/types'
import { useCityStore } from '@/stores/city'
import { useFilterStore } from '@/stores/filter'
import { exportMatrixPng } from '@/components/phenology/matrixPng'
import PhenologyView from '../PhenologyView.vue'
import EmergenceChart from '@/components/species/EmergenceChart.vue'

vi.mock('vue-echarts', () => ({ default: { template: '<div />' } }))
vi.mock('@/components/phenology/matrixPng', () => ({ exportMatrixPng: vi.fn() }))

function row(name: string, month: number, total: number): PhenologyRow {
  return {
    taxonId: name, commonNameCn: name, scientificName: name, iconicTaxon: 1, total,
    counts: Array.from({ length: 12 }, (_, i) => i === month - 1 ? total : 0)
  }
}

describe('物候矩阵和曲线', () => {
  afterEach(() => vi.restoreAllMocks())

  it('按全局鉴定、类群和有图口径导出，与屏幕同序，切城期间锁定 PNG', async () => {
    const pinia = createPinia()
    const city = useCityStore(pinia)
    city.cities = city.cities.slice(0, 2).map((item, i) => ({ ...item, id: i + 1 }))
    city.offline = false
    city.loaded = true
    const filter = useFilterStore(pinia)
    filter.quality = [2]
    filter.iconicTaxa = [1]
    filter.photoOnly = true
    const rows = [row('晚峰', 10, 30), row('早峰', 2, 10)]
    const load = vi.spyOn(phenologyApi, 'matrix').mockResolvedValueOnce({ rows }).mockImplementation(() => new Promise(() => {}))
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: PhenologyView }] })
    await router.push('/')
    const wrapper = mount(PhenologyView, { global: { plugins: [testI18n(), pinia, router, VueQueryPlugin] } })
    await vi.waitFor(() => expect(wrapper.text()).toContain('晚峰'))
    const png = () => wrapper.findAll('button').find((btn) => btn.text() === 'PNG')!
    await wrapper.get('button[title*="峰值"]').trigger('click')
    expect(wrapper.findAll('button.matrix-grid')[0].text()).toContain('早峰')
    await png().trigger('click')
    const [exported, options] = vi.mocked(exportMatrixPng).mock.calls[0]
    expect(exported.map((r) => r.taxonId)).toEqual(['早峰', '晚峰'])
    expect(options.caliberText).toContain('待鉴定')
    expect(options.caliberText).toContain('鸟')
    expect(options.caliberText).toContain('仅看有图')
    expect(options.caliberText).not.toContain('研究级')
    await wrapper.findAll('button').find((btn) => btn.text() === '10')!.trigger('click')
    await png().trigger('click')
    expect(vi.mocked(exportMatrixPng).mock.calls[1][0][0].taxonId).toBe('晚峰')
    city.setCity('shanghai')
    await vi.waitFor(() => expect(load).toHaveBeenCalledTimes(2))
    expect(png().element.disabled).toBe(true)
    expect(wrapper.text()).not.toContain('晚峰')
    wrapper.unmount()
  })

  it('历史回退展示实际来源、起止月份和原因', () => {
    const wrapper = mount(EmergenceChart, {
      global: { plugins: [testI18n(), createPinia()] },
      props: { iconicTaxon: 1, data: { mode: 'history', unit: 'month', sampleSize: 0, series: [],
        dataSource: 'local', coverageFrom: '2024-01', coverageTo: '2025-12', fallbackReason: 'researchOnly' } }
    })
    expect(wrapper.text()).toContain('本站观察明细')
    expect(wrapper.text()).toContain('2024-01 – 2025-12')
    expect(wrapper.text()).toContain('研究级')
    wrapper.unmount()
  })
})
