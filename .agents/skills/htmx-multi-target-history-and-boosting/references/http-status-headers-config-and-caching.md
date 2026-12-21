# HTTP Status Routing (`hx-status:*`), `HX-*` Headers, `hx-config` & Caching

Reference distilled from **htmx 4.0.2 Documentation** (*Advanced Request & Response Techniques* and *Caching*).

## 1. HTTP Status Code Handling (`hx-status:*`)

In htmx 4, **all HTTP status codes except `204` and `304` swap by default** (including `4xx` and `5xx`, which also dispatch `htmx:response:error`).
- To revert to htmx 2 behavior globally: `<meta name="htmx-config" content='{"noSwap":[204,304,"4xx","5xx"]}'>`.
- **Per-element status routing:** Precedence is **exact code** (`503`) -> **two-digit wildcard** (`50x`) -> **one-digit wildcard** (`5xx`):
  ```html
  <form hx-post="/submit"
        hx-target="#result"
        hx-status:422="target:#validation-errors swap:innerHTML"
        hx-status:503="swap:none"
        hx-status:5xx="target:#server-error">
  ```

## 2. `HX-*` Request Headers (Sent by htmx to Server)

| Header | Value / Meaning |
|---|---|
| `HX-Request` | Always `"true"` |
| `HX-Request-Type` | `"partial"` for targeted fragment swaps; `"full"` for `body`-level or `hx-select` requests |
| `HX-Boosted` | `"true"` when triggered via `hx-boost` |
| `HX-Current-URL` | Current browser URL |
| `HX-Source` | Triggering element in `tag#id` format (e.g., `button#submit`) |
| `HX-Target` | Target element in `tag#id` format (e.g., `div#results`) |
| `HX-History-Restore-Request` | `"true"` during history back/forward restoration |

Add custom request headers declaratively with `hx-headers='{"X-Widget-Id":"42"}'` (or `hx-headers:inherited='...'` for global CSRF tokens), or programmatically via the `htmx:config:request` event.

## 3. `HX-*` Response Headers (Sent by Server to htmx)

| Header | Effect on Client |
|---|---|
| `HX-Location` | Client-side navigation without full page reload |
| `HX-Redirect` | Full browser redirect to a new URL |
| `HX-Refresh` | `"true"` triggers a full page refresh |
| `HX-Push-Url` | Pushes URL onto browser history stack (`"false"` prevents push) |
| `HX-Replace-Url` | Replaces current URL in address bar |
| `HX-Retarget` | Overrides `hx-target` CSS selector for this response |
| `HX-Reswap` | Overrides `hx-swap` strategy/modifiers for this response |
| `HX-Reselect` | Overrides `hx-select` CSS selector for this response |
| `HX-Trigger` | Dispatches one or more custom DOM events (great for decoupled JS/widget updates!) |

## 4. Per-Request Fetch Options (`hx-config`)

```html
<button hx-post="/api/users" hx-config="timeout:5s credentials:same-origin cache:no-cache">
  Create User
</button>
```
Supported options: `timeout` (`500ms`, `5s`, `2m`, or ms), `credentials` (`"omit"` | `"same-origin"` | `"include"`), `cache` (Fetch cache mode), `redirect` (`"follow"` | `"error"` | `"manual"`), `referrer`, `integrity` (SRI hash), `validate` (`true`).
- **Security rule:** `mode` is **not** allowed in `hx-config`—htmx always resets `mode` to global `htmx.config.mode` (default `"same-origin"`) so injected attributes cannot perform cross-origin requests.

## 5. HTTP Caching & `Vary`

- Standard `Last-Modified` / `If-Modified-Since` and `304 Not Modified` (in default `noSwap`) work out of the box.
- **Critical `Vary` rule:** Whenever the same URL returns a **fragment** when `HX-Request: true` and a **full page** otherwise, the server **MUST** send:
  ```http
  Vary: HX-Request
  ```
  Without `Vary: HX-Request`, browser back/forward or CDN caches can serve a raw HTML fragment as a full document!
- For efficient polling where unchanged payloads should be skipped, use the **`hx-ptag`** extension (`HX-PTag: "v42"`).
