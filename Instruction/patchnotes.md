# Patch notes

Dated, version-scoped change log. The other guides describe the library as it is *now*; this file
records *what changed and why*.

## 11.0.0-preview.2 — 2026-12-21

### New models: Claude Opus 5.6 and Claude Sonnet 5.6

- `Opus56` (`claude-opus-5-6`): $4 / $20 per MTok, cache write $5 (5 min) / $8 (1 h), cache read $0.20.
  1M context, 128K output. Thinking is always on (no `ReasonType.None`), default effort `medium`;
  forced `tool_choice`, sampling parameters and prefill are rejected, as on `Opus55`. No fast mode on
  the Claude API (Anthropic offers it only on Google-managed Vertex AI), so the class has no `Speed`.
- `Sonnet56` (`claude-sonnet-5-6`): $2 / $10 per MTok, cache write $2.50 / $4, cache read $0.10.
  1M context, 128K output. Thinking is always on and the default effort drops to `medium` (Sonnet 5.5:
  `high`). **No tool-step reasoning**: `thinking.type = "between_tools"` returns a 400, so the class
  has no `ToolStepReasoning`; use `ReasonType.Low` instead.
- Both: the `output-300k-2026-03-24` Batch API beta has no effect (batch output stays at 128K), and
  a thinking block replayed after an edited earlier turn returns a 400 (the agent loop already
  replays the assistant content unchanged).

### Obsolete

- `Sonnet55` is marked `[Obsolete]` (superseded by `Sonnet56` at the same price). `Opus55` is **not**:
  it stays the Opus with fast mode on the Claude API.
- The `[Obsolete]` messages of older Opus and Sonnet models, and the examples in the guides, now point
  at `Opus56` / `Sonnet56`.

### AI-assistant instructions


- The Cursor rules are valid YAML: their descriptions are quoted (a summary with `: ` broke the
  frontmatter).
- A generated file that a parallel build of another project holds open is skipped, and written by
  the next build, instead of failing the build.

## 11.0.0-preview.1 — 2026-12-10

First release of the 11.x line. **`net11.0` only**: the 10.x line stays on `net10.0`. Every package
in this repository moves together. No Zonit.Extensions.Ai API changes in this release.

### Breaking: target framework and dependencies

- All packages target `net11.0` (C# 15 by default). A consumer on `net10.0` stays on 10.x.
- `Microsoft.Extensions.*` floors are 11.0.1 (`Microsoft.Extensions.Http.Resilience` 11.1.0),
  Scriban 7.6.1. The source generator shipped in `Zonit.Extensions.Ai` is built against Roslyn
  5.12, so it needs SDK 11.0.100 or newer, which any `net11.0` build needs anyway.
- `Microsoft.Extensions.Configuration.Abstractions`, `.DependencyInjection.Abstractions`,
  `.Logging.Abstractions` and `.Options` are part of the net11.0 base framework, so the packages
  no longer declare them (NuGet would prune them with NU1510). Nothing changes for a consumer: the
  types are still there, from `Microsoft.NETCore.App`.

### Zonit.Extensions 0.2.11 → 11.0.0-preview.1

The library uses three value objects from `Zonit.Extensions`: `Asset` (with `Asset.FileName` and
`Asset.MimeType`), `Price` and `Culture`. None changed shape in a way that touches this library,
so no Zonit.Extensions.Ai API changed. What a consumer can notice:

- The stable 11.0.0 packages depend on a **prerelease** `Zonit.Extensions` (11.0.0-preview.1).
- `Zonit.Extensions.Abstractions` is no longer pulled in transitively (the 11.x line has no such
  package; the 0.2.11 one had no public types). `Diacritics` comes in at 4.2.3 instead of 4.0.17.
- `Asset.Data` (and the implicit `byte[]` conversion) now returns a **copy** of the payload on every
  read, so mutating the array no longer changes the asset behind its cached hash. Use `AsSpan()`,
  `AsMemory()` or `ToStream()` for allocation-free reads. Code in this library reads `.Data` once
  per request (OpenAI image edits and transcription uploads, xAI transcription, `File` from `Asset`).
- `Asset.Md5` and `Asset.VerifyMd5` are `[Obsolete]` with diagnostic `ZONIT0001` (MD5 is kept for
  legacy interop only). This library does not use them.
- `Culture` works under globalization-invariant mode (`InvariantGlobalization=true`, ICU-less
  containers); with 0.2.11 the first touch threw `TypeInitializationException`. There,
  `EnglishName` is `null`, so `TranslatePrompt` names the language by its tag (`"pl-PL"` rather than
  `"Polish"`); `LanguageCode` is read from the tag, so the language section is still chosen.
- `Price` gains `ToString(string format)`, and `Price.TryParse` accepts both `,` and `.` as the
  decimal separator regardless of culture. Cost values are unchanged.

### .NET 11 runtime: exact `(decimal)double`

On .NET 11 an explicit `double` → `decimal` conversion is exact (`(decimal)0.4` is
0.4000000000000000222044604925; .NET 10 rounded it to 0.4).

- **Fixed** xAI transcription (`GrokVoiceTranscribe20`) cost: the duration the API reports is now
  read as `decimal`, so a fractional duration bills exactly (36.9 s at $0.10/h is $0.001025, not
  $0.0010249999999999999605254036). It was the only such conversion in the library; every other
  price is `decimal` end to end.

## 10.22.0 — 2026-11-26

### Sdk transport (Claude Code CLI): long prompts, isolation, agent tool calls (#32, #33, #34)

- **Fixed (#32)** long prompts on Windows. The prompt was a command-line argument, so it failed
  above 8,191 characters through the npm `claude.cmd` shim (`The command line is too long.`) and
  above 32,767 with the native `claude.exe` (`The filename or extension is too long`). The prompt
  now goes to the CLI's **stdin**, and the system prompt (with the structured-output schema) to a
  file; with the MCP config, which was already a file, they live in a per-run temporary folder that
  is deleted afterwards. Stdin is written UTF-8 without a BOM and concurrently with the stdout read.
- **Changed (#32)** discovery: when it finds the npm shim `claude.cmd`, it uses the native
  `node_modules\@anthropic-ai\claude-code\bin\claude.exe` next to it, so no argument passes through
  `cmd.exe`. The Claude Desktop bundle is also probed one folder deeper, for the
  `claude-code\<version>\<build>\claude.exe` layout of current Desktop builds.
- **Added (#33)** `AnthropicCliOptions.Isolated`, **on by default**. A CLI run used to be a full
  Claude Code session: the model had Bash, PowerShell, Read, Write, Edit, Agent and the other
  built-in tools, the signed-in claude.ai account's connectors, and read `CLAUDE.md` (also from
  parent folders) and memory of the working directory. Verified on Claude Code 2.1.310: without
  isolation a test prompt listed those tools and quoted a word from a `CLAUDE.md` one folder up;
  isolated it answered that it has no tools and no such word. Isolated runs pass `--tools ""`,
  `--strict-mcp-config`, `--setting-sources local`, `--disable-slash-commands` and
  `--no-session-persistence`, replace Claude Code's system prompt with the request's system text
  (`--system-prompt-file`), start in a fresh empty working directory unless `WorkingDirectory` is
  set, and remove `CLAUDECODE`, `CLAUDE_CODE_*`, `CLAUDE_AGENT_SDK_*` and `ANTHROPIC_API_KEY` from
  the child environment (credentials and routing such as `CLAUDE_CODE_OAUTH_TOKEN` and
  `CLAUDE_CODE_USE_BEDROCK` are kept; `AdditionalEnvironment` is applied last). The tool bridge keeps
  working, because it is passed through `--mcp-config`.
  **Behaviour change:** set `Cli.Isolated = false` to get the full Claude Code session back (its
  tools, connectors, `CLAUDE.md`, memory and system prompt, with the request's system text appended
  through `--append-system-prompt-file`). A setup that relied on an inherited `ANTHROPIC_API_KEY`
  must pass it through `AdditionalEnvironment`.
- **Fixed (#34)** agent results on the CLI path. `ResultAgent<T>.Iterations` was always 1 and
  `ToolCalls` always empty. The agent run is now read as `stream-json`: `ToolCalls` lists every
  tool call (name, input, result or error, duration, the iteration it was issued in), each also
  emitted as an `AgentToolCallCompletedEvent`, and `Iterations` counts the model round-trips.
  `MaxIterations` is passed as `--max-turns`; a run that reaches it fails with
  `AgentIterationLimitException`, with the iterations, tool calls and usage in `Partial`.
- **Added** `AgentTurn.CompletedToolCalls` / `AgentTurn.Iterations` and
  `AgentSessionContext.MaxIterations` for sessions whose external runtime owns the loop. The runner
  records those calls, counts those iterations, and keeps a session exception's own `Partial`.
- A chat-seeded agent run on the CLI now sends `Prompt.Text` as the system prompt and the
  conversation as the prompt, like the HTTP agent session (it was appended after the transcript).
- Still CLI-owned: `MaxParallelToolCalls`, `OnToolCall`, the per-tool timeout and nested-usage
  tracking do not apply on this path.

## 10.21.0 — 2026-11-24

### New models: GPT-6.2 Sol and GPT-6.2 Astra; Anthropic retirement dates

- **Added OpenAI `Sol62`** (`gpt-6.2-sol`, released 2026-11-17) — successor to `Sol61` at the same
  rates: $2 input / $0.10 cached / $2.50 cache write / $10 output per 1M up to 272K input tokens,
  above that 2× input-side and 1.5× output ($4 / $0.20 / $5 / $15). Batch half. 1.05M context,
  128K output, knowledge cutoff 2026-06-01. Reasoning effort `none` is rejected, so the class takes
  `OpenAiReasonEffortAlwaysOn` (`Low` … `Max`). Fast mode 2×.
- **Added OpenAI `Astra62`** (`gpt-6.2-astra`, released 2026-11-17) — successor to `Astra6`, input
  and output 20% cheaper and cached input 60% cheaper: $8 / $0.40 cached / $10 cache write / $40
  output per 1M, long context $16 / $0.80 / $20 / $60. Batch half. 1.05M context, 128K output,
  knowledge cutoff 2026-05-18. `OpenAiReasonEffortAlwaysOn`, fast mode 2×. Unlike `Astra6` it does
  not support predicted outputs.
- **Ultrafast launch promotion on the GPT-6.2 models:** `SpeedType.UltraFast` on `Sol62` / `Astra62`
  costs **3×** the standard card through 28 February 2027 and **6×** from 1 March 2027 (Pacific time,
  taken as 00:00 PST). The factor follows the system clock (`UltraFastMultiplier`), the way the
  Gemini 4 rate card does. `Sol61` and `Astra6` are not part of the promotion and stay at 6×.
- `Sol61` and `Astra6` are marked `[Obsolete]` (superseded, still work). The `[Obsolete]` messages
  that pointed at `Sol61` / `Astra6` now point at `Sol62` / `Astra62`.
- Neither 6.2 model takes `temperature` / `top_p`, Flex processing, or tool calling on Chat
  Completions (this SDK uses the Responses API). The 12-hour prompt-cache lifetime
  (`prompt_cache_options.ttl: "12h"`, 2.5× input) is not wrapped; the default 30-minute write is
  what is billed.
- **Anthropic:** `Opus45` is deprecated (2026-11-23) and retires from the Claude API on
  **22 January 2027** — its message now points at `Opus55`. `Sonnet45`'s message names its retirement
  on **30 November 2026**. `Opus46` / `Opus47` point at `Opus55` instead of the already obsolete
  `Opus48`. `Opus48` documents that Anthropic removes its fast mode on 30 November 2026.
- Not added: `gpt-6.2-astra-law` (legal configuration of Astra, not confirmed as a public API id);
  xAI and Anthropic released no new API model since 10.20 (Grok 4.8 has no public model id yet);
  ElevenLabs Scribe v3 speech-to-text (the ElevenLabs package wraps text-to-speech only).

## 10.20.2 — 2026-11-11

### GPT Image 2.6 SVG: the SVG author model is sent

- **Fixed** SVG output on GPT Image 2.6 (`OutputFormat = OutputFormatType.Svg`): the API rejects
  the request with `SVG generation requires 'svg.model'`. SVG is drawn in two steps — the image
  model renders a raster reference, then a vision-capable text model writes the markup — and the
  request now carries that author as `svg: { model, reasoning: { effort } }`.
- **Added** `GPTImage26Base.SvgModel` (default `GPTImage26Base.DefaultSvgModel`, `gpt-6.1-sol`) and
  `GPTImage26Base.SvgReasoning` (`None` … `Max`; unset uses the author model's default). Setting
  either without SVG output throws `ArgumentException` before anything is sent. The author model's
  tokens are billed on its own rate card and are not part of the image cost estimate.

## 10.20.1 — 2026-11-11

### OpenAI image edits: the input image is sent

- **Fixed** `GenerateAsync(IImageLlm, ImagePrompt { Image = … })` on OpenAI: the input image was
  dropped and a new image was generated from the text alone, so an "edit" silently ignored the
  picture it was given. A prompt with input images now goes to `POST /v1/images/edits` (multipart,
  every image as an `image[]` part with its media type), with the same size, quality and GPT Image
  2.6 options as a generation. A model without `EndpointsType.ImageEdit` throws
  `NotSupportedException`, and `OutputFormatType.Svg` with an input image throws
  `ArgumentException` (OpenAI takes SVG on generations only) — both before anything is sent.

## 10.20.0 — 2026-11-11

### New models: Claude Fable 5.2 / Mythos 5.2, GPT-6.1 Terra, GPT-6 Cyber, GPT Image 2.6, Gemini 4

- **Added Anthropic `Fable52`** (`claude-fable-5-2`) — successor to Fable 5.1 at a lower price:
  $8 input / $0.20 cache read / $10 cache write (5 min; 1 h is $16) / $40 output per MTok, batch
  half. 1M context, 128K output, no long-context surcharge. Thinking always on (no `None` level,
  default effort `high`), forced `tool_choice` and sampling parameters rejected — same surface as
  Fable 5.1. **Fast mode** (`IFast`, `speed: "fast"`) at $16 / $80 per MTok.
- **Added Anthropic `Mythos52`** (`claude-mythos-5-2`) — the same model for verified organizations
  only, same prices and fast mode.
- **Added OpenAI `Terra61`** (`gpt-6.1-terra`) — the GPT-6 balanced tier: $1 input / $0.05 cached /
  $1.25 cache write / $5 output per 1M up to 272K input tokens; above that 2× input-side and 1.5×
  output. Batch half. Reasoning `none` … `max` (default `medium`), fast mode 2×. The `[Obsolete]`
  messages that pointed at `Terra56` as the standard model now point at `Terra61`.
- **Added OpenAI `Cyber6`** (`gpt-6-cyber`) — gated (Daybreak Red access): $20 / $2 cached / $25
  cache write / $100 output per 1M; above 272K $40 / $4 / $50 / $150. Chat and Responses, no Batch.
  OpenAI does not publish its effort levels, so the class takes `OpenAiReasonEffortAlwaysOn` like
  `Astra6`.
- **Added OpenAI `GPTImage26Flare` / `GPTImage26Sunburst`** (`gpt-image-2.6-flare`,
  `gpt-image-2.6-sunburst`, released 2026-11-04) at the GPT Image 2.5 token rates ($5 / $1.25 text,
  $8 / $2 image in, $30 image out per 1M). New options on `GPTImage26Base`: `Complexity`
  (`low` / `medium` / `high`, server default `high`), `OutputFormat` (`png` / `jpeg` / `webp` /
  `svg` / `gif`) and, for GIF, `FrameCount` (2–16) and `FrameDurationMs` (20–2000). The returned
  asset is named after the format (`generated.svg`, `generated.gif`); frame settings on a non-GIF
  format throw before the request is sent.
- **Added Google `Gemini4Argon`** (`gemini-4-argon`, GA 2026-10-13) and **`Gemini4Carbon`**
  (`gemini-4-carbon`, GA 2026-11-10). Introductory pricing $2 input / $0.10 cached / $10 output per
  1M through 30 November 2026, **$4 / $0.20 / $20 from 1 December 2026** — the prices follow the
  system clock (UTC), as on `Gemini38Flash`. 1M context, 64K output, thinking `low` / `medium` /
  `high`. Google's long-decode mode (output up to 1M) is not wrapped.
- Not added: xAI released no new API model since Grok 4.7; Gemini 3.8 TTS / Live, Gemini Omni
  and the OpenAI Realtime models are endpoints this library does not wrap.

### Cache billing verified

Re-checked the cache path end to end after the earlier report that cache was priced wrong. The fix
is in place: the Anthropic provider (single shot, agent and CLI transport) normalizes
`input_tokens` to the inclusive total before costing, OpenAI, xAI and Google report it inclusive
already, and the calculator bills uncached input, cache reads and cache writes at their own rates
(long-context and fast tiers included). New tests pin the Fable 5.2 buckets (5-minute and 1-hour
writes) and the GPT-6 cache-write tiering.

## 10.19.1 — 2026-10-12

The 10.19.0 publish timed out on NuGet after `Zonit.Extensions.Ai` and
`Zonit.Extensions.Ai.Abstractions`, so the provider packages never shipped as 10.19.0. 10.19.1 is the
same code, published as a complete set. The changes below are what 10.19.x adds over 10.18.0.

### xAI voice (speech-to-text and text-to-speech), Grok Imagine Video 1.5 Lite, ElevenLabs v4, OpenAI ultrafast

- **Added xAI `GrokVoiceTranscribe20`** (`grok-voice-transcribe-2.0`, released 2026-09-18) — the
  xAI provider now transcribes (`POST /v1/stt`, multipart, the file sent last as xAI requires). $0.10
  per hour of audio; the cost is filled in from the duration xAI reports. Before this release the xAI
  provider threw `NotSupportedException` for transcription.
- **Added xAI `GrokTts`** — text-to-speech on `POST /v1/tts`, including timed synthesis
  (`GenerateWithTimestampsAsync`, from xAI's `graph_chars` / `graph_times`). Voice (`GrokVoices.Eve`
  / `Ara` / `Rex` or any id), language (BCP-47 or `auto`), `GrokAudioFormat` (MP3 / WAV / PCM /
  µ-law / A-law), speed 0.7–1.5, text normalization. $15 per 1M characters, 60,000 per request. The
  endpoint takes no model id; `grok-tts` is only a label. No request stitching.
- **Added xAI `GrokImagineVideo15Lite`** (`grok-imagine-video-1.5-lite`): text- and image-to-video
  at $0.02 per second at 480p. xAI has not published the 720p / 1080p rates; they are billed at the
  $0.14 per second Artificial Analysis lists for 1080p (Lite renders 1080p at 720p and upscales), so
  cost errs high until xAI publishes them.
- **Added ElevenLabs `ElevenV4` / `ElevenV4Turbo`** (`eleven_v4`, `eleven_v4_turbo`, released
  2026-09-28): 90+ languages, audio tags, 10,000 characters per request; Turbo for ~100 ms agents.
  v4 takes only stability and similarity, so a new `SupportsStyleAndSpeed` flag (false on v4) keeps
  `style` / `speed` out of its requests; request stitching is off until ElevenLabs documents it for v4.
  `ElevenTurboV2` / `ElevenTurboV2_5` are marked obsolete (ElevenLabs deprecated them for Flash).
- **Added OpenAI ultrafast**: `SpeedType.UltraFast` and `IUltraFast` (6× the standard card on every
  token type, long context included), on `Sol61` and `Astra6` (`service_tier: "ultrafast"`). Asking
  for it on any other model throws `NotSupportedException` before the request is sent.
- **Billing follows the served tier, not just "granted or not":** `AiFastTier.Served` maps the
  echoed `service_tier` (`ultrafast` / `fast` / `priority` / anything else) to a `SpeedType`, never
  above the requested one, and `AiCostCalculator.CalculateCosts(llm, usage, SpeedType)` bills that
  card — an ultrafast request downgraded to fast pays the fast rate. `AiFastTier.Requested` is the
  one place providers read the requested tier. The `bool fastGranted` overloads and
  `AiFastTier.WasGranted` keep working.
- Not added: OpenAI `gpt-realtime-2.1-mini` (Realtime API only, which this library does not wrap).

## 10.18.0 — 2026-10-12

### TranslatePrompt: register follows the kind of text; spoken forms stay out of written text (#31)

In longer plain-language articles the translation drifted into spoken connectives of the target
language. In Polish: `bo` (speech) where a written article uses `ponieważ` or `gdyż`, most of all
when an author note asked for plain, short sentences.

- **Changed** the generic rule (split from the idiom rule): the translation is written in the layer
  of the target language that matches the kind of text the source is — a chat message or casual
  post, an article or newsletter, a letter or report, a legal or official document. Connectives,
  contractions, particles and everyday words come from that layer, so a spoken form appears only when
  the source is equally casual; plain wording and short sentences still make written text. Stated as
  a rule applied while writing, not as an analysis step the model might print.
- **Added** a `Register` line to the sections where a spoken form commonly slips into written text,
  naming the form (the vocabulary exception to the no-literal-examples rule):
  - pl: a cause takes `ponieważ`, `gdyż` or `dlatego że`; `bo` belongs to speech;
  - de: a `weil` clause puts the verb last; main-clause order after `weil` belongs to speech;
  - fr: `ne` stays in every negation, `cela` over `ça`;
  - pt: `para` and `nós`; `pra` and `a gente` belong to speech;
  - cs: spisovná čeština; obecná čeština endings belong to speech;
  - fi: kirjakieli; puhekieli forms belong to speech;
  - ar: Modern Standard Arabic; dialect forms belong to speech;
  - en: contractions belong to conversational text; a formal document spells them out.

  Other languages rely on the generic rule.
- Measured EN → pl on three plain-language market articles, 4 translations each (12 texts per row),
  plus a casual chat as a control:

  | model, note | `bo` in 12 articles, 10.17 → 10.18 | chat keeps `bo` |
  | :--- | :---: | :---: |
  | Claude Sonnet 5.5, note "Short sentences for ordinary readers." | 39 (12 texts) → 5 (4 texts) | 4/4 → 4/4 |
  | Claude Sonnet 5.5, no note | 18 (12 texts) → 2 (2 texts) | 4/4 → 4/4 |
  | GPT-6 Luna, Low, same note | 28 (11 texts) → 1 (1 text) | 4/4 → 4/4 |

  A spot check in de, fr, fi, pt and cs kept written forms in the article and casual forms in the
  chat (German `weil` with verb-second order and Finnish puhekieli in the chat only). Currency and unit
  handling is unchanged (live smoke test passes).
- Tests: the generic rule renders for every language; the Polish section names `bo`.

### New model: Claude Haiku 5.5; Sonnet 5.5 and Mythos 5.1 cache-read prices

- **Added Anthropic `Haiku55`** (`claude-haiku-5-5`, released 2026-10-07). 1M context, 128K output,
  no fast mode. The first Claude model priced by **prompt length**: $0.10 input / $0.01 cache read /
  $0.125 cache write (5 min; 1 h is $0.20) / $0.50 output per MTok when the prompt is 100K tokens or
  fewer, and 5× every rate above that ($0.50 / $0.05 / $0.625 / $2.50). The prompt length counts
  cache reads and writes, as Anthropic bills it; batch is half of whichever card applies.
- `Haiku55` is the first Haiku with adaptive thinking and five effort levels (`ReasonType.None` …
  `Max`, server default `medium`). The API thinks by default, so an unset `Reason` sends an explicit
  `thinking: disabled` — same opt-out as `Opus5`, legal because no effort is sent. Non-default
  `temperature` / `top_p` are a 400, so they no longer compile on this model. Forced `tool_choice` is
  accepted. `Haiku45` is marked obsolete; doc examples of a cheap router model now use `Haiku55`.
- **Fixed** `Sonnet55` cache reads: $0.20 → **$0.10** per MTok (0.05× input), Anthropic's price
  since 2026-10-07.
- **Fixed** `Mythos51` cache reads: $1.00 → **$0.25** per MTok. Anthropic now publishes the same rate
  as Fable 5.1; the class had kept the Mythos 5 rate until it was confirmed.

## 10.17.0 — 2026-10-04

### TranslatePrompt: `Notes` from the author

- **Added** `TranslatePrompt.Notes` (`string?`, default `null`): what the author knows about the text
  — a term to keep, a part a model tends to get wrong. Any language. When set, the prompt gets a
  "Notes from the author" block in `<author_notes>` tags right before the source text, saying the
  notes apply together with the rules and decide where they disagree. When unset or blank, the
  prompt carries no trace of it.
- Measured on a market signal with a price block, EN → pl, 40 runs per row:

  | model | note | half-translated rate (`USD/funt`) |
  | :--- | :--- | :---: |
  | GPT-6 Luna, Low | none | 19 |
  | GPT-6 Luna, Low | "Price lists and tables are translated too: …" | 3 |
  | GPT-6 Luna, Low | "tłumacz bloki cen" | 1 |
  | GPT-6 Luna, Low | "The price list follows the same rules as the prose, …" | 2 |
  | Claude Sonnet 5.5 | none / targeted | 0 / 0 |

  No run echoed the notes into the translation. Identifier fields (`specNet`) were renamed in 1 or 2
  runs of 40 with and without a note alike.
- Tests: an unset, empty or blank note leaves no trace; a note sits between the language rules and
  the source text, and the output contract stays last.

## 10.16.0 — 2026-10-04

### One stream stall limit: `InterEventTimeout`, default 10 minutes

10.14 and 10.15 added `OutputStallTimeout` and `ThinkingStallTimeout` next to the existing
`InterEventTimeout`. All three measured the same thing — the longest silence between two stream
frames — split by phase on the assumption that a model may think silently for many minutes.
Measured on the live APIs, it does not:

| model, effort | run | longest gap between frames |
| :--- | ---: | ---: |
| `gpt-6.1-sol`, xhigh | 121 s | 15 s (reasoning arrives as separate items) |
| `gpt-6.1-sol`, high | 82 s | 12.5 s |
| `gpt-6-luna`, xhigh | 47 s | 4.4 s |
| `gpt-6.1-sol`, low, long answer | 6 to 7 min | 6 s |
| `claude-opus-5-5`, max | 4.7 min | 30 s (`ping` every 30 s while thinking) |
| `claude-sonnet-5-5`, max | 3 min | 30 s |

What can legitimately delay a frame — an overloaded server, a very long prompt being read — does not
depend on the phase, the model or the reasoning effort. So the phases are gone and one setting covers
every streaming provider and every phase:

- **Changed** `Ai:Resilience:InterEventTimeout` default 30 → **10 minutes**: 20× the longest healthy
  gap measured, and a dead stream is re-issued long before a typical caller deadline. Applies to
  Anthropic, OpenAI and xAI streams, single-shot and agent alike.
- **Obsolete** `OutputStallTimeout` and `ThinkingStallTimeout`: ignored, with a compiler warning
  pointing to `InterEventTimeout`. A configuration file that still sets them keeps loading.
- **Removed** the phase tracking and its infrastructure overloads added in 10.14 / 10.15
  (`ResponsesStreamAssembler.ReadAsync` with extra limits, `AiSseReader.ReadFramesAsync` with a
  `Func<TimeSpan>`). The single-limit signatures are unchanged.
- **Kept** from 10.14 / 10.15: re-issuing a stream that stalls, drops or ends early (within
  `MaxRetryAttempts`), and the diagnostic message, which names the last event and when it arrived,
  e.g. `no event for 600 s after response.output_item.added (reasoning) at 7.5 s`.
- **Docs** `AiProviderOptions.Timeout` described a global `HttpClientTimeout` fallback that does not
  exist (`HttpClientTimeout` is obsolete and ignored); it now says what it is — the run timeout of the
  Anthropic CLI transport, ignored by HTTP providers.
- Tests: the stall tests now cover one limit in every phase (mid-answer, before output, after the
  answer), a gap shorter than the limit, and the re-issue paths.

## 10.15.0 — 2026-10-04

### OpenAI / xAI: every phase of a Responses stream has a limit that fits it (#30)

10.14 tightened the watchdog only while a `message` / `function_call` item was open. A stream that
went silent *before* the first output item, or between the answer and `response.completed`, still
waited the full 30-minute `InterEventTimeout`, so the 10.14 stream retry never ran. Reported on
`Sol61 { Reason = Low }`: three hangs in four runs, one HTTP request each, no stall warning.

- **Added** `Ai:Resilience:ThinkingStallTimeout` (default 10 min): the limit while the model
  thinks — before its first output item, inside a reasoning item, around a server-side tool.
  One value for every model and reasoning effort. Measured on the live API, reasoning is not one long
  silence: GPT-6 emits a new reasoning item every few seconds, and the longest gap was 15 s
  (`gpt-6.1-sol`, `xhigh`, 121 s run; 12.5 s at `high`, 4.4 s on `gpt-6-luna` at `xhigh`). What does
  delay the first frame — an overloaded server, a very long prompt being read — is independent of
  effort, so a limit scaled by effort would cut a slow but live low-effort request and still wait too
  long on a dead high-effort one. 10 min leaves a wide margin for a slow server and still re-issues a
  dead stream long before the 30-minute `InterEventTimeout`. (Polling the server instead is not
  available: `GET /v1/responses/{id}` returns 404 while a non-background response is streaming.)
- **Changed** after a writing item closes with nothing else open, the stream only waits for
  `response.completed`, which follows within a second, so `OutputStallTimeout` applies there too. A
  reasoning item opened after an answer (a model that searches again) returns to the thinking limit.
- **Added** diagnostics: the `TimeoutException` names the last event, when it arrived and the phase,
  e.g. `no event for 300 s after response.output_item.done (reasoning) at 7.5 s (thinking)`, and
  the setting to tune. A stream that ends without its terminal event names its last event too.
- **Added** a `ResponsesStreamAssembler.ReadAsync` overload that takes the thinking limit;
  `ResponsesApiTransport.SendAsync(…, AiResilienceOptions, …)` now applies all three limits. Existing
  signatures are unchanged.
- Tests: deterministic streams for a silence before any output (thinking limit), after the answer
  (output limit), reasoning after an answer (no false stall), the diagnostic message, a zero thinking
  limit falling back to `InterEventTimeout`, and a request that never starts answering being
  re-issued. Live: OpenAI / xAI streaming and agent smoke tests, and the long Sol61 `Low` request.

### TranslatePrompt: rewritten without prompt anti-patterns (#29, review)

A review of the 10.14 template found patterns that leak into output or weaken rules. The template is
rewritten across all 19 languages and the fallback:

- the first sentence states the task instead of a persona with a "not a word-for-word converter"
  contrast;
- no em or en dash characters anywhere in the prompt (it had 17 in the Polish render, whose own
  section forbids them); dashes are named where a language uses them;
- formats are shown with placeholders (`<amount> <code>`, `<amount> <code> za <unit>`) instead of
  real currencies, units and values, which models copy into the text at hand;
- one currency rule: an amount takes the ISO code of its currency in the form the language section
  gives (no spelled-out alternative);
- a number next to an identifier, field name or code is still a number and takes the target format;
- plain labels, no bold and no "ONLY"; the source sits in `<source_text>` tags and the output
  contract comes last.

Placeholders alone lost the distinction the old examples carried: the first draft let GPT-6 Luna (Low)
keep `USD/oz`, `USD/bbl` in 8 of 10 runs and made Sonnet 5.5 write the metric rate as a "za" form. The
unit rule now says it in words: a metric or SI symbol keeps its slash, an imperial or US customary
unit is always written out (also in price lists and tables), and a code built from initials stays.

Measured on market text EN → pl (identifier fields, a price block, imperial and metric rates), 10.14
→ new template. The identifier rule and the Polish aside rule were the same in the last three rounds
(52 runs per cell); the final unit rule ran in the last round (20 runs per cell):

| model | numbers next to identifiers left in source format (52) | imperial rates left in English (20) | `MMBtu` rewritten (20) | dashes (52) |
| :--- | :---: | :---: | :---: | :---: |
| GPT-6 Luna, Low | 1 → 2 | 0 → 0 | 0 → 0 | 0 → 0 |
| Claude Sonnet 5.5 | 7 → 0 | 0 → 0 | 0 → 0 | 0 → 0 |

The live smoke test (prose with a `USD/MMBtu` rate) then passed 27 of 28 runs across both models.

## 10.14.0 — 2026-10-04

### OpenAI / xAI: a stream that freezes mid-answer is detected in minutes and re-issued

Reported on `Sol61` (`Reason = Low`, `MaxTokens = 64000`): `GenerateAsync` returned HTTP 200, then
sat silent for 25 minutes until the caller's own deadline. Reproduced the same long request through
the library and straight against `/v1/responses`: both completed (7:04 and 6:38, 34k output tokens,
no gap between frames above 1.2 s), and the library sent the same request body as the direct call.
The parser and the request were fine; what failed was the handling of a server stream that freezes:

- the only stall detector, `InterEventTimeout`, defaults to 30 minutes (reasoning may legitimately
  be silent that long), so a stream that froze mid-answer outlived any reasonable caller deadline;
- once the response headers arrived, nothing re-issued the request — Polly retries only before the
  headers, and the Responses transport had no retry of its own.

Changes:

- **Added** `Ai:Resilience:OutputStallTimeout` (default 2 min). The Responses stream assembler tracks
  whether an output item that streams token by token (`message`, `function_call`) is open; while one
  is, a silence of `OutputStallTimeout` is a dead stream. Reasoning and server-side tools keep the
  long `InterEventTimeout`.
- **Added** stream retries to `ResponsesApiTransport` (OpenAI and xAI: `GenerateAsync`, `ChatAsync`,
  agent turns). A watchdog timeout, a connection that drops mid-body, or a body that ends without
  `response.completed` re-issues the request on the shared schedule (`MaxRetryAttempts`,
  `RetryDelay`), with a warning in the log. The retry restarts generation and is billed again. An
  `error` event, an HTTP error status, a failure before the headers (Polly's job) and caller
  cancellation are not retried. When the budget runs out the original exception surfaces.
- **Added** overloads: `ResponsesApiTransport.SendAsync(…, AiResilienceOptions, …)`,
  `ResponsesStreamAssembler.ReadAsync(…, interEventTimeout, outputStallTimeout, …)` and
  `AiSseReader.ReadFramesAsync(…, Func<TimeSpan>, …)` (limit re-read before every wait). The existing
  overloads behave as before.
- **Changed** a stream that ends before its terminal event now throws `HttpRequestException` with
  `HttpRequestError.ResponseEnded` (same message as before).
- Tests: deterministic stall/retry tests on scripted SSE streams (freeze mid-answer → timeout on the
  short limit; a long silence while reasoning → no timeout; freeze → re-issued and completed;
  truncation → re-issued; retries exhausted → original `TimeoutException`; `error` event and caller
  cancellation → no retry). Live: OpenAI / xAI streaming and agent smoke tests, and the long Sol61
  request re-run on the new code.

### TranslatePrompt: explicit rules for currencies, units and percent signs (#29)

Models localized separators correctly but filled the gaps around money and units differently:
`USD/gal` stayed as is on one model and became the half-translated `USD/galon` on another, and
nothing said where a currency symbol goes.

- **Universal rules**: amounts stay in their source currency with their exact value and decimals
  (never converted); foreign currencies are written with their ISO code unless the language says
  otherwise; units take the target's names without converting values; metric symbols and domain codes
  the culture uses as-is (`kg`, `MWh`, `EUR/MWh`, `MMBtu`) stay; a rate on an English abbreviation
  (`USD/gal`) is written out whole in the target's form; each currency and unit has one form per text.
  The number format explicitly covers ranges, prices, percentages and compound units.
- **Per language** (all 19 sections): a `Currency` line (symbol/code, position, spacing), a `Units`
  line (unit names and the "per" construction — `USD za galon`, `USD je Gallone`, `USD par gallon`,
  `galon başına 3,40 USD`, …) and the percent spacing (`12,5%`, `12,5 %`, Turkish `%12,5`). The
  fallback for other languages states the same rules generically.
- Live EN → pl on market text: GPT-6 Luna and Claude Sonnet 5.5 now both write `4 327,29 USD za uncję`,
  `3,3995 USD za galon`, `96 038`, and keep `USD/MMBtu` and `EUR/MWh`.
- Tests: `TranslatePromptTests` renders every language section; `TranslatePromptLiveSmokeTests`
  (opt-in) checks the Polish forms on two model families.

## 10.13.0 — 2026-09-30

### Tool-step reasoning becomes a separate switch (`ToolStepReasoning`), guarded by analyzer ZAI001

Replaces the 10.12.0 design, where the mode was chosen by assigning a second enum to `Reason`. A
separate switch reads better and keeps "does the model think up front?" independent of "how hard".

- **Changed** `Sonnet55`: new `bool ToolStepReasoning` (default `false`). Off → adaptive thinking
  exactly as before; on → `thinking.type = "between_tools"` (no up-front thinking, reasoning only
  between tool calls, none without tools), with `Reason` as its effort. `Reason` is back to the plain
  `Sonnet55.ReasonType?`.
  - `ToolStepReasoning = true` with `Reason` unset sends no `output_config.effort` (server default
    `high`, which the mode accepts).
- **Added analyzer ZAI001** (shipped in the existing `analyzers/dotnet/cs/Zonit.Extensions.Ai.SourceGenerators.dll`,
  so every package consumer gets it): a compile error when an object initializer sets a switch marked
  `[CapsReason(max)]` to `true` together with a `Reason` above `max` —
  `new Sonnet55 { ToolStepReasoning = true, Reason = Sonnet55.ReasonType.Max }` does not build.
  Verified against a consumer that references the packed packages, not the projects.
- **Added** `CapsReasonAttribute` (Abstractions): declares the cap on a model switch; provider-neutral,
  so a similar mode from another provider can reuse it and the analyzer picks it up without changes.
- **Added a runtime guard**: `AnthropicProvider.ApplyThinking` throws `InvalidOperationException`
  before sending when `ToolStepReasoning` is on and `Reason` is above `High` (the case the compiler
  cannot see, e.g. a level read from configuration). Covers `GenerateAsync`, `ChatAsync`, streaming
  and the agent loop.
- **Removed** (from 10.12.0, published earlier the same day): `Sonnet55.ToolStepReasonType`,
  `AnthropicReason<TReason, TToolStepReason>`, and the two-parameter
  `AnthropicToolStepReasoningBase<TReason, TToolStepReason>` — now
  `AnthropicToolStepReasoningBase<TReason>` (derives from `AnthropicFixedSamplingBase<TReason>`).
  Migration: `Reason = Sonnet55.ToolStepReasonType.Medium` →
  `ToolStepReasoning = true, Reason = Sonnet55.ReasonType.Medium`.
- Tests: `CapsReasonAnalyzerTests` runs the analyzer over in-memory snippets (invalid → ZAI001 error,
  valid → nothing); provider tests cover the wire shape, the no-effort case and the runtime guard.

## 10.12.0 — 2026-09-30

### Tool-step reasoning on Sonnet 5.5; settings that would be an HTTP 400 no longer compile

Breaking (compile-time) — every break below replaces a setting the provider already answered with a
400, so code that compiled against 10.11.0 *and worked* is unaffected except for the Grok enum
rename.

- **Added tool-step reasoning** on `Sonnet55` — the cheapest thinking mode it offers. The model skips
  up-front thinking and reasons only between tool calls; without tools it does not think at all.
  Wire value `thinking.type = "between_tools"` (Anthropic, Sonnet 5.5 only — Opus 5.5 and every other
  Claude model answer it with a 400, verified against the thinking-configuration table). Selected by
  assigning the new `Sonnet55.ToolStepReasonType` (`Low` / `Medium` / `High`) to `Reason`:
  `new Sonnet55 { Reason = Sonnet55.ToolStepReasonType.Medium }`. `Reason = Sonnet55.ReasonType.X`
  still selects adaptive thinking, unchanged.
  - Why one property with two enums rather than a separate flag: two properties could both be set,
    and the API rejects tool-step reasoning at `xhigh` / `max`. `ToolStepReasonType` has no `Extra`
    or `Max`, so the invalid combination is unrepresentable.
  - New types: `AnthropicReason<TReason, TToolStepReason>` (the value `Reason` holds; implicit
    conversions from both enums) and `AnthropicToolStepReasoningBase<TReason, TToolStepReason>`.
    Provider hook: `AnthropicAdaptiveBase.ReasonsAtToolStepsOnly`. The name is provider-neutral on
    purpose, so an equivalent mode from another provider can reuse it.
- **Removed `ReasonType.None`** from `Fable5`, `Fable51`, `Mythos5` and `Mythos51`. These models always
  think; `None` silently meant "server default", not "no thinking". (`Opus55` and `Sonnet55` never had
  it.)
- **Changed** `Grok43` / `Grok45` / `Grok46` / `Grok47` `Reason` from the global `ReasoningEffort?` to a
  nested per-model `ReasonType` holding only the levels xAI accepts: grok-4.3 none…xhigh; grok-4.5
  low/medium/high; grok-4.6 and grok-4.7 low…xhigh. `ReasoningEffort.Max` (and `None` on 4.5–4.7) used
  to compile and fail with a 400. Migration: `Reason = ReasoningEffort.High` →
  `Reason = Grok47.ReasonType.High`.
- **Hid `Temperature` / `TopP`** behind `[Obsolete(error: true)]` on every Claude model that rejects
  non-default sampling parameters (`Opus47`, `Opus48`, `Opus5`, `Opus55`, `Sonnet5`, `Sonnet55`,
  `Fable5`, `Fable51`, `Mythos5`, `Mythos51`), via the new `AnthropicFixedSamplingBase<TReason>`. The
  provider and agent session also stop sending them for these models
  (`AnthropicBase.SupportsSamplingParameters`), so a value set through `ITextLlm` is ignored instead of
  rejected. `Sonnet46`, `Opus46`, `Haiku45` and older keep working sampling parameters.
- `ModelGuardrailTests` pins all of the above by reflection; a scratch compile was used to confirm each
  invalid form fails to build (CS0117 / CS0619 / CS0266).
- Docs: `models.md` gains "Tool-step reasoning" and "Settings that do not compile".

## 10.11.0 — 2026-09-30

### New models: Claude Sonnet 5.5 and GPT-6.1 Sol; Gemini 3.8 Flash pricing follows the clock

- **Added Anthropic `Sonnet55`** (`claude-sonnet-5-5`, released 2026-09-28). Same price as Sonnet 5:
  $2 input / $0.20 cache read / $2.50 cache write (5 min; 1 h is $4) / $10 output per MTok. 1M
  context, 128K output, no fast mode. Thinking **cannot be disabled** (`thinking: disabled` is a
  400), so there is no `ReasonType.None` and an unset `Reason` omits the `thinking` field (server
  default effort `high`). Forced `tool_choice` is rejected, so structured output takes the `auto` +
  instruction path. `Sonnet5` is marked obsolete.
- **Added OpenAI `Sol61`** (`gpt-6.1-sol`, released 2026-09-29). Same rates as `Sol6` except
  cached input, halved to $0.10 per MTok (cache write $2.50, long-context rates past 272K, fast mode
  2×). It rejects reasoning effort `none`, so it uses `OpenAiReasonEffortAlwaysOn`. `Sol6` is marked
  obsolete.
- **Removed** `Gemini38Flash.PricingDate` and `Gemini38Flash.IsLaunchPricing` (added in 10.10.0). The
  prices now read the system clock directly — launch rates through 31 December 2026, $1.50 / $0.15 /
  $7.50 from 1 January 2027 UTC — with the switch itself in an internal, pure `RateCard(at)` function
  that the tests exercise at fixed dates. No per-instance date override is part of the public model.

## 10.10.0 — 2026-09-28

### OpenAI cache-write billing, date-aware Gemini 3.8 Flash pricing, Astra6 effort enum

- **Added** cache-write billing for OpenAI GPT-5.6 and later (`Astra6`, `Sol6`, `Luna6`, `Sol56`,
  `Terra56`, `Luna56`, `Cyber56`). OpenAI charges 1.25× the uncached input rate for tokens written to
  the prompt cache and reports them as `usage.input_tokens_details.cache_write_tokens` (part of
  `input_tokens`). The provider and the agent session now read that field into
  `TokenUsage.CacheWriteTokens`, and the models publish `PriceCachedInputWrite`. Previously those
  tokens were billed as plain input, under-reporting them by 20%. The write rate follows the input
  rate's long-context tier (×2 past 272K input tokens) and the fast-mode 2×. GPT-5.5 and earlier bill
  no cache-write premium and are unchanged.
- **Changed** `Gemini38Flash` to switch its rate card on its own: $0.75 / $0.075 / $3.75 through
  31 December 2026, $1.50 / $0.15 / $7.50 from 1 January 2027 (UTC). The new `PricingDate` property
  (default: now) prices a request at a specific date, e.g. for re-costing historical usage;
  `IsLaunchPricing` says which card applies.
- **Breaking (compile-time):** `Astra6` now takes the new `OpenAiReasonEffortAlwaysOn` enum (`Low` …
  `Max`, no `None`). gpt-6-astra always reasons and answers `reasoning.effort: "none"` with HTTP 400,
  so the old `OpenAiReasonEffortExtended.None` could only fail at runtime. Replace
  `OpenAiReasonEffortExtended.X` with `OpenAiReasonEffortAlwaysOn.X` on `Astra6`.

## 10.9.0 — 2026-09-28

### New models: Claude Opus 5.5, GPT-6 Sol / Luna, Grok 4.7 and the Gemini 3.x line

Additive — no API breaks. Models superseded by these are marked `[Obsolete]` (warning only) and keep
working.

New models:

- **Anthropic `Opus55`** (`claude-opus-5-5`, released 2026-09-22). $4 input / $0.20 cache read /
  $5 cache write (5 min; 1 h is $8) / $20 output per MTok — cheaper than Opus 5 on every rate, with
  a 0.05× cache-read ratio. 1M context, 128K output, fast mode at $8 / $40. **Thinking is always on**:
  there is no `ReasonType.None`, and an unset `Reason` omits the `thinking` field (server default
  effort `medium`) instead of sending `thinking: disabled`, which Opus 5.5 rejects. Forced
  `tool_choice` is rejected too, so structured output takes the `auto` + instruction path
  (`SupportsForcedToolChoice => false`), as on Fable 5.1 / Mythos 5.1.
- **OpenAI `Sol6`** (`gpt-6-sol`) and **`Luna6`** (`gpt-6-luna`), released 2026-09-22 — the GPT-6
  generation of the Sol and Luna tiers at half the GPT-5.6 price: Sol $2 / $0.20 / $10, Luna
  $0.10 / $0.01 / $0.50 per MTok. 1.05M context, 128K output, long-context rates above 272K input
  (input and cache ×2, output ×1.5), fast mode at 2×, batch at half price, effort none → max.
- **OpenAI `GPTTranscribe`** (`gpt-transcribe`, $0.0045/min) — the replacement for `whisper-1` and
  the `gpt-4o-*-transcribe` family, which OpenAI shuts down on 2027-02-26.
- **xAI `Grok47`** (`grok-4.7`, released 2026-09-21). Same rate card as Grok 4.6 ($2 / $0.50 / $6,
  doubled from 200K prompt tokens), 500K context, effort `low` / `medium` / `high` / `xhigh`,
  Priority Processing via `Speed = SpeedType.Fast`. Wired into the effort mapping of both
  `XProvider` and the agent session.
- **Google Gemini 3.x**: `Gemini38Flash` (`gemini-3.8-flash`, GA 2026-09-02 — launch price
  $0.75 / $3.75 until 2026-12-31, then $1.50 / $7.50), `Gemini35Flash`, `Gemini35FlashLite`,
  `Gemini31FlashLite` and `Gemini31Pro` (`gemini-3.1-pro-preview`, tiered above 200K prompt tokens),
  plus the embedding model `GeminiEmbedding2` (`gemini-embedding-2`).

Google provider:

- **Added** thinking-level support. Gemini 3.x models derive from the new
  `GoogleThinkingBase<TReason>` and send `Reason` as `generationConfig.thinkingConfig.thinkingLevel`
  (`minimal` / `low` / `medium` / `high`, per model). They also default `TopP` to `1.0`, so the
  sampling parameters Google deprecated on 2026-07-21 stay off the wire.
- **Fixed** the agent loop for Gemini 3.x: the `thoughtSignature` Gemini returns on a function-call
  part is now echoed back with it. Without it Gemini 3.x rejects the next turn with a 400.
- **Fixed** `GenerateAsync` / `ChatAsync` / streaming reading only the first part of a candidate. A
  thinking model can split its answer across parts; all non-thought text parts are now joined.
- **Fixed** implicit cache hits being billed at the full input rate: `cachedContentTokenCount` is now
  read and billed at the model's cached rate (Gemini 2.5 / 3.x publish one).
- **Added** `outputDimensionality` on embedding requests, taken from `IEmbeddingLlm.Dimensions`.

Pricing and model-id corrections:

- `Gemini25Pro` / `Gemini25Flash` / `Gemini25FlashLite` pointed at preview ids that Google has shut
  down; they now use the stable `gemini-2.5-pro` / `gemini-2.5-flash` / `gemini-2.5-flash-lite`.
  Gemini 2.5 Flash was billed at $0.15 / $0.60 instead of $0.30 / $2.50, Flash-Lite at $0.075 / $0.30
  instead of $0.10 / $0.40, and 2.5 Pro now tiers above 200K ($2.50 / $15). All three are marked
  obsolete — Google limited Gemini 2.5 to existing users on 2026-09-18.
- `GPT4oTranscribe` and `GPT4oTranscribeDiarize` were billed at $0.012/min; OpenAI charges $0.006.

Deprecations (`[Obsolete]`, still functional unless noted):

- Superseded: `Opus5` → `Opus55`, `Sol56` → `Sol6`, `Luna56` → `Luna6`, `Grok46` → `Grok47`.
- Being shut down by the provider: `GPT4oTranscribe`, `GPT4oMiniTranscribe`,
  `GPT4oTranscribeDiarize` (2027-02-26), `GPTImage1Mini` and `GPTImage15` (2026-12-01),
  `GrokImagineImageQuality` (2026-11-02, then redirected to `grok-imagine-image-2.0`).
- Already shut down (requests fail): `Gemini15Pro`, `Gemini20Flash`, `Gemini20FlashLite`,
  `TextEmbedding004`; `Grok41FastReasoning` / `Grok41FastNonReasoning` are redirected by xAI to
  grok-4.3.

## 10.8.1 — 2026-09-17

### Fixed: a web-search answer came back as its preamble

- **Fixed** `AnthropicProvider` reading only the **first** text block of a response. An assistant
  message is a sequence of blocks, and once a server-side tool runs (`web_search`, `web_fetch`,
  code execution) that sequence is `text` ("I'll search for this.") → `server_tool_use` →
  `web_search_tool_result` → several more `text` blocks carrying the researched answer and its
  citations. `GenerateAsync` / `ChatAsync` returned the preamble and silently discarded the answer
  — and with no preamble, one fragment out of a dozen. The whole message is now concatenated, which
  is what the agent loop and the streaming path had always done; that asymmetry is why the same
  prompt worked through `ai.Agent(...)` and made the fault look like a missing tool-continuation
  loop rather than lost text. Anthropic resolves web search **inside one request** (`stop_reason:
  end_turn`), so no loop was ever needed.
- **Changed** the OpenAI and xAI providers to read every `output_text` part of every `message` item
  instead of the first part of the first one. Neither had visibly broken — both return a single
  message today — but a model that searches more than once can emit several, and the truncation
  would have been just as silent.
- Live-verified on all three providers: a "what is the Brent price" prompt now returns the searched
  answer with its numbers, through plain `GenerateAsync`.

**Known limitation, unchanged:** when Anthropic caps its own server-side sampling loop it returns
`stop_reason: pause_turn`, which a single-shot call cannot resume — it throws with a message
pointing at `ai.Agent(...)`, which continues the turn transparently. Rare for a normal search; ask
if you want single-shot to auto-resume too.

## 10.8.0 — 2026-09-17

### Fast mode on OpenAI and xAI, and a shared streaming transport for every Responses-API provider

Additive — no API breaks. `Speed` defaults to `SpeedType.Standard`, so nothing changes until you
opt in, and the transport change is invisible to callers.

Fast mode — one property, three providers:

- **Added** `IFast` to `Astra6`, `Sol56`, `Terra56` and `Luna56`. `Speed = SpeedType.Fast` sends
  OpenAI's `service_tier: "fast"` — up to ~2.5× output tokens/sec and steadier latency, at 2× the
  standard rate on input, cached input and output. The premium composes with long-context tiering
  (fast Sol above 272K input bills $16 / $60 per MTok, not $8 / $40), and Batch rates are untouched
  because fast mode is a synchronous-API tier. Fast mode was renamed from priority processing on
  30 July 2026; GPT-5.6 and earlier echo `priority` back either way.
- **Added** `IFast` to `Grok46`. `Speed = SpeedType.Fast` sends xAI's `service_tier: "priority"`
  (Priority Processing) — higher scheduling priority when xAI is under load, at 2× on every token
  type. Same property and enum as Anthropic's and OpenAI's fast modes; only the wire value differs.
- **Changed** `IFast` into a **rate card rather than a decision**. A model publishes two sets of
  prices — the standard ones on `ILlm` and the fast ones on `IFast` (`GetFastInputPrice`,
  `GetFastOutputPrice`, `GetFastCachedInputPrice`, `GetFastCachedInputWritePrice`) — and no longer
  folds the premium into its own getters. `AiCostCalculator` picks the card when the cost is
  computed. Without that split "asked for fast, was served standard" is inexpressible, and every
  consumer of `ILlm` (estimates, dashboards) silently reports the premium rate.
  - The simple case stays free: a model implements nothing but `Speed` and inherits a uniform 2×
    from the interface defaults — applied on top of its own long-context tiering, not instead of
    it. `FastMultiplier` changes the factor.
  - A tier that is **not** a flat multiple overrides only the rates that differ (e.g. triple
    output, no surcharge on cache reads); the rest keep the default.
- **Added** tier-aware billing (`AiFastTier.WasGranted`, `AiCostCalculator.CalculateCosts(…,
  fastGranted)`). Both providers downgrade to standard scheduling when their fast capacity is
  exhausted and only charge the premium when the response echoes the tier back — so the library
  reads that echo, logs a warning, and bills the tier that was actually served. Billing the
  requested tier would have inflated every cost figure by 2× for as long as a provider was busy.
  Verified against both APIs: OpenAI answers a `service_tier: "fast"` request with `"priority"`
  (the pre-rename spelling) and a downgraded one with `"default"`; xAI echoes `"priority"`.

Long-response fix, now for OpenAI **and** xAI (the fault fixed on Anthropic in 10.6.3):

- **Fixed** `GenerateAsync` / `ChatAsync` and every agent turn dropping long answers on both
  providers. They held one buffered HTTP response open for the whole generation, so with
  `max_output_tokens` defaulting to the model's full capacity (128K–131K) a large structured answer
  could outlive `AttemptTimeout` — Polly then cancelled it and retried **from zero**, burning the
  budget on a request that failed the same way each time. All of them now send `stream: true` and
  reassemble the SSE frames, so liveness rather than total duration is what is measured. Both HTTP
  clients moved to `AddAiStreamingResilienceHandler`, and stalls are caught by
  `Ai:Resilience:InterEventTimeout` plus HTTP/2 keep-alive pings. A stream that ends before its
  terminal event throws instead of returning half an answer.
- **Fixed** `StreamAsync` / `ChatStreamAsync` yielding nothing on both providers. OpenAI read the
  Chat Completions shape (`delta.text`) and xAI read the buffered shape
  (`output[].content[].text`); the Responses API streams text as a plain string `delta` on
  `response.output_text.delta`. Neither shape ever appears on a frame.
- **Changed** OpenAI's non-`completed` status error from `"OpenAI status: incomplete"` to the reason
  the API actually gave. `incomplete` + `max_output_tokens` now raises `AiEmptyResponseException`
  with `AiResponseError.Truncated` (not transient — raise `MaxTokens` or lower reasoning effort),
  `content_filter` raises `Refusal`, and a `failed` status carries the server's own error message.
- **Added** a buffered fallback for accounts that may not stream: OpenAI gates streaming on
  organization verification for several model families, so a 400 naming the `stream` parameter now
  switches that provider to buffered requests (with a warning) instead of failing every call.

New shared infrastructure in `Zonit.Extensions.Ai` (provider packages build on it):

- `AiSseReader` — SSE frame reading plus the dead-stream watchdog, in one place. Anthropic's
  assembler now reads through it too, so every provider stall-detects identically.
- `ResponsesStreamAssembler` — Responses-API stream → the same body the buffered endpoint returns.
  Shared by OpenAI and xAI, which mirrors OpenAI's wire format.
- `ResponsesApiTransport` — the POST itself: streaming by default, the verified-org fallback, and
  error handling. Used by both providers' single-shot paths and both agent loops.

## Unreleased

### GPT-6 Astra, Claude Fable 5.1, GPT Image 2.5, Grok Imagine 2.0 — and token-billed images

**Breaking only for hand-rolled image models.** `IImageLlm` is unchanged; the new
`ITokenPricedImageLlm` sits beside it. Everything else is additive plus pricing corrections.

New models:

- **Added** `Astra6` (`gpt-6-astra`) — OpenAI's most capable model, released September 3, 2026.
  1.05M context (922K max input), 128K output, $10 / $1 cached / $50 per MTok, batch and flex at
  half, knowledge cutoff April 30, 2026. Long context (>272K input) doubles the input side and
  raises output by half ($20 / $2 / $75), same shape as GPT-5.6.
- **Added** `Cyber56` (`gpt-5.6-cyber`) — the security-research member of the GPT-5.6 family.
  400K context / 272K max input, $12.50 / $1.25 / $75, Responses endpoint only. Gated: requires
  approval through OpenAI's Daybreak program, so an ordinary key gets model-not-found.
- **Added** `GPTImage25Flare` (`gpt-image-2.5-flare`, fast everyday generation) and
  `GPTImage25Sunburst` (`gpt-image-2.5-sunburst`, editing precision). Both add the `xhigh` and
  `max` quality tiers above the 1.x line.
- **Added** `Fable51` (`claude-fable-5-1`) and `Mythos51` (`claude-mythos-5-1`) — the successors to
  Fable 5 / Mythos 5 at the same $10 / $50 per MTok. Fable 5.1 cuts cache reads to **$0.25**
  (a quarter of Fable 5). Mythos 5.1 keeps $1.00: Anthropic has not confirmed it shares the lower
  rate, and over-reporting beats under-reporting a budget.
- **Added** `GrokImagineImage20` (`grok-imagine-image-2.0`, $0.04/image) and
  `GrokImagineImageQuality` (`grok-imagine-image-quality`, $0.05/image), with the wider aspect-ratio
  set (16 values incl. ultrawide 21:9 and 5:2) plus optional `resolution` (1k / 2k) and `quality`
  (low / medium / auto). Both parameters are omitted from the request unless set, so the API
  defaults still apply.

Pricing corrections:

- **Changed** `Sol56` to OpenAI's cut: **$5/$30 → $4/$20** per MTok (cached $0.50 → **$0.40**,
  batch $2.50/$15 → **$2/$10**; long context $10/$1/$45 → **$8/$0.80/$30**). Every Sol-56 cost
  figure was ~50% high. OpenAI lists the new rates as promotional through November 21, 2026.
- **Changed** image billing for `gpt-image-2` and the 2.5 family from per-image to **per token** —
  the scheme OpenAI actually uses. Text input $5 / $1.25 cached, image input $8 / $2 cached, image
  output $30 per MTok. `GPTImage2` previously carried a placeholder per-image schedule copied from
  GPT Image 1.5, which had no relationship to the bill.
- **Fixed** `AiProvider.CalculateCost(IImageLlm, int)`, which returned `PriceOutput × imageCount`
  instead of the per-image price — harmless while `PriceOutput` was a per-image figure, but $30 per
  image once the token rate moved in. It now delegates to `AiCostCalculator.CalculateImageCost`,
  the same path the rest of the library used.

New API:

- **Added** `ITokenPricedImageLlm` (five per-MTok rates) and `ImageTokenUsage` (the text/image
  input/output token split), plus `AiCostCalculator.CalculateImageTokenCosts`. The OpenAI provider
  now reads the images endpoint's `usage` block and reports real input/output token counts and
  costs on `MetaData.Usage`; it previously discarded that block and reported only a flat output
  cost. `GetImageGenerationPrice()` stays on these models as a documented pre-flight **estimate**.
- **Added** `AnthropicBase.SupportsForcedToolChoice`. The always-thinking Fable / Mythos tier
  rejects a forced `tool_choice` with a 400 even when the request omits `thinking` — thinking runs
  server-side regardless. Structured output on `Fable5`, `Fable51`, `Mythos5` and `Mythos51` now
  takes the `auto` + instruction path unconditionally instead of forcing the tool and failing.

> **Estimate caveat:** OpenAI has not published a token table for GPT Image 2.5, so
> `GetImageGenerationPrice()` extrapolates from the published GPT Image 1 table (1024×1024: low
> 272, medium 1 056, high 4 160 tokens), which scales exactly with pixel area; `xhigh` and `max`
> are estimated at 1.5× and 2× `high`. Billing is unaffected — it uses the endpoint's own counts.


### Grok 4.6, and xAI's 200K price tier applied where it was missing

**Not breaking for callers — one new model plus pricing fixes.** Code that pins `Grok45` keeps
working; it now raises `CS0618` like the rest of the superseded Grok line.

- **Added** `Grok46` (`grok-4.6`) — xAI's frontier model for coding, agentic work and knowledge
  work. 500K context, text + image in, $2 / $6 per MTok, knowledge cutoff February 1, 2026.
- **Added** the `xhigh` reasoning level to the xAI provider. grok-4.6 is the first Grok model to
  accept a fourth effort level, and xAI spells it `"xhigh"` — `ReasoningEffort.Extra.ToString()`
  would have sent `"extra"` and taken an HTTP 400, so the enum→wire step now goes through
  `XEffortWire.Map`. `ReasoningEffort.None` and `.Max` remain rejected by grok-4.6.
- **Fixed** `Grok45`'s cached-input rate: **$0.50 → $0.30** per MTok. $0.50 is grok-4.**6**'s rate;
  grok-4.5 has always been cheaper on cache reads, so every cached token was over-reported by 67%.
- **Added** the 200K context tier to `Grok45`, which had none — above the threshold xAI bills
  **double on all three rates** ($4 / $0.60 / $12). Long-context calls were under-reported by half.
- **Added** cached-read tiering (`GetCachedInputPrice`) on both `Grok45` and `Grok46`. The existing
  Grok classes tier input and output only, so cache reads on a ≥200K prompt still bill at the
  short-context rate — exactly the workload where cache reads dominate the bill.
- **Changed** the threshold comparison to `>=`. xAI documents the tier as "≥ 200k"; the older Grok
  classes use `> 200_000`, which mis-prices a request of exactly 200,000 prompt tokens.
- **Deprecated** `Grok45` → migrate to `Grok46`, and repointed the `[Obsolete]` text on `Grok43`,
  the `Grok420*` family and `Grok41Fast*` at `Grok46` (they still named grok-4.5 "xAI's current
  flagship").

> **Still outstanding:** `Grok43`, `Grok420*` and `Grok41Fast*` keep the exclusive `>` threshold,
> carry cached rates derived as 25% of input rather than xAI's published values (e.g. `Grok43`
> $0.3125 vs a published $0.20), and never tier the cached rate. They are all `[Obsolete]`, so this
> was left alone rather than rewritten blind.

### Claude Sonnet 5 price cut is now permanent

**Not breaking — pricing metadata only.** No API change; existing calls just cost less to report.

- **Changed** `Sonnet5` pricing to Anthropic's standing rate: **$2 / $10** per MTok (input / output),
  down from $3 / $15. Cache rates follow the same 1.25× / 0.1× multipliers: write $3.75 → **$2.50**,
  read $0.30 → **$0.20**.
- **Why:** the $2 / $10 rate shipped at launch as introductory pricing through August 31, 2026, and
  Anthropic has since made it the standard price — the increase to $3 / $15 scheduled for
  September 1, 2026 will not happen. The class documented the *scheduled* rate, so every cost
  figure it produced was ~50% high.

### GPT-5.6 price cut, and long-context pricing keyed on the context size

**Breaking — `ILlm` gained methods and `GetOutputPrice` gained a parameter.** Only code that
*implements* `ILlm` by hand is affected; callers of `IAiProvider.CalculateCost` are not.

- **Changed** GPT-5.6 pricing to OpenAI's 2026-07-30 cut: `Terra56` $2.50/$15 → **$2/$12** (cached
  $0.25 → $0.20, batch $1.25/$7.50 → $1/$6) and `Luna56` $1/$6 → **$0.20/$1.20** (cached $0.10 →
  $0.02, batch $0.50/$3 → $0.10/$0.60). `Sol56` is unchanged at $5/$30.
- **Changed** `ILlm.GetOutputPrice(long tokenCount)` to `GetOutputPrice(long inputTokens, long
  outputTokens)`. Long-context surcharges are keyed on the size of the **context**, even the ones
  that raise the *output* rate — GPT-5.6 bills output at 1.5× ($45 / $18 / $1.80) once input passes
  272K. The old signature only saw the output count, so that tier could never be reached.
- **Fixed** the same dead threshold in five xAI models (`Grok420Reasoning`, `Grok420NonReasoning`,
  `Grok420MultiAgent`, `Grok41FastReasoning`, `Grok41FastNonReasoning`): they compared the *output*
  count against 200K / 128K / 512K, above `MaxOutputTokens`, so the doubled and quadrupled output
  rates were unreachable.
- **Fixed** cache pricing being ignored for every reasoning model. `AiCostCalculator` gated its
  cache-aware path on `ITextLlm`, but `IReasoningLlm` declares its own `PriceCachedInput` without
  deriving from `ITextLlm` — so cache reads on the whole GPT-5.x / o3 / Sol / Terra / Luna family
  were billed at the **full input rate**. Cache rates now resolve through `ILlm.GetCachedInputPrice`
  / `GetCachedInputWritePrice`, with no marker-interface gate.
- **Added** `ILlm.GetBatchInputPrice` / `GetBatchOutputPrice`, so `CalculateBatchCost` picks up
  long-context batch tiers (Sol: $5 / $22.50 past 272K) instead of the flat `BatchPrice*`
  properties.
- **Changed** `AiCostCalculator.CalculateOutputCost(llm, outputTokens)` to
  `CalculateOutputCost(llm, inputTokens, outputTokens)`.
- **Unchanged** for model authors who do not tier by context: `LlmBase` supplies every new method
  with the classic flat-rate behaviour, so only models that genuinely price differently above a
  threshold override anything.

### Anthropic single-shot calls stream on the wire and reassemble

**Not breaking — no API change.** `GenerateAsync` / `ChatAsync` still take the same arguments and
still return one finished `Result<T>`. What changed is underneath: the Anthropic HTTP transport now
sends `stream: true` and rebuilds the complete response from the SSE frames.

- **Fixed** a hang on large responses. The previous buffered `POST` held one HTTP response open for
  the entire generation. Because `MaxTokens` defaults to the model's full output capacity (128k on
  Opus / Sonnet 5), a large structured answer could legitimately outlive the per-attempt timeout —
  at which point the request was cancelled and **retried from zero**, multiplying cost with no
  chance of succeeding. Anthropic documents this and their own SDKs refuse to send such a request.
  Lowering `MaxTokens` (the historical workaround) is no longer needed.
- **Changed** the Anthropic API transport to streaming resilience. A per-attempt wall-clock cap must
  not apply to a stream; liveness is enforced by `Ai:Resilience.InterEventTimeout` and HTTP/2
  keep-alive pings instead. `AttemptTimeout` no longer affects Anthropic text calls.
- **Added** strict truncation handling. A stream that ends before the terminal `message_stop`, or
  whose tool-input fragments do not form valid JSON, now throws. A buffered response was
  all-or-nothing for free; a stream is not, and a half-parsed structured answer must never reach the
  caller as a success.
- **Unchanged** `StreamAsync` / `ChatStreamAsync` — still live text deltas, still text-only. Output
  size is not a reason to choose them over `GenerateAsync`; see [`usage.md`](./usage.md) → *Three
  ways to run a call*.

## 10.6.2 — 2026-07-26

### Claude Opus 5; batch TTS with stitching, seeds and subtitle alignment

- **Added** `Opus5` (`claude-opus-5`) — successor to `Opus48`, same pricing ($5 / $25 per MTok,
  cache write $6.25, read $0.50), 1M context / 128K output, fast mode ($10 / $50) via `IFast`, full
  `Low`…`Max` effort ladder including `Extra` (wire `xhigh`). Thinking is **on by default on the
  wire**, so the class sets `ThinkingEnabledByDefault` like `Sonnet5`: leaving `Reason` unset still
  means "no thinking" because the provider then sends an explicit `thinking: {"type":"disabled"}`.
- **Deprecated** `Opus48` → migrate to `Opus5`.
- **Added** TTS overloads on `IAiProvider` / `IModelProvider`: `SpeechPrompt { Text, PreviousText?,
  NextText? }` (keeps prosody continuous between lines), batch synthesis from
  `IReadOnlyList<string>` with automatic stitching of neighbouring sentences, and
  `GenerateWithTimestampsAsync` → `Result<SpeechTimestamps>` with per-character timing
  (`.ToWords()` for subtitle cues).
- **Added** ElevenLabs request options: seed, speed, language, text normalization and audio tags;
  implemented the `/with-timestamps` endpoints and alignment mapping, plus request validation.

## 10.6.1 — 2026-07-22

### Superseded models marked `[Obsolete]`

- **Deprecated** model classes that newer releases replaced, across Google (Gemini), OpenAI (GPT,
  image) and xAI (Grok), each carrying its recommended replacement in the attribute message.
  Behaviour is unchanged — the models still work; the attribute only signals what not to pick for
  new code.
- **Changed** `llms.md` to flag deprecated classes with ⚠️ and list the replacement in the
  *Deprecated models* section.

## 10.6.0 — 2026-07-22

### Typed image/video prompts and central input validation

**Breaking.** The image and video `GenerateAsync` overloads no longer accept a plain `IPrompt<Asset>` —
they take `IImagePrompt` / `IVideoPrompt`, so a text prompt can no longer be passed to an image model
by accident.

- **Added** `IImagePrompt` / `IVideoPrompt` and the ready-made `ImagePrompt` / `VideoPrompt` classes
  (`Text` plus an optional source `Image` / `Video`). For templated prompts, inherit
  `ImagePromptBase` / `VideoPromptBase`.
- **Added** central input validation: files are checked against the model's declared channels, and a
  call must carry text or a file. Mismatches now fail fast with a clear message instead of reaching
  the provider.
- **Added** `GrokImagineVideo15` (`grok-imagine-video-1.5`).

#### Migration

```csharp
// Before
await ai.GenerateAsync(imageModel, new MyPrompt { … }, ct);

// After
await ai.GenerateAsync(imageModel, new ImagePrompt { Text = "a red bicycle" }, ct);
await ai.GenerateAsync(imageModel, new ImagePrompt { Text = "make it snowy", Image = source }, ct);
await ai.GenerateAsync(videoModel, new VideoPrompt { Text = "slow zoom in", Image = photo }, ct);
```

## 10.5.0 — 2026-07-19

### ElevenLabs provider: text-to-speech (`ISpeechLlm`)

- **Added** the `Zonit.Extensions.Ai.ElevenLabs` package with DI registration
  (`AddAiElevenLabs()`, binds `Ai:ElevenLabs`) and the `ISpeechLlm` capability interface, so
  `GenerateAsync(speechLlm, string)` returns `Result<Asset>` with the audio.
- **Added** TTS models (`ElevenV3`, `ElevenMultilingualV2`, `ElevenTurboV2` / `V2_5`,
  `ElevenFlashV2` / `V2_5`), the `ElevenVoices` catalogue, `ElevenAudioFormat`, and per-character
  billing so cost lands in `MetaData` like every other modality.

## 10.4.0 — 2026-07-12

### Global HTTP/SOCKS proxy for every provider

- **Added** the `Ai:Proxy` section (`AiProxyOptions`: `Enabled`, `Address`, `Username`, `Password`)
  — set once, applied to every provider's HTTP client. Supports HTTP and SOCKS addresses.
- **Added** a per-provider opt-out: `AiProviderOptions.UseProxy = false` excludes one provider while
  the rest keep the proxy. Useful for reaching a region-locked model (e.g. Grok 4.5 is EU-blocked)
  through an allowed-region exit node without routing unrelated traffic.

## 10.3.7 — 2026-07-12

### Fixed: OpenAI agent stopped after one tool call

- **Fixed** `OpenAiAgentSession` dropping per-request configuration on continuation. Tools,
  instructions, output format and reasoning are now resent with **every** request that carries a
  `previous_response_id` — previously they were sent only on the first turn, so the model lost its
  tools mid-run and the agent behaved as if it had none.

## 10.3.6 — 2026-07-12

### Strongly-typed reasoning effort for OpenAI models

**Breaking.** The per-model nested `ReasonType` enum is gone. Effort levels are now enforced by the
model's own enum, so passing a level a model does not support is a compile-time error.

- **Removed** `ReasonType` from OpenAI model classes.
- **Added** `OpenAiReasoningBase<TReason>` plus `OpenAiReasonEffort` (`None`, `Low`, `Medium`,
  `High` — GPT-5.0–5.5 and the o-series) and `OpenAiReasonEffortExtended`, which adds `Xhigh` for
  GPT-5.6 (Sol / Terra / Luna).

#### Migration

```csharp
// Before
new GPT55 { Reason = GPT55.ReasonType.High }

// After
new GPT55 { Reason = OpenAiReasonEffort.High }
new Sol56 { Reason = OpenAiReasonEffortExtended.Xhigh }
```

## 10.3.5 — 2026-07-11

### OpenAI GPT-5.6 tier: Sol / Terra / Luna

- **Added** `Sol56` (`gpt-5.6-sol`), `Terra56` (`gpt-5.6-terra`) and `Luna56` (`gpt-5.6-luna`) —
  1,050,000 context / 128,000 output, text + image in. GPT-5.6 replaces the pro/mini/nano naming
  with these three tiers.

## 10.3.4 — 2026-07-09

### xAI Grok 4.5

- **Added** `Grok45` (`grok-4.5`) and extended `reasoning.effort` support through `XProvider` and
  `XAgentSession`.
- **Note** the model is region-locked: xAI answers `403 … not available in your region` based on the
  **source IP**, not the account. Route that provider through an allowed-region proxy — see the
  `Ai:Proxy` support added in 10.4.0.

## 10.3.3 — 2026-06-30

### Claude Sonnet 5

- **Added** `Sonnet5` (`claude-sonnet-5`) — adaptive thinking, 1M context, 128K output (Sonnet 4.6
  capped at 64K), and `Reason = Sonnet5.ReasonType.Extra` (wire `xhigh`), which Sonnet 4.6 does not
  expose.
- **Added** `AnthropicAdaptiveBase.ThinkingEnabledByDefault`. Sonnet 5 turns thinking **on** when the
  `thinking` field is omitted — unlike every other model here. With the flag set, the provider sends
  an explicit `thinking: {"type":"disabled"}` when `Reason` is unset, so "Reason not set" keeps
  meaning "no thinking" across the whole SDK.
- **Deprecated** `Sonnet46` → migrate to `Sonnet5`.

## 10.3.2 — 2026-06-30

### Recovery from double-encoded JSON

- **Fixed** `JsonResponseParser` failing when a model returned JSON as a *string* inside the JSON
  (arrays and objects alike, including a whole collection stuffed into one property). Recovery runs
  **only** after a deserialization error, so valid responses take the same path as before.

## 10.3.1 — 2026-06-21

### `ConversationInfo` in the run context

- **Added** `ConversationInfo` to `IRunContext` (`MessageCount`, `IsEmpty`), initialized by
  `AgentRunner` before tools are resolved. Lets a tool or a sub-agent's `IsAvailable` branch on how
  far the conversation has got — e.g. expose an onboarding tool only on an empty conversation.

## 10.3.0 — 2026-06-20

### Tool context is now a typed bag (`IRunContext`); sub-agents can hide themselves (`IsAvailable`)

**Breaking.** A tool's trusted server context moved from a single typed `TScope` to a typed **bag**
passed as the first parameter of `ExecuteAsync`. This lets one tool read many context models — and
*write* back into them — instead of being limited to one overloaded context object.

- **Removed** `ToolBase<TScope, TInput, TOutput>` (the three-generic scoped base) and the internal
  `IScopedTool`. `ToolBase` is back to two generics: `ToolBase<TInput, TOutput>`.
- **Changed** the tool entry point to take the run context first:
  `ExecuteAsync(IRunContext context, TInput input, CancellationToken ct)`. **Every** tool override
  gains the `IRunContext context` first parameter (tools that need no context simply ignore it).
- **Added** `IRunContext` (+ `RunContext`, public, in `Zonit.Extensions.Ai.Abstractions`; reflection-free,
  AOT/trim-clean). A type-keyed bag mirroring ASP.NET Core's `IFeatureCollection`:
  - `Get<T>()` → value or `null`; `GetRequired<T>()` → value or throws `AiToolContextException` **to
    the caller** (a wiring mistake, never reported to the model); `TryGet<T>(out T?)`; `Has<T>()`;
    `Set<T>(value)`; `Values`.
  - The bag holds your instances **by reference**, so a tool can write a server-resolved value into a
    context model (e.g. stamp a worker id) instead of returning it through the model — keeping it out
    of the token stream where the model could alter it. Mutability follows the model's own accessors
    (`set` vs `init`). Backed by a `ConcurrentDictionary` (structurally safe under parallel tool calls;
    making the held models thread-safe is yours to decide).
- **Added** `IAgent.IsAvailable(IRunContext context)` (default `true`, overridable on `AgentBase`).
  Return `false` and the sub-agent is omitted from the parent model's tool set — declarative
  permission / scenario gating. Evaluated **once** when the run's tool set is assembled (a sub-agent
  can't be removed mid-run); the next run re-evaluates against a refreshed context. Keep it
  synchronous and side-effect-free — load permission data into the context *before* the run.
- **Unchanged** `.WithContext(...)` on the fluent builder still seeds the values (call once per
  distinct type); the runner now builds one `IRunContext` per run, shares it across every tool, and
  forwards it to sub-agents.

#### Migration

```csharp
// Before (≤ 10.2.x) — single TScope, resolved by type into the first parameter:
public sealed class GetMyOrdersTool : ToolBase<UserContext, Input, Output>
{
    public override Task<Output> ExecuteAsync(UserContext context, Input input, CancellationToken ct)
    {
        var userId = context.UserId;
        ...
    }
}

// After (11.0.0) — two generics; read what you need from the bag:
public sealed class GetMyOrdersTool : ToolBase<Input, Output>
{
    public override Task<Output> ExecuteAsync(IRunContext context, Input input, CancellationToken ct)
    {
        var user = context.GetRequired<UserContext>();   // same throw-if-missing guarantee
        var userId = user.UserId;
        ...
    }
}
```

A plain tool that read no context simply adds the unused first parameter:
`ExecuteAsync(Input input, …)` → `ExecuteAsync(IRunContext context, Input input, …)`. `.WithContext(...)`
call sites are unchanged. See [`tools.md`](./tools.md) and [`subagents.md`](./subagents.md).

#### Why

The single-`TScope` model forced one overloaded context object and capped a tool at exactly one
context type — a tool needing data from two models couldn't get it, and the object grew bloated. The
bag lets each tool pull only the models it cares about, register as many as needed, and write
server-resolved values back so sensitive ids never round-trip through the model. `IsAvailable` builds
permissions, plans and scenarios straight into agent assembly instead of leaving the model to police
itself.

## 10.2.2 — 2026-06-19

### Provider fixes: MCP config on Windows, Gemini tool results, OpenAI/xAI structured output

- **Fixed** the Anthropic CLI transport passing MCP configuration inline, which `cmd.exe` mangled on
  Windows. It is now written to a temporary `.json` file and deleted after the run.
- **Fixed** Google / Gemini rejecting a tool result that was not a JSON object. A scalar or array
  return value is now wrapped as `{ "result": … }` before being sent as `functionResponse.response`.
- **Fixed** OpenAI and xAI structured output being sent as `response_format`. Both now use
  `text.format`, which is what those APIs require — and it is resent on every turn, verified by a
  regression test.
- **Added** LIVE smoke tests for OpenAI, Google, Anthropic (API and SDK) and xAI agents covering
  tool use, structured output and loose schemas.

## 10.2.1 — 2026-06-17

### Trusted tool context over the CLI / MCP bridge

- **Added** `AgentSessionContext.Context` and `AgentToolContextBinder`, so a tool exposed through the
  Claude Code CLI / MCP bridge receives the same trusted context as one running on the HTTP path.
  Before this, `.WithContext(...)` values reached tools only on the direct provider path.

## 10.2.0 — 2026-06-17

### Sub-agents: their own MCP servers, and an unbounded tool builder

- **Added** `IAgent.Mcps` (`IReadOnlyList<Mcp>`, empty by default, defaulted on both `AgentBase<TOutput>`
  and `AgentBase<TInput, TOutput>`). A sub-agent can now declare its **own** MCP servers alongside its
  own `Tools` — `public override IReadOnlyList<Mcp> Mcps => [new("github", "https://…/sse", token, …)];`.
  When the parent delegates, those servers are connected for the sub-agent's nested run and their remote
  tools are exposed under the `"{Name}.{tool}"` prefix (filtered by `Mcp.AllowedTools`: `null` = all,
  empty = none). The parent's MCP servers are **not** inherited — a sub-agent only sees what it declares,
  the same rule already used for `Tools`. See [`subagents.md`](./subagents.md).
- **Added** `Toolset.Add<T>()` → `ToolsetBuilder`, a `typeof`-free, compile-checked, **unbounded** tool
  chain: `Toolset.Add<A>().Add<B>().Add<C>()…`. The fixed-arity `Toolset.Of<…>()` overloads (one to six)
  capped a sub-agent at six tools; `Add<T>()` removes that ceiling. The builder implements
  `IReadOnlyList<Type>`, so it drops straight into `IAgent.Tools`; each `Add` returns a new immutable
  builder (no shared-state surprises). `Of<…>()` and `Toolset.None` are unchanged.

#### Why

Sub-agents could already carry their own local tools but had no way to reach an external MCP server, and
the `Toolset.Of<…>()` helper stopped at six tools. Both are now first-class: per-agent MCP and an
arbitrary number of tools, with no `typeof` and no reflection (AOT/trim-clean).

## 10.1.0 — 2026-06-17

### Anthropic: Claude Code CLI transport, and tool-using agents over it

- **Added** `AnthropicOptions.Transport` (`AnthropicTransport` enum): `Api` (default, HTTP Messages
  API — unchanged behaviour), `Sdk` (run through the local **Claude Code CLI** `claude -p`, authed by
  the machine's `claude login` subscription — no API key), and `Auto` (CLI first, fall back to the
  HTTP API for what the CLI can't do when `ApiKey` is set, else throw). The transport is chosen
  **explicitly** as the first argument — `AddAiAnthropic(AnthropicTransport.Sdk, …)` — or via
  `"Ai:Anthropic:Transport"`, because the CLI is not behaviourally identical to the API (Claude Code
  applies its own system prompt). See [`sdk.md`](./sdk.md).
- **Added** `AnthropicCliOptions` (bound from `Ai:Anthropic:Cli`): `ExecutablePath` (else OS
  auto-discovery), `PermissionMode`, `OAuthToken`, `AuthToken`, `WorkingDirectory`, `Timeout`,
  `AdditionalArguments`, `AdditionalEnvironment`. On the SDK transport, prompt-cache markers are
  ignored (the CLI caches automatically); requests the CLI can't represent (image/PDF attachments)
  fall back to the API under `Auto`, or throw under `Sdk`.
- **Added** the opt-in **`Zonit.Extensions.Ai.Sdk`** package + `AddAiAgentToolBridge()`. It hosts the
  app's `ITool` set as a secured **loopback (`127.0.0.1`) MCP server** (per-run bearer token) so a
  CLI-driven agent (`claude -p`) can call your C# tools. Required for tool-using agents on `Sdk`/`Auto`;
  without it, `Auto` falls back to the HTTP API (when `ApiKey` is set) and `Sdk` throws. Hand-rolled
  (`HttpListener` + `System.Text.Json`), no ASP.NET Core, AOT/trim-clean. (The `Zonit.Extensions.Ai.Mcp.Server`
  name is reserved for a future general-purpose MCP server.) See [`sdk.md`](./sdk.md).
- **Note** — on the CLI agent path the CLI owns the loop, so framework-side gates
  (`MaxIterations`/`MaxParallelToolCalls`/`OnToolCall`/per-tool timeout) and nested-usage tracking do
  not apply; token usage comes from the CLI's report. Use the `Api` transport when you need them.

#### Why

To let requests (and tool-using agents) run through a Claude **subscription** via the Claude Code CLI
instead of a metered API key, on Windows and Linux — while keeping the HTTP API as the default and the
`Auto` fallback for anything the CLI cannot do.

## 10.0.8 — 2026-06-17

### Resilience: one shared retry model for every provider

- **Added** `Ai:Resilience.InterEventTimeout` (stream-liveness watchdog) and a shared
  `AiResilienceOptions.RetryDelay(attempt)` schedule. The client-side stream / agent-turn retry now
  reads the **same** `MaxRetryAttempts` / `RetryBaseDelay` / `RetryMaxDelay` knobs as the HTTP-layer
  Polly retries — configure retry once, it applies to both layers and every provider.
- **Changed** retry defaults to step over a typical 30–90 s provider incident:
  `MaxRetryAttempts` 3 → 6, `RetryBaseDelay` 2 s → 5 s, `RetryMaxDelay` 30 s → 60 s.
- **Removed** the provider-local stream knobs `AnthropicOptions.StreamMaxRetries`,
  `StreamRetryBaseDelay`, `StreamInterEventTimeout`. Use `Ai:Resilience` instead.

  | Old (`Ai:Anthropic`) | New (`Ai:Resilience`) |
  | :--- | :--- |
  | `StreamMaxRetries` | `MaxRetryAttempts` |
  | `StreamRetryBaseDelay` | `RetryBaseDelay` |
  | `StreamInterEventTimeout` | `InterEventTimeout` |

### Empty responses now throw instead of returning empty — on every call path

- **Added** `AiEmptyResponseException` (a plain `Exception`, **not** tied to the agent loop) and the
  `AiResponseError` codes `AI-E1001` (empty after retries), `AI-E1002` (truncated), `AI-E1003`
  (refusal). See [`errors.md`](./errors.md).
- **Changed** every call path — `GenerateAsync`, `ChatAsync`, `StreamAsync`, `ChatStreamAsync`, and
  the agent loop — across **all** providers to throw a coded `AiEmptyResponseException` when the
  model yields no usable content, rather than surfacing an empty `Value` (or, on the single-shot
  path, an untyped `InvalidOperationException` — the old `"No text in … response"`). A server-side
  empty response can happen anywhere, so the type and codes are uniform everywhere. Anthropic and X
  classify the cause (truncated / refusal / data-loss) and retry the data-loss case on the shared
  budget; the OpenAI-compatible providers throw `EmptyAfterRetries` directly. Callers no longer need
  an `if (string.IsNullOrWhiteSpace(result.Value))` guard.
- `stop_reason=pause_turn` on a non-agent call still throws `InvalidOperationException` — it is a
  misuse (only the agent path resumes server-tool continuations), not an empty-content fault.

#### Why

A scheduled publish was lost during a ~35-minute provider incident: the previous defaults put all
retry attempts inside the same bad window, the turn stayed empty, and the agent returned an empty
value that flowed downstream. The longer shared budget rides out the common short blips; when an
outage outlasts it, the operation fails loudly (and is re-runnable) instead of emitting nothing.
