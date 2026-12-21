# Official htmx 4 Extensions Catalog & Loading

Reference distilled from **htmx 4.0.2 Documentation** (*Extensions* and *Installing htmx*).

## 1. Installing & Enabling Extensions

Include extension scripts **after** `htmx.min.js`, or use the pre-bundled **`htmax.js`** distribution:
```html
<script src="/js/htmx.min.js"></script>
<script src="/js/ext/hx-sse.js"></script>
```
```javascript
// Or via bundler:
import 'htmx.org';
import 'htmx.org/dist/ext/hx-sse';
```
Extensions can also be declared via `<meta name="htmx-config" content='{"extensions":"preload,pending"}'>` (note: `extensions` must be set via the `<meta>` tag before init!). Custom extensions register via `htmx.registerExtension(...)`.

## 2. Official htmx 4.0.2 Extensions

| Extension | Category | Purpose |
|---|---|---|
| `hx-sse` | Streaming HTML | Stream HTML with `text/event-stream` (SSE) |
| `hx-ws` | Streaming HTML | Bidirectional WebSockets (`hx-ws:connect`, `hx-ws:send`) |
| `hx-multipart` | Streaming HTML | Stream HTML with `multipart/mixed` |
| `hx-live` | UX | Built-in DOM-based reactive scripting (`q()`, `:text`) |
| `hx-pending` | UX | Show custom content while requests are in flight |
| `hx-browser-indicator` | UX | Show browser tab spinner during requests |
| `hx-prompt` | UX | Prompt user for input before requests (`hx-prompt="Reason?"`) |
| `hx-preload` | Performance | Preload links on hover/mousedown (`hx-preload="mouseover"`) |
| `hx-history-cache` | Performance | Restore back/forward pages from `sessionStorage` (htmx 2 style; works with Alpine & `hx-live`) |
| `hx-ptag` | Performance | Skip unchanged poll responses with `HX-PTag: "v42"` |
| `hx-download` | Swaps | Trigger file downloads with `hx-swap="download"` |
| `hx-head` | Swaps | Merge `<head>` tags across swaps (`hx-head="merge"`) |
| `hx-targets` | Swaps | Target multiple elements at once (`hx-targets=".selector"`) |
| `hx-upsert` | Swaps | Update existing or insert missing elements (`hx-swap="upsert"`) |
| `htmx-2-compat` | Compatibility | Restore htmx 2.x defaults and event names on htmx 4 |
| `hx-alpine-compat` | Compatibility | Smooth integration alongside Alpine.js |
| `hx-csp` | Security | Per-request nonces, Trusted Types `'htmx'` policy, and `safeEval:true` without `unsafe-eval` |
