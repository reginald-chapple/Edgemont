# Global Configuration (`htmx.config`) & Debugging

Reference distilled from **htmx 4.0.2 Documentation** (*Configuration* and *Debugging*).

## 1. Global Configuration (`<meta name="htmx-config">` & `htmx.config`)

Configure declaratively via `<meta name="htmx-config" content='...'>` (accepts JSON or HCON) or via JS `htmx.config.*`. **Init-only options (`prefix`, `extensions`, `metaCharacter`) MUST be set via `<meta>` tag.**

| Config Option | Default | Notes |
|---|---|---|
| `logAll` | `false` | Log all htmx events to console for debugging |
| `prefix` *(meta-only)* | `"data-hx-"` | Secondary prefix alongside always-active `hx-`; set `""` to disable |
| `extensions` *(meta-only)* | `""` | Comma-separated extension names to load (e.g., `"preload,pending"`) |
| `metaCharacter` *(meta-only)* | `undefined` | Custom modifier separator instead of `:` (e.g., `"-"` -> `hx-get-inherited`) |
| `mode` | `"same-origin"` | Fetch mode (`"same-origin"`, `"cors"`, `"no-cors"`) |
| `defaultSwap` | `"innerHTML"` | Default swap strategy |
| `defaultTimeout` | `60000` | Default request timeout in ms |
| `defaultSettleDelay` | `1` | Settle delay in ms |
| `defaultFocusScroll` | `false` | Scroll focused elements into view after swap |
| `transitions` | `false` | Globally enable View Transitions API on swaps |
| `history` | `true` | `true` (server fetch), `"reload"` (full reload), or `false` (disabled) |
| `noSwap` | `[204, 304]` | HTTP status codes/wildcards (`"4xx"`, `"5xx"`) that skip swapping |
| `allowEmptySwapAfterOOB` | `false` | Whether empty remaining body runs main swap after OOB extraction |
| `implicitInheritance` | `false` | Restore htmx 2 implicit inheritance (verbs/`hx-action`/`hx-trigger` never inherit) |
| `indicatorClass` | `"htmx-indicator"` | CSS class for loading indicators |
| `requestClass` | `"htmx-request"` | CSS class added while request is in flight |
| `includeIndicatorCSS` | `true` | Inject indicator Constructable Stylesheet |
| `inlineScriptNonce` | unset | CSP nonce applied to inline scripts |
| `morphIgnore` | `["data-htmx-powered"]` | Attribute name prefixes preserved during morphing |
| `morphScanLimit` | unset | Max nodes scanned during morphing |
| `morphSkip` | `"[hx-morph-skip]"` | Selector for elements frozen completely during morphing |
| `morphSkipChildren` | `"[hx-morph-skip-children]"` | Selector for elements whose children stay frozen during morphing |

## 2. Debugging htmx 4

1. **Log all htmx lifecycle events:**
   ```javascript
   htmx.config.logAll = true;
   ```
   Errors and warnings flow to `console.error` / `console.warn` by default (captured automatically by Sentry/Datadog RUM).
2. **Inspect raw DOM events on an element** (DevTools console only):
   ```javascript
   monitorEvents(htmx.find('#theElement'));
   ```
3. **Step through unminified source:** Load `htmx.js` (unminified) locally and set breakpoints in request/swap handlers.
