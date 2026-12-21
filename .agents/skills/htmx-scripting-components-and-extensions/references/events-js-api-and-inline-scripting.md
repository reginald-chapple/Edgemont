# `htmx:*` Events, `htmx` JS API, `hx-on:*`, `hx-live` & 3rd-Party JS

Reference distilled from **htmx 4.0.2 Documentation** (*Client-Side Scripting*).

## 1. The `htmx` JavaScript Object API

| Method | Purpose |
|---|---|
| `htmx.ajax()` | Issue an htmx request programmatically from JavaScript |
| `htmx.find(sel)` | Find first element matching CSS selector |
| `htmx.findAll(sel)` | Find all elements matching CSS selector |
| `htmx.process(elt)` | Initialize htmx attributes on dynamically created DOM / Web Components |
| `htmx.swap(...)` | Run the htmx swap lifecycle locally without issuing an HTTP request |
| `htmx.initialize()` | Initialize htmx manually if automatic startup was too early |
| `htmx.on(...)` | Attach an event listener |
| `htmx.onLoad(fn)` | Run `fn(content)` on initial load and whenever htmx inserts new DOM content |
| `htmx.trigger(elt, name, detail)` | Dispatch a custom DOM event (e.g., `htmx.trigger('#btn', 'htmx:abort')`) |
| `htmx.registerExtension(...)` | Register a custom htmx 4 extension |
| `htmx.parseInterval(str)` | Parse time intervals like `'5s'` or `'250ms'` into milliseconds |
| `htmx.timeout(ms)` | Return a `Promise` that resolves after `ms` milliseconds |

## 2. Events & `hx-on:*` Inline Scripting

htmx 4 standardizes event names with colon separators (e.g., `htmx:after:init`, `htmx:config:request`, `htmx:response:error`, `htmx:abort`):
```javascript
document.body.addEventListener('htmx:after:init', (evt) => {
  setupElement(evt.detail.elt);
});
```

### `hx-on:<event>` Top-Level Scope
`hx-on:*` supports `await` and automatically puts these symbols in scope:
- `this` — the element carrying `hx-on:*`
- `event` — the triggering DOM `Event`
- Every property of `event.detail` directly (e.g., `ctx`, the request context on htmx events)
- Every `htmx.*` method without the `htmx.` prefix (`find()`, `trigger()`, `timeout()`, etc.)

```html
<button hx-on:click="alert('Clicked!'); await timeout(1000); console.log('done')">
  Click Me
</button>
```
**CSP warning:** `hx-on:*` uses `new Function()`—requires either `unsafe-eval` or the `hx-csp` extension with `safeEval:true`. For strict CSP without `hx-csp`, bind listeners in external JS files using `htmx.on()` / `addEventListener`.

## 3. `hx-live`, Alpine.js & 3rd-Party JS

- **`hx-live` (new in htmx 4):** Lightweight DOM-reactive extension exposing `q()` (with relative selectors) and reactive bindings like `:text`:
  ```html
  <input placeholder="Enter your name" type="text">
  <p :text="'Hello, ' + q('previous input').value"></p>
  ```
- **Alpine.js:** Plays well with htmx; load **`hx-alpine-compat`** to smooth morph/history edge cases.
- **3rd-Party Libraries (e.g., SortableJS, charts, date pickers):** Initialize inside `htmx.onLoad((content) => ...)` and let the library emit standard DOM events that htmx listens for via `hx-trigger="<event>"`.
