---
name: htmx-multi-target-history-and-boosting
description: >-
  Guides htmx 4.x multi-region updates, navigation, HTTP status/header
  protocol, and caching: <hx-partial> (and <template hx type="partial">) vs
  hx-swap-oob, pure-partial empty-main-swap skipping, hx-boost:inherited &
  progressive enhancement, htmx 4 server-backed browser history &
  hx-history-elt, hx-status:422/5xx response routing (4xx/5xx swap by default
  in htmx 4), HX-* request/response headers (HX-Request-Type, HX-Source,
  HX-Target, HX-Trigger, HX-Retarget), per-request hx-config Fetch options,
  and HTTP Vary: HX-Request caching. Use when designing htmx 4 endpoints,
  navigation, or multi-target HTML responses.
---

# htmx 4 Multi-Target Updates, History, Boosting & HTTP Protocol

Authoritative htmx 4.x multi-target, navigation, HTTP status/header, and caching guide distilled from the official **htmx 4.0.2 Documentation** (*Multi-Target Updates*, *Link & Form Boosting*, *Browser History Support*, *Advanced Request & Response Techniques*, and *Caching*).

> **Scope Distinction:** Use **`htmx-multi-target-history-and-boosting`** for `<hx-partial>`, `hx-swap-oob`, `hx-boost`, history (`hx-push-url`/`hx-history-elt`), `hx-status:*`, `HX-*` headers, `hx-config`, and HTTP caching. Use **`htmx-core-requests-and-swapping`** for request triggers, swaps/morphing, forms, and `:inherited`; **`htmx-streaming-and-realtime`** for SSE/WebSockets/multipart; and **`htmx-security-debugging-and-migration`** for CSP, CSRF, and 2.x -> 4.x migration.

## High-Priority Multi-Target, Navigation & HTTP Rules

### 1. Multi-Target Responses: `<hx-partial>` vs. `hx-swap-oob`
- **Use `<hx-partial>` (new in htmx 4) for flexible multi-target updates:** Supports arbitrary CSS selectors (`hx-target="#messages"` or shorthand `id="messages"`), any `hx-swap` (default `innerHTML`), and multiple top-level child nodes. For template engines that strip unknown tags, emit `<template hx type="partial" hx-target="..." hx-swap="...">`.
- **Use `hx-swap-oob="true"` (or `hx-swap-oob="beforeend"`) for simple 1-to-1 element replacements by `id`.** Both `<hx-partial>` and `hx-swap-oob` can coexist in a single response.
- **Pure-partial / pure-OOB responses skip the main swap automatically:** If a response contains *only* `<hx-partial>` or `hx-swap-oob` nodes and no remaining body, htmx leaves the main target untouched (override per-element with `hx-swap="... swapEmpty:true"`).

### 2. Boosting & htmx 4 Server-Backed History
- **Boost with explicit inheritance:** `<div hx-boost:inherited="true">` converts descendant `<a href>` and `<form>` elements into `fetch()` requests targeting `body`, degrading gracefully without JS. Remember boosted navigation does **not** reset the JS global environment—avoid top-level `let`/`const` redeclarations in body scripts.
- **Every pushed URL MUST render a full page on direct GET:** In htmx 4, browser back/forward history **no longer snapshots DOM into `sessionStorage`**—it re-requests the URL from the server! Use `<main hx-history-elt>` to restore only a sub-region on back/forward, or add the `hx-history-cache` extension if local snapshot caching is required.

### 3. htmx 4 HTTP Status Routing, `HX-*` Headers & Caching
- **`4xx` and `5xx` responses ARE swapped by default in htmx 4!** (`htmx.config.noSwap = [204, 304]`; `4xx`/`5xx` also fire `htmx:response:error`). Route validation and server errors declaratively using **`hx-status:*`** (precedence: exact `422` -> two-digit `50x` -> one-digit `5xx`):
  ```html
  <form hx-post="/submit" hx-target="#result"
        hx-status:422="target:#validation-errors"
        hx-status:5xx="target:#server-error"
        hx-status:503="swap:none">
  ```
- **Inspect `HX-Request` and `HX-Request-Type` (`"partial"` vs `"full"`) on the server** to decide whether to render a fragment or a full HTML layout—and **ALWAYS emit `Vary: HX-Request`** whenever the same URL returns different HTML for htmx vs. regular browser requests so browser/CDN caches never serve a fragment as a full page!
- **Tune per-request Fetch behavior with `hx-config`:** `timeout`, `credentials`, `cache`, `redirect`, `referrer`, `integrity`, `validate`. (`mode` is intentionally blocked in `hx-config` for security.)

## Quick Multi-Target Server Response Example

```html
<!-- Main response swaps into hx-target; partials update badge & feed simultaneously -->
<hx-partial hx-target="#notifications" hx-swap="innerHTML">
  <span class="badge">5</span>
</hx-partial>
<hx-partial hx-target="#activity-feed" hx-swap="afterbegin">
  <li>Order #1042 saved</li>
</hx-partial>
<div id="order-status">Saved!</div>
```

## References
- [Multi-Target Updates: `<hx-partial>` vs. Out-of-Band Swaps](./references/multi-target-oob-and-partials.md) — `<hx-partial>`, `<template hx type="partial">`, `hx-swap-oob`, pure-OOB/partial empty-swap rules, and when to choose each.
- [Link & Form Boosting, Progressive Enhancement & Browser History](./references/boosting-history-and-progressive-enhancement.md) — `hx-boost:inherited`, JS-environment caveats, accessible progressive enhancement, server-backed history, `hx-history-elt`, and `htmx.config.history`.
- [HTTP Status Routing (`hx-status:*`), `HX-*` Headers, `hx-config` & Caching](./references/http-status-headers-config-and-caching.md) — Complete `HX-*` request & response header tables, `hx-status:*` precedence, `hx-config` Fetch options, `Vary: HX-Request`, and `hx-ptag`.
