<p align="center"><img src="assets/picohex.svg" alt="PicoHex" width="120"></p>

# PicoUI

**AOT-first UI & rendering toolkit for .NET** — server-rendered HTML/HTMX
tooling, terminal UI, and the markdown/mermaid rendering cores behind them.
Every module compiles to NativeAOT. The only runtime reflection in the stack is
PicoHtmx's attribute writer, whose property preservation is guaranteed by
`[DynamicallyAccessedMembers]` at every call site (no reflection-based
serialization, no runtime code generation).

## Modules

| Module | Role | Packages |
|---|---|---|
| **PicoMarkdown** | Zero-dependency, AOT-safe markdown parsing core (bounded AST + streaming metadata) | `PicoMarkdown` |
| **PicoMermaid** | Zero-dependency Mermaid diagram renderer (flowchart subset) | `PicoMermaid` |
| **PicoTui** | Terminal UI framework on PicoMarkdown + PicoMermaid | `PicoTui` |
| **PicoHtmx** | AOT-safe HTML + HTMX toolkit for PicoWeb apps (server-rendered components, htmx response helpers) | `PicoHtmx` |

Each module is **independent** — use one, some, or all. `PicoHtmx` is the only
module with external dependencies: `PicoNode.Http` + `PicoNode.Web` (PicoNode
repo, HTTP/web layers; deliberately not `PicoWeb`, which injects source
generators into every consumer) plus `PicoJetson` for JSON writing. Those are
consumed as published packages, always — a checkout of `../PicoNode` does not
change the graph, so local development builds exactly what a consumer restores.

## Quick Start

```bash
dotnet add package PicoMarkdown   # parse markdown to a bounded AST
dotnet add package PicoHtmx       # server-rendered htmx fragments on PicoWeb
dotnet add package PicoTui        # terminal UI apps
```

## AOT Contract

All modules target **`net11.0`** (single target framework; PicoHex unifies on it) and
declare `<IsAotCompatible>true</IsAotCompatible>` +
`<IsTrimmable>true</IsTrimmable>` — zero reflection, zero expression trees,
zero runtime code generation. `PicoHtmx` attribute bags are compile-time
anonymous types only (see its design docs).

## Performance

The hot paths are written to a rule, not to a number: **a call that changes nothing must
not allocate.** Machine-specific timings do not live here - they move with the CPU, the
runtime and the load - so what follows are the invariants a change has to keep, each of
which has a test that fails when it is broken.

| Path | Invariant |
|---|---|
| `H.E` (text escaping) | A string containing none of `& < > "` is returned as the **same instance** - zero allocation. Escaping itself is one pass and one allocation, whatever the input. |
| `Markdown.Parse` | An emphasis pair whose content holds no parser trigger (backslash, newline, backtick, `[`, `*`, `_`, `~`) builds its single `Text` child directly: no `List`, no `StringBuilder`, no recursion. The AST is byte-identical either way. |
| `AnsiEncoder.EncodeLine` | One pass straight into the result buffer: no string per character (`Rune.TryEncodeToUtf16` into a stack span), no intermediate list per style change. |
| `ScreenRenderer.Render` | Frame buffers are **swapped, not cloned**; a steady-state frame allocates nothing for the grid. Every cell is written each frame, so a recycled buffer cannot show a stale cell. |
| `WidthTable` (column math) | A rune below `U+0300` — every ASCII character — costs **one comparison**; the wide/combining/zero-width range chains run only above it. The result is unchanged for all 1,112,064 code points, and a test sweeps all of them. |
| `BlockParser` | A line is a `ReadOnlySpan<char>` view over the source, never a `string`: a string is materialised only where the AST stores one. |
| `Mermaid.Render` | One pass over the diagram: no per-line `string[]`, no intermediate trim strings, and a row's display width is computed once rather than once per scan. |
| `H.Tag` / `H.Div` | The common element shape is written once into a string of known length — no growing `StringBuilder` chunk, no `ToString()` copy. |

The measuring protocol matters as much as the code. These paths are small enough that
tier-0 JIT code can hide - or invent - a 5x difference, and on .NET 11 tier-1 promotion
waits for **wall-clock time (~100 ms of call counting), not a call count**: "warm up N
times" inside a short-lived benchmark still measures instrumented tier-0 code. Compare
steady state instead - run both variants with `DOTNET_TieredCompilation=0` (fully
optimised from the first call), **alternately**, in separate processes, and compare
medians. One A/B pair is not a measurement, and a single tier is not a result.

## URL Policy

`H.Url` decides every URL that reaches an attribute: relative references and the
`http`/`https`/`mailto`/`tel` schemes pass unchanged, every other scheme becomes
`about:blank`. Three narrow points:

- **`data:` is not allowed wholesale.** Only
  `data:image/(png|jpeg|jpg|gif|webp);base64,<payload>` passes — the form a favicon or
  an inline image is written in. `data:text/html`, `data:image/svg+xml`,
  `data:application/*` and anything without `;base64` right before the comma stay
  `about:blank`: those are documents that run script, not pixels.
- **`H.RawUrl(string)` is the explicit escape hatch** — a type marker like `H.Raw`,
  emitted without the scheme whitelist. Attribute escaping still applies; `null` is an
  empty value (`href=""`), not a fallback URL. Constants and values you sanitized
  yourself only: anything from a user, a request or a model belongs in a plain string.
- **Attribute bags are gated by rendered name**, whatever entry point produced the
  value. The set is closed: `href`, `src`, `action`, `formaction`, `poster`,
  `xlink:href`. `poster` is in it because the browser fetches and decodes it exactly
  like `src`.

## Behaviour Changes

Public behaviours **corrected** in this release — these are not new features, and
each now matches what its member's XML docs say:

- **`MarkdownUrl.Sanitize(null)` / `("")` / `("   ")` now return `""`** (was
  `about:blank`). "No destination" is no longer rewritten into a fallback URL;
  unsafe schemes still degrade to `MarkdownUrl.Fallback` (`about:blank`).
  Same for `H.Url` in PicoHtmx — the two are pinned together by a parity test.
- **Text is escaped by default; markup is explicit.** Every builder escapes its content
  (`H.A(x)` and `H.Span(x)` are byte-identical for the same `x`); only `H.Raw(html)`
  emits markup verbatim.
- **Void elements with null/empty content self-close: `<br />`** (was `<br></br>`).
  An end tag for a void element is a *second* start tag, so the old pair rendered an
  extra break for `H.Tag("br", null)` and an extra request for `<img>`. Non-void
  elements are unchanged (`<div></div>`).
- **`HtmxResult.WithRetry` is gone.** htmx has no retry response header, so the
  `HX-Retry` it wrote was silently ignored. Retries are client-side now: `HX-Trigger`
  (`WithTrigger`) plus an `hx-trigger` handler in the page, or
  `htmx.config.responseHandling` / `htmx:responseError`. `WithHeader` rejects unknown
  `HX-*` names.
- **`Ux.FormField(label, name, type: "textarea")` emits a real `<textarea>`** — value
  between the tags and `rows` (default 3) as an attribute, where the `<input>` branch
  puts the value in `value=""` and has no rows. `<input type="textarea">` is invalid and
  its Text state deletes newlines, so a multi-line prompt used to collapse onto one line.
- **SSE frames keep real blank lines.** `H.SseHtml` frames an interior `\n\n` as its own
  `data: ` field (dropping it glued markdown paragraphs back together), while a run of CRs
  is one terminator: `"a\r\rb"` is two payload lines.

## Ecosystem

```
PicoInfra   infrastructure (DI / Cfg / Log / Aop / Mediator / Schedule)
PicoNode    network + web framework (PicoWeb ← PicoHtmx depends on it)
PicoUI      this repo — UI / rendering
PicoAgent   consumer product (PicoAgent.Htmx / PicoAgent.Tui samples)
```