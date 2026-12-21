---
name: htmx-security-debugging-and-migration
description: >-
  Guides htmx 4.x security hardening, strict CSP, CSRF protection, global
  configuration, debugging, and migrating from htmx 2.x to 4.x: XSS escaping &
  hx-ignore (replacing 2.x hx-disable), same-origin fetch mode enforcement,
  hx-csp extension (nonces, Trusted Types, safeEval), morphIgnore "style" for
  strict style-src CSP, CSRF via hx-headers:inherited, all htmx.config.*
  options, htmx.config.logAll = true & monitorEvents() debugging, and the
  htmx 2.x -> 4.x upgrade checklist + CLI upgrade-check. Use when hardening,
  configuring, debugging, or upgrading htmx 4 applications.
---

# htmx 4 Security, CSP, Configuration, Debugging & 2.x Migration

Authoritative htmx 4.x security, configuration, debugging, and migration guide distilled from the official **htmx 4.0.2 Documentation** (*Security Considerations*, *Configuration*, *Debugging*, and *Migrating From htmx 2.x to 4.x*).

> **Scope Distinction:** Use **`htmx-security-debugging-and-migration`** for XSS/`hx-ignore`, CSP/`hx-csp`, CSRF, `<meta name="htmx-config">`, debugging (`htmx.config.logAll`), and htmx 2.x -> 4.x migration. Use **`htmx-core-requests-and-swapping`** for core request/swap attributes and `hx-disable` (disabling controls during requests); **`htmx-multi-target-history-and-boosting`** for `hx-status:*`, `HX-*` headers, `hx-config`, and `Vary` caching; and **`htmx-scripting-components-and-extensions`** for `hx-on:*` and extensions.

## High-Priority Security, Config & Migration Rules

### 1. Defense-in-Depth Security (XSS, `hx-ignore`, CORS, CSP, CSRF)
- **Escape all untrusted user content (Rule 1):** If rendering sanitized raw HTML, use an **allowlist** sanitizer that strips all `hx-*` and `data-hx-*` attributes and `<script>` tags—and wrap the untrusted container in **`hx-ignore`** (`<div hx-ignore>...</div>`), which permanently blocks htmx processing for its entire subtree and cannot be overridden by injected descendants.
- **Keep `htmx.config.mode = "same-origin"` (default):** Prevents injected `hx-get` attributes from exfiltrating data cross-origin; `hx-config` **cannot** override `mode`. If cross-origin APIs are needed, set `htmx.config.mode = "cors"` globally AND restrict destinations via CSP `connect-src 'self' https://api.example.com`.
- **Run cleanly under strict CSP (no `unsafe-eval`, no `unsafe-inline`):**
  - Indicator CSS uses Constructable Stylesheets (`document.adoptedStyleSheets`), which do **not** violate `style-src`!
  - Only 3 optional features use `new Function()`: event trigger filters (`[expr]`), `hx-on:*`, and `js:`/`javascript:` attribute values. Avoid them to omit `unsafe-eval`, OR load the **`hx-csp`** extension (`safeEval:true` + per-request nonces + Trusted Types `'htmx'` policy).
  - When using morph swaps with JS frameworks that mutate inline `style`, add `"style"` to `htmx.config.morphIgnore` to avoid `style-src` violations.
- **Attach CSRF tokens globally via explicit inheritance:** `<html lang="en" hx-headers:inherited='{"X-CSRF-TOKEN": "..."}'>`.

### 2. Configuration & Debugging
- **Set init-only options via `<meta name="htmx-config">`:** `prefix`, `extensions`, and `metaCharacter` are read once at startup and MUST be set in the `<meta>` tag (accepts JSON or HCON), not JS after load.
- **Debug with `htmx.config.logAll = true`** (replaces htmx 2's `htmx.logAll()`!) and browser console `monitorEvents(htmx.find("#el"))`. Errors/warnings already flow to `console.error`/`console.warn` for automatic RUM/Sentry capture.

### 3. Migrating from htmx 2.x to 4.x
- **3 major behavioral shifts:** (1) Inheritance is **explicit** (`:inherited`; or `implicitInheritance: true`), (2) **`4xx`/`5xx` responses swap by default** (`noSwap: [204, 304]`), and (3) **History fetches from the server** instead of `sessionStorage` snapshots (or add `hx-history-cache`).
- **Run the official CLI scanner first:** `npx htmx.org@4.0.2 upgrade-check -- ./path/to/project` (add `--ext .go` / `--ext .templ` for custom templates), or bridge incrementally with `htmx-2-compat`.

## Quick Hardening & Upgrade Commands

```html
<!-- Hardened htmx 4 config + global CSRF header -->
<meta name="htmx-config" content='{"morphIgnore":["data-htmx-powered","style"],"inlineScriptNonce":"<nonce>"}'>
<html lang="en" hx-headers:inherited='{"X-CSRF-TOKEN":"<token>"}'>
```

```sh
# Scan templates & JS for htmx 2.x patterns needing updates
npx htmx.org@4.0.2 upgrade-check --ext .go -- ./
```

## References
- [Security Hardening: `hx-ignore`, Strict CSP (`hx-csp`), CORS & CSRF](./references/security-csp-and-csrf.md) — Allowlist sanitization, `hx-ignore`, `mode: 'same-origin'`, `hx-csp` nonces & Trusted Types, `eval`-free checklist, `morphIgnore` `"style"`, and CSRF.
- [Global Configuration (`htmx.config`) & Debugging](./references/configuration-and-debugging.md) — Complete 22-option `htmx.config.*` reference table, init-only `<meta>` rules, `htmx.config.logAll = true`, and `monitorEvents()`.
- [Migrating from htmx 2.x to 4.x](./references/migrating-htmx-2-to-4.md) — Breaking changes table, attribute/event renames (`hx-disable` vs `hx-ignore`), `htmx-2-compat`, and CLI `upgrade-check` workflow.
