# Migrating from htmx 2.x to 4.x

Reference distilled from **htmx 4.0.2 Documentation** (*Migrating From htmx 2.x to 4.x*).

## 1. Core Breaking Changes (2.x -> 4.x)

| Area | htmx 2.x | htmx 4.x | 2.x Compatibility Escape Hatch |
|---|---|---|---|
| **Attribute inheritance** | Implicit by default | **Explicit** via `:inherited` (and `:append`) | `htmx.config.implicitInheritance = true` |
| **4xx / 5xx responses** | Not swapped by default | **Swapped by default** (use `hx-status:*` to route!) | `htmx.config.noSwap = [204, 304, '4xx', '5xx']` |
| **Browser history** | `sessionStorage` DOM snapshot | **Fresh server request** (with `hx-history-elt` option) | Load `hx-history-cache` extension |
| **Disable during request** | `hx-disabled-elt` | **`hx-disable="this"`** / `hx-disable="closest fieldset"` | — |
| **Ignore untrusted HTML** | `hx-disable` | **`hx-ignore`** | — |
| **Event names** | CamelCase (`htmx:configRequest`, `htmx:responseError`) | **Colon-namespaced** (`htmx:config:request`, `htmx:response:error`, `htmx:after:init`) | Load `htmx-2-compat` extension |
| **Event logging** | `htmx.logAll()` | **`htmx.config.logAll = true`** | — |
| **Morphing** | External `idiomorph` extension | **Built-in** `innerMorph` / `outerMorph` / `outerSync` | — |
| **Multi-target updates** | `hx-swap-oob` only | **`<hx-partial>`** (or `<template hx type="partial">`) + `hx-swap-oob` | Both supported |

## 2. Automated Migration Workflow

1. **Run the official CLI Upgrade Checker** across your templates and JS:
   ```sh
   npx htmx.org@4.0.2 upgrade-check -- ./path/to/project/root
   # Include custom template extensions (e.g., .go, .templ, .vue, .svelte):
   npx htmx.org@4.0.2 upgrade-check --ext .go --ext .vue ./path/to/project/root
   ```
   Default scanned extensions: `.html`, `.php`, `.js`, `.ts`, `.jinja`, `.jinja2`, `.j2`, `.erb`, `.hbs`. Emits clickable `file:line` diagnostics for removed attributes, old event names, implicit inheritance patterns, and extension changes.
2. **Staged rollout option:** Temporarily include the **`htmx-2-compat`** extension (restores htmx 2.x defaults and event names on htmx 4) while migrating templates incrementally, then remove `htmx-2-compat` once clean.
3. **Verify `hx-disable` -> `hx-ignore` carefully:** Any old `hx-disable` used for XSS quarantine in htmx 2 **must** be renamed to `hx-ignore` in htmx 4!
