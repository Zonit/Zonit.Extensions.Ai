# Models and capabilities

A model is a small strongly-typed class that implements `ILlm` plus one or more capability
interfaces. The interface it implements decides which `GenerateAsync` overload accepts it, so
the compiler stops you from, for example, asking an embedding model to generate an image.

| Interface | Enables |
| :--- | :--- |
| `ILlm` | Base contract: name, context window, pricing, capabilities |
| `IAgentLlm` | Tool-calling and the agent loop (most chat models implement this) |
| `IReasoningLlm` | Configurable reasoning effort, summary, verbosity |
| `IImageLlm` | Image generation |
| `IEmbeddingLlm` | Text embeddings |
| `IAudioLlm` | Audio transcription (speech → text) |
| `ISpeechLlm` | Speech synthesis / TTS (text → speech) |
| `IVideoLlm` | Video generation |
| `IFast` | Opt-in fast inference tier (premium pricing) |

## Picking a model

Concrete model classes live in the provider package under its `Llm/` folder. Use IntelliSense;
do not invent or memorise model names, because they change every release. Verified examples at
the time of writing: OpenAI `Sol62`, `Astra62`, `Terra61`, `Luna6`, `GPTImage26Flare`, `TextEmbedding3Large`,
`GPTTranscribe`; Anthropic `Sonnet56`, `Opus56`, `Haiku55`, `Fable52`; Google `Gemini38Flash`,
`Gemini4Argon`, `Gemini4Carbon`; xAI `Grok47`. For the capability each package provides,
see [`providers.md`](./providers.md).

> 📋 For the complete, always-current list of **every** model — provider, context window,
> modalities, capabilities and price (including cache) — see the generated
> [`llms.md`](./llms.md). It is produced from the model types by a test, so it
> never goes stale; do not edit it by hand.

Select the model in one place and pass it to `GenerateAsync`.

```csharp
ILlm model = quality switch
{
    Quality.Low    => new GPT5Mini(),
    Quality.Medium => new GPT5(),
    Quality.High   => new GPT52(),
    _              => new GPT5(),
};
var result = await ai.GenerateAsync(model, prompt, ct);
```

## Speech (text-to-speech)

`ISpeechLlm` models turn **text into audio** — the mirror of `IAudioLlm` transcription. Install a
TTS provider (`Zonit.Extensions.Ai.ElevenLabs`, register with `AddAiElevenLabs()`), pick a model,
set the voice and output format on the instance, then pass the text:

```csharp
using Zonit.Extensions.Ai.ElevenLabs;

var speech = new ElevenMultilingualV2
{
    Voice  = ElevenVoices.Rachel,               // any voice id — see below
    Format = ElevenAudioFormat.Mp3_44100_128,   // enum, not a raw string
};

Result<Asset> audio = await ai.GenerateAsync(speech, "Cześć, jak się masz?", ct);
await File.WriteAllBytesAsync("out.mp3", audio.Value.Data, ct);   // Asset carries bytes in .Data
```

The configuration lives on the model object (same convention as image models), so the positional
call takes only the text. Cost is per input character: `ai.CalculateCost(speech, text.Length)`.

### Continuous, consistent narration

Each `GenerateAsync` is a **separate synthesis**, so both the voice character and the intonation
reset between calls — audible as "jumps" when you render a script line-by-line. Two knobs fix that,
and both are **on by default**:

**1. Seed (`ElevenLabsSpeechBase.Seed`) — consistent voice character.** A seed (0..4 294 967 295) makes
sampling *best-effort deterministic*: the same text + seed + settings yields the same audio
(determinism is not guaranteed). By default **the model auto-generates one random seed per instance**
and sends it on every call — so reusing one model object across a script already keeps the voice
steady, even if you never touch the property. Set your own value for full run-to-run reproducibility,
or set `Seed = null` to opt out (ElevenLabs then randomizes per call and does **not** return the seed).

**2. `SpeechPrompt.PreviousText` / `NextText` — continuous intonation.** Feed each line the surrounding
text as context (ElevenLabs `previous_text` / `next_text`); it is not spoken and not billed, but lets
the narrator flow out of the previous line and into the next.

**Easiest: hand the whole script to the batch overload.** It returns one recording per line and fills
the context automatically — `previous_text` = the *last sentence* of the previous line, `next_text` =
the *first sentence* of the next — while the model's shared seed keeps the character consistent:

```csharp
var speech = new ElevenMultilingualV2 { Voice = ElevenVoices.Rachel }; // random seed auto-set & reused

string[] script =
[
    "She slowly opened the ancient door.",
    "I could not believe my eyes. The whole room was made of gold.",
    "We had finally found it.",
];

IReadOnlyList<Result<Asset>> takes = await ai.GenerateAsync(speech, script, ct);
for (var i = 0; i < takes.Count; i++)
    await File.WriteAllBytesAsync($"line{i}.mp3", takes[i].Value.Data, ct);
```

Prefer manual control? Use the single-line `SpeechPrompt` overload and set the context yourself:

```csharp
var line = await ai.GenerateAsync(speech, new SpeechPrompt
{
    Text         = lines[i],
    PreviousText = i > 0 ? lines[i - 1] : null,
    NextText     = i < lines.Count - 1 ? lines[i + 1] : null,
}, ct);
```

The boundary sentences are also **character-capped** (~300, whole-word) taken from the correct end —
the *tail* of the previous line, the *head* of the next — so unpunctuated text (one giant "sentence")
never blows up the context.

### Emotion & delivery (audio tags — no separate "prompt" field)

There is no dedicated emotion parameter — delivery is directed **inside the text**, plus the numeric
`Style` / `Stability` on the model. On the **`ElevenV3`** model you write inline
[audio tags](https://elevenlabs.io/blog/v3-audiotags): cues in square brackets that the model interprets
and performs. Because the direction rides in the string, a plain script array already carries it (other
models — Multilingual v2, Turbo, Flash — do **not** interpret tags and would read the brackets literally,
so use `ElevenV3` for this).

**Tags are free-form, not a fixed list.** They are descriptive cues the model *interprets*, so you are
not limited to a fixed vocabulary — experiment with plain descriptions. In particular:

- **Multi-word tags work:** `[resigned tone]`, `[laughs softly]`, `[speaking quickly]`, `[drawn out]`.
  So yes — something like `[nervous]` or `[nervous, rushed]` is fine; it's your description, not a keyword.
- **Stack them:** you can place several tags in one line/sentence, e.g. `[nervous][whispers]`.
- It is **best-effort / experimental** (v3 is alpha): "there are likely many more effective tags — try
  descriptive emotional states and actions and keep what lands."

Rough menu of what people use (any descriptive variant works):

| Category | Examples |
| :--- | :--- |
| Emotion | `[excited]` `[nervous]` `[sad]` `[angry]` `[happily]` `[calm]` `[curious]` `[frustrated]` `[sorrowful]` |
| Delivery / tone | `[whispers]` `[shouts]` `[rushed]` `[drawn out]` `[cheerfully]` `[deadpan]` `[sarcastic]` `[resigned tone]` `[<x> accent]` |
| Non-verbal / reactions | `[laughs]` `[laughs softly]` `[sighs]` `[gasps]` `[gulps]` `[clears throat]` `[stammers]` `[crying]` |
| Sound effects | `[gunshot]` `[clapping]` `[explosion]` |

**Caveat — the tag must fit the voice.** A calm voice asked to `[shout]`, or a shouting voice asked to
`[whisper]`, won't land well; pick a voice whose character can reach the direction (and Instant Voice
Clones handle v3 better than Professional ones).

**Usage — one tag per example:**

```csharp
var voice = new ElevenV3 { Voice = ElevenVoices.Rachel };   // v3 = audio-tag support

// emotion — tag at the start sets the mood for the line
await ai.GenerateAsync(voice, "[excited] We actually did it!");

// non-verbal reaction — mid-sentence
await ai.GenerateAsync(voice, "Well [sighs] I suppose we can try again.");

// delivery + multi-word tag
await ai.GenerateAsync(voice, "[whispers] Don't tell anyone.");
await ai.GenerateAsync(voice, "Fine [resigned tone], have it your way.");

// stacked tags on one line
await ai.GenerateAsync(voice, "[nervous][rushed] We need to leave. Now.");

// a whole directed scene in one call — each prompt rendered exactly as given, no stitching
IReadOnlyList<Result<Asset>> takes = await ai.GenerateAsync(voice,
[
    new SpeechPrompt { Text = "[excited] We did it!" },
    new SpeechPrompt { Text = "[whispers] ...but don't tell anyone." },
]);
```

### Subtitles / captions — timestamps

For a voice-over on a subtitled video, use `GenerateWithTimestampsAsync` — it returns the audio
**plus per-character timing**, and `ToWords()` rolls those up to word cues you can turn into an SRT/VTT:

```csharp
Result<SpeechTimestamps> r = await ai.GenerateWithTimestampsAsync(speech, "Hello there, welcome back.");

await File.WriteAllBytesAsync("vo.mp3", r.Value.Audio.Data);      // the audio
foreach (var w in r.Value.ToWords())                              // word-level cues
    Console.WriteLine($"{w.Start:mm\\:ss\\.fff} → {w.End:mm\\:ss\\.fff}  {w.Word}");

// r.Value.Characters gives the raw per-character alignment if you need finer control.
```

Only providers that return alignment (ElevenLabs, xAI) support this; others throw `NotSupportedException`.

### Model capability matrix (ElevenLabs)

| Model | Audio tags (`[excited]`…) | Request stitching (prev/next) | Max chars |
| :--- | :---: | :---: | ---: |
| `ElevenV4` / `ElevenV4Turbo` | ✅ | ❌ (not documented for v4) | 10 000 |
| `ElevenV3` | ✅ | ❌ (v3 doesn't support it) | ~5 000 |
| `ElevenMultilingualV2` | ❌ | ✅ | 10 000 |
| `ElevenTurboV2_5` / `ElevenFlashV2_5` | ❌ | ✅ | 40 000 |
| `ElevenTurboV2` / `ElevenFlashV2` | ❌ | ✅ | 30 000 |

The provider enforces this: on v3 and v4 it **omits** `previous_text`/`next_text` automatically, so
the same `SpeechPrompt` / script code works on any model — they express through tags instead of
stitching. v4 also takes only stability and similarity, so `Style` and `Speed` are left out of its
requests. `SupportsAudioTags` / `SupportsRequestStitching` / `SupportsStyleAndSpeed` on the model
expose these flags. (`ElevenTurboV2` / `ElevenTurboV2_5` are deprecated by ElevenLabs — use the Flash
models.)

**Choosing a model.** Concrete `Eleven*` classes live under the package's `Llm/` folder and appear
in [`llms.md`](./llms.md). Rough guide: `ElevenV4` (flagship, most natural, 90+ languages),
`ElevenV4Turbo` (v4 at ~100 ms latency, for agents), `ElevenV3` (previous generation),
`ElevenMultilingualV2` (quality, 29 languages), `ElevenFlashV2_5` (lowest latency, cheapest). Pick
with IntelliSense.

**xAI voices.** `Zonit.Extensions.Ai.X` also synthesizes speech: `new GrokTts { Voice =
GrokVoices.Ara, Language = "pl" }` ($15 per 1M characters, up to 60 000 per request, timed synthesis
supported, no request stitching).

**Voice.** A voice is a string id, because providers expose thousands of premade voices plus your
own cloned/designed ones — too many to enumerate. `ElevenVoices` is a small catalog of premade ids
for convenience (`ElevenVoices.Rachel`), but **any** id works, including a cloned-voice id from your
account: `new ElevenMultilingualV2 { Voice = "xxxx" }`. (Professional/cloned voices
may require a higher ElevenLabs subscription tier; the API returns a clear 403 if your plan can't use
one.)

**Format.** `ElevenAudioFormat` is an enum (fixed set, IDE-discoverable) whose members map to the
API's `output_format` wire value — MP3 at several bitrates, raw PCM, and μ-law for telephony.

**Tuning delivery.** `Stability`, `SimilarityBoost`, `Style` and `UseSpeakerBoost` are init
properties on the model with sensible defaults; override them for more or less expressive output.

### Creating your own model

The `Eleven*` classes cover the current engines, but the set of models changes — you can add one
(or a preconfigured variant) yourself without waiting for a package update. Derive from
`ElevenLabsSpeechBase` and set `Name` to the ElevenLabs `model_id`:

```csharp
using Zonit.Extensions.Ai.ElevenLabs;

// A brand-new engine id not yet in the package:
public sealed class ElevenSomethingNew : ElevenLabsSpeechBase
{
    public override string Name => "eleven_something_new";   // the model_id sent to the API
    public override int MaxCharacters => 40_000;             // reject longer text up front
    public override decimal PricePerThousandCharacters => 0.30m; // your plan's rate, for cost math
}
```

Because it derives from the same base, it flows through `ai.GenerateAsync(speech, text)` exactly like
the built-ins. Often you don't even need a subclass — just build a preconfigured instance where you
need it (voice and delivery are init properties):

```csharp
var narrator = new ElevenMultilingualV2 { Voice = ElevenVoices.Adam, Stability = 0.7 };
var line = await ai.GenerateAsync(narrator, "Rozdział pierwszy.", ct);
```

Custom subclasses you define in your own project do **not** appear in the generated
[`llms.md`](./llms.md) (that catalog reflects only the provider packages) — that is expected; the
catalog lists what ships in the box, your models are yours.

## Reasoning models

Reasoning models expose effort, summary and verbosity through typed properties. The effort enum is
per tier, so a model only accepts the levels its API actually supports (passing an unsupported level
is a compile-time error). OpenAI GPT-5.0–5.5 / o-series use `OpenAiReasonEffort`
(none/low/medium/high); GPT-5.6 (Sol / Terra / Luna), GPT-5.6 Cyber, GPT-6 Sol and GPT-6 Luna use
`OpenAiReasonEffortExtended`, which adds `Xhigh` and `Max`; GPT-6 / GPT-6.2 Astra and GPT-6.1 / GPT-6.2 Sol, which
always reason, use `OpenAiReasonEffortAlwaysOn` (no `None`). Anthropic, Google and xAI models carry
a nested `ReasonType` per model (e.g. `Opus56.ReasonType`, `Grok47.ReasonType`).

```csharp
var r = await ai.GenerateAsync(
    new GPT52
    {
        Reason    = OpenAiReasonEffort.High,     // None, Low, Medium, High
        Verbosity = OpenAiReasoningBase.VerbosityType.Low,   // Low, Medium, High
    },
    prompt, ct);

// O-series models always reason.
await ai.GenerateAsync(new O3 { Reason = OpenAiReasonEffort.High }, "Prove...", ct);

// GPT-5.6+ (Sol / Terra / Luna) and GPT-6 (Astra / Sol / Luna) add two deeper effort levels: Xhigh and Max.
await ai.GenerateAsync(new Luna6 { Reason = OpenAiReasonEffortExtended.Xhigh }, prompt, ct);

// GPT-6.2 Astra / Sol (and GPT-6 Astra, GPT-6.1 Sol) always reason: their enum has no None (the API rejects it).
await ai.GenerateAsync(new Astra62 { Reason = OpenAiReasonEffortAlwaysOn.Max }, prompt, ct);
await ai.GenerateAsync(new Sol62 { Reason = OpenAiReasonEffortAlwaysOn.Xhigh }, prompt, ct);
```

Gemini 3.x models take a `thinkingLevel` the same way, through a model-specific `ReasonType`. Gemini
3.x cannot switch thinking off; the lowest level, `Minimal`, exists only on the models whose API
accepts it (e.g. `Gemini35Flash`, `Gemini35FlashLite` — not `Gemini38Flash`).

```csharp
await ai.GenerateAsync(new Gemini38Flash { Reason = Gemini38Flash.ReasonType.High }, prompt, ct);
await ai.GenerateAsync(new Gemini35FlashLite { Reason = Gemini35FlashLite.ReasonType.Minimal }, prompt, ct);
```

Reasoning tokens are reported on `MetaData.Usage.ReasoningTokens`. See [`results.md`](./results.md).

### Tool-step reasoning (cheapest thinking mode)

Some models can skip up-front thinking and reason **only between tool calls**. Without tools they do
not think at all. It is the cheapest thinking mode on models where thinking cannot be switched off,
and the natural choice for price-sensitive tool loops. Today only Claude Sonnet 5.5 offers it
(Anthropic wire value `thinking.type = "between_tools"`); every other Claude model answers it with a
400, so it is not exposed on them.

Its successor, Claude Sonnet 5.6 (`Sonnet56`), dropped it: `between_tools` returns a 400 there too.
Moving a tool-step loop to `Sonnet56` means adaptive thinking at `ReasonType.Low`.

It is a separate switch, **off by default** — the model thinks normally unless you turn it on.
`Reason` keeps its meaning: with the switch off it is the adaptive-thinking level, with it on it is
the effort of the tool-step reasoning.

```csharp
new Sonnet55()                                                                  // adaptive thinking, server default (high)
new Sonnet55 { Reason = Sonnet55.ReasonType.Max }                               // adaptive thinking, max
new Sonnet55 { ToolStepReasoning = true }                                       // tool-step, server default (high)
new Sonnet55 { ToolStepReasoning = true, Reason = Sonnet55.ReasonType.Medium } // tool-step, medium
new Sonnet55 { ToolStepReasoning = true, Reason = Sonnet55.ReasonType.Max }    // error ZAI001 — does not compile
```

The API accepts tool-step reasoning only up to `high`. The switch carries `[CapsReason(High)]`, and the
analyzer shipped in the `Zonit.Extensions.Ai` package reports **ZAI001** (a compile error) when an
object initializer sets it together with `Extra` / `Max`. A level the compiler cannot see (computed at
runtime) is rejected by the provider with an `InvalidOperationException` before anything is sent.
Progress notes the model writes between tool calls come back as `thinking` blocks and are billed as
output.

### Settings that do not compile (instead of failing with HTTP 400)

The library keeps settings a provider rejects off the model type, so a mistake is a compile error
rather than a 400 at runtime:

| Setting | Models | Why |
| :--- | :--- | :--- |
| `ReasonType.None` | `Opus56`, `Sonnet56`, `Opus55`, `Sonnet55`, `Fable5`, `Fable51`, `Fable52`, `Mythos5`, `Mythos51`, `Mythos52` | Thinking cannot be disabled (`thinking: disabled` → 400). Leave `Reason` null for the server default. |
| `OpenAiReasonEffortAlwaysOn` (no `None`) | `Astra62`, `Sol62`, `Astra6`, `Sol61`, `Cyber6` | Reasoning effort `none` → 400. |
| `Grok47.ReasonType` etc. (no `Max`; no `None` on 4.5–4.7; no `Extra` on 4.5) | `Grok43`, `Grok45`, `Grok46`, `Grok47` | Levels xAI does not accept → 400. |
| `ToolStepReasoning = true` with `Reason` above `High` (analyzer **ZAI001**) | `Sonnet55` | Tool-step reasoning at `xhigh` / `max` → 400. Runtime values are checked before sending. |
| `Temperature`, `TopP` (`[Obsolete(error: true)]`) | `Opus47`, `Opus48`, `Opus5`, `Opus55`, `Opus56`, `Sonnet5`, `Sonnet55`, `Sonnet56`, `Fable5`, `Fable51`, `Fable52`, `Mythos5`, `Mythos51`, `Mythos52` | Non-default sampling parameters → 400. A value set through `ITextLlm` is not sent. |

## Fast mode (`IFast`)

Some models offer a faster inference tier with the same weights at premium pricing. Cost
calculation switches to the fast rate automatically when it is selected.

```csharp
await ai.GenerateAsync(new Opus55 { Speed = SpeedType.Fast }, "Draft a release note.", ct);
await ai.GenerateAsync(new Sol62 { Speed = SpeedType.Fast }, "Draft a release note.", ct);
await ai.GenerateAsync(new Grok47 { Speed = SpeedType.Fast }, "Draft a release note.", ct);
```

One property, three providers — each provider's own wire spelling is handled for you:

| Models | On the wire | Premium | Notes |
| :--- | :--- | :--- | :--- |
| `Opus55`, `Opus5`, `Opus48` | `speed: "fast"` (+ fast-mode beta header) | 2× input and output | Needs fast-mode access on the account (research preview, first-party API only). Anthropic removes fast mode for `Opus48` on 30 November 2026. `Opus56` has no fast mode on the Claude API (only on Google-managed Vertex AI), so keep `Opus55` where fast mode matters. |
| `Fable52`, `Mythos52` | `speed: "fast"` | 2× input and output ($16 / $80 per MTok) | Messages API on the Claude API; not on Batch. |
| `Astra62`, `Sol62`, `Astra6`, `Sol61`, `Sol6`, `Terra61`, `Luna6`, `Sol56`, `Terra56`, `Luna56` | `service_tier: "fast"` | 2× on input, cached input and output | OpenAI fast mode (renamed from priority processing). Up to ~2.5× output tokens/sec and steadier latency. Not available for Batch, fine-tuned models or embeddings. |
| `Grok47`, `Grok46` | `service_tier: "priority"` | 2× on every token type | xAI Priority Processing — higher scheduling priority (lower TTFT and inter-token latency) when xAI is under load. |
| `Sol62`, `Astra62` with `SpeedType.UltraFast` | `service_tier: "ultrafast"` | 3× on every token type through 28 February 2027, 6× from 1 March 2027 (Pacific time) | OpenAI ultrafast (`IUltraFast`) — a tier above fast mode with its own capacity and rate limits, US data residency only. The GPT-6.2 launch promotion follows the system clock. |
| `Sol61`, `Astra6` with `SpeedType.UltraFast` | `service_tier: "ultrafast"` | 6× on every token type | Not part of the GPT-6.2 promotion. |

The premium composes with long-context tiering rather than replacing it: a fast `Sol62` request
above 272K input tokens bills at 2× the *long-context* rate ($8 / $30 per MTok), not 2× the short
one. `Speed` defaults to `SpeedType.Standard` everywhere, so nothing changes until you opt in, and
setting it on a model that does not implement `IFast` has no effect. `SpeedType.UltraFast` on a
model without `IUltraFast` (e.g. `new Opus55 { Speed = SpeedType.UltraFast }`) is rejected with
`NotSupportedException` before the request is sent, rather than silently run at another tier.

```csharp
await ai.GenerateAsync(new Sol62 { Speed = SpeedType.UltraFast }, "Draft a release note.", ct);  // $6 / $30 per MTok until 28 Feb 2027, then $12 / $60
```

### How the premium is applied

A model publishes its **rate cards** — standard prices on `ILlm`, fast ones on `IFast`, ultrafast
ones on `IUltraFast` — and never chooses between them itself. The choice happens where the cost is
computed:

```csharp
// standard card
AiCostCalculator.CalculateCosts(llm, usage);
// the card of the tier the provider says it served (downgrades included)
AiCostCalculator.CalculateCosts(llm, usage, AiFastTier.Served(llm, echoedTier, …));
```

`model.GetInputPrice(...)` therefore always returns the *standard* rate, whatever `Speed` says.
That is deliberate: a model that folded the premium into its own getters could not express "asked
for fast, was served standard", and every other reader of `ILlm` — estimates, dashboards, reports —
would quote the premium rate for a request that was billed as standard.

Writing a fast-capable model is still a one-liner when the tier is a flat multiple (every provider
today charges 2× on everything):

```csharp
public class MyModel : LlmBase, IFast
{
    public SpeedType Speed { get; init; } = SpeedType.Standard;   // that's it — 2× by default
    // public decimal FastMultiplier => 1.5m;                     // a different uniform factor
}
```

If the fast tier is **not** a flat multiple, override only the rates that differ — the rest keep
the uniform default:

```csharp
public class MyModel : LlmBase, IFast
{
    public SpeedType Speed { get; init; } = SpeedType.Standard;

    public decimal GetFastOutputPrice(long inputTokens, long outputTokens) => 30.00m;  // triples
    public decimal GetFastCachedInputPrice(long inputTokens) => PriceCachedInput!.Value; // no surcharge
    // input keeps the default 2×
}
```

Both OpenAI and xAI serve fast mode as best-effort: if the account's fast/priority capacity is
exhausted, the request runs at standard speed and the response says so (`service_tier: "default"`).
The provider reads that echo back, logs a warning, and **bills the request at the standard rate** —
the same rule the providers themselves use, so a busy hour does not silently double every cost
figure. Watch for those warnings if latency matters: they mean you paid for standard speed and got
it.

## Prompt caching (Anthropic)

Anthropic models cache the stable prefix of a request (system prompt, tool catalogue, the
conversation so far) server-side and replay it on later turns at ~10% of the input price. Turn it
on with the `Cache` property — it is **off by default** (`Cache.None`).

```csharp
using Zonit.Extensions.Ai.Anthropic;   // the Cache enum

await ai.Agent(
        new Opus56 { Cache = Cache.FiveMinutes },  // None | FiveMinutes | OneHour
        new ResearchPrompt { Topic = "EU AI Act" })
    .AddTool<SearchTool>()
    .RunAsync();
```

| TTL | When to use it |
| :--- | :--- |
| `Cache.None` | One-off calls with no shared prefix (default). |
| `Cache.FiveMinutes` | Agent and chat loops where turns land within a few minutes. |
| `Cache.OneHour` | Long-running sessions or chats with idle gaps over five minutes (beta TTL). |

The first turn *writes* the prefix (1.25× input for `FiveMinutes`, 2× for `OneHour`); every later
turn *reads* it at ~10% of input price, so caching is net-positive from the second turn onward —
the exact shape of an agent run, where the system prompt and tool definitions repeat every turn.
**Enable it whenever you build an agent, run a multi-turn chat, or fire repeated calls that share
a large prompt prefix.** No per-call wiring is needed: once `Cache` is set the library places the
cache breakpoints (tools, system, the two most recent turns) automatically, and cached /
cache-write tokens are reported and priced separately on `MetaData.Usage` (see
[`results.md`](./results.md)). Caching is Anthropic-only; other providers ignore the property.
