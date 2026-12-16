(() => {
    'use strict';
    const { esc, excel, parse, readRow } = QuickQuoteRules;
    const root = document.querySelector('#quickQuote');
    const $ = selector => root.querySelector(selector);
    const el = id => $(`#qq${id}`);
    const dialog = el('Dialog');
    const steps = ['选择文件', '自动识别', '核对控制柜', '核对元件', '确认清单', '转入报价单'];
    const status = { Pending: '待处理', Running: '进行中', Complete: '已完成', NotStarted: '未开始',
        Invalidated: '已作废', Failed: '失败' };
    const layouts = { OneUnit: '单单元', BySheet: '按页分柜', MultiUnit: '同页多柜', Unknown: '待判断' };
    const stamp = time => new Date(time).toLocaleString('zh-CN', { hour12: false });
    const button = (label, action, id = '', style = '') =>
        `<button type="button" data-action="${action}" data-id="${esc(id)}" class="${style}">${esc(label)}</button>`;
    const primary = (label, action, id) => button(label, action, id, 'oa-qq-primary');
    const options = (pairs, selected) => pairs.map(([key, text]) =>
        `<option value="${esc(key)}" ${String(key) === String(selected) ? 'selected' : ''}>${esc(text)}</option>`).join('');
    const note = text => `<div class="oa-qq-note">${esc(text)}</div>`;
    const table = (heads, rows) => `<div class="oa-qq-scroll"><table><thead><tr>${heads.map(x => `<th>${esc(x)}</th>`).join('')}</tr></thead>
        <tbody>${rows.join('')}</tbody></table></div>`;
    let data, page, unitEdits, busy = false, dirty = false, offset = 0;
    let onAccept, onPick, treeFilter = '', treeSearch = '';
    const current = () => data.draft.currentStep;
    const fileOf = sheet => data.files.find(f => f.fileId === sheet.fileId);
    const sheetsOf = f => data.sheets.filter(s => s.fileId === f.fileId);
    const caption = s => `${fileOf(s).relativePath} / ${s.sheetNo}. ${s.name}`;
    const group = id => data.groups.find(g => g.groupId === id)?.name || '未分组';
    const sum = (sheets, field) => sheets.reduce((total, s) => total + s[field], 0);
    const revision = () => data.draft.revision;
    const askLeave = () => !dirty || confirm('有未提交的修改，放弃这些修改并继续？');
    const show = (node, text = '') => { node.hidden = !text; node.textContent = text; };

    async function api(action, body, query = {}) {
        const uploading = action === 'Process';
        const headers = { Accept: 'application/json' };
        const request = { headers, cache: 'no-store' };
        if (body !== undefined) {
            headers.RequestVerificationToken = $('[name=__RequestVerificationToken]').value;
            headers['Content-Type'] = uploading ? 'application/octet-stream' : 'application/json';
            request.method = 'POST';
            request.body = uploading ? body : JSON.stringify(body);
        }
        const response = await fetch(root.dataset.url + action + '?' + new URLSearchParams(query), request);
        if (response.redirected) throw new Error('登录已过期或权限改变，请重新登录后从我的草稿继续。');
        if (!response.headers.get('content-type')?.includes('application/json'))
            throw new Error(`请求未完成（${response.status}），请刷新核对草稿状态。`);
        const result = parse(await response.text());
        if (!response.ok) throw new Error(result.message || '保存失败，请刷新核对。');
        return result;
    }

    async function run(fn) {
        if (busy) return;
        busy = true;
        root.setAttribute('aria-busy', 'true');
        show(el('Error'));
        show(el('DialogError'));
        try { await fn(); }
        catch (e) {
            const target = dialog.open ? el('DialogError') : el('Error');
            show(target, e.message || '请求失败，请重新连接后刷新。');
            target.scrollIntoView({ block: 'nearest' });
        } finally {
            busy = false;
            root.removeAttribute('aria-busy');
            el('Progress').hidden = true;
        }
    }
    function modal(title, content, accept, callback) {
        el('DialogTitle').textContent = title;
        el('DialogBody').innerHTML = content;
        el('DialogActions').innerHTML = button(accept ? '取消' : '关闭', 'close') + (accept ? primary(accept, 'accept') : '');
        onAccept = callback;
        if (!dialog.open) dialog.showModal();
        dialog.scrollTop = 0;
    }
    function progress(text, done, total) {
        el('Progress').hidden = false;
        $('#qqProgress span').textContent = text;
        $('#qqProgress progress').max = total;
        $('#qqProgress progress').value = done;
    }
    function title(name, subtitle, work) {
        el('Title').textContent = name;
        el('Subtitle').textContent = subtitle;
        el('Home').hidden = work;
        el('Work').hidden = !work;
        $('[data-action=home]').hidden = !work;
    }
    async function home(start = 0) {
        offset = start;
        dirty = false;
        data = page = null;
        title('我的快速报价', 'Excel 清单核对 · 草稿不占正式方案号', false);
        history.replaceState(null, '', location.pathname);
        el('List').textContent = '正在读取本人草稿…';
        const list = await api('List', undefined, { offset });
        el('List').innerHTML = (list.length ? list.map(d => `<div class="oa-qq-item">
            <div><b>${esc(d.name)}</b><small>${esc(d.draftNo)} · ${stamp(d.updatedAt)}</small></div>
            <span>${d.state === 'Confirmed' ? '已确认 · 待转入' : `${d.currentStep} / 6　${steps[d.currentStep - 1]}`}</span>
            ${button(d.state === 'Confirmed' ? '查看清单' : '继续核对', 'open', d.revision.draftId)}</div>`).join('') :
            note(offset ? '没有更多草稿。' : '还没有草稿。选择 Excel 后，系统会自动建稿并保留识别结果。')) +
            (offset ? button('上一页', 'list', offset - 50) : '') + (list.length === 50 ? button('下一页', 'list', offset + 50) : '');
    }
    async function openDraft(id, staySheet) {
        const snapshot = await api('Snapshot', undefined, { draftId: id });
        const conflicts = parse(snapshot.comparisonsJson)?.Matches.flatMap(x => x.Sources) || [];
        for (const s of snapshot.sheets) {
            s.findings = parse(s.hintsJson).Detection.Findings;
            s.mappings = parse(s.mappingJson).Mappings;
            const path = snapshot.files.find(f => f.fileId === s.fileId).relativePath;
            s.conflict = conflicts.some(x => x.RelativePath === path && (!x.SheetNo || x.SheetNo === s.sheetNo));
        }
        if (data?.draft.revision.draftId !== id) treeFilter = treeSearch = '';
        data = snapshot;
        page = null;
        dirty = false;
        unitEdits = data.units.map(u => ({
            cabinetId: u.cabinetId, name: u.name || u.code || '', ktlx: u.ktlx || 5,
            scope: u.scope === 'Unknown' ? 'Full' : u.scope, note: u.note || ''
        }));
        history.replaceState(null, '', `?draftId=${id}`);
        title(data.draft.name, `${data.draft.draftNo} · 清单 v${data.draft.contentVersion} · ${stamp(data.draft.updatedAt)}`, true);
        renderSteps();
        el('Filters').innerHTML = `<input type="search" aria-label="搜索原件" id="qqSearch" placeholder="搜索文件或页名" value="${esc(treeSearch)}">
            <select aria-label="筛选工作表" id="qqFilter">${options([['', '全部工作表'], ['pending', '本稿待处理'],
                ['issue', '识别疑点'], ['excluded', '空白或排除'], ['supply', '客供提示']], treeFilter)}</select>`;
        renderTree();
        const selected = data.sheets.find(s => s.sheetId === staySheet && s.pendingRows);
        await navigate(current(), selected);
    }
    async function change(action, payload, staySheet) {
        const result = await api(action, { ...revision(), ...payload });
        dialog.close();
        dirty = false;
        await openDraft((result.target || result).revision.draftId, staySheet);
    }

    // 内网 HTTP 也支持 getRandomValues；清单标识与文件名无关，同名文件不会互相覆盖。
    function guid() {
        const bytes = crypto.getRandomValues(new Uint8Array(16));
        bytes[6] = (bytes[6] & 15) | 64;
        bytes[8] = (bytes[8] & 63) | 128;
        return Array.from(bytes, (b, i) => ([4, 6, 8, 10].includes(i) ? '-' : '') + b.toString(16).padStart(2, '0')).join('');
    }
    async function create(selection) {
        const files = selection.filter(excel);
        if (!files.length) throw new Error('请选择非临时 .xls 或 .xlsx 文件。');
        if (files.length > +root.dataset.count || files.reduce((s, f) => s + f.size, 0) > +root.dataset.batch)
            throw new Error('超出批次上限，请按项目分批选择。');
        const invalid = files.find(f => !f.size || f.size > +root.dataset.file);
        if (invalid) throw new Error(`${invalid.name} 为空或超过单份上限，请先检查。`);
        const manifest = files.map(f => ({ selectionKey: guid(), relativePath: f.webkitRelativePath || f.name, byteLength: f.size }));
        const draft = await api('Create', { requestId: guid(), files: manifest });
        await openDraft(draft.revision.draftId);
        const byKey = new Map(manifest.map((m, i) => [m.selectionKey, files[i]]));
        await process(data.files.map(f => [f, byKey.get(f.selectionKey)]));
    }
    async function process(queue) {
        let version = revision();
        const id = version.draftId;
        try {
            for (const [i, [file, blob]] of queue.entries()) {
                progress(`上传并识别 ${i + 1} / ${queue.length}　${file.relativePath}`, i, queue.length);
                const label = el(`File${file.fileId}`);
                if (label) label.textContent = '处理中…';
                const result = await api('Process', blob ?? null, { ...version, fileId: file.fileId, reuseOriginal: !blob });
                version = result.revision;
                if (label) label.textContent = '已处理';
                progress(`已处理 ${i + 1} / ${queue.length} 份 · 正在核对结果`, i + 1, queue.length);
            }
        } finally {
            await openDraft(id);
        }
    }
    function fileAction(f, action) {
        if (!askLeave()) return;
        if (action === 'excludeFile') {
            const reason = prompt(`移出未能读取的 ${f.relativePath}，请说明原因：`);
            if (reason?.trim()) return change('ExcludeFile', { fileId: f.fileId, reason });
            return;
        }
        const replace = async blob => {
            if (blob && (!excel(blob) || blob.name !== f.relativePath.split('/').pop() || !blob.size))
                throw new Error('请选择同名、非空的 Excel 原件。');
            if (action === 'retry') {
                if (blob && blob.size !== f.byteLength) throw new Error('文件大小已变化，请使用替换。');
                return process([[f, blob]]);
            }
            if (!confirm(`${f.relativePath}：将重做 ${sheetsOf(f).length} 页、${sum(sheetsOf(f), 'draftRows')} 行的识别，旧版修正不沿用。继续？`)) return;
            await change('Replace', { fileId: f.fileId, byteLength: blob?.size ?? f.byteLength, reuseOriginal: !blob });
            await process([[data.files.find(x => x.selectionKey === f.selectionKey), blob]]);
        };
        if (action === 'rescan' || action === 'retry' && f.hasOriginal) return replace(null);
        onPick = replace;
        el('Single').click();
    }
    function renderSteps() {
        const state = parse(data.stepsJson);
        el('Steps').innerHTML = steps.map((label, i) => `<button data-action="step" data-id="${i + 1}"
            ${i + 1 > current() ? 'disabled' : ''}><b>${i + 1}　${label}</b>
            <small>${i === 5 && current() === 6 ? '待转入 · 未开放' : status[state.Steps[i]]}</small></button>`).join('');
    }
    function renderTree() {
        const match = s => !treeFilter || (treeFilter === 'pending' && s.pendingRows) ||
            (treeFilter === 'issue' && s.findings.length) || (treeFilter === 'supply' && s.findings.some(x => x.Issue === 20)) ||
            (treeFilter === 'excluded' && (!s.nonEmptyCount || s.excludedRows));
        const tree = el('Tree');
        const opened = new Set([...tree.querySelectorAll('details[open]')].map(x => +x.dataset.file));
        tree.innerHTML = data.files.map(f => {
            const sheets = sheetsOf(f).filter(s => match(s) && caption(s).toLowerCase().includes(treeSearch.toLowerCase()));
            if (!sheets.length && (treeFilter || treeSearch)) return '';
            const expand = opened.has(f.fileId) || page?.fileId === f.fileId || data.files.length < 4 || treeSearch || treeFilter;
            return `<details data-file="${f.fileId}" ${expand ? 'open' : ''}>
                <summary>${esc(f.relativePath)}<small>${f.sheetCount ?? '未知'} 页 · ${f.disposition === 'Exclude' ?
                    '已移出' : f.parseState === 'Complete' ? `${sum(sheets, 'pendingRows')} 行待处理` : status[f.parseState]}</small></summary>
                ${sheets.map(s => button(`${s.sheetNo}. ${s.name} · ${s.draftRows} 行${s.pendingRows ? ` / 待 ${s.pendingRows}` : ''}${s.findings.length ? ' ⚑' : ''}`,
                    'sheet', s.sheetId, page === s ? 'oa-qq-active' : '')).join('')}</details>`;
        }).join('') || '<small>没有匹配的原件</small>';
    }
    function inventory() {
        const done = data.files.filter(f => f.parseState === 'Complete').length;
        const excluded = data.files.filter(f => f.disposition === 'Exclude').length;
        return `<h2>清点结果 · 已读取 ${done} / ${data.files.length} 份，移出 ${excluded} 份</h2>
            ${note('工作表为全批次原始页数，行与分配按本草稿统计。替换或重新识别仅对未拆单、未冻结的草稿开放。')}
            ${data.files.map(f => {
                const sheets = sheetsOf(f);
                const complete = f.parseState === 'Complete', out = f.disposition === 'Exclude';
                const running = f.parseState === 'Running' && Date.parse(f.leaseUntil) > Date.now();
                return `<div class="oa-qq-item"><div><b>${esc(f.relativePath)}</b>
                    <small>版本 ${f.fileVersion} · ${Math.ceil(f.byteLength / 1024)} KB · ${f.hasOriginal ? '已保管' : '未上传'} ·
                    <span id="qqFile${f.fileId}">${out ? '已移出' : status[f.parseState]}</span></small>
                    ${complete ? `<small>${layouts[f.layoutHint]} · ${f.sheetCount} 页，${sheets.filter(s => s.nonEmptyCount).length} 非空 ·
                        ${data.units.filter(u => sheets.some(s => s.sheetId === u.sourceSheetId)).length} 个来源单元 ·
                        本稿 ${sum(sheets, 'draftRows')} 行 / ${sum(sheets, 'detailCount')} 条分配（含建议）</small>` :
                        `<small>${f.sheetCount ?? '未知'} 页 · 行数未知　${esc(f.reason || f.error)}${running ? ' 正在识别，请稍后刷新' : ''}</small>`}
                    </div><div class="oa-qq-actions">
                    ${!complete && !out && !running ? button(f.hasOriginal ? '恢复识别' : '重新上传', 'retry', f.fileId) : ''}
                    ${!out && f.parseState === 'Failed' ? button('移出', 'excludeFile', f.fileId) : ''}
                    ${data.canReplace && !running && current() < 6 ? button('替换', 'replace', f.fileId) +
                        (f.hasOriginal ? button('重新识别', 'rescan', f.fileId) : '') : ''}</div></div>`;
            }).join('')}`;
    }

    const types = [[1, '控制柜'], [2, '操作台'], [3, '操作箱'], [4, '操作盒'], [5, '其他']];
    const scopes = [['Full', '完整柜'], ['Parts', '仅供元件'], ['Assembly', '加工安装'], ['Housing', '仅供壳体'],
        ['Custom', '自定义'], ['Exclude', '移出单元']];
    function units() {
        const edit = current() === 3;
        const matches = parse(data.comparisonsJson).Matches;
        const kinds = ['重复文件', '同名不同内容', '同组同号', '跨组同号', '相同配置'];
        const warnings = data.sheets.filter(s => s.draftRows && s.findings.length);
        const conflicts = matches.map(m => `<p><b>${kinds[m.Kind]}</b>　${m.Sources.map(x =>
            esc([x.RelativePath, x.SheetNo && `第 ${x.SheetNo} 页`, x.Cabinet].filter(Boolean).join(' · '))).join(' / ')}</p>`).join('');
        return `<h2>核对控制柜 · ${data.units.length} 个单元</h2>
            ${note('一台实际设备对应一个单元。多台请补建后逐行分配；移出柜不会删除原行。完整柜是待确认的建议，不代表元件均需采购。')}
            ${data.groups.length > 1 ? note('存在多个目录或项目，建议先拆单。保留在本稿则按合报处理。') : ''}
            <div class="oa-qq-actions">${data.siblings.map(d => button(`同批：${d.name}`, 'open', d.revision.draftId)).join('')}</div>
            ${matches.length ? `<details class="oa-qq-warn" open><summary>全批重复与冲突 ${matches.length} 组 · 不自动删除</summary>${conflicts}</details>` : ''}
            ${warnings.length ? `<details class="oa-qq-warn"><summary>${warnings.length} 页有识别提示 · 点击查看原行</summary>
                ${warnings.map(s => `<div>${button(caption(s), 'sheet', s.sheetId)} ${esc([...new Set(s.findings.map(f => f.Reason))].join('；'))}</div>`).join('')}</details>` : ''}
            ${edit ? `<div class="oa-qq-actions">${button('＋ 补建单元', 'addUnit')}${button('分单 / 合报', 'moveScope')}
                <select id="qqType" aria-label="批量类别">${options(types)}</select>${button('应用到全部类别', 'applyType')}</div>` : ''}
            ${data.units.map((u, i) => {
                const s = data.sheets.find(s => s.sheetId === u.sourceSheetId);
                const v = unitEdits[i];
                return `<fieldset class="oa-qq-unit" data-unit="${i}" ${edit ? '' : 'disabled'}>
                    <div><b>${esc(group(u.groupId))} · ${esc(u.code)}</b><small>${s ? esc(caption(s)) : '人工补建'} · ${u.allocationCount} 条分配</small>
                    ${s ? s.findings.filter(f => f.Issue === 21 || f.Issue === 6).map(f => `<small class="text-danger">${esc(f.Reason)}</small>`).join('') : ''}</div>
                    <label>确认名称<input name="name" maxlength="256" value="${esc(v.name)}"></label>
                    <label>类别<select name="ktlx">${options(types, v.ktlx)}</select></label>
                    <label>供货范围<select name="scope">${options(scopes, v.scope)}</select></label>
                    <label>说明 / 移出原因<input name="note" maxlength="1000" value="${esc(v.note)}"></label></fieldset>`;
            }).join('') || note('尚无可靠柜号，请补建单元，并在下一步指定元件归属。')}
            ${edit && (matches.length || warnings.length || data.groups.length > 1) ?
                '<label class="oa-qq-warn"><input type="checkbox" id="qqChecked"> 已核实上述来源、重复、供货及分单范围；保留的单元按本稿一并处理。</label>' : ''}`;
    }

    function summary() {
        const s = data.sheets;
        return `<h2>${current() === 6 ? '已确认清单 · 等待转入' : '核对本稿清单'}</h2>
            ${note('仅确认元件范围及数量，不创建正式报价单，不包含价格、壳体或附加费用。正式转入功能尚未开放。')}
            <div class="oa-qq-stats">${[['单元', data.units.length], ['本稿原行', sum(s, 'draftRows')], ['纳入', sum(s, 'includedRows')],
                ['分配明细', sum(s, 'detailCount')], ['非明细', sum(s, 'nonDetailRows')], ['已排除', sum(s, 'excludedRows')], ['待处理', data.pendingRows]]
                .map(([k, v]) => `<div>${k}<b>${v}</b></div>`).join('')}</div>
            ${table(['采购属性', '单位', '明细数', '分配数量'], data.totals.map(t => `<tr><td>${t.purchaseFlag ? '采购' : '客供'}</td>
                <td>${esc(t.unit || '未注明')}</td><td>${t.detailCount}</td><td>${esc(t.quantity)}</td></tr>`))}
            ${data.units.filter(u => !u.allocationCount && u.scope !== 'Housing').map(u => note(`${u.name} 尚无明细，请退回核对。`)).join('')}
            <h3>逐页核对</h3>${table(['来源', '原页行', '本稿行', '纳入', '非明细', '排除', '明细'],
                s.filter(x => x.draftRows).map(x => `<tr><td>${button(caption(x), 'sheet', x.sheetId)}</td><td>${x.nonEmptyCount}</td>
                <td>${x.draftRows}</td><td>${x.includedRows}</td><td>${x.nonDetailRows}</td><td>${x.excludedRows}</td><td>${x.detailCount}</td></tr>`))}
            ${data.files.filter(f => f.disposition === 'Exclude').map(f => note(`移出文件：${f.relativePath} · ${f.reason}`)).join('')}`;
    }

    // 只在打开某页或明确选择整组分单时读取原文，跨页请求固定源行坐标，不按数组序号分页。
    async function rowsFor(s) {
        const rows = [];
        while (rows.length < s.draftRows) {
            const chunk = await api('Rows', undefined, { draftId: revision().draftId, sheetId: s.sheetId, afterRow: rows.at(-1)?.rowNo || 0 });
            if (!chunk.length) break;
            rows.push(...chunk);
        }
        if (rows.length !== s.draftRows) throw new Error('当前页归属已变化，请刷新后核对。');
        return rows.map(r => readRow(r, s));
    }
    function move(selected) {
        if (!askLeave()) return;
        const siblings = data.siblings.filter(d => d.currentStep === 3);
        const targets = [['', '拆为新稿'], ...siblings.map(d => [d.revision.draftId, `${d.name} · ${d.draftNo}`])];
        const ranges = [['all', '整张草稿（仅合报）'], ...data.files.map(f => [`f${f.fileId}`, f.relativePath]),
            ...data.groups.map(g => [`g${g.groupId}`, `分组：${g.name}`])];
        modal('分单 / 合报', note('只可移动未经人工改写的原行。拆单后不可替换共用原件，合入已有草稿时双方须在第 3 步。') +
            (selected ? `<p>${esc(caption(page))} · 已选 ${selected.length} 行</p>` : `<label>移动范围<select id="qqRange">${options(ranges)}</select></label>`) +
            `<label>目标草稿<select id="qqTarget">${options(targets)}</select></label>
            <label>新分组名称<input id="qqGroupName" maxlength="256"></label>`, '预览移动', async () => {
            const target = siblings.find(d => d.revision.draftId === +el('Target').value);
            const groupName = el('GroupName').value.trim();
            if (!groupName) throw new Error('请填写目标分组名称。');
            const range = el('Range')?.value;
            if (range === 'all' && !target) throw new Error('整稿只能合入同批其他草稿。');
            const lines = [], ids = [];
            for (const s of selected ? [page] : data.sheets.filter(s => s.draftRows && (!range.startsWith('f') || range === `f${s.fileId}`))) {
                const rows = selected || (await rowsFor(s)).filter(r => !range.startsWith('g') || range === `g${r.groupId}`);
                if (rows.length) lines.push(`${caption(s)}：${rows.length} 行`);
                ids.push(...rows.map(r => r.sourceRowId));
            }
            if (!ids.length) throw new Error('所选范围没有可移动行。');
            modal(`移动 ${ids.length} 行至 ${target?.name || '新稿'} / ${groupName}`, lines.map(note).join(''), '确认移动',
                () => change('Move', { target: target?.revision, groupName, sourceRowIds: ids }));
        });
    }

    const review = QuickQuoteReviewUI({ el, $, button, primary, options, note, table, modal, move, change, rowsFor, progress,
        group, caption, data: () => data, sheet: () => page, editable: () => current() === 4, current });
    async function navigate(step, sheet) {
        if (step === 4 && !sheet) sheet = data.sheets.find(s => s.pendingRows) || data.sheets.find(s => s.draftRows);
        const rows = sheet ? await rowsFor(sheet) : null;
        page = sheet;
        for (const node of el('Steps').children) node.classList.toggle('oa-qq-active', +node.dataset.id === step);
        renderTree();
        if (sheet) review.render(rows);
        else el('Body').innerHTML = step <= 2 ? inventory() : step === 3 ? units() : summary();
        const c = current();
        const actions = [];
        if (page || step !== c) actions.push(button('返回当前步骤', 'step', c));
        if (c > 3) actions.push(button('退回核对柜', 'reopen', 3));
        if (c > 4) actions.push(button('退回核对元件', 'reopen', 4));
        if (c === 3 && step === c && !page && data.units.length) actions.push(primary('确认单元与供货范围', 'saveUnits'));
        if (c === 4 && data.pendingRows) actions.push(primary('下一项待办', 'next'));
        if (c === 4 && !data.pendingRows) actions.push(primary('继续核对清单', 'advance'));
        if (c === 5 && step === c && !page) actions.push(primary('确认清单', 'confirm'));
        el('Footer').innerHTML = `<small id="qqSaved">${dirty ? '有未提交的单元修改' : '已保存至草稿'} · ${c <= 2 ?
            '请完成原件处理' : `待核对 ${data.pendingRows} 行`}</small><div class="oa-qq-actions">${actions.join('')}</div>`;
        el('Body').scrollIntoView({ block: 'nearest' });
    }

    const actions = {
        home: () => askLeave() && home(), refresh: () => askLeave() && (data ? openDraft(revision().draftId) : home(offset)),
        open: id => askLeave() && openDraft(id), list: home,
        files: () => el('Files').click(), folder: () => el('Folder').click(),
        step: id => navigate(id), sheet: id => navigate(current(), data.sheets.find(s => s.sheetId === id)),
        close: () => dialog.close(), accept: () => onAccept(),
        next: () => {
            const pending = data.sheets.filter(s => s.pendingRows);
            return navigate(4, pending[(pending.indexOf(page) + 1) % pending.length]);
        },
        applyType: () => {
            if (!confirm(`将本稿 ${unitEdits.length} 个单元全部改成“${el('Type').selectedOptions[0].text}”？`)) return;
            unitEdits.forEach(e => e.ktlx = +el('Type').value);
            dirty = true;
            return navigate(3);
        },
        moveScope: () => move(),
        addUnit: () => {
            if (!askLeave()) return;
            modal('补建实体单元', `<label>分组<select id="qqGroup">${options(data.groups.map(g => [g.groupId, g.name]))}</select></label>
                <label>名称<input id="qqName" maxlength="256"></label>`, '添加单元', () =>
                change('AddUnit', { groupId: +el('Group').value, name: el('Name').value.trim() }));
        },
        saveUnits: () => {
            if (el('Checked') && !el('Checked').checked) throw new Error('请确认重复、供货及项目范围。');
            const removed = unitEdits.filter(u => u.scope === 'Exclude');
            modal('确认单元', note(`保留 ${unitEdits.length - removed.length} 个单元，移出 ${removed.length} 个。移出后原行仍需分配或明确排除。`) +
                removed.map(u => note(`${u.name}：${u.note}`)).join(''), '确认并核对元件', () => change('Units', { edits: unitEdits }));
        },
        reopen: step => {
            const reason = prompt(`退回“${steps[step - 1]}”将使后续确认失效，已保存的修改保留。请填写原因：`);
            if (reason?.trim()) return change('Reopen', { step, reason });
        },
        advance: () => change('Review', { edits: [] }),
        confirm: () => confirm('已核对本稿数量、客供、排除及逐柜分配？确认后冻结本版，不创建正式单。') && change('Confirm', {}),
        ...review.actions
    };
    root.addEventListener('click', event => {
        const node = event.target.closest('button[data-action]');
        if (!node || node.disabled) return;
        const { action, id } = node.dataset;
        run(() => ['replace', 'retry', 'rescan', 'excludeFile'].includes(action)
            ? fileAction(data.files.find(f => f.fileId === +id), action) : actions[action](+id));
    });
    root.addEventListener('input', ({ target }) => {
        if (target === el('Search')) { treeSearch = target.value; renderTree(); }
        if (target === el('Filter')) { treeFilter = target.value; renderTree(); }
        const parent = target.closest('[data-unit]');
        if (parent) {
            unitEdits[+parent.dataset.unit][target.name] = target.name === 'ktlx' ? +target.value : target.value;
            dirty = true;
            el('Saved').textContent = '有未提交的单元修改';
        }
    });
    root.addEventListener('change', ({ target }) => {
        if (target.type === 'file') {
            const files = [...target.files];
            target.value = '';
            if (files.length) run(() => target === el('Single') ? onPick(files[0]) : create(files));
        } else review.changed(target);
    });
    dialog.addEventListener('cancel', e => { if (busy) e.preventDefault(); });
    window.addEventListener('beforeunload', event => {
        if (busy || dirty || dialog.open) { event.preventDefault(); event.returnValue = ''; }
    });
    if (!('webkitdirectory' in el('Folder'))) $('[data-action=folder]').hidden = true;
    const id = Number(new URLSearchParams(location.search).get('draftId'));
    run(() => id > 0 ? openDraft(id) : home());
})();
