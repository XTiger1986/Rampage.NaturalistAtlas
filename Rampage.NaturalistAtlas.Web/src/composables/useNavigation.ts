import { computed } from 'vue'
import { useRoute } from 'vue-router'
import { useRankStore } from '@/stores/rank'

const NAV_ITEMS = [
  { key: 'explore', path: '/' },
  { key: 'overview', path: '/overview' },
  { key: 'species', path: '/species' },
  { key: 'phenology', path: '/phenology' },
  { key: 'gaps', path: '/gaps' }
] as const

export function useNavigation() {
  const route = useRoute()
  const rank = useRankStore()
  return computed(() => NAV_ITEMS.map(({ key, path }) => {
    const query = { ...route.query }
    delete query.keyword
    delete query.order
    delete query.page
    if (key !== 'phenology') delete query.taxon
    return { key, to: { path, query: key === 'species' ? { ...query, ...rank.params } : query } }
  }))
}
