# Multi-Target Updates: `<hx-partial>` vs. Out-of-Band Swaps

Reference distilled from **htmx 4.0.2 Documentation** (*Multi-Target Updates*).

## 1. `<hx-partial>` (New in htmx 4)

Wraps arbitrary HTML (including multiple sibling elements or text nodes) with explicit target and swap attributes:

```html
<hx-partial hx-target="#messages" hx-swap="beforeend">
  <div class="message">Item 1</div>
  <div class="message">Item 2</div>
</hx-partial>

<!-- Shorthand: id="notifications" targets #notifications (default swap: innerHTML) -->
<hx-partial id="notifications">
  <span class="badge">5</span>
</hx-partial>

<!-- Remaining HTML performs the normal main swap -->
<form id="my-form">...</form>
```

- **Template-parser fallback:** If your server templating engine or HTML sanitizer strips unknown custom elements, use the standard `<template>` equivalent:
  ```html
  <template hx type="partial" hx-target="#messages" hx-swap="beforeend">
    <div class="message">New message</div>
  </template>
  ```

## 2. Out-of-Band Swaps (`hx-swap-oob`)

Swaps an element in the response directly into the DOM element with the **same `id`**:

```html
<!-- Replaces #toast (outerHTML) -->
<div id="toast" hx-swap-oob="true">Saved!</div>

<!-- Appends inside #notifications -->
<div id="notifications" hx-swap-oob="beforeend">
  <span>New notification</span>
</div>
```

## 3. Pure OOB / Pure `<hx-partial>` Responses (Empty Main Swap Rule)

When a response contains **only** `<hx-partial>` and/or `hx-swap-oob` elements and nothing remains for the main swap:
- **Default in htmx 4:** htmx **skips** the main swap so the triggering element's target stays intact!
- **Overriding for OOB:** Set `<meta name="htmx-config" content="allowEmptySwapAfterOOB:true">` globally, or `hx-swap="outerHTML swapEmpty:true"` on a specific element.
- **Overriding for `<hx-partial>`:** `<hx-partial>` ignores `allowEmptySwapAfterOOB` and always skips an empty main swap unless `swapEmpty:true` is explicitly set on the triggering element's `hx-swap`.

## 4. Choosing Between `hx-swap-oob` and `<hx-partial>`

| Criterion | `hx-swap-oob` | `<hx-partial>` |
|---|---|---|
| Target matching | Strictly by matching `id` | Any CSS selector (`hx-target`) or `id` shorthand |
| Multiple top-level elements | No (single element) | **Yes** (arbitrary fragment inside wrapper) |
| Table rows (`<tr>`) / strict HTML parsers | Watch HTML5 parsing rules for bare `<tr>` | `<template hx type="partial">` parses any tag cleanly |
| Best for | Simple 1-for-1 element replacement by ID | Complex multi-region updates, lists, non-ID targets |
