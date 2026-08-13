(() => {
    const container = document.getElementById("hot-summary-container");
    if (!container || typeof Handsontable === "undefined") {
        return;
    }

    const licenseKey = container.dataset.licenseKey || "";
    const groupsUrl = (container.dataset.groupsUrl || "").trim();
    const previewPriceUrl = (container.dataset.previewPriceUrl || "").trim();
    const applyPriceUrl = (container.dataset.applyPriceUrl || "").trim();
    const previewReplaceUrl = (container.dataset.previewReplaceUrl || "").trim();
    const replaceSpecUrl = (container.dataset.replaceSpecUrl || "").trim();
    const globalReadOnly = (container.dataset.readOnly || "").toLowerCase() === "true";
    const quotationNo = (container.dataset.quotationNo || "").trim();

    const COL = {
        SEQ: 0,
        NAME: 1,
        SPEC: 2,
        UNIT_PRICE: 3,
        QTY: 4,
        FDDS: 5,
        BJ: 6,
        AMOUNT: 7
    };
    const HEADERS = ["序号", "名称", "型号", "单价", "数量", "点数", "报价", "金额"];

    const infoBarEl = document.getElementById("page-info-bar");
    const treeNamesEl = document.getElementById("summary-tree-names");
    const treeRootBtn = document.getElementById("summary-tree-root");
    const nodeLabelEl = document.getElementById("summary-node-label");
    const nodeTotalEl = document.getElementById("summary-node-total");
    const findBtn = document.getElementById("summary-find-btn");
    const replaceBtn = document.getElementById("summary-replace-btn");
    const findPanel = document.getElementById("summary-find-panel");
    const findInput = document.getElementById("summary-find-input");
    const findCountEl = document.getElementById("summary-find-count");
    const findPrevBtn = document.getElementById("summary-find-prev");
    const findNextBtn = document.getElementById("summary-find-next");
    const findCloseBtn = document.getElementById("summary-find-close");
    const exportZeroBtn = document.getElementById("summary-export-zero-price-btn");
    const viewSummaryBtn = document.getElementById("view-summary-btn");
    const priceWorkspace = document.getElementById("price-workspace");

    let hot = null;
    let groupMeta = [];
    let currentNameFilter = "";
    let currentEmptyNameOnly = false;
    let syncInFlight = false;
    let findHits = [];
    let findIndex = -1;
    let replacePreviewOk = false;

    const setMessage = (text, isError) => {
        if (!infoBarEl) return;
        infoBarEl.textContent = text || "";
        infoBarEl.classList.toggle("alert-danger", !!isError);
        infoBarEl.classList.toggle("alert-info", !isError);
        infoBarEl.classList.toggle("alert-secondary", false);
    };

    const getAntiForgeryToken = () => {
        const form = document.getElementById("summary-save-form") || document.getElementById("price-save-form");
        const input = form?.querySelector("input[name='__RequestVerificationToken']");
        return input ? input.value : "";
    };

    const appendQuery = (baseUrl, params) => {
        const base = (baseUrl || "").trim();
        if (!base) return "";
        const qs = Object.entries(params)
            .filter(([, v]) => v !== undefined && v !== null && String(v).length > 0)
            .map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(String(v))}`)
            .join("&");
        if (!qs) return base;
        return `${base}${base.includes("?") ? "&" : "?"}${qs}`;
    };

    const fmt2 = (n) => {
        const v = Number(n);
        if (!Number.isFinite(v)) return "0.00";
        return v.toFixed(2);
    };

    const parseNum = (raw) => {
        const t = (raw ?? "").toString().trim();
        if (!t) return 0;
        const n = Number(t.replace(/,/g, ""));
        return Number.isFinite(n) ? n : 0;
    };

    const isTotalRow = (row) => {
        if (!hot || row < 0) return false;
        const name = (hot.getDataAtCell(row, COL.NAME) ?? "").toString();
        return name === "合计";
    };

    const calcAmountHeight = () => {
        const pane = document.getElementById("summary-table-pane")?.querySelector(".oa-card");
        const bar = document.getElementById("summary-status-bar");
        const paneH = pane?.clientHeight || 500;
        const barH = bar?.offsetHeight || 40;
        return Math.max(220, paneH - barH - 48);
    };

    const updateStatusTotal = (amount) => {
        if (nodeTotalEl) nodeTotalEl.textContent = `¥${fmt2(amount)}`;
    };

    const setSelectedTree = () => {
        document.querySelectorAll(".summary-tree-node-link").forEach((el) => {
            el.classList.remove("summary-tree-node-link-selected");
        });
        if (currentEmptyNameOnly) {
            treeNamesEl?.querySelectorAll(".summary-tree-node-link").forEach((el) => {
                if (el.dataset.summaryEmpty === "1") {
                    el.classList.add("summary-tree-node-link-selected");
                }
            });
            return;
        }
        if (!currentNameFilter) {
            treeRootBtn?.classList.add("summary-tree-node-link-selected");
            return;
        }
        treeNamesEl?.querySelectorAll(".summary-tree-node-link").forEach((el) => {
            if (el.dataset.summaryEmpty !== "1" && (el.dataset.summaryName || "") === currentNameFilter) {
                el.classList.add("summary-tree-node-link-selected");
            }
        });
    };

    const renderNameTree = (names, quotationName) => {
        if (treeRootBtn && quotationName) {
            treeRootBtn.innerHTML = `<i class="bi bi-diagram-3 me-1 text-primary"></i>${quotationName}<span class="text-muted small ms-1">(全部)</span>`;
        }
        if (!treeNamesEl) return;
        treeNamesEl.innerHTML = "";
        (names || []).forEach((n) => {
            const li = document.createElement("li");
            li.className = "mb-1";
            const btn = document.createElement("button");
            btn.type = "button";
            btn.className = "summary-tree-node-link";
            btn.dataset.summaryName = n.name || "";
            btn.dataset.summaryEmpty = n.name ? "0" : "1";
            btn.innerHTML = `<i class="bi bi-tag me-1 text-secondary"></i>${n.name || "(空名称)"}<span class="text-muted small ms-1">(${n.groupCount ?? 0})</span>`;
            li.appendChild(btn);
            treeNamesEl.appendChild(li);
        });
        setSelectedTree();
    };

    const buildTableRows = (rows) => {
        groupMeta = [];
        let totalQty = 0;
        let totalAmount = 0;
        const mapped = (rows || []).map((r, idx) => {
            const qty = Number(r.x_sl ?? 0);
            const amount = Number(r.amount ?? 0);
            const unitPrice = Number(r.unitPrice ?? 0);
            const fdds = Number(r.x_fdds ?? 0);
            const bj = Number(r.x_bj_dj ?? 0);
            totalQty += qty;
            totalAmount += amount;
            groupMeta.push({
                name: (r.x_mc ?? "").toString(),
                spec: (r.x_ggxh ?? "").toString(),
                fdds,
                bj,
                codes: Array.isArray(r.codes) ? r.codes : [],
                cabinets: Array.isArray(r.cabinets) ? r.cabinets : [],
                rowCount: Number(r.rowCount ?? 0)
            });
            return [
                String(idx + 1),
                (r.x_mc ?? "").toString(),
                (r.x_ggxh ?? "").toString(),
                fmt2(unitPrice),
                fmt2(qty),
                fmt2(fdds),
                fmt2(bj),
                fmt2(amount)
            ];
        });
        mapped.push(["", "合计", "", "", fmt2(totalQty), "", "", fmt2(totalAmount)]);
        updateStatusTotal(totalAmount);
        return mapped;
    };

    const recalculateRowDerived = (rowIndex) => {
        if (!hot || isTotalRow(rowIndex) || rowIndex >= groupMeta.length) return;
        const fdds = parseNum(hot.getDataAtCell(rowIndex, COL.FDDS));
        const bj = parseNum(hot.getDataAtCell(rowIndex, COL.BJ));
        const qty = parseNum(hot.getDataAtCell(rowIndex, COL.QTY));
        const unitPrice = bj * (1 + fdds / 100);
        const amount = unitPrice * qty;
        hot.setDataAtCell(rowIndex, COL.UNIT_PRICE, fmt2(unitPrice), "recalc");
        hot.setDataAtCell(rowIndex, COL.AMOUNT, fmt2(amount), "recalc");
        let totalAmount = 0;
        let totalQty = 0;
        for (let i = 0; i < groupMeta.length; i++) {
            totalQty += parseNum(hot.getDataAtCell(i, COL.QTY));
            totalAmount += parseNum(hot.getDataAtCell(i, COL.AMOUNT));
        }
        const totalRow = hot.countRows() - 1;
        hot.setDataAtCell(totalRow, COL.QTY, fmt2(totalQty), "recalc");
        hot.setDataAtCell(totalRow, COL.AMOUNT, fmt2(totalAmount), "recalc");
        updateStatusTotal(totalAmount);
    };

    const loadGroups = async (nameFilter, emptyNameOnly) => {
        if (!groupsUrl) {
            setMessage("缺少汇总视图接口地址。", true);
            return;
        }
        currentEmptyNameOnly = !!emptyNameOnly;
        currentNameFilter = currentEmptyNameOnly ? "" : (nameFilter || "").trim();
        const url = currentEmptyNameOnly
            ? appendQuery(groupsUrl, { emptyName: "true" })
            : currentNameFilter
                ? appendQuery(groupsUrl, { name: currentNameFilter })
                : groupsUrl;
        setMessage("正在加载汇总视图…", false);
        const response = await fetch(url, { method: "GET" });
        const result = await response.json().catch(() => ({}));
        if (!response.ok || !result.success) {
            throw new Error(result.message || "加载汇总失败");
        }
        renderNameTree(result.names || [], result.quotationName || "");
        if (nodeLabelEl) {
            nodeLabelEl.textContent = currentEmptyNameOnly
                ? "名称「(空名称)」"
                : currentNameFilter
                    ? `名称「${currentNameFilter}」`
                    : "当前报价单";
        }
        setSelectedTree();
        const data = buildTableRows(result.rows || []);
        hot.loadData(data);
        hot.updateSettings({ height: calcAmountHeight() });
        clearFindHits();
        setMessage(
            `汇总视图已加载，共 ${(result.rows || []).length} 组。${globalReadOnly ? "" : "可修改点数/报价；型号请用「替换型号」。"}`,
            false
        );
    };

    /** 本页生命周期内：首次改价/点数已确认过跨柜影响；离开页面再进会重置 */
    let summaryWriteAcknowledged = false;

    const previewAndConfirmPrice = async (meta, oldFdds, oldBj, newFdds, newBj) => {
        // 进入本页后仅第 1 次改点数/报价弹出总提示；同页后续跳过以加快报价
        if (!summaryWriteAcknowledged) {
            const ok = window.confirm(
                "修改会影响本报价单内所有同规格元件的价格，请确认。"
            );
            if (!ok) {
                return false;
            }
            summaryWriteAcknowledged = true;
        }

        const needPct =
            oldBj !== 0 &&
            newBj !== 0 &&
            Math.abs(newBj - oldBj) / Math.abs(oldBj) > 0.3;
        if (needPct) {
            return window.confirm(
                `报价变动超过 30%（${fmt2(oldBj)} → ${fmt2(newBj)}）。\n请再次确认是否继续？`
            );
        }
        return true;
    };

    const applyGroupPrice = async (rowIndex, newFdds, newBj, oldFdds, oldBj) => {
        if (syncInFlight || globalReadOnly || !applyPriceUrl || isTotalRow(rowIndex)) return;
        const meta = groupMeta[rowIndex];
        if (!meta) return;

        const ok = await previewAndConfirmPrice(meta, oldFdds, oldBj, newFdds, newBj);
        if (!ok) {
            hot.setDataAtCell(rowIndex, COL.FDDS, fmt2(oldFdds), "rollback");
            hot.setDataAtCell(rowIndex, COL.BJ, fmt2(oldBj), "rollback");
            recalculateRowDerived(rowIndex);
            setMessage("已取消写回。", false);
            return;
        }

        syncInFlight = true;
        try {
            const token = getAntiForgeryToken();
            const response = await fetch(applyPriceUrl, {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    ...(token ? { RequestVerificationToken: token } : {})
                },
                body: JSON.stringify({
                    name: meta.name,
                    spec: meta.spec,
                    oldFloatRate: oldFdds,
                    oldQuotePrice: oldBj,
                    newFloatRate: newFdds,
                    newQuotePrice: newBj
                })
            });
            const payload = await response.json().catch(() => ({}));
            if (!response.ok || payload.success === false) {
                throw new Error(payload.message || "写回失败");
            }
            setMessage(payload.message || "已写回。", false);
            await loadGroups(currentNameFilter, currentEmptyNameOnly);
        } catch (error) {
            hot.setDataAtCell(rowIndex, COL.FDDS, fmt2(oldFdds), "rollback");
            hot.setDataAtCell(rowIndex, COL.BJ, fmt2(oldBj), "rollback");
            recalculateRowDerived(rowIndex);
            setMessage(error instanceof Error ? error.message : "写回失败", true);
        } finally {
            syncInFlight = false;
        }
    };

    const clearFindHits = () => {
        findHits = [];
        findIndex = -1;
        if (findCountEl) findCountEl.textContent = "0/0";
    };

    /** 优先落在名称列；名称未命中则落在型号列。 */
    const resolveFindCol = (row, kw) => {
        if (!hot || !kw) return COL.NAME;
        const name = (hot.getDataAtCell(row, COL.NAME) ?? "").toString().toLowerCase();
        const spec = (hot.getDataAtCell(row, COL.SPEC) ?? "").toString().toLowerCase();
        if (name.includes(kw)) return COL.NAME;
        if (spec.includes(kw)) return COL.SPEC;
        return COL.NAME;
    };

    const refreshFindHits = () => {
        const kw = (findInput?.value || "").trim().toLowerCase();
        findHits = [];
        if (!kw || !hot) {
            clearFindHits();
            return;
        }
        for (let r = 0; r < groupMeta.length; r++) {
            const name = (hot.getDataAtCell(r, COL.NAME) ?? "").toString().toLowerCase();
            const spec = (hot.getDataAtCell(r, COL.SPEC) ?? "").toString().toLowerCase();
            if (name.includes(kw) || spec.includes(kw)) {
                findHits.push({ row: r, col: resolveFindCol(r, kw) });
            }
        }
        findIndex = findHits.length > 0 ? 0 : -1;
        if (findCountEl) {
            findCountEl.textContent = findHits.length
                ? `${findIndex + 1}/${findHits.length}`
                : "0/0";
        }
        // 输入时选中第 1 个匹配单元格（蓝色焦点），焦点仍留在查找框便于继续输入
        if (findIndex >= 0) jumpToFind(findIndex, { keepFindFocus: true, selectCell: true });
    };

    /**
     * @param {number} idx
     * @param {{ keepFindFocus?: boolean, selectCell?: boolean }} [options]
     */
    const jumpToFind = (idx, options = {}) => {
        if (!hot || findHits.length === 0) return;
        const keepFindFocus = options.keepFindFocus === true
            || (findPanel && !findPanel.classList.contains("d-none"));
        const doSelect = options.selectCell !== false;
        findIndex = ((idx % findHits.length) + findHits.length) % findHits.length;
        const hit = findHits[findIndex];
        const row = hit.row;
        const col = hit.col ?? COL.NAME;
        hot.scrollViewportTo(row, col);
        if (doSelect) {
            // 选中含关键词的单元格（名称或型号），不要选报价列
            hot.selectCell(row, col);
        }
        if (findCountEl) findCountEl.textContent = `${findIndex + 1}/${findHits.length}`;
        if (keepFindFocus) {
            // selectCell 会抢走焦点；下一帧 + macrotask 再夺回，保证可连续输入
            const refocus = () => findInput?.focus({ preventScroll: true });
            requestAnimationFrame(refocus);
            setTimeout(refocus, 0);
        }
    };

    const openFindPanel = () => {
        findPanel?.classList.remove("d-none");
        findInput?.focus();
        findInput?.select();
        requestAnimationFrame(() => {
            hot?.updateSettings({ height: calcAmountHeight() });
        });
    };

    const closeFindPanel = () => {
        findPanel?.classList.add("d-none");
        clearFindHits();
        requestAnimationFrame(() => {
            hot?.updateSettings({ height: calcAmountHeight() });
        });
    };

    const getReplaceScopeLabel = () => {
        if (currentEmptyNameOnly) return "当前范围：名称「(空名称)」（仅该名称）";
        if (currentNameFilter) return `当前范围：名称「${currentNameFilter}」（仅该名称）`;
        return "当前范围：当前报价单";
    };

    const openReplaceModal = () => {
        if (globalReadOnly) return;
        const modalEl = document.getElementById("summary-replace-modal");
        if (!modalEl || typeof bootstrap === "undefined") return;
        const scopeEl = document.getElementById("summary-replace-scope");
        if (scopeEl) scopeEl.textContent = getReplaceScopeLabel();
        const oldInput = document.getElementById("summary-replace-old");
        const newInput = document.getElementById("summary-replace-new");
        const previewEl = document.getElementById("summary-replace-preview");
        const applyBtn = document.getElementById("summary-replace-apply-btn");
        replacePreviewOk = false;
        if (applyBtn) applyBtn.disabled = true;
        if (previewEl) previewEl.textContent = "点击「预览」查看将更新的条数与柜。";

        const sel = hot?.getSelectedLast?.();
        if (sel && sel[0] >= 0 && sel[0] < groupMeta.length && oldInput) {
            oldInput.value = groupMeta[sel[0]].spec || "";
        }
        if (newInput) newInput.value = "";

        const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
        modal.show();
    };

    const runReplacePreview = async () => {
        const oldSpec = (document.getElementById("summary-replace-old")?.value || "").trim();
        const previewEl = document.getElementById("summary-replace-preview");
        const applyBtn = document.getElementById("summary-replace-apply-btn");
        replacePreviewOk = false;
        if (applyBtn) applyBtn.disabled = true;
        if (!oldSpec) {
            if (previewEl) previewEl.textContent = "请输入查找型号（精确匹配）。";
            return;
        }
        if (!previewReplaceUrl) {
            if (previewEl) previewEl.textContent = "缺少预览接口。";
            return;
        }
        const url = appendQuery(previewReplaceUrl, {
            oldSpec,
            ...(currentEmptyNameOnly
                ? { emptyName: "true" }
                : currentNameFilter
                    ? { nameFilter: currentNameFilter }
                    : {})
        });
        const resp = await fetch(url, { method: "GET" });
        const payload = await resp.json().catch(() => ({}));
        if (!resp.ok || !payload.success) {
            if (previewEl) previewEl.textContent = payload.message || "预览失败";
            return;
        }
        const cabinets = Array.isArray(payload.cabinets) ? payload.cabinets : [];
        if (previewEl) {
            previewEl.innerHTML = `${payload.scopeLabel || getReplaceScopeLabel()}<br/>将更新 <strong>${payload.rowCount || 0}</strong> 条，涉及 <strong>${payload.cabinetCount || 0}</strong> 个柜：${cabinets.join("、") || "无"}`;
        }
        replacePreviewOk = (payload.rowCount || 0) > 0;
        if (applyBtn) applyBtn.disabled = !replacePreviewOk;
    };

    const runReplaceApply = async () => {
        if (!replacePreviewOk || !replaceSpecUrl || globalReadOnly) return;
        const oldSpec = (document.getElementById("summary-replace-old")?.value || "").trim();
        const newSpec = (document.getElementById("summary-replace-new")?.value || "").trim();
        if (!oldSpec || !newSpec) {
            setMessage("请填写查找型号与替换型号。", true);
            return;
        }
        const scopeConfirm = currentEmptyNameOnly
            ? "名称「(空名称)」"
            : currentNameFilter
                ? `名称「${currentNameFilter}」`
                : "当前报价单";
        if (!window.confirm(`确认在${scopeConfirm}内，将型号精确匹配「${oldSpec}」的全部元件替换为「${newSpec}」？`)) {
            return;
        }
        const token = getAntiForgeryToken();
        const response = await fetch(replaceSpecUrl, {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                ...(token ? { RequestVerificationToken: token } : {})
            },
            body: JSON.stringify({
                oldSpec,
                newSpec,
                nameFilter: currentEmptyNameOnly ? null : (currentNameFilter || null),
                emptyNameOnly: currentEmptyNameOnly
            })
        });
        const payload = await response.json().catch(() => ({}));
        if (!response.ok || payload.success === false) {
            setMessage(payload.message || "替换失败", true);
            return;
        }
            setMessage(payload.message || "替换完成。", false);
        const modalEl = document.getElementById("summary-replace-modal");
        if (modalEl && typeof bootstrap !== "undefined") {
            bootstrap.Modal.getOrCreateInstance(modalEl).hide();
        }
        await loadGroups(currentNameFilter, currentEmptyNameOnly);
    };

    const exportZeroPrice = async () => {
        const url = (exportZeroBtn?.dataset.exportUrl || "").trim();
        if (!url) {
            setMessage("缺少导出地址。", true);
            return;
        }
        try {
            const response = await fetch(url, { method: "GET" });
            if (!response.ok) {
                const payload = await response.json().catch(() => ({}));
                throw new Error(payload.message || "导出失败");
            }
            const blob = await response.blob();
            const fabh = exportZeroBtn?.dataset.quotationNo || quotationNo || "报价单";
            const fileName = `${fabh}-零价询价.xlsx`;
            if (window.showSaveFilePicker) {
                try {
                    const handle = await window.showSaveFilePicker({
                        suggestedName: fileName,
                        types: [{ description: "Excel", accept: { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": [".xlsx"] } }]
                    });
                    const writable = await handle.createWritable();
                    await writable.write(blob);
                    await writable.close();
                    setMessage("零价询价已导出。", false);
                    return;
                } catch (e) {
                    if (e && e.name === "AbortError") return;
                }
            }
            const a = document.createElement("a");
            a.href = URL.createObjectURL(blob);
            a.download = fileName;
            a.click();
            URL.revokeObjectURL(a.href);
            setMessage("零价询价已下载。", false);
        } catch (error) {
            setMessage(error instanceof Error ? error.message : "导出失败", true);
        }
    };

    hot = new Handsontable(container, {
        data: [],
        licenseKey: licenseKey || "non-commercial-and-evaluation",
        colHeaders: HEADERS,
        columns: HEADERS.map(() => ({ type: "text" })),
        rowHeaders: false,
        stretchH: "all",
        height: calcAmountHeight(),
        manualColumnResize: true,
        cells(row, col) {
            const total = isTotalRow(row);
            const editable = !globalReadOnly && !total && (col === COL.FDDS || col === COL.BJ);
            return {
                readOnly: !editable,
                className: total ? "htCenter fw-semibold" : ""
            };
        },
        afterChange(changes, source) {
            if (!changes || source === "loadData" || source === "recalc" || source === "rollback" || syncInFlight) {
                return;
            }
            const pending = new Map();
            changes.forEach(([row, col]) => {
                if (isTotalRow(row) || row >= groupMeta.length) return;
                if (col !== COL.FDDS && col !== COL.BJ) return;
                const meta = groupMeta[row];
                if (!meta) return;
                const newFdds = parseNum(hot.getDataAtCell(row, COL.FDDS));
                const newBj = parseNum(hot.getDataAtCell(row, COL.BJ));
                if (newBj < 0) {
                    hot.setDataAtCell(row, COL.BJ, fmt2(meta.bj), "rollback");
                    setMessage("报价不能为负数。", true);
                    return;
                }
                if (newFdds === meta.fdds && newBj === meta.bj) {
                    recalculateRowDerived(row);
                    return;
                }
                recalculateRowDerived(row);
                pending.set(row, { newFdds, newBj, oldFdds: meta.fdds, oldBj: meta.bj });
            });
            pending.forEach((v, row) => {
                applyGroupPrice(row, v.newFdds, v.newBj, v.oldFdds, v.oldBj);
            });
        }
    });

    treeRootBtn?.addEventListener("click", () => {
        loadGroups("", false).catch((e) => setMessage(e.message || "加载失败", true));
    });

    treeNamesEl?.addEventListener("click", (event) => {
        const btn = event.target.closest(".summary-tree-node-link");
        if (!btn) return;
        const emptyOnly = btn.dataset.summaryEmpty === "1";
        const name = (btn.dataset.summaryName || "").trim();
        loadGroups(name, emptyOnly).catch((e) => setMessage(e.message || "加载失败", true));
    });

    findBtn?.addEventListener("click", openFindPanel);
    findCloseBtn?.addEventListener("click", closeFindPanel);
    findInput?.addEventListener("input", () => refreshFindHits());
    findInput?.addEventListener("keydown", (e) => {
        if (e.key === "Enter") {
            e.preventDefault();
            if (e.shiftKey) jumpToFind(findIndex - 1);
            else jumpToFind(findIndex + 1);
        }
        if (e.key === "Escape") closeFindPanel();
    });
    findPrevBtn?.addEventListener("click", () => jumpToFind(findIndex - 1));
    findNextBtn?.addEventListener("click", () => jumpToFind(findIndex + 1));
    replaceBtn?.addEventListener("click", openReplaceModal);
    document.getElementById("summary-replace-preview-btn")?.addEventListener("click", () => {
        runReplacePreview().catch((e) => setMessage(e.message || "预览失败", true));
    });
    document.getElementById("summary-replace-apply-btn")?.addEventListener("click", () => {
        runReplaceApply().catch((e) => setMessage(e.message || "替换失败", true));
    });
    document.getElementById("summary-replace-old")?.addEventListener("input", () => {
        replacePreviewOk = false;
        const applyBtn = document.getElementById("summary-replace-apply-btn");
        if (applyBtn) applyBtn.disabled = true;
    });
    document.getElementById("summary-replace-new")?.addEventListener("input", () => {
        replacePreviewOk = false;
        const applyBtn = document.getElementById("summary-replace-apply-btn");
        if (applyBtn) applyBtn.disabled = true;
    });
    exportZeroBtn?.addEventListener("click", () => {
        exportZeroPrice().catch((e) => setMessage(e.message || "导出失败", true));
    });

    window.PanelFlowFillSummary = {
        activate: async () => {
            await loadGroups(currentNameFilter, currentEmptyNameOnly);
            requestAnimationFrame(() => {
                hot?.updateSettings({ height: calcAmountHeight() });
                hot?.render();
            });
        },
        isActive: () => priceWorkspace?.classList.contains("view-mode-summary") === true
    };

    document.addEventListener("keydown", (e) => {
        if (!priceWorkspace?.classList.contains("view-mode-summary")) return;
        const mod = e.ctrlKey || e.metaKey;
        if (mod && (e.key === "f" || e.key === "F")) {
            e.preventDefault();
            openFindPanel();
        }
        if (mod && (e.key === "h" || e.key === "H") && !globalReadOnly) {
            e.preventDefault();
            openReplaceModal();
        }
        if (e.key === "F3" && findPanel && !findPanel.classList.contains("d-none")) {
            e.preventDefault();
            jumpToFind(e.shiftKey ? findIndex - 1 : findIndex + 1);
        }
    });

    window.addEventListener("resize", () => {
        if (!priceWorkspace?.classList.contains("view-mode-summary")) return;
        hot?.updateSettings({ height: calcAmountHeight() });
    });

    // 供视图切换按钮在 quotation-fill-price.js 中调用；若该文件尚未绑定，这里兜底
    viewSummaryBtn?.addEventListener("click", () => {
        // 实际切换由主脚本处理；此处仅在已处于 summary 时刷新
        if (priceWorkspace?.classList.contains("view-mode-summary")) {
            window.PanelFlowFillSummary.activate();
        }
    });
})();
