# Security Hardening: `hx-ignore`, Strict CSP (`hx-csp`), CORS & CSRF

Reference distilled from **htmx 4.0.2 Documentation** (*Security Considerations*).

## 1. Preventing XSS & Attribute Injection

1. **Always auto-escape untrusted user input** in server templates.
2. **Allowlist-sanitize any intentional raw HTML:** Never blocklist—explicitly allowlist safe tags/attributes and strip all `hx-*`, `data-hx-*`, `on*`, and `<script>` tags.
3. **Quarantine untrusted HTML subtrees with `hx-ignore`:**
   ```html
   <div hx-ignore>
     <!-- Untrusted / third-party HTML: htmx ignores all attributes in this subtree -->
   </div>
   ```
   `hx-ignore` checks the entire ancestor chain and **cannot** be turned off by injected child attributes.

## 2. Cross-Origin Request Protection (`mode`)

- `htmx.config.mode` defaults to **`"same-origin"`**, causing `fetch()` to reject cross-origin URLs even if an attacker injects `hx-get="https://evil.example"`.
- Per-element `hx-config` **ignores `mode`** and resets it to `htmx.config.mode`.
- If legitimate CORS is required, pair global `htmx.config.mode = "cors"` with a strict HTTP CSP header:
  ```http
  Content-Security-Policy: default-src 'self'; connect-src 'self' https://api.example.com; script-src 'self' 'nonce-<nonce>'
  ```

## 3. Strict CSP & the `hx-csp` Extension

Prefer HTTP `Content-Security-Policy` headers over `<meta>` tags (headers enforce all directives and cover scripts before `<meta>`).

- **Zero `unsafe-eval` by default:** Only 3 optional features call `new Function()`:
  1. Trigger filters (`hx-trigger="click[shiftKey]"`)
  2. `hx-on:*` inline handlers
  3. `js:` / `javascript:` attribute values (`hx-vals="js:..."`, `hx-headers="js:..."`, `hx-confirm="js:..."`)
  Avoid these 3 (or use `hx-csp` with `safeEval:true`) to remove `'unsafe-eval'` completely!
- **`hx-csp` extension (nonce-based strict CSP):**
  - Gates all htmx attribute processing behind a per-request nonce (blocking injected `hx-*` attributes!).
  - Registers a **`'htmx'` Trusted Types policy** so only htmx writes HTML into DOM sinks.
  - With `safeEval:true`, replaces `new Function()` with nonce-based script injection.
- **Strict `style-src` (no `'unsafe-inline'`):**
  - htmx's indicator CSS uses Constructable Stylesheets (`document.adoptedStyleSheets`, accessible via `htmx.indicatorStyleSheet`), which are **exempt** from `style-src` restrictions!
  - If using morph swaps (`innerMorph`/`outerMorph`) alongside JS that sets inline `style` attributes, add `"style"` to `morphIgnore` so morph reconciliation doesn't trigger `setAttribute("style", ...)` CSP violations:
    ```html
    <meta name="htmx-config" content='{"morphIgnore":["data-htmx-powered","style"]}'>
    ```

## 4. CSRF Protection

Attach your backend's CSRF token to every htmx request via explicit inheritance on `<html>` or `<body>`:
```html
<html lang="en" hx-headers:inherited='{"X-CSRF-TOKEN": "CSRF_TOKEN_VALUE"}'>
```
(Or compute dynamically from a cookie/meta tag via `htmx:config:request` without `eval`.)
