# Explicit Inheritance, `hx-sync`, Indicators, `hx-disable`, Confirmations & Transitions

Reference distilled from **htmx 4.0.2 Documentation** (*Attribute Inheritance*, *Synchronizing Requests*, *Request Indicators*, *User Confirmations*, and *Swapping Animations*).

## 1. Explicit Attribute Inheritance (`:inherited` & `:append`)

In htmx 4, attributes are **not** implicitly inherited from ancestors (eliminating surprise action-at-a-distance bugs).

```html
<!-- Explicitly share hx-confirm and hx-vals across all descendant controls -->
<div hx-confirm:inherited="Are you sure?" hx-vals:inherited='{"scope":"billing"}'>
  <button hx-delete="/account">Delete</button>
  <!-- Child :append merges with ancestor inherited value instead of overwriting -->
  <button hx-post="/account/archive" hx-vals:append='{"reason":"manual"}'>Archive</button>
</div>
```
- Combining `:inherited` and `:append` on an intermediate node merges with its ancestor *and* passes the combined value down to its own descendants.
- If your template engine/XML parser rejects `:` in attribute names, configure `<meta name="htmx-config" content='{"metaCharacter":"-"}'>` to write `hx-confirm-inherited` instead of `hx-confirm:inherited`.

## 2. Synchronizing & Aborting Requests (`hx-sync` & `htmx:abort`)

Prevent race conditions between related controls (e.g., per-field validation racing form submission):
```html
<form hx-post="/store" hx-sync="this:replace">
  <input name="title" hx-post="/validate" hx-trigger="change" hx-sync="closest form">
  <button type="submit">Submit</button>
</form>
```
- **Abort programmatically:** Dispatch `htmx:abort` to cancel any in-flight request on an element:
  ```javascript
  htmx.trigger('#request-button', 'htmx:abort');
  ```

## 3. Request Indicators & Disabling Elements (`htmx-indicator`, `hx-disable`)

- **Indicators:** htmx adds `.htmx-request` to the triggering element (or to the element matched by `hx-indicator="<extended-selector>"`) while a request is in flight. Descendants with `.htmx-indicator` transition from `opacity: 0` to `opacity: 1` automatically (via Constructable Stylesheets—no `style-src` CSP issue!).
- **Custom indicator CSS:** Override opacity with `display: none` -> `.htmx-request .htmx-indicator, .htmx-request.htmx-indicator { display: inline; }` if you don't want hidden spinners reserving layout space.
- **Disabling controls during requests (`hx-disable`):**
  ```html
  <fieldset>
    <input name="email">
    <button hx-post="/submit" hx-disable="closest fieldset">Submit</button>
  </fieldset>
  ```
  *(Reminder: in htmx 4, `hx-disable` disables elements during a request; use `hx-ignore` to exclude untrusted HTML from htmx processing!)*

## 4. User Confirmations (`hx-confirm`)

- **Native dialog:** `<button hx-delete="/account" hx-confirm="Delete your account?">Delete</button>`
- **Async custom modal (`js:` / `javascript:` prefix):** If the JS expression returns a `Promise`, htmx awaits it and proceeds only if it resolves to `true`:
  ```html
  <button hx-delete="/account" hx-confirm="js:openConfirmModal()">Delete</button>
  ```
  *(Note: `js:` uses `new Function()`—under strict CSP, use `hx-csp` with `safeEval:true` or intercept via an event listener.)*

## 5. Swapping Animations (CSS & View Transitions)

- **CSS Transitions:** Give elements a **stable `id`** across the old and new HTML; htmx automatically preserves transition state during settle (`defaultSettleDelay: 1ms`). Keep transitions snappy (<100ms).
- **View Transitions API:** Enable globally (`htmx.config.transitions = true`), per-swap (`hx-swap="outerHTML transition:true"`), or on boosted links (`hx-boost="transition:true"`). Always customize `::view-transition-old(root)` / `::view-transition-new(root)` duration because the browser's 250ms cross-fade default feels sluggish for interactive swaps.
