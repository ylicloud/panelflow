(() => {
    const config = () => window.quotationEditConfig || {};
    const keywordInput = document.getElementById("customerKeyword");
    const searchBtn = document.getElementById("customerSearchBtn");
    const hint = document.getElementById("customerSearchHint");
    const resultBox = document.getElementById("customerSearchResult");
    const companyNoInput = document.getElementById("CustomerNo");
    const companyNameInput = document.getElementById("CustomerName");
    const aliasInput = document.getElementById("CustomerAlias");
    const contactSelect = document.getElementById("ContactId");
    const contactHint = document.getElementById("contactSelectHint");
    const renameForm = document.getElementById("renameFabhForm");

    function setHint(text, isError = false) {
        if (!hint) return;
        hint.textContent = text;
        hint.className = isError ? "small text-danger mt-1" : "small text-muted mt-1";
    }

    function setContactHint(text, isError = false) {
        if (!contactHint) return;
        contactHint.textContent = text;
        contactHint.className = isError ? "small text-danger mt-1" : "small text-muted mt-1";
    }

    function clearResult() {
        if (!resultBox) return;
        resultBox.innerHTML = "";
        resultBox.classList.add("d-none");
    }

    function resetContactSelect(message) {
        if (!contactSelect) return;
        contactSelect.innerHTML = '<option value="">请先选择客户</option>';
        contactSelect.disabled = true;
        if (message) setContactHint(message);
    }

    function formatContactLabel(item) {
        const name = item.contactName || "";
        const phone = item.phone || "";
        const title = item.title || "";
        const def = item.isDefault ? " [默认]" : "";
        const parts = [name];
        if (phone) parts.push(phone);
        if (title) parts.push(title);
        return `${parts.join(" / ")}${def}`;
    }

    async function loadContacts(companyNo, preferredContactId) {
        if (!contactSelect) return;

        const urlBase = config().searchContactsUrl;
        if (!urlBase) {
            setContactHint("联系人接口未配置", true);
            return;
        }

        if (!companyNo) {
            resetContactSelect("请先选择客户");
            return;
        }

        contactSelect.disabled = true;
        contactSelect.innerHTML = '<option value="">加载中...</option>';
        setContactHint("正在加载联系人...");

        try {
            const url = `${urlBase}?companyNo=${encodeURIComponent(companyNo)}`;
            const response = await fetch(url, { method: "GET" });
            if (!response.ok) {
                resetContactSelect("加载联系人失败");
                setContactHint("加载联系人失败，请稍后重试", true);
                return;
            }

            const list = await response.json();
            contactSelect.innerHTML = "";

            if (!Array.isArray(list) || list.length === 0) {
                const opt = document.createElement("option");
                opt.value = "";
                opt.textContent = "该客户暂无联系人";
                contactSelect.appendChild(opt);
                contactSelect.disabled = true;
                setContactHint("暂无联系人，请先在客户管理中维护", true);
                return;
            }

            const empty = document.createElement("option");
            empty.value = "";
            empty.textContent = "请选择联系人";
            contactSelect.appendChild(empty);

            let defaultId = null;
            list.forEach(item => {
                const opt = document.createElement("option");
                opt.value = String(item.id);
                opt.textContent = formatContactLabel(item);
                contactSelect.appendChild(opt);
                if (item.isDefault) defaultId = item.id;
            });

            contactSelect.disabled = false;
            const preferred = preferredContactId != null && preferredContactId !== ""
                ? String(preferredContactId)
                : "";
            if (preferred && [...contactSelect.options].some(o => o.value === preferred)) {
                contactSelect.value = preferred;
            } else if (defaultId != null) {
                contactSelect.value = String(defaultId);
            }

            setContactHint(`共 ${list.length} 位联系人，数据来自客户管理`);
        } catch {
            resetContactSelect("加载联系人异常");
            setContactHint("加载联系人异常，请稍后重试", true);
        }
    }

    function chooseCustomer(item) {
        if (companyNoInput) companyNoInput.value = item.companyNo || "";
        if (companyNameInput) companyNameInput.value = item.companyName || "";
        if (aliasInput) aliasInput.value = item.alias || "";
        clearResult();
        setHint(`已选择：${companyNameInput?.value || ""} (${aliasInput?.value || ""})`);
        loadContacts(item.companyNo || "", null);
    }

    async function search() {
        if (!keywordInput) return;
        const keyword = (keywordInput.value || "").trim();
        clearResult();
        if (!keyword) {
            setHint("请输入搜索关键字", true);
            return;
        }

        const searchUrl = config().searchCustomersUrl;
        if (!searchUrl) {
            setHint("搜索地址未配置", true);
            return;
        }

        setHint("搜索中...");
        try {
            const url = `${searchUrl}?keyword=${encodeURIComponent(keyword)}`;
            const response = await fetch(url, { method: "GET" });
            if (!response.ok) {
                setHint("搜索失败，请稍后重试", true);
                return;
            }

            const list = await response.json();
            if (!Array.isArray(list) || list.length === 0) {
                setHint("未找到匹配客户", true);
                return;
            }

            list.forEach(item => {
                const button = document.createElement("button");
                button.type = "button";
                button.className = "list-group-item list-group-item-action";
                button.textContent = `${item.companyName} (${item.alias}) [${item.companyNo}]`;
                button.addEventListener("click", () => chooseCustomer(item));
                resultBox.appendChild(button);
            });
            resultBox.classList.remove("d-none");
            setHint(`找到 ${list.length} 条，请点击选择`);
        } catch {
            setHint("搜索异常，请稍后重试", true);
        }
    }

    if (searchBtn) searchBtn.addEventListener("click", search);
    if (keywordInput) {
        keywordInput.addEventListener("keydown", e => {
            if (e.key === "Enter") {
                e.preventDefault();
                search();
            }
        });
    }

    if (renameForm) {
        renameForm.addEventListener("submit", e => {
            const input = document.getElementById("newQuotationNo");
            const submitBtn = document.getElementById("renameFabhSubmitBtn");
            const newNo = (input?.value || "").trim();
            if (!newNo) {
                e.preventDefault();
                alert("请输入新方案编号");
                return;
            }
            if (!confirm("改号后无法通过本页面撤销，是否继续？")) {
                e.preventDefault();
                return;
            }
            if (submitBtn && !submitBtn.disabled) {
                submitBtn.disabled = true;
                submitBtn.innerHTML =
                    '<span class="spinner-border spinner-border-sm me-1" role="status" aria-hidden="true"></span>正在修改...';
            }
        });
    }

    // 编辑页已有客户时，预加载联系人并回显已选 ContactId
    const initialCompanyNo = (companyNoInput?.value || "").trim();
    const initialContactId = config().initialContactId;
    if (initialCompanyNo) {
        loadContacts(initialCompanyNo, initialContactId);
    } else {
        resetContactSelect("请先选择客户");
    }
})();
