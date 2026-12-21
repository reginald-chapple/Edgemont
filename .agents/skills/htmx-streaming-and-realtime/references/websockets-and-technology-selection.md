# WebSockets (`hx-ws`) & Real-Time Transport Selection Matrix

Reference distilled from **htmx 4.0.2 Documentation** (*Streaming HTML — Web Sockets & Picking a Streaming Technology*).

## 1. Bidirectional WebSockets (`hx-ws`)

Install `htmx.org/dist/ext/hx-ws` (or use `htmax.js`). Unlike SSE/multipart, WebSockets keep a persistent full-duplex channel open so both browser and server can push messages at any time:

```html
<script src="/js/htmx.min.js"></script>
<script src="/js/ext/hx-ws.js"></script>

<div hx-ws:connect="/chat"
     hx-target="#messages"
     hx-swap="append">
  <div id="messages"></div>

  <form hx-ws:send>
    <input name="message" autocomplete="off">
    <button type="submit">Send</button>
  </form>
</div>
```

- **`hx-ws:connect="/chat"`:** Opens the WebSocket connection on load; incoming HTML messages from the server are swapped into `hx-target` using `hx-swap` (and can also carry `<hx-partial>` or `hx-swap-oob` fragments to update multiple targets on the page).
- **`hx-ws:send`:** Serializes the form/element values as **JSON** and sends them over the enclosing WebSocket connection without issuing a new HTTP request.
- **Server contract:** Parse incoming JSON frames from `hx-ws:send`, render escaped HTML fragments, and push HTML back over the socket.

## 2. Picking the Right Real-Time Transport

| Mechanism | Direction | Persistent Socket? | Server/Proxy Complexity | Best For |
|---|---|---|---|---|
| **Polling** (`every 2s`, `load delay:1s`, `hx-ptag`) | Client -> Server | No | Lowest | Status checks, progress bars, dashboards tolerant of 1–10s latency |
| **SSE (`hx-sse`)** *(Recommended default for streaming)* | Server -> Client | Yes (HTTP stream) | Low (standard HTTP/2+) | Live feeds, notifications, LLM/AI streaming, build logs |
| **Multi-Part (`hx-multipart`)** | Server -> Client | Yes (HTTP stream) | Medium (custom framing) | Multi-line raw HTML streaming with pure RFC 2046 HTTP semantics |
| **WebSockets (`hx-ws`)** | Bidirectional | Yes (WS upgrade) | High (stateful WS tier, sticky routing) | Chat, collaborative presence, interactive games, sub-second two-way control |
