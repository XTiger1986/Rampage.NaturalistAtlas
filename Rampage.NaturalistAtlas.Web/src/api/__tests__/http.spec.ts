/** http.ts 单元测试：PascalCase → camelCase 递归转换 */
import { describe, expect, it, vi } from 'vitest'
import { camelizeKeys } from '../http'
import { geoApi } from '../atlas'

it('复核公开版本绕过浏览器缓存，保留后端字符串版本与 TTL', async () => {
  const fetcher = vi.fn().mockResolvedValue(Response.json({
    Code: 0, Data: { Version: '9007199254740997', HiddenObservationCacheTtlSeconds: 120, DefaultCityId: 8 }
  }))
  vi.stubGlobal('fetch', fetcher)
  try {
    const signal = new AbortController().signal
    expect(await geoApi.publicState(signal)).toEqual({
      version: '9007199254740997', hiddenObservationCacheTtlSeconds: 120, defaultCityId: 8
    })
    expect(fetcher).toHaveBeenCalledWith(expect.stringMatching(/\/api\/geo\/public-state$/),
      expect.objectContaining({ cache: 'no-store', signal }))
  } finally {
    vi.unstubAllGlobals()
  }
})

describe('camelizeKeys', () => {
  it('首字母小写', () => {
    expect(camelizeKeys({ Code: 0, Message: null, Data: { TaxonId: 'x' } })).toEqual({
      code: 0,
      message: null,
      data: { taxonId: 'x' }
    })
  })
  it('数组递归', () => {
    expect(camelizeKeys([{ Id: 1 }, { Id: 2 }])).toEqual([{ id: 1 }, { id: 2 }])
  })
  it('嵌套对象递归', () => {
    const input = { Pager: { PageIndex: 1, DataList: [{ PhotoSquareUrl: null }] } }
    expect(camelizeKeys(input)).toEqual({ pager: { pageIndex: 1, dataList: [{ photoSquareUrl: null }] } })
  })
  it('原始值与 null 原样返回', () => {
    expect(camelizeKeys(42)).toBe(42)
    expect(camelizeKeys(null)).toBe(null)
    expect(camelizeKeys('Pager')).toBe('Pager')
  })
  it('已是 camelCase 的键不受影响', () => {
    expect(camelizeKeys({ cityId: 1 })).toEqual({ cityId: 1 })
  })
})
