# Server-Sent Events (`hx-sse`) & HTTP Multi-Part (`hx-multipart`) Streaming

Reference distilled from **htmx 4.0.2 Documentation** (*Streaming HTML — SSE & Multi-Part*).

## 1. Server-Sent Events (`hx-sse`)

Install `htmx.org/dist/ext/hx-sse` (or use `htmax.js`). With `hx-sse` loaded, any normal htmx request (`hx-get`, `hx-post`, etc.) whose server responds with `Content-Type: text/event-stream` streams HTML fragments directly into the DOM!

```html
<script src="/js/htmx.min.js"></script>
<script src="/js/ext/hx-sse.js"></script>

<button hx-post="/generate"
        hx-target="next output"
        hx-swap="append">
  Generate
</button>
<output></output>
```

### Server Response Format (`text/event-stream`)
```http
HTTP/1.1 200 OK
Content-Type: text/event-stream
Cache-Control: no-cache
X-Accel-Buffering: no

data: <span>Hello</span>

data: <span>, world!</span>

```
- Unnamed SSE events (`data: ...`) are swapped into the triggering element's `hx-target` using its `hx-swap` strategy (e.g., `append` for token/log streaming, or `innerMorph`/`outerMorph` for live state snapshots).
- Multi-line HTML chunks can be sent using multiple `data:` lines within one event block, terminated by a blank line (`\n\n`).
- **Reverse-proxy tip:** Disable response buffering (e.g., `X-Accel-Buffering: no` for Nginx) and flush after every event so chunks reach the browser immediately.

## 2. HTTP Multi-Part Streaming (`hx-multipart`)

Install `htmx.org/dist/ext/hx-multipart`. Uses standard RFC 2046 `multipart/mixed` responses where each part is swapped into the DOM as it arrives:

```http
HTTP/1.1 200 OK
Content-Type: multipart/mixed; boundary=frame

--frame
Content-Type: text/html

<span>Part 1</span>
--frame
Content-Type: text/html

<span>Part 2</span>
--frame--
```
- Uses the exact same HTML markup on the client (`hx-post="/generate" hx-target="next output" hx-swap="append"`).
- **Strength:** Pure HTTP semantics without escaping newlines inside `data:` prefixes (multi-line HTML fragments pass through verbatim).
- **Trade-off:** Less built-in server framework tooling than SSE; best when your server stack makes streaming `multipart/mixed` straightforward.
