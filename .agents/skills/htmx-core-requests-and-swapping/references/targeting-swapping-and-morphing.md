# Extended Selectors, Swap Strategies, Morphing & `hx-select`

Reference distilled from **htmx 4.0.2 Documentation** (*Handling Responses*).

## 1. Extended Selectors (`hx-target`, `hx-include`, `hx-indicator`, `hx-disable`, `from:`)

| Selector | Matches | Example |
|---|---|---|
| `<CSS selector>` | Standard `querySelectorAll()` | `hx-target="#results"` |
| `this` | The element itself (default target) | `hx-target="this"` |
| `closest <sel>` | Nearest matching ancestor | `hx-target="closest tr"` |
| `find <sel>` | First matching descendant | `hx-target="find .error"` |
| `next` / `next <sel>` | Next sibling / first match after element in document order | `hx-target="next output"` |
| `previous` / `previous <sel>` | Previous sibling / first match before element in document order | `hx-target="previous .msg"` |
| `body` / `document` / `window` | Global DOM objects | `hx-trigger="scroll from:window"` |
| `host` | Shadow root host (inside a Web Component) | `hx-target="host"` |
| `global <sel>` | Breaks out of Shadow DOM to document scope | `hx-target="global #toast"` |

## 2. Swap Strategies (`hx-swap`)

| Strategy | Behavior |
|---|---|
| `innerHTML` *(default)* | Replaces children inside target |
| `outerHTML` | Replaces the entire target element |
| **`outerSync`** *(htmx 4)* | Morphs the target's attributes in-place, then replaces its children (target element stays in DOM) |
| **`innerMorph`** *(htmx 4 built-in)* | Morphs the target's children in-place, preserving DOM state/focus |
| **`outerMorph`** *(htmx 4 built-in)* | Morphs the target element itself in-place, preserving DOM state/focus |
| `before` (`beforebegin`) | Inserts before target in target's parent |
| `prepend` (`afterbegin`) | Inserts as first child inside target |
| `append` (`beforeend`) | Inserts as last child inside target |
| `after` (`afterend`) | Inserts after target in target's parent |
| `delete` | Removes target regardless of response content |
| `none` | Skips main swap (OOB swaps, `<hx-partial>`, and `HX-*` response headers still execute!) |
| **`textContent`** *(htmx 4)* | Sets target's `textContent` directly (no HTML parsing — XSS-safe plain text!) |

## 3. Swap Modifiers (Appended After Swap Style)

```html
<button hx-post="/save" hx-swap="outerMorph transition:true ignoreTitle:true swapEmpty:false">
  Save
</button>
```

| Modifier | Values & Effect |
|---|---|
| `swap:<time>` | Delay before swap (e.g., `100ms`) |
| `settle:<time>` | Delay before settle phase (default `1ms`) |
| `transition:<bool>` | Enable/disable View Transitions API for this swap |
| `ignoreTitle:<bool>` | Ignore `<title>` tags in response when `true` |
| `strip:<bool>` | Unwrap/strip the outer element of the response when `true` |
| `focusScroll:<bool>` | Scroll focused element into view after swap |
| `swapEmpty:<bool>` | Control whether an empty response body performs the main swap (`true` forces main swap even after pure OOB/`<hx-partial>`) |
| `scroll:top\|bottom` | Scroll the target container to its top or bottom |
| `show:top\|bottom` | Scroll the target element's top or bottom into viewport |
| `target:<sel>` | Retarget the swap inline |

## 4. Preserving & Skipping Elements During Swaps/Morphs

- **`hx-preserve`:** Keeps an element completely untouched across any swap (e.g., `<video id="player" hx-preserve></video>`). Requires a **stable `id`** present in both the current DOM and the incoming response.
- **Morph skip controls (`htmx.config.morphSkip` / `morphSkipChildren` / `morphIgnore`):**
  - `hx-morph-skip`: Freeze the element and its entire subtree during `innerMorph`/`outerMorph`.
  - `hx-morph-skip-children`: Update the element's attributes during morph, but leave its children untouched.
  - `htmx.config.morphIgnore`: Array of attribute prefixes preserved during morph (default `["data-htmx-powered"]`; add `"style"` under strict `style-src` CSP!).

## 5. Extracting Subtrees from Full-Page Responses (`hx-select` / `hx-select-oob`)
- `hx-select="#detail"`: Extracts only `#detail` from a larger HTML response for the main swap.
- `hx-select-oob="#alert,#sidebar"`: Additionally extracts matching elements and swaps them out-of-band by matching `id`.
