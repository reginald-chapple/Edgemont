---
name: htmx-scripting-components-and-extensions
description: >-
  Guides htmx 4.x client-side scripting, Web Components, and extensions:
  colon-namespaced htmx:* events (htmx:after:init, htmx:config:request,
  htmx:response:error, htmx:abort), the htmx JS object API (ajax, process,
  swap, onLoad, trigger, registerExtension, timeout), hx-on:* inline handlers,
  hx-live DOM reactivity (q() & :text), Alpine.js (hx-alpine-compat), 3rd-party
  widget initialization via htmx.onLoad(), Web Components & Shadow DOM
  (htmx.process(shadow), host, global), and the 17 official htmx 4 extensions.
  Use when integrating JS, Web Components, or extensions with htmx 4.
---

# htmx 4 Client-Side Scripting, Web Components & Extensions

Authoritative htmx 4.x JavaScript interop, Web Component, and extension guide distilled from the official **htmx 4.0.2 Documentation** (*Client-Side Scripting*, *Web Components*, and *Extensions*).

> **Scope Distinction:** Use **`htmx-scripting-components-and-extensions`** for `htmx:*` events, `htmx.*` JS API, `hx-on:*`, `hx-live`, Alpine.js, 3rd-party widgets, Web Components/Shadow DOM, and official/custom extensions. Use **`htmx-core-requests-and-swapping`** for declarative HTML requests/swaps; **`htmx-streaming-and-realtime`** for `hx-sse`/`hx-ws`/`hx-multipart`; and **`htmx-security-debugging-and-migration`** for strict CSP (`hx-csp` / `eval` rules), `htmx.config.logAll`, and 2.x -> 4.x event migration.

## High-Priority Scripting, Web Component & Extension Rules

### 1. Mount 3rd-Party JS Widgets via `htmx.onLoad()` & Events
- **Always initialize 3rd-party widgets inside `htmx.onLoad((content) => ...)`:** Runs on initial page load AND whenever htmx swaps new HTML into the DOM. Scope queries to `content.querySelectorAll(...)` so existing widgets aren't double-initialized!
- **Drive htmx from custom DOM events:** If a JS library or Web Component emits a DOM event (e.g., `end` from SortableJS), wire it directly via `hx-trigger="end"`. Trigger htmx requests imperatively with `htmx.ajax()` or dispatch events with `htmx.trigger()`.
- **Use htmx 4 colon-namespaced event names:** e.g., `htmx:after:init`, `htmx:config:request`, `htmx:response:error`, `htmx:abort` (not htmx 2 camelCase names!).

### 2. Inline Scripting (`hx-on:*`, `hx-live`, Alpine.js) & CSP Awareness
- **`hx-on:<event>` supports async code and exposes `this`, `event`, `event.detail` properties (incl. `ctx`), and bare `htmx` methods (`find()`, `timeout()`, `trigger()`):** Remember `hx-on:*` uses `new Function()`—under strict CSP without `unsafe-eval`, either use external JS listeners (`htmx.on()`/`addEventListener`) or load the `hx-csp` extension with `safeEval:true`.
- **`hx-live` (new in htmx 4)** adds DOM-oriented reactivity (`q('previous input').value` and `:text="..."`) without a separate framework. When pairing with Alpine.js, load **`hx-alpine-compat`** (and add `"style"` to `morphIgnore` under strict `style-src` CSP).

### 3. Web Components & Shadow DOM Boundaries
- **htmx does NOT auto-initialize Web Components:** Always call **`htmx.process(shadow)`** (or `htmx.process(this)` for light DOM) inside `connectedCallback()`.
- **Cross Shadow DOM boundaries explicitly:** Selectors inside a Shadow Root only match inside that Shadow Root—use `hx-target="host"` to target the custom element itself, or **`hx-target="global #target"`** to target an element in the main document!

### 4. Loading Official Extensions (`htmax.js` or Per-Extension Scripts)
- Load extension scripts *after* `htmx.min.js` (or import `'htmx.org/dist/ext/...'`, or use the all-in-one **`htmax.js`** bundle). Register custom extensions with `htmx.registerExtension()`.

## Quick Interop Snippets

```javascript
// 1. Initialize 3rd-party widgets cleanly on every htmx swap
htmx.onLoad((content) => {
  content.querySelectorAll('.sortable').forEach((el) => new Sortable(el, { animation: 150 }));
});

// 2. Web Component with Shadow DOM + htmx.process()
customElements.define('my-counter', class extends HTMLElement {
  connectedCallback() {
    const shadow = this.attachShadow({ mode: 'open' });
    shadow.innerHTML = `<button hx-post="/inc" hx-target="global #total">+1</button>`;
    htmx.process(shadow);
  }
});
```

## References
- [`htmx:*` Events, `htmx` JS API, `hx-on:*`, `hx-live` & 3rd-Party JS](./references/events-js-api-and-inline-scripting.md) — Complete 12-method `htmx` API table, `hx-on:*` scope rules, `hx-live`, Alpine.js (`hx-alpine-compat`), and `htmx.onLoad()`.
- [Web Components, `htmx.process()` & Shadow DOM Targeting](./references/web-components-and-shadow-dom.md) — `connectedCallback()` initialization, `host` vs `global <selector>`, and event-driven client-island boundaries.
- [Official htmx 4 Extensions Catalog & Loading](./references/core-extensions-catalog.md) — All 17 built-in extensions (Streaming, UX, Performance, Swaps, Compatibility, Security), `htmax.js`, and `htmx.registerExtension()`.
