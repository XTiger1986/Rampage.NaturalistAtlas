import { onBeforeUnmount, onMounted, ref, shallowRef } from 'vue'
import { useQueryClient } from '@tanstack/vue-query'
import { geoApi } from '@/api/atlas'
import type { PublicState } from '@/api/types'
import { useCityStore } from '@/stores/city'
import { useUiStore } from '@/stores/ui'

const MAX_POLL_MS = 60_000
const RETRY_MS = 10_000
const TIMEOUT_MS = 8_000
const CONTENT_DOMAINS = new Set(['observation', 'species', 'stats', 'phenology', 'gaps', 'taxon'])

/**
 * 保留底图、城市选择和筛选。仅在复核通过后展示站内记录。
 * TTL 从请求发起时算起。独立到期闹钟避免网络阻塞延长展示时间。
 */
export function usePublicState() {
  const client = useQueryClient()
  const ui = useUiStore()
  const city = useCityStore()
  const state = shallowRef<PublicState | null>(null)
  const checking = ref(false)
  let revision = 0
  let expiresAt = 0
  let pollTimer: number | undefined
  let expiryTimer: number | undefined
  let request: AbortController | undefined

  function withdraw(): void {
    window.clearTimeout(expiryTimer)
    state.value = null
    ui.publicRevision = null
    ui.reportId = null
    ui.closeObservation()
    ui.hoverId = null
    // removeQueries 同步销毁查询，连同正在取数的请求与已预取的时间档一起失效。
    client.removeQueries({ predicate: ({ queryKey }) => CONTENT_DOMAINS.has(String(queryKey[0])) })
  }

  function expireIfDue(): void {
    if (state.value && Date.now() >= expiresAt) withdraw()
  }

  async function check(): Promise<void> {
    expireIfDue()
    if (document.hidden || request) return
    window.clearTimeout(pollTimer)
    const active = new AbortController()
    request = active
    checking.value = true
    const started = Date.now()
    const timeout = window.setTimeout(() => active.abort(), TIMEOUT_MS)
    let next = RETRY_MS
    try {
      const data = await geoApi.publicState(active.signal)
      if (active.signal.aborted || request !== active) return
      const ttl = data.hiddenObservationCacheTtlSeconds
      if (typeof data.version !== 'string' || !data.version.trim() || !Number.isInteger(ttl) || ttl < 30 || ttl > 300) {
        return
      }
      const remaining = started + ttl * 1000 - Date.now()
      if (remaining <= 0) return
      expireIfDue()
      if (state.value && state.value.version !== data.version) withdraw()
      city.setDefaultCityId(data.defaultCityId)
      if (!state.value) ui.publicRevision = ++revision
      state.value = data
      expiresAt = started + ttl * 1000
      window.clearTimeout(expiryTimer)
      expiryTimer = window.setTimeout(withdraw, remaining)
      next = Math.min(MAX_POLL_MS, remaining / 2)
      if (city.loaded && city.offline) void city.load()
    } catch {
      // 失败时保留原到期时刻，网络恢复后再尝试。
      expireIfDue()
    } finally {
      window.clearTimeout(timeout)
      if (request === active) {
        checking.value = false
        request = undefined
        if (!document.hidden) pollTimer = window.setTimeout(check, next)
      }
    }
  }

  function pause(): void {
    window.clearTimeout(pollTimer)
    request?.abort()
    request = undefined
    checking.value = false
  }

  function visibilityChanged(): void {
    if (document.hidden) pause()
    else void check()
  }

  onMounted(() => {
    document.addEventListener('visibilitychange', visibilityChanged)
    window.addEventListener('pageshow', check)
    window.addEventListener('online', check)
    void check()
  })
  onBeforeUnmount(() => {
    document.removeEventListener('visibilitychange', visibilityChanged)
    window.removeEventListener('pageshow', check)
    window.removeEventListener('online', check)
    pause()
    withdraw()
  })

  return { state, checking, check }
}
