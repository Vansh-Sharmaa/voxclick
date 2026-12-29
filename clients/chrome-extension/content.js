(() => {
  if (window.__voxclickBridgeInstalled) return;
  window.__voxclickBridgeInstalled = true;

  function buildSelectorHint(el) {
    if (el.id) return `#${CSS.escape(el.id)}`;
    const testId = el.getAttribute("data-testid") || el.getAttribute("data-test");
    if (testId) {
      const attr = el.hasAttribute("data-testid") ? "data-testid" : "data-test";
      return `${el.tagName.toLowerCase()}[${attr}="${CSS.escape(testId)}"]`;
    }
    const name = el.getAttribute("name");
    if (name) return `${el.tagName.toLowerCase()}[name="${CSS.escape(name)}"]`;
    const aria = el.getAttribute("aria-label");
    if (aria) return `${el.tagName.toLowerCase()}[aria-label="${CSS.escape(aria)}"]`;
    const placeholder = el.getAttribute("placeholder");
    if (placeholder) return `${el.tagName.toLowerCase()}[placeholder="${CSS.escape(placeholder)}"]`;
    return el.tagName.toLowerCase();
  }

  function readPage(params) {
    const maxLength =
      params && typeof params.maxLength === "number" && params.maxLength > 0
        ? params.maxLength
        : 16000;
    const rawText = (document.body && document.body.innerText) || "";
    const text = rawText.trim().slice(0, maxLength);

    const interactiveNodes = document.querySelectorAll(
      "a[href], button, input, textarea, select, [role='button'], [role='link'], [tabindex]"
    );
    const interactive = [];
    for (const el of interactiveNodes) {
      if (interactive.length >= 100) break;
      const rect = el.getBoundingClientRect();
      if (rect.width <= 0 && rect.height <= 0) continue;
      interactive.push({
        tag: el.tagName.toLowerCase(),
        selector: buildSelectorHint(el),
        text: (el.innerText || el.value || el.getAttribute("aria-label") || "").trim().slice(0, 120),
        role: el.getAttribute("role") || "",
        type: el.getAttribute("type") || "",
        rect: {
          x: Math.round(rect.x),
          y: Math.round(rect.y),
          width: Math.round(rect.width),
          height: Math.round(rect.height),
        },
      });
    }

    return {
      title: document.title || "",
      url: location.href,
      text,
      truncated: rawText.trim().length > text.length,
      interactive,
    };
  }

  function requireElement(selector) {
    if (!selector || typeof selector !== "string") {
      throw new Error("selector is required");
    }
    const el = document.querySelector(selector);
    if (!el) {
      throw new Error(`element not found for selector: ${selector}`);
    }
    return el;
  }

  function clickSelector(params) {
    const selector = params && params.selector;
    const el = requireElement(selector);
    el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
    if (typeof el.focus === "function") {
      el.focus({ preventScroll: true });
    }
    el.click();
    return {
      clicked: true,
      selector,
      tagName: el.tagName.toLowerCase(),
      text: (el.innerText || el.value || "").trim().slice(0, 120),
    };
  }

  function setNativeValue(el, value) {
    const proto =
      el instanceof HTMLTextAreaElement
        ? HTMLTextAreaElement.prototype
        : el instanceof HTMLInputElement
          ? HTMLInputElement.prototype
          : null;
    const descriptor = proto ? Object.getOwnPropertyDescriptor(proto, "value") : null;
    if (descriptor && typeof descriptor.set === "function") {
      descriptor.set.call(el, value);
    } else {
      el.value = value;
    }
  }

  function typeSelector(params) {
    const selector = params && params.selector;
    const text = params && typeof params.text === "string" ? params.text : "";
    const clear = !params || params.clear !== false;
    const submit = Boolean(params && params.submit);

    const el = requireElement(selector);
    el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
    if (typeof el.focus === "function") {
      el.focus({ preventScroll: true });
    }

    if (el.isContentEditable) {
      el.textContent = clear ? text : (el.textContent || "") + text;
    } else if ("value" in el) {
      const next = clear ? text : String(el.value || "") + text;
      setNativeValue(el, next);
    } else {
      throw new Error(`element is not editable: ${selector}`);
    }

    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));

    if (submit) {
      const form = el.form || el.closest("form");
      if (form && typeof form.requestSubmit === "function") {
        form.requestSubmit();
      } else {
        el.dispatchEvent(
          new KeyboardEvent("keydown", { key: "Enter", code: "Enter", keyCode: 13, bubbles: true })
        );
        el.dispatchEvent(
          new KeyboardEvent("keyup", { key: "Enter", code: "Enter", keyCode: 13, bubbles: true })
        );
      }
    }

    return {
      typed: true,
      selector,
      length: text.length,
    };
  }

  function scrollPage(params) {
    const p = params || {};
    const amount = typeof p.amount === "number" ? p.amount : 500;
    let dx = typeof p.dx === "number" ? p.dx : 0;
    let dy = typeof p.dy === "number" ? p.dy : 0;

    if (p.direction && dx === 0 && dy === 0) {
      switch (String(p.direction).toLowerCase()) {
        case "down":
          dy = amount;
          break;
        case "up":
          dy = -amount;
          break;
        case "right":
          dx = amount;
          break;
        case "left":
          dx = -amount;
          break;
        case "top":
          window.scrollTo({ top: 0, behavior: "instant" });
          return { scrolled: true, scrollX: window.scrollX, scrollY: window.scrollY };
        case "bottom":
          window.scrollTo({
            top: document.documentElement.scrollHeight,
            behavior: "instant",
          });
          return { scrolled: true, scrollX: window.scrollX, scrollY: window.scrollY };
        default:
          throw new Error(`unsupported scroll direction: ${p.direction}`);
      }
    }

    if (p.selector) {
      const el = requireElement(p.selector);
      el.scrollBy({ left: dx, top: dy, behavior: "instant" });
      return { scrolled: true, scrollX: el.scrollLeft, scrollY: el.scrollTop };
    }

    window.scrollBy({ left: dx, top: dy, behavior: "instant" });
    return { scrolled: true, scrollX: window.scrollX, scrollY: window.scrollY };
  }

  function selectOption(params) {
    const selector = params && params.selector;
    const value = params && typeof params.value === "string" ? params.value : "";
    const el = requireElement(selector);
    if (!(el instanceof HTMLSelectElement)) {
      throw new Error(`element is not a <select>: ${selector}`);
    }
    const options = Array.from(el.options);
    const match =
      options.find((opt) => opt.value === value) ||
      options.find((opt) => (opt.text || "").trim().toLowerCase() === value.trim().toLowerCase());
    if (!match) {
      throw new Error(`option not found: ${value}`);
    }
    el.value = match.value;
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return {
      selected: true,
      selector,
      value: el.value,
      label: (match.text || "").trim(),
    };
  }

  function extractPage(params) {
    const p = params || {};
    const mode = String(p.mode || "all").toLowerCase();
    const maxItems = typeof p.maxItems === "number" && p.maxItems > 0 ? Math.min(p.maxItems, 300) : 80;
    const maxLength = typeof p.maxLength === "number" && p.maxLength > 0 ? p.maxLength : 12000;
    const scope = p.selector ? document.querySelector(p.selector) : document;
    if (!scope) {
      throw new Error(`element not found for selector: ${p.selector}`);
    }
    const clean = (value, limit) => String(value || "").replace(/\s+/g, " ").trim().slice(0, limit || 200);
    const absUrl = (raw) => {
      try {
        return new URL(raw, location.href).href;
      } catch (_err) {
        return String(raw || "");
      }
    };

    if (mode === "probe") {
      const el = p.selector ? document.querySelector(p.selector) : null;
      return {
        exists: Boolean(el),
        selector: String(p.selector || ""),
        tag: el ? el.tagName.toLowerCase() : "",
        text: el ? clean(el.innerText || el.value || "", 300) : "",
      };
    }

    const meta = () => {
      const og = {};
      for (const node of document.querySelectorAll("meta[property^='og:'], meta[name^='twitter:']")) {
        const key = node.getAttribute("property") || node.getAttribute("name");
        if (key && !og[key]) og[key] = clean(node.getAttribute("content") || "", 300);
      }
      const canonical = document.querySelector("link[rel='canonical']");
      const description = document.querySelector("meta[name='description']");
      return {
        title: document.title || "",
        url: location.href,
        description: description ? clean(description.getAttribute("content") || "", 500) : "",
        canonical: canonical ? absUrl(canonical.getAttribute("href") || "") : "",
        openGraph: og,
      };
    };

    const headings = () => {
      const out = [];
      for (const el of scope.querySelectorAll("h1, h2, h3, h4, h5, h6")) {
        if (out.length >= maxItems) break;
        const text = clean(el.innerText || "", 200);
        if (text) out.push({ level: Number(el.tagName.slice(1)), text });
      }
      return out;
    };

    const links = () => {
      const out = [];
      const seen = new Set();
      for (const el of scope.querySelectorAll("a[href]")) {
        if (out.length >= maxItems) break;
        const href = absUrl(el.getAttribute("href") || "");
        if (!href || seen.has(href)) continue;
        seen.add(href);
        out.push({ href, text: clean(el.innerText || el.getAttribute("aria-label") || "", 160) });
      }
      return out;
    };

    const images = () => {
      const out = [];
      for (const el of scope.querySelectorAll("img")) {
        if (out.length >= maxItems) break;
        const src = absUrl(el.currentSrc || el.getAttribute("src") || el.getAttribute("data-src") || "");
        if (!src) continue;
        out.push({
          src,
          alt: clean(el.getAttribute("alt") || "", 160),
          width: el.naturalWidth || 0,
          height: el.naturalHeight || 0,
        });
      }
      return out;
    };

    const tables = () => {
      const out = [];
      for (const table of scope.querySelectorAll("table")) {
        if (out.length >= 10) break;
        const headers = [];
        const firstRow = table.querySelector("tr");
        if (firstRow) {
          for (const cell of Array.from(firstRow.children).slice(0, 30)) {
            headers.push(clean(cell.innerText || cell.textContent || "", 120));
          }
        }
        const rows = [];
        for (const tr of table.querySelectorAll("tr")) {
          if (rows.length >= Math.min(maxItems, 120)) break;
          const cells = [];
          for (const td of Array.from(tr.children).slice(0, 30)) {
            cells.push(clean(td.innerText || td.textContent || "", 180));
          }
          if (cells.some((c) => c)) rows.push(cells);
        }
        const caption = table.caption ? clean(table.caption.innerText || "", 160) : "";
        out.push({ caption, headers, rows });
      }
      return out;
    };

    const forms = () => {
      const out = [];
      const inputs = scope.querySelectorAll("input, textarea, select");
      for (const el of inputs) {
        if (out.length >= maxItems) break;
        const tag = el.tagName.toLowerCase();
        const type = (el.getAttribute("type") || (tag === "input" ? "text" : tag)).toLowerCase();
        const isPassword = type === "password";
        const field = {
          tag,
          type,
          name: el.getAttribute("name") || "",
          id: el.id || "",
          placeholder: clean(el.getAttribute("placeholder") || "", 120),
          ariaLabel: clean(el.getAttribute("aria-label") || "", 120),
          required: Boolean(el.required),
          selector: buildSelectorHint(el),
          value: type === "checkbox" || type === "radio" ? String(Boolean(el.checked)) : isPassword ? "" : clean(el.value || "", 160),
        };
        if (tag === "select") {
          field.options = Array.from(el.options)
            .slice(0, 40)
            .map((opt) => ({ value: opt.value, label: clean(opt.text || "", 100) }));
        }
        const form = el.form || el.closest("form");
        if (form && !field.formAction) {
          field.formAction = clean(form.getAttribute("action") || "", 200);
          field.formMethod = clean(form.getAttribute("method") || "get", 10);
        }
        out.push(field);
      }
      const formNodes = scope.querySelectorAll("form");
      const formSummaries = [];
      for (const form of formNodes) {
        if (formSummaries.length >= 20) break;
        formSummaries.push({
          action: absUrl(form.getAttribute("action") || ""),
          method: clean(form.getAttribute("method") || "get", 10),
          fields: form.querySelectorAll("input, textarea, select").length,
        });
      }
      return { fields: out, forms: formSummaries };
    };

    const text = () => {
      const raw = ((scope === document ? document.body && document.body.innerText : scope.innerText) || "").trim();
      return { text: raw.slice(0, maxLength), textTruncated: raw.length > maxLength };
    };

    const base = meta();
    if (mode === "text") return { ...base, ...text() };
    if (mode === "meta") return base;
    if (mode === "headings") return { ...base, headings: headings() };
    if (mode === "links") return { ...base, links: links() };
    if (mode === "images") return { ...base, images: images() };
    if (mode === "tables") return { ...base, tables: tables() };
    if (mode === "forms") return { ...base, ...forms() };
    if (mode === "all") {
      return {
        ...base,
        headings: headings(),
        links: links(),
        images: images(),
        tables: tables(),
        ...forms(),
        ...text(),
      };
    }
    throw new Error(`unsupported extract mode: ${mode}`);
  }

  chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
    if (!message || typeof message !== "object") return false;
    try {
      let result;
      switch (message.action) {
        case "read_page":
          result = readPage(message.params);
          break;
        case "click_selector":
          result = clickSelector(message.params);
          break;
        case "type_selector":
          result = typeSelector(message.params);
          break;
        case "select_option":
          result = selectOption(message.params);
          break;
        case "scroll":
          result = scrollPage(message.params);
          break;
        case "extract":
          result = extractPage(message.params);
          break;
        default:
          sendResponse({ ok: false, error: `unknown action: ${String(message.action)}` });
          return false;
      }
      sendResponse({ ok: true, result });
    } catch (err) {
      sendResponse({ ok: false, error: String(err && err.message ? err.message : err) });
    }
    return false;
  });
})();
