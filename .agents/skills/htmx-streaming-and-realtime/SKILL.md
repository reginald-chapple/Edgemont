---
name: htmx-streaming-and-realtime
description: >-
  Guides htmx 4.x real-time and streaming HTML updates: Server-Sent Events
  (hx-sse extension), bidirectional WebSockets (hx-ws extension with
  hx-ws:connect and hx-ws:send), HTTP multipart/mixed streaming (hx-multipart
  extension), and choosing between SSE, WebSockets, multipart/mixed, and
  polling (including hx-ptag). Use when streaming HTML fragments, live feeds,
  AI/LLM outputs, or chat UIs in htmx 4.
---

# htmx 4 Streaming HTML & Real-Time Updates

Authoritative htmx 4.x streaming and real-time guide distilled from the official **htmx 4.0.2 Documentation** (*Streaming HTML*, *Polling*, and *Extensions*).

> **Scope Distinction:** Use **`htmx-streaming-and-realtime`** for `hx-sse`, `hx-ws`, `hx-multipart`, and streaming vs. polling architecture decisions. Use **`htmx-core-requests-and-swapping`** for interval/load polling (`hx-trigger="every 2s"` / `load delay:1s`) and `hx-swap` strategies; **`htmx-multi-target-history-and-boosting`** for `<hx-partial>`, `hx-swap-oob`, and `hx-ptag` caching; and **`htmx-scripting-components-and-extensions`** for loading/registering htmx 4 extensions.

## High-Priority Streaming & Real-Time Rules

### 1. Choose the Simplest Transport That Fits Your Flow
- **Start with Polling (`hx-trigger="every 2s"` or `load delay:1s`) + `hx-ptag`** for low-frequency status checks, progress bars, and fault-tolerant dashboards (zero persistent server connections!).
- **Default to Server-Sent Events (`hx-sse`)** for server-to-client streaming (LLM token streams, live feeds, build logs, notifications). Widely supported across HTTP/2 & HTTP/3 proxies and requires minimal server plumbing.
- **Use WebSockets (`hx-ws`) only when true bidirectional, low-latency client-and-server messaging is required** (chat rooms, collaborative presence, live games).
- **Use `multipart/mixed` (`hx-multipart`)** if you prefer pure HTTP multi-part responses with per-part `Content-Type: text/html` headers and have server-side multipart streaming support.

### 2. Extension Loading Requirements
- Streaming transports are modular extensions in htmx 4 (`dist/ext/hx-sse.js`, `dist/ext/hx-ws.js`, `dist/ext/hx-multipart.js`)—or pre-bundled in **`htmax.js`**. Always load the extension script *after* `htmx.min.js`.
- **Combine streaming chunks with `hx-swap="append"` or `<hx-partial>`:** Append incremental chunks into a target (`hx-target="next output" hx-swap="append"`) or emit `<hx-partial>`/`hx-swap-oob` fragments inside streamed messages to update multiple regions on the page.

## Quick Examples

```html
<!-- 1. SSE or Multipart streaming response (install hx-sse or hx-multipart) -->
<button hx-post="/generate" hx-target="next output" hx-swap="append">Generate</button>
<output></output>

<!-- 2. Bidirectional WebSocket chat (install hx-ws) -->
<div hx-ws:connect="/chat" hx-target="#messages" hx-swap="append">
  <div id="messages"></div>
  <form hx-ws:send>
    <input name="message">
    <button>Send</button>
  </form>
</div>
```

## References
- [Server-Sent Events (`hx-sse`) & HTTP Multi-Part (`hx-multipart`) Streaming](./references/sse-and-multipart-streaming.md) — Streaming HTML over `text/event-stream` and `multipart/mixed`, server response framing, and proxy/buffering tips.
- [WebSockets (`hx-ws`) & Real-Time Transport Selection Matrix](./references/websockets-and-technology-selection.md) — `hx-ws:connect` / `hx-ws:send` mechanics, JSON-out / HTML-in flow, and choosing SSE vs. WebSockets vs. Multi-Part vs. Polling.
