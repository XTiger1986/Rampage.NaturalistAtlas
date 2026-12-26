// Run with node --test scripts/test-atlas-admin.mjs. Only the standard library and vendored Chart.js are needed.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInNewContext } from 'node:vm'

const site = new URL('../Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.ManagementSite/', import.meta.url)
const script = name => readFileSync(new URL('wwwroot/assets/js/' + name + '.js', site), 'utf8')
const Chart = createRequire(import.meta.url)('../Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.ManagementSite/wwwroot/assets/vendor/chartjs4.4.9/chart.umd.min.js')

test('dashboard keeps category labels, uses the value axis and links a specific global task', () => {
  const charts = {}
  const nodes = {}
  const document = { getElementById: id => nodes[id] ??= { id, style: {} } }
  function $(target) {
    if (typeof target === 'function') return target()
    return { text(value) { nodes[target] = value } }
  }
  $.getJSON = (_, success) => {
    success({ Data: {
      IconicDistribution: [], Recent30Days: [{ Label: '2026-01-02', Value: 10000 }],
      Monthly12: [{ Label: '2026-01', Value: 10000 }],
      CityTop10: [{ Label: '北京', Value: 25300 }, { Label: '上海', Value: 12000 }],
      SyncHealthList: [{ SourceId: 2, SourceName: 'GBIF', CityId: 0, CityName: '全局任务',
        TaskCode: 'taxon_refresh', Task: '分类刷新', RequiresAttention: true,
        LastRunTime: '2026-12-20T00:00:00Z', LastRunMessage: 'read <failed>' }]
    } })
    return { fail() {} }
  }
  runInNewContext(script('admin-dashboard'), {
    window: { RPG: { isSuccess: () => true } }, document, $, URLSearchParams,
    Chart: function (canvas, config) { charts[canvas.id] = config }
  })
  const city = charts.chartCityTop
  const category = Chart.registry.getScale('category')
  const scale = new category({ id: 'y', type: 'category', chart: city })
  scale.options = {}
  const label = city.options.scales.y.ticks.callback
  assert.deepEqual([0, 1].map(i => label.call(scale, i)), ['北京', '上海'])
  const tick = city.options.scales.x.ticks.callback
  assert.equal(tick(10000), '1万')
  assert.equal(tick(25300), '2.53万')
  const tooltip = city.options.plugins.tooltip.callbacks.label
  assert.equal(tooltip({ chart: city, parsed: { x: 25300, y: 1 } }), '25,300')
  assert.equal(tooltip({ chart: charts.chartMonthly, parsed: { x: 0, y: 10000 } }), '10,000')
  const html = nodes.dashHealthBody.innerHTML
  assert.match(html, /Source=2&amp;CityId=0&amp;Task=taxon_refresh/)
  assert.match(html, /read &lt;failed&gt;/)
  assert.doesNotMatch(html, /Invalid Date/)
  assert.match(nodes['#dashHealthSummary'], /1 项异常/)
})

test('province selection survives fast country switches and requires explicit clearing', () => {
  const window = {}
  runInNewContext(script('admin-city'), { window, $() {} })
  const control = value => ({
    value,
    addEventListener(name, callback) { this[name] = callback },
    set(next) { this.value = next; this.change() }
  })
  const country = control('1')
  const province = Object.assign(control(''), {
    options: ['', '1', '2'].map(c => ({ value: c ? c + '0' : '', dataset: { country: c } })),
    dataset: { country: '1', selected: '10' },
    replaceChildren(...options) { this.options = options }
  })
  const box = {}, clear = {}
  const ready = window.CityPages.bindProvinces(country, province, box, clear)
  assert.equal(province.value, '10')
  country.set('2')
  assert.equal(ready(), false)
  assert.equal(box.hidden, false)
  assert.deepEqual(province.options.map(o => o.value), ['', '20'])
  province.set('20')
  assert.equal(ready(), true)
  country.set('1')
  assert.equal(province.value, '10')
  province.set('')
  assert.equal(ready(), false)
  clear.checked = true
  assert.equal(ready(), true)
  country.set('2')
  assert.equal(province.value, '20')
  assert.equal(clear.checked, false)
})

test('moderation previews before posting a batch and displays the exact undo result', () => {
  const document = { querySelector: () => null }, handlers = {}, calls = [], tips = [], dialogs = []
  function $(arg) {
    if (typeof arg === 'function') return arg()
    if (arg === document) return { on(event, selector, callback) { handlers[selector] = callback } }
    if (arg === '<span>') return { text: v => ({ html: () => v.replaceAll('<', '&lt;') }) }
    return arg
  }
  const btn = { prop(k, v) { this[k] = v }, attr(k) { return this[k] }, 'data-id': 'row', 'data-source': 'iNaturalist',
    'data-scope': 'all' }
  const batch = { BatchId: 'abc', SourceUserId: '123', UserLogin: '<name>', ObservationCount: 3,
    CityCount: 2, SampleObservations: 'id1 · 2026-12-15' }
  const RPG = {
    Post(url, input, cb) {
      calls.push({ url, input })
      cb({ IsSuccess: true, Data: url.endsWith('preview') ? batch : url.endsWith('undo') ? 2 : { AffectedCount: 3 } })
    },
    confirm(text, ok, cancel, opt) { dialogs.push({ text, ok, cancel, opt }) },
    isSuccess: r => r.IsSuccess, showSuccessTip(m) { tips.push(m) }
  }
  runInNewContext(script('admin-observation'), { window: { RPG, bootstrap: { Modal: true }, setTimeout() {} }, document, $ })
  const preview = handlers['[data-action=author-preview]']
  preview.call(btn)
  assert.equal(calls.length, 1)
  assert.equal(calls[0].input.ObservationId, 'row')
  assert.equal(calls[0].input.Scope, 'all')
  assert.match(dialogs[0].text, /全站 2 个城市/)
  assert.equal(dialogs[0].opt.requireText, '123')
  assert.doesNotMatch(dialogs[0].text, /<name>/)
  assert.match(dialogs[0].text, /id1/)
  dialogs[0].cancel()
  assert.equal(btn.disabled, false)
  btn['data-scope'] = 'city'
  btn['data-city'] = '南京'
  batch.ScopeCityId = 8
  batch.CityCount = 1
  preview.call(btn)
  assert.equal(calls[1].input.Scope, 'city')
  assert.match(dialogs[1].text, /仅当前城市 南京（ID 8）/)
  dialogs[1].ok()
  assert.equal(calls[2].input.BatchId, 'abc')
  assert.equal(calls[2].input.SourceUserId, '123')
  handlers['[data-action=author-undo]'].call({ ...btn, 'data-count': '3', 'data-batch': 'abc', 'data-account': '123' })
  dialogs[2].ok()
  assert.equal(calls[3].input.BatchId, 'abc')
  assert.match(tips[1], /跳过 1/)
})

test('page selection rejects mixed sources and confirms only explicitly checked IDs', () => {
  const control = () => ({ addEventListener(evt, fn) { this[evt] = fn } })
  const boxes = ['GBIF', 'GBIF', 'GBIF', 'iNaturalist'].map((source, i) => Object.assign(control(), {
    value: '999999999999999999' + i, dataset: { source }
  }))
  const preview = control(), clear = control(), hint = {}, dialogs = [], posts = [], errors = [], tips = []
  const document = {
    querySelector: sel => sel.includes('preview') ? preview : clear,
    querySelectorAll: () => boxes, getElementById: () => hint
  }
  function $(arg) {
    if (typeof arg === 'function') return arg()
    if (arg === document) return { on() {} }
    if (arg === '<span>') return { text: v => ({ html: () => v.replaceAll('<', '&lt;') }) }
  }
  const RPG = {
    Post(url, data, cb) { posts.push({ url, data, cb }) },
    confirm(text, ok, cancel, opt) { dialogs.push({ text, ok, cancel, opt }) },
    isSuccess: v => v?.IsSuccess, getMessage: v => v.error,
    showErrorTip: v => errors.push(v), showSuccessTip: v => tips.push(v)
  }
  runInNewContext(script('admin-observation'), { window: { RPG, bootstrap: { Modal: true }, setTimeout() {} }, document, $ })
  assert.equal(preview.disabled, true)
  boxes[0].checked = boxes[3].checked = true
  boxes[3].change()
  assert.equal(preview.disabled, true)
  assert.match(hint.textContent, /同一来源/)
  clear.click()
  assert.equal(boxes.some(b => b.checked), false)
  boxes[0].checked = boxes[2].checked = true
  boxes[2].change()
  assert.equal(preview.disabled, false)
  preview.click()
  assert.equal(posts[0].url, '/api/observation/hide-selected/preview')
  assert.deepEqual([...posts[0].data.ObservationIds], [boxes[0].value, boxes[2].value])
  assert.ok(boxes.every(b => b.disabled))
  const batch = { IsSuccess: true, Data: { BatchId: 'batch', ObservationCount: 2, CityCount: 1,
    SampleObservations: 'selected-1，<selected-2>' } }
  posts[0].cb(batch)
  assert.match(dialogs[0].text, /本页勾选/)
  assert.match(dialogs[0].text, /&lt;selected-2>/)
  assert.equal(dialogs[0].opt.requireText, '2')
  dialogs[0].cancel()
  assert.ok(boxes.every(b => !b.disabled))
  assert.equal(posts.length, 1)
  preview.click()
  posts[1].cb(batch)
  dialogs[1].ok()
  assert.equal(posts[2].url, '/api/observation/hide-selected')
  assert.deepEqual([...posts[2].data.ObservationIds], [boxes[0].value, boxes[2].value])
  assert.equal(posts[2].data.BatchId, 'batch')
  posts[2].cb({ IsSuccess: false, error: 'expired' })
  assert.equal(errors[0], 'expired')
  assert.equal(preview.disabled, false)
  preview.click()
  posts[3].cb(batch)
  dialogs[2].ok()
  posts[4].cb({ IsSuccess: true, Data: { AffectedCount: 2 } })
  assert.match(tips[0], /已隐藏 2 条/)
})

test('every preview, batch execution and undo uses the existing observation operation permission', () => {
  const controller = readFileSync(new URL('InternalApi/ObservationApiController.cs', site), 'utf8')
  for (const action of ['QueryPreviewAuthorHide', 'QueryHideByAuthor', 'QueryPreviewSelectedHide',
    'QueryHideSelected', 'QueryUndoAuthorHide']) {
    const prefix = controller.split('public R ' + action + '(')
    assert.equal(prefix.length, 2)
    const attributes = prefix[0].slice(prefix[0].lastIndexOf('[PermissionAction'))
    assert.match(attributes, /Resource = "ObservationOperation"/)
    assert.match(attributes, /\[HttpPost\(/)
    assert.match(prefix[1].split('}')[0], /CurrentAdmin!\.Id/)
  }
})

test('ticket handling rejects missing decisions and returns to the filtered queue', () => {
  let options, returned
  const file = readFileSync(new URL('Views/Report/Report_Handle.cshtml', site), 'utf8')
  const inline = file.split('<script>')[1].split('</script>')[0]
  const target = '/Report/Report_List?ps=20&page=5&Status=0&Reason=1'
  runInNewContext(inline, {
    window: { location: { assign: url => { returned = url } } },
    document: { getElementById: () => ({ href: target }) }, $: fn => fn(),
    RPG: { FormSubmitter(_, o) { options = o } }
  })
  assert.ok(options.validationHandler({}).Hide)
  assert.equal(options.validationHandler({ Hide: 'false' }), true)
  options.completeHandler()
  assert.equal(returned, target)
})

test('city search and bulk selection preserve checked items outside the filter', () => {
  let options
  const handlers = {}
  const cities = ['北京（中国）', '南京（中国）', '巴黎（法国）'].map((city, index) => ({
    value: String(index + 1), checked: index === 2, parentElement: { textContent: city }
  }))
  const search = { value: '中国' }, onlyPicked = { checked: false }
  const document = {
    querySelectorAll: () => cities,
    getElementById: name => name === 'onlyPicked' ? onlyPicked : search
  }
  function $(target) {
    if (typeof target === 'function') return target()
    return { text() {}, prop() {}, on(event, callback) { handlers[event] = callback } }
  }
  const view = readFileSync(new URL('Views/Setting/GeneralConfig.cshtml', site), 'utf8')
  runInNewContext(view.split('<script>')[1].split('</script>')[0], {
    document, $, RPG: { FormSubmitter(_, o) { options = o } }
  })
  const data = {}
  handlers.click.call({ id: 'btnSelectAllCities' })
  options.prepareHandler(data)
  assert.equal(data.CollectionCityIds, '1,2,3')
  handlers.click.call({ id: 'btnClearCities' })
  options.prepareHandler(data)
  assert.equal(data.CollectionCityIds, '3')
  search.value = ''
  onlyPicked.checked = true
  handlers.change()
  assert.deepEqual(cities.map(c => c.parentElement.hidden), [true, true, false])
  handlers.click.call({ id: 'btnClearCities' })
  options.prepareHandler(data)
  assert.equal(data.CollectionCityIds, '')
})
