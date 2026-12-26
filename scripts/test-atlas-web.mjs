import { spawn } from 'node:child_process'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { resolve } from 'node:path'
import { tmpdir } from 'node:os'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'
import { setTimeout as delay } from 'node:timers/promises'

// Isolated, local UI regression. Run from any directory with Node 22+ and Chrome.
const web = fileURLToPath(new URL('../Rampage.NaturalistAtlas.Web', import.meta.url))
const dev = spawn(process.execPath, ['node_modules/vite/bin/vite.js', '--host', '127.0.0.1', '--port', '5197', '--strictPort'], {
  cwd: web, env: {...process.env,VITE_API_BASE_URL:''}, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe']
})
let devLog = ''
dev.stdout.on('data', (chunk) => { devLog += chunk })
dev.stderr.on('data', (chunk) => { devLog += chunk })
const userData = await mkdtemp(resolve(tmpdir(), 'atlas-ui-'))
const chrome = spawn(process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe', [
  '--headless', '--use-angle=swiftshader', '--enable-unsafe-swiftshader',
  '--disable-background-networking', '--disable-component-update', '--no-first-run',
  '--remote-debugging-port=0', '--user-data-dir=' + userData, 'about:blank'
], { windowsHide: true, stdio: ['ignore', 'ignore', 'pipe'] })
chrome.stderr.on('data', buf => { if(!devLog.includes('Chrome:')) devLog += 'Chrome:'+String(buf).slice(0,200) })
async function waitFor(check, message, ms = 45000) {
  const until = Date.now() + ms
  while (Date.now() < until) {
    const found = await check().catch(() => null)
    if (found) return found
    await delay(250)
  }
  throw new Error(message)
}
let ws, diagnostics = () => ({ devLog })
try {
  const portFile = await waitFor(() => readFile(resolve(userData, 'DevToolsActivePort'), 'utf8'), 'Chrome DevTools failed to start')
  const port = parseInt(portFile)
  const target = await fetch('http://127.0.0.1:' + port + '/json/list').then((r) => r.json())
  ws = new WebSocket(target[0].webSocketDebuggerUrl)
  await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no })
  let id = 0
  const pending = new Map()
  const exceptions = []
  const warnings = []
  let onPaused
  ws.onmessage = ({ data }) => {
    const msg = JSON.parse(data)
    if (msg.method === 'Fetch.requestPaused') onPaused?.(msg.params)
    if (msg.id && pending.has(msg.id)) {
      const { ok, no } = pending.get(msg.id)
      pending.delete(msg.id)
      msg.error ? no(new Error(msg.error.message)) : ok(msg.result)
    }
    if (msg.method === 'Runtime.exceptionThrown') exceptions.push(msg.params.exceptionDetails.exception?.description ?? msg.params.exceptionDetails.text)
    if (msg.method === 'Runtime.consoleAPICalled' && ['warning', 'error'].includes(msg.params.type)) {
      warnings.push(msg.params.args.map((v) => v.value ?? v.description).join(' '))
    }
  }
  function cdp(method, params = {}) {
    return new Promise((ok, no) => {
      pending.set(++id, { ok, no })
      ws.send(JSON.stringify({ id, method, params }))
    })
  }
  async function evaluate(expression) {
    const result = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text)
    return result.result.value
  }
  await Promise.all(['Runtime.enable', 'Network.enable', 'Page.enable'].map((method) => cdp(method)))
  const base = 'http://127.0.0.1:5197'
  let version = 1
  let hidden = false
  let detailStatus = 404
  let matrixFilter
  const pointQueries = []
  const listQueries = []
  const rankQueries = []
  const shanghai = {
    Id: 2, Name: '上海', NameEn: 'Shanghai', Slug: 'shanghai', CountryId: 1,
    Bbox: [120.85, 30.67, 122.2, 31.87], Center: [121.525, 31.27]
  }
  const beijing = {
    Id: 1, Name: '北京', NameEn: 'Beijing', Slug: 'beijing', CountryId: 1,
    Bbox: [115.42, 39.44, 117.51, 41.06], Center: [116.465, 40.25]
  }
  const photo = {
    Id: 'A', Source: 1, CommonNameCn: '模拟观察', CommonNameEn: 'Local record',
    PhotoSquareUrl: '/favicon.svg', UserLogin: 'atlas-author',
    IconicTaxon: 1, QualityGrade: 1, License: 1, ObservedOn: '2026-03-02',
    Lng: 116.41, Lat: 39.91, Geoprivacy: 0
  }
  const withoutPhoto = { ...photo, Id: 'B', CommonNameCn: '无图记录', CommonNameEn: 'No photo', PhotoSquareUrl: null }
  const bird = {
    TaxonId: 'bird', Source: 1, SourceTaxonId: '900', IconicTaxon: 1, Rank: 7,
    ScientificName: 'Testus avis', CommonNameCn: '模拟鸟', CommonNameEn: 'Test bird',
    RecordCount: 50, ObserverCount: 10, PhotoUserLogin: 'bird-author', PhotoLicense: 1,
    PhotoSquareUrl: '/favicon.svg', LastObservedOn: '2026-03-01'
  }
  const matrix = { Rows: [
    { TaxonId: 'a', IconicTaxon: 1, CommonNameCn: '晚峰', Counts: [1,0,0,0,0,0,0,0,0,0,0,10], Total: 11 },
    { TaxonId: 'b', IconicTaxon: 1, CommonNameCn: '早峰', Counts: [3,0,0,0,0,0,0,0,0,0,0,0], Total: 3 }
  ] }
  onPaused = async ({ requestId, request }) => {
    const url = new URL(request.url)
    const q = Object.fromEntries(url.searchParams)
    let result, code = 0, status = 200
    switch (url.pathname) {
      case '/api/geo/public-state':
        result = { Version: String(version), DefaultCityId: 1, HiddenObservationCacheTtlSeconds: 30 }
        break
      case '/api/geo/cities':
        result = [shanghai, beijing] // default is deliberately not the first item
        break
      case '/api/observation/list': {
        listQueries.push(q)
        const rows = hidden ? [] : q.photoOnly === 'true' ? [photo] : [photo, withoutPhoto]
        result = {
          Pager: { PageIndex: 1, PageSize: 30, RecordCount: rows.length, TotalPage: 1 },
          DataList: rows
        }
        break
      }
      case '/api/observation/points':
        pointQueries.push(q)
        result = hidden ? { Total: 0, Points: [], Truncated: false } : q.bbox
          ? { Total: 1, Points: [photo], Truncated: false }
          : { Total: 8001, Truncated: true, Points: Array.from({ length: 8000 }, (_, i) =>
            ({ Id: String(i), Lat: 40.2, Lng: 116.7, IconicTaxon: 1, QualityGrade: 1 })) }
        break
      case '/api/observation/A':
        if (detailStatus === 410) code = 410
        else status = detailStatus
        result = status === 200 && !code ? photo : null
        break
      case '/api/phenology/matrix':
        matrixFilter = q
        result = matrix
        break
      case '/api/species/rank': {
        rankQueries.push(q)
        const first = { ...bird, TaxonId: 'first', CommonNameEn: 'First bird', ObserverCount: 100 }
        result = {
          Pager: { PageIndex: Number(q.pageIndex), PageSize: 30, RecordCount: 31, TotalPage: 2 },
          DataList: q.pageIndex === '2' ? [bird] : [first]
        }
        break
      }
      case '/api/species/bird':
        result = { Taxon: bird, RecordCount: 50, ObserverCount: 10, Photos: [], Points: [] }
        break
      case '/api/species/bird/similar':
      case '/api/taxon/bird/ancestors':
        result = []
        break
      case '/api/species/bird/emergence': {
        const history = q.mode === 'history'
        result = {
          Mode: q.mode, Unit: history ? 'month' : 'tenDay', DataSource: 'local',
          CoverageFrom: '2025-03', CoverageTo: '2026-03', FallbackReason: history ? 'noHistory' : null,
          SampleSize: 3, Series: Array.from({ length: history ? 12 : 36 }, (_, i) =>
            ({ Index: i + 1, RecordCount: i === 2 ? 3 : 0, ResearchCount: 0 }))
        }
        break
      }
      case '/api/gaps':
        result = [{ ...bird, NearbyCount: 10, PhotoAttribution: '© Nearby author', PhotoLicense: null }]
        break
      default:
        exceptions.push('Unexpected API request ' + url.pathname)
        status = 404
    }
    await cdp('Fetch.fulfillRequest', {
      requestId, responseCode: status, responseHeaders: [{ name: 'Content-Type', value: 'application/json' }],
      body: Buffer.from(JSON.stringify({ Data: result, Code: code, Message: '', IsSuccess: !code })).toString('base64')
    }).catch(() => {}) // viewport changes can cancel a pending request
  }
  await cdp('Fetch.enable', { patterns: [{ urlPattern: base + '/api/*' }] })
  await cdp('Network.setBlockedURLs', { urls: ['https://*'] })
  await cdp('Page.addScriptToEvaluateOnNewDocument', {
    source: "localStorage.setItem('na.viewMode','2d');localStorage.setItem('na.overlays',JSON.stringify({global:false}))"
  })
  const resize = (width) => cdp('Emulation.setDeviceMetricsOverride',
    { width, height: 880, deviceScaleFactor: 1, mobile: width < 1024 })
  const visible = (js, message) => waitFor(() => evaluate(js), message, 15000)
  const click = (selector) => evaluate('document.querySelector(' + JSON.stringify(selector) + ').click();true')
  const button = (label) => evaluate('[...document.querySelectorAll("button")].find(b=>b.innerText.trim()==='
    + JSON.stringify(label) + ').click(); true')
  diagnostics = async () => ({
    exceptions, warnings: warnings.slice(-4), devLog: devLog.slice(-500),
    lastQuery: listQueries.at(-1), points: pointQueries.at(-1), matrixFilter, lastRank: rankQueries.at(-1),
    url: await evaluate('location.href'),
    body: await evaluate('document.body.innerText.slice(0,700)')
  })
  await resize(1440)
  await waitFor(async () => (await fetch(base)).ok, 'Vite did not start')
  await cdp('Page.navigate', { url: base + '/' })
  await waitFor(() => evaluate("!!document.querySelector('.photo-card') && document.body.innerText.includes('全城共')"),
    'Missing city records or truncation notice')
  assert.equal(await evaluate("new URLSearchParams(location.search).get('city')"), 'beijing')
  assert.equal(listQueries.at(-1).cityId, '1')
  const jump = (lng) => evaluate(`(async()=>{
    const engine = (await import('/src/map/MapEngine.ts')).mapEngine
    engine.instance.jumpTo({ center: [${lng}, 39.91], zoom: 12 })
    return true
  })()`)
  await jump(116.41)
  await visible("!document.body.innerText.includes('全城共') && !!document.querySelector('.photo-card')", 'Zoom did not refill')
  assert.equal(pointQueries.filter(q => !!q.bbox).length, 1)
  assert.ok(Number(listQueries.at(-1).bbox.split(',')[0]) > 116)
  const firstBox = pointQueries.at(-1).bbox
  await jump(116.8)
  await waitFor(async () => pointQueries.at(-1).bbox && pointQueries.at(-1).bbox !== firstBox
    && Number(listQueries.at(-1).bbox.split(',')[0]) > 116.6, 'Pan did not refill a second viewport')
  await visible("!document.body.innerText.includes('全城共') && !!document.querySelector('.photo-card')", 'Pan refill')
  const [west, south, east, north] = pointQueries.at(-1).bbox.split(',').map(Number)
  const [left, bottom, right, top] = listQueries.at(-1).bbox.split(',').map(Number)
  assert.ok(west <= left && south <= bottom && east >= right && north >= top && west > 116.6)
  assert.equal(pointQueries.filter(q => !!q.bbox).length, 2)
  const togglePhotos = () => evaluate(`[...document.querySelectorAll('.n-checkbox')]
    .find(el => el.innerText.includes('仅看有图')).click();true`)
  await visible("!!document.querySelector('[aria-label=无图记录]')", 'Missing non-photo record')
  await togglePhotos()
  await visible(`new URLSearchParams(location.search).get('p') === '1'
    && document.querySelectorAll('.photo-card').length === 1 && !!document.querySelector('[aria-label=模拟观察]')`, 'Photos only')
  assert.equal(listQueries.at(-1).photoOnly, 'true')
  await waitFor(async () => pointQueries.some(q => q.photoOnly === 'true' && q.bbox), 'Photo filter on viewport points')
  await togglePhotos()
  await visible(`!new URLSearchParams(location.search).has('p') && !!document.querySelector('[aria-label=无图记录]')`, 'Clear photo filter')
  console.log('PASS default city, second viewport bounds and synchronized photo filter')
  await click('.photo-card')
  await visible("document.querySelector('.n-modal')?.innerText.includes('重试')", '404 recovery')
  detailStatus = 410
  await button('重试')
  await visible("document.querySelector('.n-modal')?.innerText.includes('已下架或不存在')", 'Withdrawn state')
  await button('关闭')
  await visible("!document.querySelector('.n-modal') && !!document.querySelector('.photo-card')", 'Close dialog')
  detailStatus = 200
  await click('.photo-card')
  await visible("document.querySelector('.n-modal')?.innerText.includes('模拟观察')", 'Valid detail')
  hidden = true
  version++
  const withdrawnAt = Date.now() // Background polling alone must clear an active page.
  await visible("!document.querySelector('.n-modal') && !document.querySelector('.photo-card') && document.body.innerText.includes('视野内 0 条')", 'Public version refresh')
  const removalMs = Date.now() - withdrawnAt
  assert.ok(removalMs <= 30_000, 'Active tab retained a withdrawn record beyond the configured TTL')
  console.log('PASS viewport refill, error states and automatic withdrawal in an open tab in', removalMs, 'ms')
  hidden = false
  await cdp('Page.navigate', { url: base + '/phenology?city=beijing&q=2&p=1' })
  await visible("document.querySelectorAll('[aria-rowindex]').length === 2", 'Matrix')
  assert.equal(matrixFilter.quality, '2')
  assert.equal(matrixFilter.photoOnly, 'true')
  await click('.matrix-grid.sticky button')
  await visible("document.querySelector('[aria-rowindex]')?.innerText.includes('早峰')", 'Peak sort')
  // Inspect the actual text drawn on export, prevent a file download.
  await evaluate("window.labels=[];CanvasRenderingContext2D.prototype.fillText=function(txt){labels.push(txt)};HTMLCanvasElement.prototype.toBlob=()=>{};true")
  await button('PNG')
  const labels = await evaluate('labels')
  assert.ok(labels.includes('早峰') && labels.indexOf('早峰') < labels.indexOf('晚峰'))
  assert.match(labels.join(' '), /待鉴定/)
  assert.match(labels.join(' '), /仅看有图/)
  assert.doesNotMatch(labels.join(' '), /研究级/)
  for (const width of [1440, 1024, 390, 360]) {
    await resize(width)
    await delay(650)
    await visible("!!document.querySelector('[aria-rowindex]')", 'Matrix after resize')
    const [name, offset, hasGaps] = await evaluate(`(() => {
      const row = document.querySelector('[aria-rowindex]')
      const header = document.querySelector('.matrix-grid.sticky')
      header.parentElement.parentElement.scrollLeft = 45
      return [row.firstElementChild.getBoundingClientRect().width,
        row.children[1].getBoundingClientRect().left - header.children[1].getBoundingClientRect().left,
        [...document.querySelectorAll('a')].some(a=>a.pathname === '/gaps' && a.getBoundingClientRect().width)]
    })()`)
    assert.ok(name >= 100 && Math.abs(offset) < 1 && hasGaps, JSON.stringify({ width, name, offset, hasGaps }))
    console.log('PASS width', width, 'name column', name, 'month offset', offset)
  }
  await resize(1440)
  await visible("!!document.querySelector('header nav a')", 'Desktop navigation')
  await click('header nav a')
  await visible("location.pathname==='/' && !!document.querySelector('.photo-card')", 'Return to map')
  await button('研究级')
  await visible("!new URLSearchParams(location.search).has('q')", 'Reset quality')
  await waitFor(async () => listQueries.at(-1).quality === '1,2', 'List quality')
  await evaluate('history.back();true')
  await visible("location.pathname==='/phenology' && location.search.includes('q=2') && !!document.querySelector('[aria-rowindex]')", 'History')
  await delay(400)
  assert.equal(matrixFilter.quality, '2')
  await evaluate('history.forward();true')
  await visible(`location.pathname==='/' && !new URLSearchParams(location.search).has('q')
    && !!document.querySelector('.photo-card') && !document.querySelector('[aria-label=无图记录]')`, 'Forward to photo-only map')
  await togglePhotos()
  await visible("!!document.querySelector('[aria-label=无图记录]') && !location.search.includes('p=1')", 'Clear shared filter')
  await evaluate('history.back();true')
  await visible("location.pathname==='/phenology' && location.search.includes('p=1') && document.body.innerText.includes('仅看有图')", 'Back to photo-only matrix')
  console.log('PASS exported order and scope, navigation and history')

  await button('EN')
  await resize(360)
  await visible("document.documentElement.lang==='en-US' && document.querySelectorAll('section nav a').length===5", 'English mobile navigation')
  await cdp('Page.navigate', {
    url: base + '/species?city=shanghai&q=2&t=1&p=1&u=tenDay&d=7-7&order=observer&keyword=Test+bird&page=2'
  })
  const rankRow = 'a[href^="/species/bird?"]'
  const rankReady = `location.pathname==='/species' && document.querySelector('${rankRow}')?.innerText.includes('Test bird')
    && document.querySelector('${rankRow} [style*="width: 10%"]')`
  await visible(`!!(${rankReady})`, 'Shared second-page species rank and first-page baseline')
  const date = new Date().getFullYear() + '-03-'
  for (const page of ['1', '2']) {
    const q = rankQueries.find(q => q.pageIndex === page)
    assert.ok(q && q.cityId === '2' && q.quality === '2' && q.iconic === '1' && q.photoOnly === 'true'
      && q.order === 'observer' && q.keyword === 'Test bird' && q.d1 === date + '01' && q.d2 === date + '10', JSON.stringify(q))
  }
  const shared = await evaluate('location.search')
  const panel = await evaluate(`(() => {
    const tabs = [...document.querySelectorAll('section nav a')]
    const input = [...document.querySelectorAll('input')].find(el => el.value === 'Test bird')
    const row = document.querySelector('${rankRow}')
    return {
      labels: tabs.map(el => el.innerText.trim()),
      clickable: tabs.every(el => {
        const b = el.getBoundingClientRect()
        return b.width >= 44 && b.height >= 44 && b.left >= 0 && b.right <= innerWidth
          && el.contains(document.elementFromPoint(b.x + b.width/2, b.y + b.height/2))
      }),
      searchWidth: input?.getBoundingClientRect().width,
      author: row.innerText.includes('bird-author') && !row.querySelector('a, button'),
      birds: row.querySelector('[role="img"][aria-label="Birds"]')?.innerText.trim() === 'Bi'
        && document.querySelector('button[aria-label="Birds"]')?.getAttribute('aria-pressed') === 'true',
      date: document.body.innerText.includes('${date}01 – ${date}10'),
      scope: document.body.innerText.includes('Photos only') && document.body.innerText.includes('Shanghai')
    }
  })()`)
  assert.deepEqual(panel.labels, ['Explore', 'Overview', 'Species', 'Phenology', 'Gaps'])
  assert.ok(panel.clickable && panel.searchWidth >= 80 && panel.author && panel.birds && panel.date && panel.scope, JSON.stringify(panel))
  await click('section nav a[href^="/gaps"]')
  await visible(`location.pathname === '/gaps' && document.body.innerText.includes('Nearby author · Unknown license')`, 'Mobile gap attribution')
  assert.equal(await evaluate(`['page', 'order', 'keyword'].some(k => new URLSearchParams(location.search).has(k))`), false)
  await evaluate('history.back();true')
  await visible(`!!(${rankReady})`, 'Back to second page')
  assert.equal(await evaluate('location.search'), shared)
  console.log('PASS mobile English navigation, gap attribution and shared rank URL')

  await click(rankRow)
  const detailReady = `location.pathname==='/species/bird' && document.body.innerText.includes('Atlas observation records')
    && document.body.innerText.includes('2025-03 – 2026-03')`
  await visible(detailReady, 'Species detail in English')
  assert.equal(await evaluate('location.search'), shared)
  await evaluate(`[...document.querySelectorAll('.n-radio-button')].find(el=>el.innerText.includes('History (monthly)')).click();true`)
  await visible("document.body.innerText.includes('Full history is unavailable')", 'Local history fallback')
  await evaluate('history.back();true')
  await visible(`!!(${rankReady})`, 'Back from detail')
  await evaluate('history.forward();true')
  await visible(detailReady, 'Return to detail')
  await click('a[href^="/species?"].absolute')
  await visible(`!!(${rankReady})`, 'Detail return link')
  assert.equal(await evaluate('location.search'), shared)
  await evaluate(`(() => {
    const field = [...document.querySelectorAll('input')].find(el => el.value === 'Test bird')
    field.value = 'bird'
    field.dispatchEvent(new Event('input', {bubbles: true}))
    return true
  })()`)
  await visible(`!new URLSearchParams(location.search).has('page') && document.body.innerText.includes('First bird')`, 'Reset page on search')
  await waitFor(async () => rankQueries.at(-1).keyword === 'bird' && rankQueries.at(-1).pageIndex === '1', 'Search request')
  assert.deepEqual(exceptions, [])
  console.log('PASS rank/detail history, local data fallback and page reset on search')
} catch (error) {
  console.error(await diagnostics())
  throw error
} finally {
  dev.kill()
  if (ws?.readyState === WebSocket.OPEN) ws.close()
  chrome.kill()
  // userData is a unique profile just created by mkdtemp for this invocation.
  await rm(userData, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 })
}
