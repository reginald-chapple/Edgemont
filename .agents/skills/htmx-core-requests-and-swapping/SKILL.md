---
name: htmx-core-requests-and-swapping
description: >-
  Guides htmx 4.x core hypermedia authoring: HTTP verb attributes (hx-get,
  hx-post, hx-put, hx-patch, hx-delete, hx-query, hx-action/hx-method),
  hx-trigger modifiers/filters/polling, extended hx-target selectors, hx-swap
  strategies including built-in innerMorph/outerMorph/outerSync/textContent and
  hx-preserve/hx-morph-skip, forms/hx-include/hx-vals/hx-encoding/hx-validate,
  explicit :inherited and :append inheritance, hx-sync & htmx:abort,
  htmx-indicator, htmx 4 hx-disable (disabling during requests), hx-confirm,
  and CSS/View Transitions. Use when building htmx 4 interactive HTML controls.
---

# htmx 4 Core Requests, Triggers, Swapping & Forms

Authoritative core htmx 4.x guide distilled from the official **htmx 4.0.2 Documentation** (*Issuing Requests & Handling Responses*, *Forms*, *Attribute Inheritance*, *Synchronizing Requests*, *Request Indicators*, *User Confirmations*, and *Swapping Animations*).

> **Scope Distinction:** Use **`htmx-core-requests-and-swapping`** for request verbs, triggers, selectors, swaps/morphing, forms, `:inherited`/`:append`, `hx-sync`, indicators, `hx-disable`, `hx-confirm`, and transitions. Use **`htmx-multi-target-history-and-boosting`** for `<hx-partial>`, `hx-swap-oob`, `hx-boost`, history, `hx-status:*`, `HX-*` headers, `hx-config`, and caching; **`htmx-streaming-and-realtime`** for SSE/WebSockets/multipart; **`htmx-scripting-components-and-extensions`** for `htmx:*` events, JS API, `hx-on:*`, `hx-live`, Web Components, and extensions; and **`htmx-security-debugging-and-migration`** for `hx-ignore`, CSP/`hx-csp`, CSRF, `<meta name="htmx-config">`, debugging, and 2.x -> 4.x migration.

## High-Priority htmx 4 Core Rules

### 1. Explicit Inheritance Is Default in htmx 4 (`:inherited` & `:append`)
- **Attributes do NOT implicitly inherit from parents in htmx 4:** To share `hx-target`, `hx-confirm`, `hx-headers`, `hx-boost`, or `hx-vals` across descendants, explicitly append **`:inherited`** (e.g., `<div hx-confirm:inherited="Are you sure?">`).
- **Use `:append` to extend rather than overwrite an inherited value:** `<button hx-post="/save" hx-vals:append="source:save-btn">` merges with ancestor `hx-vals:inherited`. Combine `:inherited` and `:append` if descendants should inherit the merged result.
- **Note the htmx 4 `hx-disable` rename:** `hx-disable="this"` / `hx-disable="closest fieldset"` disables elements **while a request is in flight** (replacing htmx 2's `hx-disabled-elt`). To prevent htmx from processing untrusted HTML subtrees, use **`hx-ignore`**!

### 2. Requests, Triggers & Forms
- **Prefer semantic HTTP verbs & natural triggers:** `hx-get`, `hx-post`, `hx-put`, `hx-patch`, `hx-delete`, `hx-query` (or `hx-action` + `hx-method`). Omit redundant `hx-trigger` (`click` for buttons/links, `change` for inputs/selects/textareas, `submit` for forms).
- **Debounce live inputs and guard races:** Use `hx-trigger="input delay:500ms, keyup[key=='Enter']"` (note: bracket trigger filters `[expr]` use `new Function()` and require `unsafe-eval` or `hx-csp` `safeEval:true`!). Pair form-level `hx-sync="this:replace"` with child `hx-sync="closest form"` to prevent input-validation requests from racing form submission.
- **Form payload rules:** Non-`GET`/non-`DELETE` requests automatically include all inputs of the associated form; add `hx-include` (extended selector) or `hx-vals` for extra fields, `hx-encoding="multipart/form-data"` for file uploads, and `hx-validate="true"` to trigger HTML5 validation on non-`<form>` elements.

### 3. Targeting, Built-In Morphing & Transitions
- **Use relative extended selectors to avoid brittle IDs:** `this`, `closest <sel>`, `find <sel>`, `next [sel]`, `previous [sel]`, `body`, `host` (Web Component shadow host), `global <sel>`.
- **Use built-in `innerMorph` / `outerMorph` (or `outerSync`) to preserve DOM state:** Morph swaps mutate existing nodes in-place—preserving input focus, scroll position, and media playback without external Idiomorph! Mark untouched subtrees with `hx-preserve` (by stable `id`), `hx-morph-skip`, or `hx-morph-skip-children`.
- **Keep animations snappy (<100ms):** Stable `id`s automatically preserve CSS transitions across swaps. For View Transitions (`transition:true`), override the browser's slow 250ms cross-fade default.

## Quick Pattern Snippet

```html
<form hx-post="/items" hx-target="#list" hx-swap="innerMorph" hx-sync="this:replace">
  <input name="name" required
         hx-post="/items/validate" hx-trigger="change" hx-sync="closest form"
         hx-target="next .field-err">
  <span class="field-err"></span>
  <button type="submit" hx-disable="closest fieldset">
    Save <span class="htmx-indicator">...</span>
  </button>
</form>
```

## References
- [Requests, Triggers, Modifiers, Polling & Forms](./references/requests-triggers-and-forms.md) — Verb attributes (`hx-query`, `hx-action`/`hx-method`), complete `hx-trigger` modifier & special-event tables, polling vs. load-polling, `hx-include`/`hx-vals`/`hx-encoding`/`hx-validate`.
- [Extended Selectors, Swap Strategies, Morphing & `hx-select`](./references/targeting-swapping-and-morphing.md) — Extended selector table, all 12 `hx-swap` styles (`innerMorph`/`outerMorph`/`outerSync`/`textContent`), all 10 `hx-swap` modifiers, `hx-preserve`, `hx-morph-skip`, and `hx-select`/`hx-select-oob`.
- [Explicit Inheritance, `hx-sync`, Indicators, `hx-disable`, Confirmations & Transitions](./references/inheritance-sync-indicators-and-transitions.md) — `:inherited`/`:append`, `hx-sync` + `htmx:abort`, `.htmx-indicator` / `hx-indicator`, `hx-disable`, sync/async `hx-confirm`, and CSS vs. View Transitions.
