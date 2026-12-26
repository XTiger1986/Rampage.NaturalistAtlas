import { mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { VueQueryPlugin } from '@tanstack/vue-query'
import { createMemoryHistory, createRouter } from 'vue-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { testI18n } from '@/__tests__/setup'
import { speciesApi } from '@/api/atlas'
import { useCityStore } from '@/stores/city'
import { useFilterStore } from '@/stores/filter'
import { useRankStore } from '@/stores/rank'
import SpeciesListView from '../SpeciesListView.vue'
import LicenseBadge from '@/components/common/LicenseBadge.vue'

vi.mock('naive-ui', async (original) => ({
  ...await original<typeof import('naive-ui')>(), useMessage: () => ({ error: vi.fn() })
}))

describe('物种榜与署名', () => {
  afterEach(() => vi.restoreAllMocks())

  it('直达第二页按全榜榜首计算相对比例，显示实际旬日期、作者及协议', async () => {
    const pinia = createPinia()
    const city = useCityStore(pinia)
    city.cities = [{ ...city.current, id: 1 }]
    city.offline = false
    city.loaded = true
    const filter = useFilterStore(pinia)
    filter.setUnit('tenDay')
    filter.setTenDayRange(7, 7)
    useRankStore(pinia).page = 2
    vi.spyOn(speciesApi, 'rank').mockImplementation(async (_, page = 1) => ({
      pager: { pageIndex: page, pageSize: 30, totalPage: 2, recordCount: 31 },
      dataList: [{
        taxonId: String(page), scientificName: 'Alpha', commonNameCn: null, commonNameEn: null,
        iconicTaxon: 1, threatened: false, recordCount: page === 1 ? 100 : 20, observerCount: 1,
        photoSquareUrl: 'a.jpg', photoMediumUrl: 'b.jpg', photoUserLogin: 'Alice', photoLicense: 2, lastObservedOn: null
      }]
    }))
    const router = createRouter({ history: createMemoryHistory(), routes: [
      { path: '/species', component: SpeciesListView }, { path: '/species/:id', component: SpeciesListView }
    ] })
    await router.push('/species')
    const wrapper = mount(SpeciesListView, {
      global: { plugins: [testI18n(), pinia, router, VueQueryPlugin], stubs: { ProgressiveImage: true } }
    })
    await vi.waitFor(() => expect(wrapper.text()).toContain('© Alice · CC BY'))
    expect(wrapper.text()).toContain('-03-01')
    expect(wrapper.text()).toContain('-03-10')
    expect(wrapper.html()).toContain('width: 20%')
    wrapper.unmount()
  })

  it('缺失协议不等于保留所有权利，源站署名作为纯文本显示', async () => {
    const wrapper = mount(LicenseBadge, {
      global: { plugins: [testI18n()] },
      props: { sourceAttribution: '<b>credit</b>', license: null }
    })
    expect(wrapper.text()).toContain('<b>credit</b> · 授权未知')
    expect(wrapper.find('b').exists()).toBe(false)
    await wrapper.setProps({ license: 0 })
    expect(wrapper.text()).toContain('保留所有权利')
    wrapper.unmount()
  })
})
