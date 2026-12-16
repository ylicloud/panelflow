'use strict';
function QuickQuoteReviewUI({ el, $, button, primary, options, note, table, modal, move, change, rowsFor, progress,
    group, caption, data, sheet, editable, current }) {
    const { esc, fields, column, ordinary, include, scaled, amount } = QuickQuoteRules;
    const roles = ['表头', '说明', '柜号标题', '合计', '明细', '待判断'];
    const pageRoles = { Empty: '空白', Mixed: '混合', Detail: '明细', Summary: '疑似汇总', Note: '说明', Unknown: '待判断' };
    const disposition = { Include: '已纳入', Exclude: '已排除', NonDetail: '非明细', Pending: '待处理' };
    const unitName = id => {
        const u = data().units.find(x => x.cabinetId === id);
        return u ? `${group(u.groupId)} / ${u.name || u.code}` : '未指定';
    };
    const text = r => r.cells.map(c => `${column(c.ColumnNo)}: ${c.DisplayText}`).join('　');
    const detail = r => r.findings.map(x => `${x.ColumnNo ? column(x.ColumnNo) + ' 列：' : ''}${x.Reason}`).join('；');
    const pending = r => r.reviewState === 'Pending';
    let rows = [], visible = [], filter, start, addTarget;
    const pageSize = 100;

    function render(source) {
        rows = source;
        filter = editable() && rows.some(pending) ? 'pending' : '';
        start = 0;
        const s = sheet();
        const mappings = s.mappings.map(m => `<p>第 ${m.FirstRow}–${m.LastRow} 行 · ${esc(m.Evidence)}<br>
            ${Object.entries(m.Columns).map(([k, v]) => `${column(v)} → ${esc(fields[k] || ({ Cabinet: '柜号', Serial: '序号' })[k] || k)}`).join('　')}</p>`);
        el('Body').innerHTML = `<h2>${esc(caption(s))}</h2>
            <p>${pageRoles[s.role] || '待判断'} · ${s.visibility === 'Visible' ? '可见' : '隐藏页'} · 原页 ${s.nonEmptyCount} 行 · 本稿 ${s.draftRows} 行 · 待处理 ${s.pendingRows} 行</p>
            <details><summary>查看规则列映射及依据</summary>${mappings.join('') || note('未识别到可靠映射，可选行后指定源列。')}</details>
            ${s.findings.length ? `<details class="oa-qq-warn" open><summary>识别疑点 ${s.findings.length} 项（保留原始提示）</summary>
                ${s.findings.map(x => `<div>${x.RowNo && rows.some(r => r.rowNo === x.RowNo) ? button(`定位第 ${x.RowNo} 行`, 'locate', x.RowNo) :
                    x.RowNo ? `原页第 ${x.RowNo} 行　` : ''}${esc(x.Reason)}</div>`).join('')}</details>` : ''}
            ${!editable() ? note(current() === 3 ? '结构核对阶段可选行分单。确认单元后，在第 4 步分配元件。' :
                '当前为只读回看。修改元件需要退回第 4 步。') : ''}
            <div class="oa-qq-actions"><select id="qqRowFilter" aria-label="筛选原行">${options([['', '全部原行'], ['pending', '仅待处理'],
                ['issue', '有疑点'], ['customer', '客供及提示'], ['excluded', '已排除']], filter)}</select>
                ${current() === 3 ? button('选行分单 / 合报', 'moveSelected') : ''}
                ${editable() ? button('选中行分柜', 'assign') + button('修正列并分柜', 'map') + button('排除 / 非明细', 'exclude') +
                    button('预览本页普通采购', 'ordinary') + primary('跨页核对普通采购', 'batch') : ''}</div>
            <div id="qqRows"></div>`;
        draw();
    }
    function draw() {
        visible = rows.filter(r => !filter || filter === 'pending' && pending(r) || filter === 'issue' && r.findings.length ||
            filter === 'customer' && (r.saved?.PurchaseFlag === 0 || r.findings.some(f => f.Issue === 20)) ||
            filter === 'excluded' && r.disposition === 'Exclude');
        const slice = visible.slice(start, start + pageSize);
        const select = current() === 3 || editable();
        const list = slice.map(r => {
            const p = r.part;
            const reason = { Header: '表头', Note: '说明', CabinetTitle: '柜号标题' }[r.reason] || r.reason;
            return `<tr id="qqRow${r.rowNo}"><td>${select ? `<input type="checkbox" aria-label="选中第 ${r.rowNo} 行" data-row="${r.rowNo}">` : ''}
                ${button(`${r.rowNo} 行`, 'original', r.rowNo)}${r.isHidden ? '隐藏' : ''}</td>
                <td><b>${esc(p.Name || roles[r.detected.Role])}</b> ${esc(p.Spec)}
                    <small>${esc(p.Manufacturer)} ${esc(p.Tag)} ${esc(p.Remark)}</small>
                    <details><summary>原始值</summary>${esc(text(r))}</details></td>
                <td>${esc(p.Quantity ?? '—')} ${esc(p.Unit)}<small>${r.saved?.QtyMode === 'PerUnit' ? '每台' : r.saved?.QtyMode === 'Total' ? '合计' : ''}</small>
                    ${r.allocations.map(a => `<small>${esc(unitName(a.cabinetId))} × ${esc(a.quantity)}</small>`).join('')}</td>
                <td>${pending(r) ? '待处理' : disposition[r.disposition]} ${r.saved?.PurchaseFlag === 0 ? '客供' : r.saved?.PurchaseFlag === 1 ? '采购' : ''}
                    <small>${esc(reason)}</small><small class="text-danger">${esc(detail(r))}</small>
                    ${editable() ? button('核对 / 修改', 'editRow', r.rowNo) : ''}</td></tr>`;
        });
        el('Rows').innerHTML = (select && slice.length ? '<label><input id="qqAll" type="checkbox"> 全选当前显示行</label>' : '') +
            (list.length ? table(['原行', '元件 / 规则建议', '用量 / 分配', '处置与疑点'], list) : note('当前范围没有匹配行。')) +
            `<div class="oa-qq-actions">${start ? button('上一组', 'previousRows') : ''} 显示 ${slice.length ? start + 1 : 0}–${start + slice.length} / ${visible.length}
            ${start + pageSize < visible.length ? button('下一组', 'moreRows') : ''}</div>`;
    }
    function selected() {
        const ids = new Set([...el('Rows').querySelectorAll('[data-row]:checked')].map(n => +n.dataset.row));
        if (!ids.size) throw new Error('请先勾选需要处理的原始行。');
        return rows.filter(r => ids.has(r.rowNo));
    }
    function original(r) {
        return table(['位置', '显示值', '原值 / 缓存', '公式'], r.cells.map(c => `<tr>
            <td>${column(c.ColumnNo)}${r.rowNo}${c.IsHidden ? ' 隐藏' : ''}</td>
            <td>${esc(c.DisplayText)}</td><td>${esc(c.RawValue)}</td><td>${esc(c.Formula)}</td></tr>`));
    }
    function preview(edits, batch) {
        if (!edits.length) throw new Error('本页没有无疑点的普通采购行。请选中原行核对。');
        const index = batch || new Map(rows.map(r => [r.sourceRowId, r]));
        const list = edits.map(e => {
            const r = index.get(e.sourceRowId), p = e.component;
            const allocations = e.allocations || [];
            const total = allocations.reduce((sum, a) => sum + scaled(a.quantity, p.Unit), 0n);
            return `<tr><td>${batch ? `${esc(r.source)} · ` : ''}${r.rowNo}</td><td>${esc(p ? [p.Name, p.Spec, p.Manufacturer, p.Tag, p.Placement, p.Remark].filter(Boolean).join(' · ') : text(r))}
                <small class="text-danger">${esc(detail(r))}</small></td><td>${p ? (e.purchaseFlag ? '采购' : '客供') +
                ` · ${e.qtyMode === 'PerUnit' ? '每台' : '合计'} ${esc(p.Quantity)} ${esc(p.Unit || '未注明')}` :
                `${disposition[e.disposition]}：${esc(e.reason)}`}</td>
                <td>${allocations.map(a => `${esc(unitName(a.cabinetId))} × ${esc(a.quantity)}`).join('<br>')}${p ? `<b> 共 ${amount(total)}</b>` : ''}</td></tr>`;
        });
        modal(`预览 ${edits.length} 行 · ${batch ? '跨页普通采购' : caption(sheet())}`,
            note(batch ? `仅预览本稿无冲突的普通采购，每次最多 500 行。保存后仍有 ${data().pendingRows - edits.length} 行待核对。` :
                '确认后覆盖所列行的当前处置，不改动其他原行。请核对客供提示及分配目标。') +
            table(['原行', '内容', '处置', '逐柜分配'], list), '确认并保存',
            () => change('Review', { edits }, sheet().sheetId));
    }
    async function ordinaryPreview(batch) {
        const eligible = new Set(data().units.filter(u => u.scope === 'Full').map(u => u.cabinetId));
        const pages = (batch ? data().sheets : [sheet()]).filter(s => s.pendingRows && !s.conflict &&
            s.visibility === 'Visible' && s.role === 'Detail' && !s.findings.some(f => !f.RowNo || f.Issue === 22));
        const entries = [], index = new Map();
        for (const [i, s] of pages.entries()) {
            progress(`核对普通采购 ${i + 1} / ${pages.length} · ${caption(s)}`, i, pages.length);
            for (const r of s === sheet() ? rows : await rowsFor(s)) {
                if (!ordinary(r, s) || !eligible.has(r.allocations[0].cabinetId)) continue;
                entries.push(include(r, r.part, '1', 'Total', [r.allocations[0].cabinetId]));
                index.set(r.sourceRowId, { rowNo: r.rowNo, findings: [], source: caption(s) });
                if (entries.length === 500) break;
            }
            if (entries.length === 500) break;
        }
        if (!entries.length) throw new Error('没有适合批量确认的普通采购行。重复、特殊供货、列映射或数量疑点请选行核对。');
        preview(entries, batch ? index : null);
    }
    function exclude() {
        const chosen = selected();
        modal(`处置选中的 ${chosen.length} 行`, `<label>行类型<select id="qqDisposition">${options([['Exclude', '排除'], ['NonDetail', '非明细']])}</select></label>
            <label>原因<input id="qqReason" maxlength="500"></label>`, '预览', () => {
            const reason = el('Reason').value.trim();
            if (!reason) throw new Error('请说明原因。');
            preview(chosen.map(r => ({ sourceRowId: r.sourceRowId, disposition: el('Disposition').value, reason, qtyMode: 'Unknown' })));
        });
    }
    function editor(chosen, mapping = false) {
        const single = chosen.length === 1, first = chosen[0];
        const targets = data().units.map(u => [u.cabinetId, unitName(u.cabinetId)]);
        const assigned = single ? first.allocations : [];
        const columns = [...new Set(chosen.flatMap(r => r.cells.map(c => c.ColumnNo)))].sort((a, b) => a - b);
        const mappingOptions = [['', '保持原建议 / 修正值'], ...columns.map(n =>
            [n, `${column(n)} · ${first.cells.find(c => c.ColumnNo === n)?.DisplayText ?? '空'}`])];
        const changes = Object.entries(fields).map(([key, label]) => `<label>${label}${mapping ?
            `<select data-field="${key}">${options(mappingOptions)}</select>` :
            `<input data-field="${key}" value="${esc(first.part[key])}" ${key === 'Quantity' ? 'inputmode="decimal"' : ''}>`}</label>`).join('');
        const mode = first.saved?.QtyMode;
        const target = a => `<div class="oa-qq-actions" data-allocation><select aria-label="目标柜">${options([['', '选择单元'], ...targets], a?.cabinetId)}</select>
            <input aria-label="分配量" placeholder="分配量" inputmode="decimal" value="${esc(a?.quantity)}">
            <button type="button" data-action="removeTarget">移除</button></div>`;
        const keep = !single && chosen.every(r => r.allocations.length === 1);
        const issues = chosen.filter(r => r.findings.length);
        modal(`核对第 ${chosen.map(r => r.rowNo).join('、')} 行`, (single || mapping ? original(first) : '') +
            (issues.length ? note(issues.map(r => `第 ${r.rowNo} 行：${detail(r)}`).join('；')) : '') +
            (mapping ? note('按每行原始列号重新提取所选字段。数量只接受非公式的纯数字原值；不改其他行或模板。') : '') +
            (mapping || single ? `<div class="oa-qq-form">${changes}</div>` : '') +
            `<div class="oa-qq-form">
                <label>采购属性<select id="qqPurchase">${options([['', '请明确选择'], ['1', '本厂采购'], ['0', '客户提供']], single ? first.saved?.PurchaseFlag : '')}</select></label>
                <label>用量口径<select id="qqMode">${options([['Total', '全部台数合计'], ['PerUnit', '每台用量']], single ? mode : 'Total')}</select></label>
                <label>分配方式<select id="qqMethod">${options([...(keep ? [['keep', '保留每行原单柜']] : []), ['equal', '指定柜 / 合计时均分'],
                    ...(single ? [['manual', '按合计逐柜填写']] : [])], single && mode === 'Total' && assigned.length > 1 ? 'manual' : '')}</select></label>
            </div>
            <div id="qqTargets">${assigned.length ? assigned.map(target).join('') : target()}</div>
            ${button('＋ 增加目标柜', 'addTarget')}
            <small>每台用量对每个目标柜各计一次。合计均分不会四舍五入；不能均分时，逐行选择“按合计逐柜填写”。</small>`,
        '预览分配', () => {
            const method = el('Method').value, qtyMode = el('Mode').value;
            const lines = [...el('Targets').querySelectorAll('[data-allocation]')];
            const ids = lines.map(x => +x.querySelector('select').value);
            if (method !== 'keep' && (!ids.length || ids.includes(0))) throw new Error('请选择每个目标单元。');
            if (method === 'manual' && qtyMode !== 'Total') throw new Error('逐柜填写仅适用于合计用量。');
            const mapped = [...el('DialogBody').querySelectorAll('[data-field]')];
            const used = mapped.map(n => n.value).filter(Boolean);
            if (mapping && (!used.length || new Set(used).size !== used.length)) throw new Error('请选择不重复的来源列。');
            const edits = chosen.map(r => {
                try {
                    const part = { ...r.part };
                    for (const n of mapped) {
                        const key = n.dataset.field;
                        if (!mapping) {
                            if (n.value !== String(part[key] ?? '')) part[key] = n.value || null;
                        } else if (n.value) {
                            const cell = r.cells.find(c => c.ColumnNo === +n.value);
                            part[key] = key === 'Quantity' ? (cell?.Formula || cell?.Kind === 3 ? null : cell?.RawValue) : cell?.DisplayText || null;
                        }
                    }
                    return include(r, part, el('Purchase').value, qtyMode,
                        method === 'keep' ? [r.allocations[0].cabinetId] : ids,
                        method === 'manual' ? lines.map(x => x.querySelector('input').value) : null);
                } catch (e) { throw new Error(`第 ${r.rowNo} 行：${e.message}`); }
            });
            preview(edits);
        });
        addTarget = () => { el('Targets').insertAdjacentHTML('beforeend', target()); syncTargets(); };
        syncTargets();
    }
    function syncTargets() {
        const method = el('Method').value;
        el('Targets').hidden = method === 'keep';
        $('[data-action=addTarget]').hidden = method === 'keep';
        el('Targets').querySelectorAll('input').forEach(n => n.hidden = method !== 'manual');
        el('Targets').querySelectorAll('[data-action=removeTarget]').forEach((node, i) => node.dataset.id = i);
    }
    function changed(target) {
        if (target === el('RowFilter')) { filter = target.value; start = 0; draw(); }
        if (target === el('All')) el('Rows').querySelectorAll('[data-row]').forEach(n => n.checked = target.checked);
        if (target === el('Method') || target === el('Mode')) syncTargets();
    }
    const find = n => rows.find(r => r.rowNo === n);
    const actions = {
        locate: n => {
            el('RowFilter').value = filter = '';
            start = Math.floor(rows.indexOf(find(n)) / pageSize) * pageSize;
            draw();
            const tr = el(`Row${n}`);
            tr.classList.add('oa-qq-active');
            tr.scrollIntoView({ block: 'center' });
        },
        previousRows: () => { start -= pageSize; draw(); },
        moreRows: () => { start += pageSize; draw(); },
        original: n => modal(`原始第 ${n} 行 · ${caption(sheet())}`, original(find(n))),
        moveSelected: () => move(selected()), editRow: n => editor([find(n)]),
        assign: () => editor(selected()), map: () => editor(selected(), true), exclude,
        ordinary: () => ordinaryPreview(false), batch: () => ordinaryPreview(true),
        addTarget: () => addTarget(),
        removeTarget: i => { el('Targets').children[i].remove(); syncTargets(); }
    };
    return { actions, changed, render };
}
