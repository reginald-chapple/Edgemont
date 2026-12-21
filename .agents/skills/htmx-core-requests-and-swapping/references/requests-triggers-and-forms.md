# Requests, Triggers, Modifiers, Polling & Forms

Reference distilled from **htmx 4.0.2 Documentation** (*Installing htmx*, *Issuing Requests & Handling Responses*, and *Forms*).

## 1. Installation & Verb Attributes

- **Self-host in production** (`/js/htmx.min.js`, or ES module `htmx.esm.min.js`, or `npm install htmx.org@4.0.2`). Use **`htmax.js`** if you want htmx + the core extensions pre-bundled in one file.
- **HTTP verb attributes:** `hx-get`, `hx-post`, `hx-put`, `hx-patch`, `hx-delete`, and **`hx-query`** (HTTP `QUERY` method).
- **Form-inspired alternative (new in htmx 4):** `hx-action="/info" hx-method="GET"` (equivalent to `hx-get="/info"`).

## 2. `hx-trigger` Modifiers & Special Events

Default natural triggers: `change` (`input`, `textarea`, `select`), `submit` (`form`), `click` (all other elements). Separate multiple triggers with commas.

| Modifier | Behavior |
|---|---|
| `once` | Fire at most once |
| `changed` | Only fire if the element's value changed |
| `delay:<interval>` | Debounce (e.g., `delay:500ms`)—resets timer on each new event |
| `throttle:<interval>` | Fire immediately, then suppress until interval elapses (fires trailing event if more occurred) |
| `from:<selector>` | Listen on another element (CSS or extended selector; wrap selectors with spaces/commas in `'...'`, `"..."`, or `<.../>`, e.g., `from:'closest form'`) |
| `target:<selector>` | Fire only if `event.target` matches selector |
| `prevent` / `stop` (`consume`) / `halt` | `preventDefault()` / `stopPropagation()` / both |
| `capture` / `passive` | Capture-phase listener / passive scroll-safe listener |

### Special Events
- `load`: Fires once when the element is initialized.
- `revealed`: Fires once when the element first scrolls into the viewport.
- `intersect [once] [root:<sel>] [rootMargin:<margin>] [threshold:<0.0..1.0>]`: Uses `IntersectionObserver` (ideal for infinite scroll / lazy tabs).
- **Trigger filters (`event[jsExpr]`):** Evaluates JS against the event first, then global scope (`this` = element); returning `false` cancels the trigger. **CSP warning:** Uses `new Function()`—avoid under strict CSP without `hx-csp` (`safeEval:true`).

### Polling vs. Load Polling
- **Interval polling:** `<div hx-get="/news" hx-trigger="every 2s"></div>`
- **Self-terminating load polling (e.g., progress bars):**
  ```html
  <div hx-get="/jobs/42/status" hx-trigger="load delay:1s" hx-swap="outerHTML">
    Working...
  </div>
  ```
  When the job completes, return a `<div>` *without* `hx-trigger="load delay:1s"` to stop polling cleanly.

## 3. Forms, Values, File Uploads & Validation

- **Automatic inclusion:** Triggering element's own `value` is included; `<form>` includes all descendant inputs; any element issuing a body-carrying request (anything except `GET` and `DELETE`) includes all inputs of its associated form (enclosing `<form>` or `form="id"`).
- **`hx-include="<extended-selector>"`:** Include values from other elements outside the form.
- **`hx-vals='{"draft": true}'`:** Attach static JSON values (or dynamic `hx-vals='js:{scrollY: window.scrollY}'`—uses `eval`!).
- **File uploads:** Add `hx-encoding="multipart/form-data"` so htmx submits a `FormData` payload.
- **HTML5 Validation:** Forms automatically validate before issuing a request. Non-`<form>` elements do not validate unless **`hx-validate="true"`** (or `hx-config="validate:true"`) is set.
