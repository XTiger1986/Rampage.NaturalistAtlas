/**
 * admin-observation.js — 内容治理页交互（观察列表/详情）
 *
 * 职责：
 *   1. ObservationPages.bindStatus —— 行内隐藏/恢复：确认后 POST api/observation/status，成功刷新
 *   2. ObservationPages.bindHideByAuthor —— 按来源账号和城市预览、执行和撤销
 *   3. ObservationPages.bindSelection —— 仅按本页明确勾选的 ID 批量隐藏
 *
 * 依赖：rpg-core.js（RPG.confirm / RPG.Post / 提示气泡）、jQuery
 */
(function (global) {
    'use strict';

    /** 绑定隐藏/恢复切换（按钮 data-id / data-status 携带目标状态） */
    function bindStatus() {
        $(document).on('click', '[data-action=obs-status]', function () {
            var btn = $(this);
            var id = btn.attr('data-id');
            var status = btn.attr('data-status');
            if (!id || status === undefined) { return; }

            var text = status === '1' ? '确认隐藏该观察？主站将在隐藏缓存时限内不再展示。' : '确认恢复该观察为正常展示？';
            global.RPG.confirm(text, function () {
                btn.prop('disabled', true);
                global.RPG.Post('/api/observation/status', { ObservationId: id, Status: status }, function (jsonResult) {
                    if (global.RPG.isSuccess(jsonResult)) {
                        window.location.reload();
                    } else {
                        btn.prop('disabled', false);
                        global.RPG.showErrorTip(global.RPG.getMessage(jsonResult, '操作失败'));
                    }
                });
            });
        });
    }

    // 弹窗内容含源站昵称，所有动态文本以纯文本插入。
    function escapeText(value) {
        return $('<span>').text(String(value || '')).html();
    }

    function finishBatch(message) {
        global.RPG.showSuccessTip(message);
        window.setTimeout(function () { window.location.reload(); }, 1400);
    }

    function batchFailed(btn, result) {
        btn.prop('disabled', false);
        global.RPG.showErrorTip(global.RPG.getMessage(result, '未能确认操作结果，请刷新后核对批次记录'));
    }

    function confirmBatch(url, data, batch, title, subject, impact, detail, required, release) {
        var examples = (data.ObservationIds ? '所选观察' : '样例') + '（源站 ID · 日期） ' + (batch.SampleObservations || '—');
        detail += '预览 10 分钟内有效，可在“我的批量隐藏记录”撤销。';
        function submit() {
            global.RPG.Post(url, data, function (saved) {
                if (!global.RPG.isSuccess(saved)) {
                    release();
                    global.RPG.showErrorTip(global.RPG.getMessage(saved, '请刷新后核对批次记录'));
                    return;
                }
                finishBatch('已隐藏 ' + saved.Data.AffectedCount + ' 条观察，可在批次记录中撤销');
            });
        }
        if (!global.bootstrap || !global.bootstrap.Modal) {
            var typed = global.prompt([subject, impact, examples, detail, '输入 ' + required + ' 确认隐藏'].join('\n'));
            if (typed === required) { submit(); } else { release(); }
            return;
        }
        global.RPG.confirm('<p>' + escapeText(subject) + '</p><p><b>' + escapeText(impact) +
            '</b></p><p class="overflow-auto" style="max-height:12rem">' + escapeText(examples) + '</p>' + escapeText(detail),
            submit, release, { title: title, danger: true, okText: '确认隐藏', requireText: required });
    }

    function bindSelection() {
        var preview = document.querySelector('[data-action=selected-preview]');
        if (!preview) { return; }
        var clear = document.querySelector('[data-action=selected-clear]');
        var hint = document.getElementById('selectedHint');
        var boxes = Array.from(document.querySelectorAll('[data-observation-pick]'));
        function update() {
            var checked = boxes.filter(function (box) { return box.checked; });
            var mixed = checked.some(function (box) { return box.dataset.source !== checked[0].dataset.source; });
            preview.disabled = !checked.length || mixed || checked.length > 100;
            clear.disabled = !checked.length;
            hint.textContent = !checked.length ? '可勾选本页同一来源的正常观察，翻页后重新选择。' :
                mixed ? '请仅勾选同一来源的观察。' : checked.length > 100 ? '每次最多勾选 100 条观察。' :
                '本页已勾选 ' + checked[0].dataset.source + ' 的 ' + checked.length + ' 条观察。';
            return checked;
        }
        function busy(value) {
            boxes.forEach(function (box) { box.disabled = value; });
            if (value) { preview.disabled = clear.disabled = true; } else { update(); }
        }
        boxes.forEach(function (box) { box.addEventListener('change', update); });
        clear.addEventListener('click', function () {
            boxes.forEach(function (box) { box.checked = false; });
            update();
        });
        preview.addEventListener('click', function () {
            var checked = update();
            if (preview.disabled) { return; }
            var ids = checked.map(function (box) { return box.value; });
            var url = '/api/observation/hide-selected';
            busy(true);
            global.RPG.Post(url + '/preview', { ObservationIds: ids }, function (result) {
                if (!global.RPG.isSuccess(result) || !result.Data || result.Data.ObservationCount !== ids.length) {
                    busy(false);
                    global.RPG.showErrorTip(global.RPG.getMessage(result, '勾选项已变化，请刷新后重新选择'));
                    return;
                }
                var batch = result.Data;
                confirmBatch(url, { BatchId: batch.BatchId, ObservationIds: ids }, batch,
                    '隐藏本页勾选项', checked[0].dataset.source + ' · 本页勾选',
                    '将隐藏 ' + batch.CityCount + ' 个城市的 ' + ids.length + ' 条观察。',
                    '仅处理上述勾选项，不依据昵称扩展。', String(ids.length), function () { busy(false); });
            });
        });
        update();
    }

    function bindHideByAuthor() {
        $(document).on('click', '[data-action=author-preview]', function () {
            var btn = $(this);
            var source = btn.attr('data-source');
            btn.prop('disabled', true);
            var request = { ObservationId: btn.attr('data-id'), Scope: btn.attr('data-scope') };
            global.RPG.Post('/api/observation/hide-by-author/preview', request, function (result) {
                if (!global.RPG.isSuccess(result) || !result.Data) { batchFailed(btn, result); return; }
                var batch = result.Data;
                var account = String(batch.SourceUserId);
                var scope = source + ' · ' + (batch.UserLogin || '未命名') + '（ID ' + account + '）';
                var area = batch.ScopeCityId == null ? '全站 ' + batch.CityCount + ' 个城市' :
                    '仅当前城市 ' + (btn.attr('data-city') || '') + '（ID ' + batch.ScopeCityId + '）';
                confirmBatch('/api/observation/hide-by-author', { BatchId: batch.BatchId, SourceUserId: account },
                    batch, '按来源账号批量隐藏', scope, area + '，将隐藏 ' + batch.ObservationCount + ' 条正常观察。',
                    '仅匹配该来源账号，忽略其他列表筛选。', account, function () { btn.prop('disabled', false); });
            });
        });

        $(document).on('click', '[data-action=author-undo]', function () {
            var btn = $(this);
            var count = Number(btn.attr('data-count'));
            var target = btn.attr('data-account') ? '账号 ID ' + escapeText(btn.attr('data-account')) : '手动勾选';
            global.RPG.confirm('撤销' + target + ' 的本次批量隐藏？最多恢复 ' +
                count + ' 条，其他处置和源站下线的记录保持原状。', function () {
                btn.prop('disabled', true);
                global.RPG.Post('/api/observation/hide-by-author/undo', { BatchId: btn.attr('data-batch') }, function (result) {
                    if (!global.RPG.isSuccess(result)) { batchFailed(btn, result); return; }
                    finishBatch('已恢复 ' + result.Data + ' 条，跳过 ' + (count - result.Data) + ' 条');
                });
            }, null, { title: '撤销批量隐藏', okText: '确认撤销' });
        });
    }
    global.ObservationPages = {
        bindStatus: bindStatus,
        bindSelection: bindSelection,
        bindHideByAuthor: bindHideByAuthor
    };

    // 页面引入即生效（事件为委托绑定）
    $(function () {
        bindStatus();
        bindHideByAuthor();
        bindSelection();
    });
})(window);
