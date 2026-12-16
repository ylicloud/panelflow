// 独立 DOM 回归；不发网络请求，也不读取客户文件。使用 Node 24 + jsdom 26。
const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const vm = require('node:vm');
const { JSDOM } = require('jsdom');
const read = path => readFileSync(`PanelFlow.Web/${path}`, 'utf8');
const script = name => read(`wwwroot/js/quick-quote${name}.js`);
const rules = vm.runInNewContext(`${script('-rules')}\nQuickQuoteRules`);

test('Excel 范围、分配精度和采购疑点', () => {
    assert.equal(['~$临时.xls', 'A.xlsx', 'B.XLS', 'C.pdf', 'D.docx'].filter(name => rules.excel({ name })).length, 2);
    assert.equal(rules.parse('{"Quantity":99999999999999.9999}').Quantity, '99999999999999.9999');
    assert.equal(rules.column(28), 'AB');
    const allocate = (qty, mode) => rules.distribute(qty, '只', mode, [1, 2, 3, 4, 5]).map(x => x.quantity).join('/');
    assert.equal(allocate('50', 'Total'), '10/10/10/10/10');
    assert.equal(allocate('10', 'PerUnit'), '10/10/10/10/10');
    assert.throws(() => allocate('7', 'Total'), /不能分配/);
    assert.throws(() => rules.distribute('10', '只', 'Total', [1, 2], ['3', '8']), /不一致/);
    assert.throws(() => rules.distribute('1', '米', 'Total', [1, 1]), /重复/);
    assert.equal(rules.distribute('0.0002', '米', 'Total', [1, 2])[0].quantity, '0.0001');
    const row = { reviewState: 'Pending', detected: { Role: 4 }, findings: [], allocations: [{}],
        part: { Name: '风机', Spec: '0002', Quantity: '10', Unit: '只' } };
    assert.equal(rules.ordinary(row, { findings: [] }), true);
    row.findings.push({ Issue: 20 });
    assert.equal(rules.ordinary(row, { findings: [] }), false);
});

test('工作台：同页分柜、预览、取消、客供提交、确认及回退', async () => {
    const markup = read('Views/QuickQuote/Index.cshtml').replace('@Html.AntiForgeryToken()', '<input name="__RequestVerificationToken">');
    const dom = new JSDOM(markup, { url: 'http://localhost/QuickQuote/Index?draftId=1', runScripts: 'outside-only' });
    const { window } = dom;
    const $ = s => window.document.querySelector(s);
    $('#quickQuote').dataset.url = '/QuickQuote/';
    window.HTMLElement.prototype.scrollIntoView = () => {};
    window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    window.HTMLDialogElement.prototype.close = function () { this.open = false; };
    window.confirm = () => true;
    window.prompt = () => '核实';
    const state = { draft: { name: '合成样例', revision: { draftId: 1, rowVersion: 'v3' }, currentStep: 3, contentVersion: 1 },
        files: [{ fileId: 1, relativePath: 'a.xlsx', sheetCount: 1, parseState: 'Complete' }],
        groups: [{ groupId: 1, name: '本组' }], siblings: [], totals: [], pendingRows: 1,
        sheets: [{ fileId: 1, sheetId: 9, sheetNo: 1, name: 'P1', role: 'Detail', visibility: 'Visible',
            hintsJson: '{"Detection":{"Findings":[]}}', mappingJson: '{"Mappings":[]}', draftRows: 1, pendingRows: 1 }],
        units: [11, 12].map(cabinetId => ({ cabinetId, groupId: 1, sourceSheetId: 9, name: `柜${cabinetId}`, scope: 'Full', ktlx: 1 })),
        comparisonsJson: '{"Matches":[]}', stepsJson: '{"Steps":["Complete","Complete","Pending","NotStarted","NotStarted","NotStarted"]}' };
    let last;
    window.fetch = async (path, request) => {
        const action = path.split('?')[0].split('/').pop();
        if (request.body) {
            last = JSON.parse(request.body);
            assert.equal(last.rowVersion, state.draft.revision.rowVersion);
            state.draft.currentStep = { Units: 4, Review: 5, Confirm: 6, Reopen: 4 }[action];
            state.draft.revision.rowVersion = `v${state.draft.currentStep}`;
            if (action === 'Review') state.pendingRows = state.sheets[0].pendingRows = 0;
        }
        const result = action === 'Snapshot' ? state : action === 'Rows' ? [{
            rowNo: 3, sourceRowId: 81, reviewState: 'Pending', allocations: [{ cabinetId: 11, quantity: 10 }],
            recognizedJson: JSON.stringify({ Role: 4, Component: { Name: '风机<原文>', Spec: 'AX', Unit: '只', Quantity: 10 } }),
            cellsJson: '{"Cells":[{"ColumnNo":1,"DisplayText":"风机"}]}'
        }] : state.draft;
        return new Response(JSON.stringify(result), { headers: { 'content-type': 'application/json' } });
    };
    const ready = async () => {
        await new Promise(resolve => setImmediate(resolve));
        assert.equal($('#qqError').textContent || $('#qqDialogError').textContent, '');
        assert.equal($('#quickQuote').hasAttribute('aria-busy'), false);
    };
    const click = async action => {
        const node = $(`[data-action="${action}"]`);
        assert.ok(node, `找不到 ${action}`);
        node.click();
        await ready();
    };
    for (const name of ['-rules', '-review', '']) vm.runInContext(script(name), dom.getInternalVMContext());
    await ready();
    await click('saveUnits');
    await click('accept');
    assert.equal(last.edits.length, 2);
    assert.match($('#qqRows').textContent, /风机<原文>/);
    await click('ordinary');
    await click('close');
    assert.equal(state.draft.currentStep, 4);
    await click('batch');
    assert.match($('#qqDialogBody').textContent, /a.xlsx/);
    await click('close');
    await click('editRow');
    $('#qqPurchase').value = '0';
    await click('addTarget');
    $('#qqTargets [data-allocation]:last-child select').value = '12';
    await click('accept');
    assert.match($('#qqDialogBody').textContent, /客供/);
    await click('accept');
    assert.deepEqual(last.edits[0].allocations, [{ cabinetId: 11, quantity: '5' }, { cabinetId: 12, quantity: '5' }]);
    assert.equal(last.edits[0].purchaseFlag, 0);
    await click('confirm');
    assert.match($('#qqBody').textContent, /等待转入/);
    $('[data-action=reopen][data-id="4"]').click();
    await ready();
    await click('advance');
    assert.deepEqual(last.edits, []);
    dom.window.close();
});
