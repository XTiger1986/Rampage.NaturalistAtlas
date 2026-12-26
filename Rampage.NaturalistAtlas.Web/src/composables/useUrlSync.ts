/**
 * URL 同步：城市 + 组合筛选 ⇄ 路由查询参数 / URL sync: city + combined filters ⇄ route query params
 *
 * 参数约定（短键，便于分享与投屏）：/ Param conventions (short keys for easy sharing and casting):
 * - city=beijing       当前城市 slug / current city slug
 * - t=1,6,9            类群代码 / iconic taxon codes
 * - u=tenDay           旬档（月份档省略）/ ten-day mode (omitted in month mode)
 * - m=3-5              月份区间（旬档/全年省略）/ month range (omitted in ten-day mode or full year)
 * - d=7-15             旬区间（月份档/全年省略；与 m 互斥）/ ten-day range (omitted in month mode or full year; mutually exclusive with m)
 * - q=1                鉴定级别（默认 1,2 省略）/ quality grades (default 1,2 omitted)
 * - p=1                仅看有图 / photo only
 *
 * 初次进入、前进和后退都从 URL 恢复。控件变动用 replace 写回，不产生历史记录。
 */
import { watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useCityStore } from '@/stores/city'
import { useFilterStore } from '@/stores/filter'
import { useRankStore } from '@/stores/rank'

/** 解析逗号分隔的数字列表 / Parse a comma-separated number list */
function parseList(v: unknown, max: number): number[] {
  if (typeof v !== 'string') return []
  const values = v.split(',').map(Number).filter((n) => Number.isInteger(n) && n > 0 && n <= max)
  return [...new Set(values)].sort((a, b) => a - b)
}

/** 解析 "a-b" 数字区间（各自 clamp 到 [min,max]） / Parse an "a-b" number range (each end clamped to [min,max]) */
function parseRange(v: unknown, min: number, max: number): [number, number] | null {
  if (typeof v !== 'string' || !/^\d{1,2}-\d{1,2}$/.test(v)) {
    return null
  }
  const [a, b] = v.split('-').map(Number) as [number, number]
  if (a < min || a > max || b < min || b > max) {
    return null
  }
  return [a, b]
}

export function useUrlSync(): void {
  const route = useRoute()
  const router = useRouter()
  const city = useCityStore()
  const filter = useFilterStore()

  const rank = useRankStore()
  let restoring = false
  watch(() => route.fullPath, () => {
    restoring = true
    const q = route.query
    filter.photoOnly = q.p === '1'
    city.requestedSlug = typeof q.city === 'string' ? q.city : undefined
    const taxa = parseList(q.t, 14)
    const grades = parseList(q.q, 2)
    const quality = grades.length ? grades : [1, 2]
    if (filter.iconicTaxa.join() !== taxa.join()) filter.iconicTaxa = taxa
    if (filter.quality.join() !== quality.join()) filter.quality = quality
    filter.unit = q.u === 'tenDay' ? 'tenDay' : 'month'
    const months: [number, number] = (filter.unit === 'month' ? parseRange(q.m, 1, 12) : null) ?? [1, 12]
    const days: [number, number] = (filter.unit === 'tenDay' ? parseRange(q.d, 1, 36) : null) ?? [1, 36]
    if (filter.monthRange.join() !== months.join()) filter.setMonthRange(...months)
    if (filter.tenDayRange.join() !== days.join()) filter.setTenDayRange(...days)
    if (route.path === '/species' || (route.path.startsWith('/species/') && (q.order || q.keyword || q.page))) {
      rank.restore(q)
    }
    restoring = false
  }, { immediate: true, flush: 'sync' })

  // 仅用户的筛选操作重置页码。目录和默认城市的异步返回不能覆盖深链接页码。
  watch(() => [city.requestedSlug, filter.iconicTaxa.join(), filter.quality.join(), filter.unit, filter.photoOnly,
    filter.monthRange.join(), filter.tenDayRange.join(), rank.order, rank.keyword], () => {
    if (!restoring) rank.page = 1
  }, { flush: 'sync' })

  watch(
    () => [
      city.urlSlug,
      [...filter.iconicTaxa].sort((a, b) => a - b).join(','),
      filter.unit,
      filter.monthRange.join('-'),
      filter.tenDayRange.join('-'),
      [...filter.quality].sort().join(','),
      rank.params,
      filter.photoOnly,
      route.fullPath
    ] as const,
    ([slug, taxa, unit, months, tenDays, quality]) => {
      const next = {
        ...route.query,
        ...(route.path === '/species' || route.path.startsWith('/species/') ? rank.params : {}),
        city: slug,
        t: taxa || undefined,
        p: filter.photoOnly ? '1' : undefined,
        u: unit === 'tenDay' ? 'tenDay' : undefined,
        m: unit === 'tenDay' || months === '1-12' ? undefined : months,
        d: unit === 'tenDay' && tenDays !== '1-36' ? tenDays : undefined,
        q: quality === '1,2' ? undefined : quality
      }
      const target = { path: route.path, query: next, hash: route.hash }
      if (router.resolve(target).fullPath !== route.fullPath) void router.replace(target)
    },
    { immediate: true }
  )
}
