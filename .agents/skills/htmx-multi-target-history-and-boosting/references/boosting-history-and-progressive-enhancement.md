# Link & Form Boosting, Progressive Enhancement & Browser History

Reference distilled from **htmx 4.0.2 Documentation** (*Link & Form Boosting* and *Browser History Support*).

## 1. Link & Form Boosting (`hx-boost`)

```html
<nav hx-boost:inherited="true">
  <a href="/blog">Blog</a>
  <a href="/about">About</a>
  <form action="/search" method="GET">
    <input name="q" type="search">
    <button type="submit">Search</button>
  </form>
</nav>
```

- Converts normal `<a>` links and `<form>` submissions into `fetch()` requests targeting `body` (with `HX-Boosted: true` header) and pushes the URL into browser history.
- **View Transitions on boosted links:** `hx-boost="transition:true"`.
- **Advantages:** Avoids re-parsing CSS/JS between pages, supports `hx-preserve` (e.g., persistent audio/video players) and CSS transitions across page navigations, and degrades 100% gracefully without JS.
- **Key caveat:** Because the browser does **not** perform a full document unload, the JavaScript global scope persists across boosted navigations—never redeclare global `const`/`let` in inline `<body>` scripts, and clean up timers/listeners on swapped-out nodes.

## 2. Progressive Enhancement Pattern

Wrap interactive htmx inputs inside a real `<form>` with a submit button so non-JS clients still work:
```html
<form action="/search" method="POST" hx-boost="true">
  <input type="search" name="search"
         hx-query="/search"
         hx-trigger="keyup changed delay:500ms, search"
         hx-target="#search-results"
         hx-indicator=".htmx-indicator">
  <button type="submit">Search</button>
</form>
```
On the server, check `HX-Request: true` (and `HX-Request-Type: partial` vs `full`) to return either the `#search-results` fragment or the complete page layout—and always emit `Vary: HX-Request`.

## 3. Browser History in htmx 4 (Server-Backed)

- **Major change from htmx 2.x:** htmx 4 **no longer snapshots the DOM into `sessionStorage`** (eliminating stale-DOM bugs and sensitive-data-in-sessionStorage security risks). Instead, back/forward navigation issues a fresh server request (sending `HX-History-Restore-Request: true`).
- **Attributes & Response Headers:**
  - `hx-push-url="true"` (or a custom URL string) / server header `HX-Push-Url: /new-url` -> pushes a new entry onto the history stack.
  - `hx-replace-url="true"` / server header `HX-Replace-Url: /canonical-url` -> updates the address bar without adding a history entry.
  - **Hard rule:** Any URL pushed into history MUST return a valid full page when navigated to directly (refresh, bookmark, new tab).
- **Partial History Restoration (`hx-history-elt`):**
  ```html
  <body>
    <nav><!-- preserved across back/forward --></nav>
    <main hx-history-elt>
      <h1>Page Content</h1>
    </main>
  </body>
  ```
  On history navigation, htmx fetches the URL, extracts the `hx-history-elt` element from the response, and swaps only that region!
- **Global config (`htmx.config.history`):**
  - `true` *(default)*: Fetch URL and swap via htmx.
  - `"reload"`: Trigger a full browser page reload on history navigation.
  - `false`: Disable htmx history handling entirely.
  - Want htmx 2.x local snapshot caching? Load the **`hx-history-cache`** extension (integrates with Alpine.js and `hx-live`).
