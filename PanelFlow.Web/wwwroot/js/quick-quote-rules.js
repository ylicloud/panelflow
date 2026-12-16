// M3 的识别建议使用原始记录字段名，MVC 快照使用 camelCase。金额和数量不经浮点运算。
const QuickQuoteRules = (() => {
    'use strict';
    const fields = { Name: '名称', Spec: '型号规格', Quantity: '数量', Unit: '单位', Manufacturer: '厂家',
        Tag: '位号', Placement: '放置', Remark: '备注' };
    const whole = /^(个|只|台|套|件|组|对|块|支|根|PCS)$/i;
    const esc = value => String(value ?? '').replace(/[&<>"']/g, c =>
        ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
    const excel = file => !file.name.startsWith('~$') && /\.xlsx?$/i.test(file.name);
    const column = n => n > 0 ? column(Math.floor((n - 1) / 26)) + String.fromCharCode(65 + (n - 1) % 26) : '';

    function parse(text) {
        return JSON.parse(text, (key, value, context) => {
            if ((key === 'Quantity' || key === 'quantity') && typeof value === 'number') {
                if (context?.source) return context.source;
                if (Math.abs(value) > Number.MAX_SAFE_INTEGER / 10000)
                    throw new Error('当前浏览器无法精确显示大数值，请升级浏览器。');
                return String(value);
            }
            return value;
        });
    }

    function scaled(value, unit) {
        const s = String(value ?? '').trim();
        if (!/^\d{1,14}(\.\d{1,4})?$/.test(s))
            throw new Error('请填写正数量，整数最多 14 位，小数最多 4 位。');
        const [integer, fraction = ''] = s.split('.');
        const n = BigInt(integer + fraction.padEnd(4, '0'));
        if (!n) throw new Error('数量必须大于零。');
        if (whole.test(unit?.trim()) && n % 10000n) throw new Error(`${unit} 不能分配小数。`);
        return n;
    }
    function amount(n) {
        const s = n.toString().padStart(5, '0');
        return `${s.slice(0, -4)}.${s.slice(-4)}`.replace(/\.?0+$/, '');
    }
    function distribute(value, unit, mode, ids, amounts) {
        if (!ids.length || new Set(ids).size !== ids.length) throw new Error('请选择不重复的目标单元。');
        const qty = scaled(value, unit);
        const count = BigInt(ids.length);
        if (mode === 'Total' && !amounts && qty % count) throw new Error('不能精确均分，请逐柜填写。');
        const entries = ids.map((cabinetId, i) => {
            const part = mode === 'PerUnit' ? qty : amounts ? scaled(amounts[i], unit) : qty / count;
            const quantity = amount(part);
            scaled(quantity, unit);
            return { cabinetId, quantity };
        });
        if (mode === 'Total' && entries.reduce((s, x) => s + scaled(x.quantity, unit), 0n) !== qty)
            throw new Error('逐柜分配总量与合计用量不一致。');
        return entries;
    }
    function readRow(row, sheet) {
        const detected = parse(row.recognizedJson);
        const saved = row.correctedJson && parse(row.correctedJson);
        return { ...row, detected, saved, cells: parse(row.cellsJson).Cells,
            part: saved?.Component ?? detected.Component ?? {},
            findings: sheet.findings.filter(x => x.RowNo === row.rowNo) };
    }
    // 整页风险与具体行风险均保留人工复核；不把客供提示、隐藏行或未知值当成普通采购。
    function ordinary(row, sheet) {
        const p = row.part;
        return row.reviewState === 'Pending' && !row.saved && row.detected.Role === 4 &&
            !row.isHidden && !row.findings.length && !sheet.findings.some(f => !f.RowNo || f.Issue === 22) &&
            row.allocations.length === 1 && !!p.Name && !!p.Spec && !!p.Quantity && !!p.Unit;
    }
    function include(row, part, purchase, mode, ids, amounts) {
        if (!part.Name?.trim() && !part.Spec?.trim()) throw new Error('请填写名称或型号。');
        if (!['0', '1'].includes(String(purchase))) throw new Error('请选择采购或客供。');
        const allocations = distribute(part.Quantity, part.Unit, mode, ids, amounts);
        return { sourceRowId: row.sourceRowId, disposition: 'Include', component: part,
            purchaseFlag: Number(purchase), qtyMode: mode, expectedUnits: ids.length, allocations };
    }
    return { fields, esc, excel, column, parse, amount, scaled, distribute, readRow, ordinary, include };
})();
