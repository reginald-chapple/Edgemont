# Web Components, `htmx.process()` & Shadow DOM Targeting

Reference distilled from **htmx 4.0.2 Documentation** (*Web Components* and *Targeting With Extended Selectors*).

## 1. Initializing htmx Inside Web Components

htmx does **not** automatically scan or process markup rendered inside custom elements—whether they use Shadow DOM or Light DOM. Always call **`htmx.process()`** inside `connectedCallback()`:

```javascript
customElements.define('my-counter', class extends HTMLElement {
  connectedCallback() {
    const shadow = this.attachShadow({ mode: 'open' });
    shadow.innerHTML = `
      <button hx-post="/increment" hx-target="#count">+1</button>
      <div id="count">0</div>
    `;
    htmx.process(shadow); // Mandatory!
  }
});
```

## 2. Crossing Shadow DOM Boundaries (`host` & `global`)

By default, selectors inside a Shadow DOM (`hx-target="#count"`) are scoped strictly to that Shadow Root.

- **Target the Web Component host element itself (`host`):**
  ```html
  <!-- Inside Shadow DOM -->
  <button hx-get="/widget/refresh" hx-target="host" hx-swap="outerHTML">Refresh</button>
  ```
- **Target an element in the main document outside Shadow DOM (`global <selector>`):**
  ```html
  <!-- Inside Shadow DOM -->
  <button hx-post="/cart/add" hx-target="global #cart-badge">Add to Cart</button>
  ```

## 3. Clean Client-Island Pattern (Events Out, HTML In)

For rich interactive islands (maps, payment elements, date-range pickers) wrapped as Web Components:
1. Pass initial configuration via HTML attributes (`data-*` or custom attributes) so server-rendered HTML remains declarative.
2. Mark stateful islands with **`hx-preserve`** (with a stable `id`) or **`hx-morph-skip`** so surrounding htmx swaps/morphs don't tear down live widget instances.
3. Dispatch standard `CustomEvent`s (`bubbles: true, composed: true`) from the Web Component when user state changes, and let a parent htmx element react with `hx-trigger="range-selected"`!
