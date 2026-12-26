import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import type { LocationQuery } from 'vue-router'
import type { SpeciesRankOrder } from '@/api/types'

/** 榜单页独立保存输入和页码，直达与历史导航以当前 URL 为准。 */
export const useRankStore = defineStore('rank', () => {
  const order = ref<SpeciesRankOrder>('record')
  const keyword = ref('')
  const page = ref(1)

  function restore(q: LocationQuery) {
    order.value = q.order === 'observer' || q.order === 'rare' ? q.order : 'record'
    keyword.value = typeof q.keyword === 'string' ? q.keyword.slice(0, 50) : ''
    page.value = typeof q.page === 'string' && /^[1-9]\d{0,6}$/.test(q.page) ? Number(q.page) : 1
  }

  const params = computed(() => ({
    order: order.value === 'record' ? undefined : order.value,
    keyword: keyword.value || undefined,
    page: page.value === 1 ? undefined : String(page.value)
  }))
  return { order, keyword, page, restore, params }
})
