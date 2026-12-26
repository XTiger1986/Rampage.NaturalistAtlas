import { afterEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { testI18n } from '@/__tests__/setup'
import { useUiStore } from '@/stores/ui'
import PhotoLightbox from '../PhotoLightbox.vue'

const retry = vi.fn()
vi.mock('@/map/MapEngine', () => ({ mapEngine: {} }))
vi.mock('vue-router', () => ({ useRouter: () => ({}), useRoute: () => ({}) }))
vi.mock('@/composables/queries', () => ({
  useObservationDetail: () => ({ data: undefined, error: new Error('offline'), isLoading: false, refetch: retry })
}))

function open() {
  const pinia = createPinia()
  const ui = useUiStore(pinia)
  ui.openObservation('A', ['A', 'B'])
  const wrapper = mount(PhotoLightbox, {
    global: { plugins: [testI18n(), pinia] },
    attachTo: document.body
  })
  return { ui, wrapper }
}

describe('PhotoLightbox', () => {
  afterEach(() => vi.clearAllMocks())

  it('加载失败提供重试与关闭入口', async () => {
    const { wrapper, ui } = open()
    await vi.waitFor(() => expect(document.body.textContent).toContain('记录可能已下架'))
    const buttons = [...document.body.querySelectorAll('button')]
    buttons.find((button) => button.textContent === '重试')!.click()
    expect(retry).toHaveBeenCalledOnce()
    buttons.find((button) => button.textContent === '关闭')!.click()
    expect(ui.lightboxId).toBeNull()
    wrapper.unmount()
  })

  it('举报和输入时方向键不切换照片', () => {
    const { ui, wrapper } = open()
    const right = () => new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true })
    ui.openReport('A')
    window.dispatchEvent(right())
    expect(ui.lightboxId).toBe('A')
    ui.reportId = null
    const el = document.body.appendChild(document.createElement('textarea'))
    el.dispatchEvent(right())
    el.remove()
    expect(ui.lightboxId).toBe('A')
    window.dispatchEvent(right())
    expect(ui.lightboxId).toBe('B')
    wrapper.unmount()
  })
})
