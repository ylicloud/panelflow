(() => {
    const container = document.getElementById("hot-summary-container");
    if (!container || typeof Handsontable === "undefined") {
        return;
    }

    const licenseKey = container.dataset.licenseKey || "";
    const groupsUrl = (container.dataset.groupsUrl || "").trim();
    const recentSourcesUrl = (container.dataset.recentSourcesUrl || "").trim();
    const previewPriceUrl = (container.dataset.previewPriceUrl || "").trim();
    const applyPriceUrl = (container.dataset.applyPriceUrl || "").trim();
    const previewReplaceUrl = (container.dataset.previewReplaceUrl || "").trim();
    const replaceSpecUrl = (container.dataset.replaceSpecUrl || "").trim();
    const toggleCustomerProvidedUrl = (container.dataset.toggleCustomerProvidedUrl || "").trim();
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
        REF: 7,
        AMOUNT: 8,
        CGF: 9
    };
    const HEADERS = ["序号", "名称", "型号", "单价", "数量", "点数", "报价", "参考价格", "金额", "采购"];
    const COLUMNS = [
        { type: "text" },
        { type: "text" },
        { type: "text" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htRight" },
        { type: "text", className: "htCenter", width: 56 }
    ];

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
    const includeSourceBtn = document.getElementById("summary-include-source-btn");
    const excludeSourceBtn = document.getElementById("summary-exclude-source-btn");
    const syncHistoryBtn = includeSourceBtn; // 兼容旧变量名
    const syncHistoryModalEl = document.getElementById("summary-sync-history-modal");
    const syncHistorySummaryEl = document.getElementById("summary-sync-history-summary");
    const syncHistoryTbody = document.getElementById("summary-sync-history-tbody");
    const syncHistoryConfirmBtn = document.getElementById("summary-sync-history-confirm-btn");
    const summaryPriceSourceBadge = document.getElementById("summary-price-source-badge");
    const viewSummaryBtn = document.getElementById("view-summary-btn");
    const priceWorkspace = document.getElementById("price-workspace");

    let isInPriceSource = (container.dataset.isInPriceSource || "").toLowerCase() === "true";
    const includeSourceUrl = (container.dataset.includeSourceUrl || "").trim();
    const excludeSourceUrl = (container.dataset.excludeSourceUrl || "").trim();
    const previewSyncHistoryUrl = (container.dataset.previewSyncHistoryUrl || "").trim();
    const syncHistoryUrl = includeSourceUrl;

    let hot = null;
    let groupMeta = [];
    let currentNameFilter = "";
    let currentEmptyNameOnly = false;
    let syncInFlight = false;
    let findHits = [];
    let findIndex = -1;
    let replacePreviewOk = false;
    /** 最近一次表格内选区（复制时若焦点已离开格子仍可用）。 */
    let lastSelectedRanges = null;
    let cgfToggleInFlight = false;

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
            const lastPrice = r.lastPrice ?? r.LastPrice ?? null;
            const hasRef = lastPrice !== null && lastPrice !== undefined && Number.isFinite(Number(lastPrice));
            totalQty += qty;
            totalAmount += amount;
            const cgf = Number(r.x_cgf ?? r.xCgf ?? r.Xcgf ?? 1) === 0 ? 0 : 1;
            groupMeta.push({
                name: (r.x_mc ?? "").toString(),
                spec: (r.x_ggxh ?? "").toString(),
                wzdh: (r.x_wzdh ?? "").toString(),
                fdds,
                bj,
                cgf,
                codes: Array.isArray(r.codes) ? r.codes : [],
                cabinets: Array.isArray(r.cabinets) ? r.cabinets : [],
                rowCount: Number(r.rowCount ?? 0),
                ref: hasRef
                    ? {
                        lastPrice: Number(lastPrice),
                        avgPrice: r.avgPrice ?? r.AvgPrice ?? null,
                        minPrice: r.minPrice ?? r.MinPrice ?? null,
                        maxPrice: r.maxPrice ?? r.MaxPrice ?? null,
                        avgCount: r.avgCount ?? r.AvgCount ?? 0
                    }
                    : null
            });
            return [
                cgf === 0 ? `${idx + 1} 客` : String(idx + 1),
                (r.x_mc ?? "").toString(),
                (r.x_ggxh ?? "").toString(),
                fmt2(unitPrice),
                fmt2(qty),
                fmt2(fdds),
                fmt2(bj),
                hasRef ? fmt2(lastPrice) : "",
                fmt2(amount),
                cgf !== 0
            ];
        });
        mapped.push(["", "合计", "", "", fmt2(totalQty), "", "", "", fmt2(totalAmount), ""]);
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

    const codesKey = (codes) =>
        (Array.isArray(codes) ? codes : [])
            .map((c) => String(c ?? "").trim())
            .filter((c) => c.length > 0)
            .sort()
            .join("\u001f");

    const loadGroups = async (nameFilter, emptyNameOnly, focusCodes) => {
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
        const getScrollTop = () => container.querySelector(".ht_master .wtHolder")?.scrollTop ?? 0;
        const setScrollTop = (top) => {
            const el = container.querySelector(".ht_master .wtHolder");
            if (el) el.scrollTop = top;
        };
        const scrollTop = getScrollTop();
        hot.loadData(data);
        hot.updateSettings({ height: calcAmountHeight() });
        const focusKey = codesKey(focusCodes);
        if (focusKey) {
            const idx = groupMeta.findIndex((m) => codesKey(m.codes) === focusKey);
            // 第 5 参 false：选中时不要把该行滚到视口顶部（否则上面的行会被挤出）
            if (idx >= 0 && typeof hot.selectCell === "function") {
                hot.selectCell(idx, COL.CGF, idx, COL.CGF, false);
            }
        } else if (typeof hot.deselectCell === "function") {
            hot.deselectCell();
            lastSelectedRanges = null;
        }
        setScrollTop(scrollTop);
        requestAnimationFrame(() => setScrollTop(scrollTop));
        clearFindHits();
        setMessage(
            `汇总视图已加载，共 ${(result.rows || []).length} 组。${globalReadOnly ? "" : "可修改点数/报价；"}悬浮/单击「参考价格」可查看历史。`,
            false
        );
    };

    /** 本页生命周期内：首次改价/点数已确认过跨柜影响；离开页面再进会重置 */
    let summaryWriteAcknowledged = false;
    /** 串行写回队列，避免拖填多行时 syncInFlight 丢掉后续变更 */
    let writeChain = Promise.resolve();

    const rollbackGroupRow = (rowIndex, oldFdds, oldBj) => {
        if (!hot || rowIndex < 0) return;
        hot.setDataAtCell(rowIndex, COL.FDDS, fmt2(oldFdds), "rollback");
        hot.setDataAtCell(rowIndex, COL.BJ, fmt2(oldBj), "rollback");
        recalculateRowDerived(rowIndex);
    };

    /** 进入本页后仅第 1 次写回前弹出常规确认（点数拖填若尚未确认过也只弹这一次）。 */
    const confirmFirstWriteIfNeeded = () => {
        if (summaryWriteAcknowledged) return true;
        const ok = window.confirm(
            "修改会影响本报价单内所有同规格元件的价格，请确认。"
        );
        if (!ok) return false;
        summaryWriteAcknowledged = true;
        return true;
    };

    const confirmPctIfNeeded = (oldBj, newBj) => {
        const needPct =
            oldBj !== 0 &&
            newBj !== 0 &&
            Math.abs(newBj - oldBj) / Math.abs(oldBj) > 0.3;
        if (!needPct) return true;
        return window.confirm(
            `报价变动超过 30%（${fmt2(oldBj)} → ${fmt2(newBj)}）。\n请再次确认是否继续？`
        );
    };

    const postApplyGroupPrice = async (item) => {
        const token = getAntiForgeryToken();
        const response = await fetch(applyPriceUrl, {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                ...(token ? { RequestVerificationToken: token } : {})
            },
            body: JSON.stringify({
                name: item.name,
                spec: item.spec,
                oldFloatRate: item.oldFdds,
                oldQuotePrice: item.oldBj,
                newFloatRate: item.newFdds,
                newQuotePrice: item.newBj
            })
        });
        const payload = await response.json().catch(() => ({}));
        if (!response.ok || payload.success === false) {
            throw new Error(payload.message || "写回失败");
        }
        return payload.message || "已写回。";
    };

    /**
     * 批量串行写回。items: { row, name, spec, newFdds, newBj, oldFdds, oldBj }[]
     * isFddsAutofill：点数拖填；确认后本页已 acknowledge 则不再弹窗。
     */
    const applyGroupPriceBatch = async (items) => {
        if (globalReadOnly || !applyPriceUrl || !items?.length) return;

        if (!confirmFirstWriteIfNeeded()) {
            items.forEach((it) => rollbackGroupRow(it.row, it.oldFdds, it.oldBj));
            setMessage("已取消写回。", false);
            return;
        }

        const toWrite = [];
        for (const it of items) {
            if (it.newBj !== it.oldBj && !confirmPctIfNeeded(it.oldBj, it.newBj)) {
                rollbackGroupRow(it.row, it.oldFdds, it.oldBj);
                setMessage("已取消该行写回。", false);
                continue;
            }
            toWrite.push(it);
        }
        if (toWrite.length === 0) return;

        syncInFlight = true;
        try {
            let lastMessage = "";
            let okCount = 0;
            for (const it of toWrite) {
                try {
                    lastMessage = await postApplyGroupPrice(it);
                    okCount += 1;
                } catch (error) {
                    rollbackGroupRow(it.row, it.oldFdds, it.oldBj);
                    setMessage(error instanceof Error ? error.message : "写回失败", true);
                }
            }
            if (okCount > 0) {
                setMessage(
                    okCount === 1
                        ? lastMessage
                        : `已写回 ${okCount} 组点数/报价。${lastMessage || ""}`.trim(),
                    false
                );
                await loadGroups(currentNameFilter, currentEmptyNameOnly);
            }
        } finally {
            syncInFlight = false;
        }
    };

    const enqueueGroupPriceBatch = (items) => {
        if (!items?.length) return;
        writeChain = writeChain
            .then(() => applyGroupPriceBatch(items))
            .catch((error) => {
                setMessage(error instanceof Error ? error.message : "写回失败", true);
            });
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

    /** 兼容 Handsontable 选区：[[r,c,r2,c2], ...] 或扁平 [r,c,r2,c2]。 */
    const normalizeHotRanges = (raw) => {
        if (!raw || !Array.isArray(raw) || raw.length === 0) return [];
        if (typeof raw[0] === "number") {
            return raw.length >= 4 ? [raw] : [];
        }
        return raw.filter((range) => Array.isArray(range) && range.length >= 4 && typeof range[0] === "number");
    };

    const rollbackCgfCell = (rowIndex) => {
        const meta = groupMeta[rowIndex];
        if (!hot || !meta) return;
        hot.setDataAtCell(rowIndex, COL.CGF, meta.cgf !== 0, "rollback");
    };

    /** 按本行编码切换采购/客户提供。必须用点击坐标上的 row，不能用选区（Handsontable 复选框会改到当前选中行）。 */
    const runToggleCustomerProvidedForRow = async (rowIndex) => {
        if (globalReadOnly || !toggleCustomerProvidedUrl) {
            throw new Error("当前为只读，无法标记。");
        }
        if (rowIndex < 0 || rowIndex >= groupMeta.length || isTotalRow(rowIndex)) {
            throw new Error("合计行不能切换采购标志。");
        }
        const meta = groupMeta[rowIndex];
        const codes = Array.isArray(meta.codes) ? meta.codes : [];
        if (codes.length === 0) {
            throw new Error("该行缺少元件编码，无法切换采购标志。");
        }
        const token = getAntiForgeryToken();
        const response = await fetch(toggleCustomerProvidedUrl, {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                ...(token ? { RequestVerificationToken: token } : {})
            },
            body: JSON.stringify({
                items: [{
                    name: meta.name ?? "",
                    spec: meta.spec ?? "",
                    xcgf: meta.cgf ?? 1,
                    codes
                }]
            })
        });
        const payload = await response.json().catch(() => ({}));
        if (!response.ok || payload.success === false) {
            throw new Error(payload.message || "标记失败");
        }
        setMessage(payload.message || "已切换客户提供标记。", false);
        await loadGroups(currentNameFilter, currentEmptyNameOnly, codes);
    };

    const requestToggleCgfForRow = (rowIndex) => {
        if (cgfToggleInFlight) {
            setMessage("正在切换采购标志，请稍候。", true);
            return;
        }
        cgfToggleInFlight = true;
        runToggleCustomerProvidedForRow(rowIndex)
            .catch((err) => setMessage(err.message || "标记失败", true))
            .finally(() => {
                cgfToggleInFlight = false;
            });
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

    const getOrCreateRefTooltip = () => {
        let el = document.getElementById("summary-ref-price-tooltip");
        if (!el) {
            el = document.createElement("div");
            el.id = "summary-ref-price-tooltip";
            el.style.cssText = [
                "position:fixed",
                "z-index:9999",
                "background:#fff",
                "border:1px solid #ccc",
                "border-radius:4px",
                "box-shadow:0 2px 8px rgba(0,0,0,0.15)",
                "padding:8px 12px",
                "font-size:13px",
                "line-height:1.6",
                "pointer-events:none",
                "display:none",
                "white-space:pre-line",
                "max-width:220px"
            ].join(";");
            document.body.appendChild(el);
        }
        return el;
    };

    const hideRefTooltip = () => {
        const el = document.getElementById("summary-ref-price-tooltip");
        if (el) el.style.display = "none";
    };

    const showRefTooltip = (row, col, td) => {
        const tooltipEl = getOrCreateRefTooltip();
        if (col !== COL.REF || isTotalRow(row) || row >= groupMeta.length) {
            tooltipEl.style.display = "none";
            return;
        }
        const ref = groupMeta[row]?.ref;
        if (!ref) {
            tooltipEl.style.display = "none";
            return;
        }
        const formatPrice = (val) => {
            if (val === null || val === undefined || !Number.isFinite(Number(val))) return "—";
            return "¥" + Number(val).toFixed(2);
        };
        tooltipEl.textContent = [
            `均价: ${formatPrice(ref.avgPrice)}`,
            `最低价: ${formatPrice(ref.minPrice)}`,
            `最高价: ${formatPrice(ref.maxPrice)}`,
            `样本数: ${ref.avgCount ?? 0}`
        ].join("\n");
        tooltipEl.style.display = "block";
        if (td) {
            const rect = td.getBoundingClientRect();
            tooltipEl.style.left = `${rect.left + 4}px`;
            tooltipEl.style.top = `${rect.bottom + 4}px`;
        }
    };

    const fmtDateTime = (raw) => {
        if (!raw) return "—";
        const d = new Date(raw);
        if (Number.isNaN(d.getTime())) return "—";
        const y = d.getFullYear();
        const m = String(d.getMonth() + 1).padStart(2, "0");
        const day = String(d.getDate()).padStart(2, "0");
        const hh = String(d.getHours()).padStart(2, "0");
        const mm = String(d.getMinutes()).padStart(2, "0");
        return `${y}-${m}-${day} ${hh}:${mm}`;
    };

    const fmtShortDate = (d) => {
        const m = String(d.getMonth() + 1).padStart(2, "0");
        const day = String(d.getDate()).padStart(2, "0");
        return `${m}-${day}`;
    };

    const refModalEl = document.getElementById("summary-ref-price-modal");
    const refModalTitle = document.getElementById("summary-ref-price-modal-label");
    const refTbody = document.getElementById("summary-ref-price-tbody");
    const refChartWrap = document.getElementById("summary-ref-chart-wrap");
    const refChart = document.getElementById("summary-ref-chart");
    const refChartLegend = document.getElementById("summary-ref-chart-legend");
    const refModal = refModalEl && typeof bootstrap !== "undefined"
        ? bootstrap.Modal.getOrCreateInstance(refModalEl)
        : null;

    const renderRefTrendChart = (sourceRows) => {
        if (!refChartWrap || !refChart) return;
        const points = (sourceRows || [])
            .filter((r) => r.x_bjb_datetime && r.x_bj_dj != null && Number(r.x_bj_dj) > 0)
            .map((r) => ({
                date: new Date(r.x_bjb_datetime),
                price: Number(r.x_bj_dj),
                fabh: r.fabh || ""
            }))
            .filter((p) => !Number.isNaN(p.date.getTime()))
            .sort((a, b) => a.date - b.date);

        if (points.length < 2) {
            refChartWrap.classList.add("d-none");
            refChart.innerHTML = "";
            if (refChartLegend) refChartLegend.textContent = "";
            return;
        }

        refChartWrap.classList.remove("d-none");
        const w = 800;
        const h = 200;
        const padL = 52;
        const padR = 16;
        const padT = 16;
        const padB = 36;
        const chartW = w - padL - padR;
        const chartH = h - padT - padB;
        const prices = points.map((p) => p.price);
        const minP = Math.min(...prices);
        const maxP = Math.max(...prices);
        const margin = (maxP - minP) * 0.1 || maxP * 0.1 || 1;
        const yMin = Math.max(0, minP - margin);
        const yMax = maxP + margin;
        const yRange = yMax - yMin || 1;
        const minT = points[0].date.getTime();
        const maxT = points[points.length - 1].date.getTime();
        const tRange = maxT - minT || 1;
        const toX = (t) => padL + ((t - minT) / tRange) * chartW;
        const toY = (price) => padT + chartH - ((price - yMin) / yRange) * chartH;
        const polyline = points.map((p) => `${toX(p.date.getTime()).toFixed(1)},${toY(p.price).toFixed(1)}`).join(" ");
        const circles = points.map((p) => {
            const cx = toX(p.date.getTime()).toFixed(1);
            const cy = toY(p.price).toFixed(1);
            const title = `${fmtShortDate(p.date)} ¥${p.price.toFixed(2)} ${escapeHtml(p.fabh)}`;
            return `<circle cx="${cx}" cy="${cy}" r="4" fill="#0d6efd" stroke="#fff" stroke-width="1"><title>${title}</title></circle>`;
        }).join("");
        const avg = prices.reduce((s, v) => s + v, 0) / prices.length;
        const avgY = toY(avg).toFixed(1);
        const yTicks = [yMin, (yMin + yMax) / 2, yMax];
        const yLabels = yTicks.map((v) => {
            const y = toY(v).toFixed(1);
            return `<text x="${padL - 6}" y="${y}" text-anchor="end" dominant-baseline="middle" font-size="10" fill="#6c757d">¥${v.toFixed(0)}</text>`;
        }).join("");
        const xLabelIndices = [0, Math.floor((points.length - 1) / 2), points.length - 1];
        const xLabels = [...new Set(xLabelIndices)].map((i) => {
            const p = points[i];
            const x = toX(p.date.getTime()).toFixed(1);
            return `<text x="${x}" y="${h - 8}" text-anchor="middle" font-size="10" fill="#6c757d">${fmtShortDate(p.date)}</text>`;
        }).join("");
        refChart.innerHTML = `<svg viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" role="img" aria-label="价格趋势折线图">
            <line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + chartH}" stroke="#dee2e6"/>
            <line x1="${padL}" y1="${padT + chartH}" x2="${padL + chartW}" y2="${padT + chartH}" stroke="#dee2e6"/>
            <line x1="${padL}" y1="${avgY}" x2="${padL + chartW}" y2="${avgY}" stroke="#fd7e14" stroke-dasharray="4 3" opacity="0.8"/>
            <text x="${padL + 4}" y="${Number(avgY) - 4}" font-size="9" fill="#fd7e14">均价</text>
            ${yLabels}
            ${xLabels}
            <polyline points="${polyline}" fill="none" stroke="#0d6efd" stroke-width="2" stroke-linejoin="round"/>
            ${circles}
        </svg>`;
        if (refChartLegend) {
            refChartLegend.textContent = `样本 ${points.length} 条 · 均价 ¥${avg.toFixed(2)}`;
        }
    };

    const openRecentSourcesModal = async (meta) => {
        if (!recentSourcesUrl || !meta?.wzdh) {
            setMessage("该行无型号指纹，无法查询历史价格。", true);
            return;
        }
        if (refModalTitle) {
            refModalTitle.textContent = `最近价格趋势 — ${meta.spec || meta.wzdh}`;
        }
        if (refTbody) {
            refTbody.innerHTML = '<tr><td colspan="8" class="text-center text-muted py-3">加载中…</td></tr>';
        }
        refChartWrap?.classList.add("d-none");
        if (refChart) refChart.innerHTML = "";
        refModal?.show();

        try {
            const url = appendQuery(recentSourcesUrl, { xWzdh: meta.wzdh, take: 10 });
            const response = await fetch(url, { method: "GET" });
            const data = await response.json().catch(() => ({}));
            if (!response.ok || !data.success) {
                throw new Error(data.message || "加载历史价格失败");
            }
            const items = data.items || [];
            if (!refTbody) return;
            if (!items.length) {
                refTbody.innerHTML = '<tr><td colspan="8" class="text-center text-muted py-3">暂无历史价格记录</td></tr>';
                renderRefTrendChart([]);
                return;
            }
            refTbody.innerHTML = items.map((row) => {
                const status = row.isExcluded
                    ? '<span class="badge text-bg-secondary">已剔除</span>'
                    : (row.isInquiryPublish
                        ? '<span class="badge text-bg-info">人工纳入</span>'
                        : (row.isSuspect
                            ? `<span class="badge text-bg-warning" title="${escapeHtml(row.suspectReason || "")}">疑似异常</span>`
                            : '<span class="text-muted">正常</span>'));
                return `<tr>
                    <td>${escapeHtml(row.fabh || "—")}</td>
                    <td class="small">${escapeHtml(row.famc || "—")}</td>
                    <td>${escapeHtml(row.x_mc || "—")}</td>
                    <td class="small">${escapeHtml(row.x_ggxh || "—")}</td>
                    <td class="text-end">${fmt2(row.x_bj_dj)}</td>
                    <td class="text-end">${row.x_sl ?? "—"}</td>
                    <td class="small">${fmtDateTime(row.x_bjb_datetime)}</td>
                    <td>${status}</td>
                </tr>`;
            }).join("");
            renderRefTrendChart(items);
        } catch (err) {
            if (refTbody) {
                refTbody.innerHTML = `<tr><td colspan="8" class="text-center text-danger py-3">${escapeHtml(err.message || "加载失败")}</td></tr>`;
            }
            setMessage(err.message || "加载历史价格失败", true);
        }
    };

    hot = new Handsontable(container, {
        data: [],
        licenseKey: licenseKey || "non-commercial-and-evaluation",
        colHeaders: HEADERS,
        columns: COLUMNS,
        rowHeaders: false,
        stretchH: "all",
        height: calcAmountHeight(),
        manualColumnResize: true,
        selectionMode: "multiple",
        // 允许复制选中单元格（含只读列：名称/型号等）
        copyPaste: true,
        contextMenu: {
            items: {
                copy: { name: "复制" }
            }
        },
        cells(row, col) {
            const total = isTotalRow(row);
            const customerProvided = !total && row < groupMeta.length && groupMeta[row]?.cgf === 0;
            const editable = !globalReadOnly && !total && !customerProvided && (col === COL.FDDS || col === COL.BJ);
            const classes = [];
            if (total) classes.push("htCenter", "fw-semibold");
            if (!total && col === COL.SEQ) classes.push("htCenter");
            if (!total && col === COL.REF && row < groupMeta.length && groupMeta[row]?.ref) {
                classes.push("ht-ref-price-cell");
            }
            if (customerProvided) {
                classes.push("ht-customer-provided-row");
            }
            if (col === COL.CGF) {
                if (!total && !globalReadOnly) classes.push("ht-cgf-cell");
                return {
                    readOnly: globalReadOnly || total,
                    copyable: true,
                    type: total ? "text" : "checkbox",
                    className: (classes.join(" ") + " htCenter").trim()
                };
            }
            return {
                readOnly: !editable,
                copyable: true,
                className: classes.join(" ")
            };
        },
        afterRenderer(TD, row, col) {
            const customerProvided = row >= 0 && row < groupMeta.length && groupMeta[row]?.cgf === 0;
            TD.style.backgroundColor = customerProvided ? "#fde8d0" : "";
            if (customerProvided && col === COL.SEQ) {
                TD.style.fontWeight = "700";
                TD.style.color = "#b85c00";
            } else if (col === COL.SEQ) {
                TD.style.fontWeight = "";
                TD.style.color = "";
            }
        },
        afterGetColHeader(col, TH) {
            TH.classList.remove("ht-ref-price-header", "ht-amount-header");
            if (col === COL.REF) TH.classList.add("ht-ref-price-header");
            if (col === COL.AMOUNT) TH.classList.add("ht-amount-header");
            if (col === COL.CGF) {
                TH.title = "勾选=本厂采购；取消勾选=客户提供（加「(客)」前缀、橙色底、报价清零）";
            }
        },
        afterSelectionEnd() {
            const sel = normalizeHotRanges(hot.getSelected());
            const valid = sel.filter((r) => Number(r[0]) >= 0 && Number(r[2]) >= 0);
            if (valid.length) lastSelectedRanges = valid;
        },
        afterOnCellMouseDown(event, coords) {
            if (coords.row < 0 || isTotalRow(coords.row)) return;
            if (coords.col === COL.SEQ) {
                const ctrl = event.ctrlKey || event.metaKey;
                const lastCol = HEADERS.length - 1;
                if (ctrl && typeof hot.selectCells === "function") {
                    const existing = (hot.getSelected() || []).map((r) => [
                        Math.min(r[0], r[2]),
                        0,
                        Math.max(r[0], r[2]),
                        lastCol
                    ]);
                    existing.push([coords.row, 0, coords.row, lastCol]);
                    hot.selectCells(existing);
                } else if (typeof hot.selectRows === "function") {
                    hot.selectRows(coords.row);
                }
                lastSelectedRanges = normalizeHotRanges(hot.getSelected());
                return;
            }
            if (coords.col !== COL.REF) return;
            const meta = groupMeta[coords.row];
            if (!meta) return;
            hideRefTooltip();
            openRecentSourcesModal(meta).catch((e) => setMessage(e.message || "打开失败", true));
        },
        afterOnCellMouseOver(event, coords, TD) {
            showRefTooltip(coords.row, coords.col, TD);
        },
        afterOnCellMouseOut() {
            hideRefTooltip();
        },
        /** 仅允许从「点数」列拖填；报价列禁止右下角拖填。 */
        beforeAutofill(_selectionData, sourceRange) {
            if (globalReadOnly) return false;
            if (!sourceRange?.from || !sourceRange?.to) return false;
            const minCol = Math.min(sourceRange.from.col, sourceRange.to.col);
            const maxCol = Math.max(sourceRange.from.col, sourceRange.to.col);
            if (minCol !== COL.FDDS || maxCol !== COL.FDDS) {
                setMessage("报价列不支持拖填，请逐格修改；点数可拖填统一设置。", true);
                return false;
            }
        },
        afterChange(changes, source) {
            if (!changes || source === "loadData" || source === "recalc" || source === "rollback") {
                return;
            }
            const isAutofill = source === "Autofill.fill";
            const pending = [];
            changes.forEach(([row, col]) => {
                if (isTotalRow(row) || row >= groupMeta.length) return;
                if (col === COL.CGF) {
                    const meta = groupMeta[row];
                    if (!meta || globalReadOnly) {
                        rollbackCgfCell(row);
                        return;
                    }
                    const checked = hot.getDataAtCell(row, COL.CGF) === true;
                    const intended = checked ? 1 : 0;
                    if (intended === (meta.cgf ?? 1)) return;
                    if (cgfToggleInFlight) {
                        rollbackCgfCell(row);
                        setMessage("正在切换采购标志，请稍候。", true);
                        return;
                    }
                    cgfToggleInFlight = true;
                    runToggleCustomerProvidedForRow(row)
                        .catch((err) => {
                            rollbackCgfCell(row);
                            setMessage(err.message || "标记失败", true);
                        })
                        .finally(() => {
                            cgfToggleInFlight = false;
                        });
                    return;
                }
                if (col !== COL.FDDS && col !== COL.BJ) return;
                const meta = groupMeta[row];
                if (!meta) return;
                if (meta.cgf === 0) {
                    hot.setDataAtCell(row, COL.FDDS, fmt2(meta.fdds), "rollback");
                    hot.setDataAtCell(row, COL.BJ, fmt2(meta.bj), "rollback");
                    return;
                }

                // 防御：拖填不应改到报价列（beforeAutofill 已拦；此处再回滚）
                if (isAutofill && col === COL.BJ) {
                    hot.setDataAtCell(row, COL.BJ, fmt2(meta.bj), "rollback");
                    return;
                }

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
                // 同一行点数+报价同时变时合并为一条
                const existing = pending.find((p) => p.row === row);
                if (existing) {
                    existing.newFdds = newFdds;
                    existing.newBj = newBj;
                } else {
                    pending.push({
                        row,
                        name: meta.name,
                        spec: meta.spec,
                        newFdds,
                        newBj,
                        oldFdds: meta.fdds,
                        oldBj: meta.bj
                    });
                }
            });
            enqueueGroupPriceBatch(pending);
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

    const fmtDateShort = (raw) => {
        if (!raw) return "—";
        const d = new Date(raw);
        if (Number.isNaN(d.getTime())) return "—";
        const y = d.getFullYear();
        const m = String(d.getMonth() + 1).padStart(2, "0");
        const day = String(d.getDate()).padStart(2, "0");
        return `${y}-${m}-${day}`;
    };

    const escapeHtml = (s) =>
        String(s ?? "")
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;");

    const buildSyncSummaryText = (preview) => {
        const parts = [
            `范围：全单纳入历史来源`,
            `约 ${preview.publishCandidateCount ?? ((preview.insertCount ?? 0) + (preview.updateCount ?? 0))} 个型号将参与聚合`,
            `相对历史：新增 ${preview.insertCount ?? 0} / 覆盖 ${preview.updateCount ?? 0}`,
            `跳过 0 价明细 ${preview.zeroPriceSkipped ?? 0} 行`
        ];
        if ((preview.noSpecSkipped ?? 0) > 0) {
            parts.push(`无规格 ${preview.noSpecSkipped}`);
        }
        if ((preview.conflictFingerprintCount ?? 0) > 0) {
            parts.push(`同指纹多价冲突 ${preview.conflictFingerprintCount}`);
        }
        return parts.join("；") + "。测试/临时报价单请勿纳入。";
    };

    const setPriceSourceUi = (included) => {
        isInPriceSource = !!included;
        includeSourceBtn?.classList.toggle("d-none", isInPriceSource);
        excludeSourceBtn?.classList.toggle("d-none", !isInPriceSource);
        if (summaryPriceSourceBadge) {
            if (isInPriceSource) {
                summaryPriceSourceBadge.classList.remove("d-none", "bg-light", "text-muted");
                summaryPriceSourceBadge.classList.add("bg-success-subtle", "text-success-emphasis", "border-success-subtle");
                summaryPriceSourceBadge.innerHTML = '<i class="bi bi-bookmark-check me-1"></i>已纳入历史来源';
            } else {
                summaryPriceSourceBadge.classList.add("d-none");
            }
        }
    };

    const renderLargeChanges = (items) => {
        if (!syncHistoryTbody) return;
        const rows = items || [];
        if (!rows.length) {
            syncHistoryTbody.innerHTML = '<tr><td colspan="7" class="text-center text-muted py-3">无超 50% 变价项</td></tr>';
            return;
        }
        syncHistoryTbody.innerHTML = rows.map((r) => {
            const pct = Number(r.changePercent);
            const pctText = Number.isFinite(pct) ? `${pct > 0 ? "+" : ""}${pct.toFixed(1)}%` : "—";
            return `<tr>
                <td>${escapeHtml(r.x_mc || "—")}</td>
                <td class="small">${escapeHtml(r.x_ggxh || "—")}</td>
                <td class="text-end">${fmt2(r.historyLastPrice)}</td>
                <td class="small">${escapeHtml(r.historyLastFabh || "—")}</td>
                <td class="small">${fmtDateShort(r.historyLastDate)}</td>
                <td class="text-end">${fmt2(r.currentPrice)}</td>
                <td class="text-end fw-semibold">${pctText}</td>
            </tr>`;
        }).join("");
    };

    const postSourceJson = async (url, confirmLargeChanges) => {
        const token = getAntiForgeryToken();
        const response = await fetch(url, {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                ...(token ? { RequestVerificationToken: token } : {})
            },
            body: JSON.stringify({
                fabh: quotationNo,
                confirmLargeChanges: !!confirmLargeChanges
            })
        });
        const text = await response.text();
        let data;
        try {
            data = JSON.parse(text);
        } catch {
            throw new Error(response.ok ? "服务器返回格式异常" : (text.slice(0, 120) || `HTTP ${response.status}`));
        }
        return { response, data };
    };

    const executeIncludeSource = async (confirmLargeChanges) => {
        const url = (includeSourceBtn?.dataset.includeUrl || includeSourceUrl || "").trim();
        if (!url || !quotationNo) {
            setMessage("纳入接口未配置。", true);
            return;
        }
        if (includeSourceBtn) includeSourceBtn.disabled = true;
        if (syncHistoryConfirmBtn) syncHistoryConfirmBtn.disabled = true;
        setMessage("正在纳入历史来源并刷新…", false);
        try {
            const { data } = await postSourceJson(url, confirmLargeChanges);
            if (!data.success) {
                if (data.requiresLargeChangeConfirm && data.preview) {
                    const preview = data.preview;
                    if (syncHistorySummaryEl) {
                        syncHistorySummaryEl.textContent = buildSyncSummaryText(preview);
                    }
                    renderLargeChanges(preview.largeChanges || []);
                    if (syncHistoryModalEl && typeof bootstrap !== "undefined" && bootstrap.Modal) {
                        bootstrap.Modal.getOrCreateInstance(syncHistoryModalEl).show();
                    }
                    setMessage(data.message || "请确认大幅变价后再纳入。", true);
                    return;
                }
                throw new Error(data.message || "纳入失败");
            }
            if (syncHistoryModalEl && typeof bootstrap !== "undefined" && bootstrap.Modal) {
                bootstrap.Modal.getInstance(syncHistoryModalEl)?.hide();
            }
            setPriceSourceUi(true);
            setMessage(data.message || "已纳入历史来源。", false);
        } finally {
            if (includeSourceBtn) includeSourceBtn.disabled = false;
            if (syncHistoryConfirmBtn) syncHistoryConfirmBtn.disabled = false;
        }
    };

    const startIncludeSource = async () => {
        const previewUrl = (includeSourceBtn?.dataset.previewUrl || previewSyncHistoryUrl || "").trim();
        if (!previewUrl || !quotationNo) {
            setMessage("纳入预览接口未配置。", true);
            return;
        }

        if (!confirm(
            "将把本报价单纳入历史价格有效来源，并立即重新生成历史价格。\n"
            + "测试/临时报价单请勿使用。\n\n是否继续预检？"
        )) {
            setMessage("已取消纳入。", false);
            return;
        }

        if (includeSourceBtn) includeSourceBtn.disabled = true;
        setMessage("正在预检相对历史价的变动…", false);
        try {
            const { data } = await postSourceJson(previewUrl, false);
            if (!data.success || !data.preview) {
                throw new Error(data.message || "预检失败");
            }
            const preview = data.preview;
            if (preview.requiresLargeChangeConfirm && (preview.largeChanges || []).length > 0) {
                if (syncHistorySummaryEl) {
                    syncHistorySummaryEl.textContent = buildSyncSummaryText(preview);
                }
                renderLargeChanges(preview.largeChanges);
                if (syncHistoryModalEl && typeof bootstrap !== "undefined" && bootstrap.Modal) {
                    bootstrap.Modal.getOrCreateInstance(syncHistoryModalEl).show();
                } else if (confirm(`有 ${(preview.largeChanges || []).length} 个元件相对历史最新价变动超过 50%。\n确认纳入？`)) {
                    await executeIncludeSource(true);
                } else {
                    setMessage("已取消纳入。", false);
                }
                return;
            }

            if (!confirm(buildSyncSummaryText(preview) + "\n\n确认纳入并刷新？")) {
                setMessage("已取消纳入。", false);
                return;
            }
            await executeIncludeSource(false);
        } finally {
            if (includeSourceBtn) includeSourceBtn.disabled = false;
        }
    };

    const startExcludeSource = async () => {
        const url = (excludeSourceBtn?.dataset.excludeUrl || excludeSourceUrl || "").trim();
        if (!url || !quotationNo) {
            setMessage("移出接口未配置。", true);
            return;
        }
        if (!confirm("将本报价单移出历史价格有效来源，并立即重新生成历史价格。\n是否继续？")) {
            setMessage("已取消移出。", false);
            return;
        }
        if (excludeSourceBtn) excludeSourceBtn.disabled = true;
        setMessage("正在移出历史来源并刷新…", false);
        try {
            const { data } = await postSourceJson(url, false);
            if (!data.success) {
                throw new Error(data.message || "移出失败");
            }
            setPriceSourceUi(false);
            setMessage(data.message || "已移出历史来源。", false);
        } finally {
            if (excludeSourceBtn) excludeSourceBtn.disabled = false;
        }
    };

    includeSourceBtn?.addEventListener("click", () => {
        startIncludeSource().catch((e) => setMessage(e.message || "纳入失败", true));
    });
    excludeSourceBtn?.addEventListener("click", () => {
        startExcludeSource().catch((e) => setMessage(e.message || "移出失败", true));
    });
    syncHistoryConfirmBtn?.addEventListener("click", () => {
        executeIncludeSource(true).catch((e) => setMessage(e.message || "纳入失败", true));
    });

    window.PanelFlowFillSummary = {
        activate: async () => {
            await loadGroups(currentNameFilter, currentEmptyNameOnly);
            requestAnimationFrame(() => {
                hot?.updateSettings({ height: calcAmountHeight() });
                hot?.render();
            });
        },
        refreshLayout: () => {
            if (!hot) return;
            hot.updateSettings({ height: calcAmountHeight() });
            hot.render();
        },
        isActive: () => priceWorkspace?.classList.contains("view-mode-summary") === true
    };

    /** 将当前选区复制为制表符分隔文本（兼容只读格 / 工具栏抢焦点）。 */
    const copySelectionToClipboard = async () => {
        if (!hot) return false;
        const ranges = hot.getSelected() || lastSelectedRanges;
        if (!ranges || ranges.length === 0) return false;

        const rowMap = new Map(); // row -> { minC, maxC }
        ranges.forEach((range) => {
            if (!range || range.length < 4) return;
            const r0 = Math.min(range[0], range[2]);
            const r1 = Math.max(range[0], range[2]);
            const c0 = Math.min(range[1], range[3]);
            const c1 = Math.max(range[1], range[3]);
            for (let r = r0; r <= r1; r++) {
                if (r < 0 || isTotalRow(r)) continue;
                const prev = rowMap.get(r);
                if (!prev) rowMap.set(r, { minC: c0, maxC: c1 });
                else {
                    prev.minC = Math.min(prev.minC, c0);
                    prev.maxC = Math.max(prev.maxC, c1);
                }
            }
        });
        if (rowMap.size === 0) return false;

        const sortedRows = [...rowMap.keys()].sort((a, b) => a - b);
        const globalMinC = Math.min(...[...rowMap.values()].map((v) => v.minC));
        const globalMaxC = Math.max(...[...rowMap.values()].map((v) => v.maxC));
        const lines = sortedRows.map((r) => {
            const cells = [];
            for (let c = globalMinC; c <= globalMaxC; c++) {
                const v = hot.getDataAtCell(r, c);
                cells.push(v == null ? "" : String(v));
            }
            return cells.join("\t");
        });
        const text = lines.join("\n");
        try {
            if (navigator.clipboard?.writeText) {
                await navigator.clipboard.writeText(text);
            } else {
                const ta = document.createElement("textarea");
                ta.value = text;
                ta.style.position = "fixed";
                ta.style.left = "-9999px";
                document.body.appendChild(ta);
                ta.select();
                document.execCommand("copy");
                document.body.removeChild(ta);
            }
            setMessage(`已复制 ${sortedRows.length} 行到剪贴板。`, false);
            return true;
        } catch {
            setMessage("复制失败，请检查浏览器剪贴板权限。", true);
            return false;
        }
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
        if (mod && (e.key === "c" || e.key === "C")) {
            const tag = (e.target?.tagName || "").toLowerCase();
            if (tag === "input" || tag === "textarea") return;
            // 主动复制选区，避免只读格/失焦时无法 Ctrl+C
            if (hot?.getSelected()?.length || lastSelectedRanges?.length) {
                e.preventDefault();
                copySelectionToClipboard().catch(() => { });
            }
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
