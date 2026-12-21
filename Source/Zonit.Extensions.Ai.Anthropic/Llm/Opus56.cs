namespace Zonit.Extensions.Ai.Anthropic;

/// <summary>
/// Claude Opus 5.6 - Successor to <see cref="Opus55"/> and the current Opus-tier
/// model, released 21 December 2026. Same rates as Opus 5.5 ($4 / $20 per MTok,
/// cache reads 0.05× input). Supports adaptive thinking with five effort levels
/// (see <see cref="ReasonType"/>), including <see cref="ReasonType.Extra"/>.
/// </summary>
/// <remarks>
/// <para>
/// 1M token context window at standard pricing (no surcharge for long context),
/// 128K max output. Unlike Opus 5.5, the <c>output-300k-2026-03-24</c> Batch API
/// beta has no effect: batch output stays at 128K. Knowledge cutoff October 2026.
/// </para>
/// <para>
/// <b>Thinking is always on.</b> Like <see cref="Opus55"/>, the model rejects both
/// an explicit <c>thinking: { "type": "disabled" }</c> and the legacy
/// <c>budget_tokens</c> mode with a 400, so there is no <c>None</c> level here and
/// leaving <see cref="AnthropicReasoningBase{TReason}.Reason"/> <c>null</c> omits
/// the <c>thinking</c> field — the server then thinks adaptively at its default
/// effort, <c>medium</c>. The effort levels are recalibrated against Opus 5.5:
/// the same level does not mean the same amount of thinking, so re-test the level
/// a prompt runs at when moving it over.
/// </para>
/// <para>
/// <b>No fast mode on the Claude API.</b> Anthropic offers Opus 5.6 fast mode only on
/// Google-managed Vertex AI, which this provider does not call, so the class has no
/// <c>Speed</c> switch; keep <see cref="Opus55"/> where fast mode matters.
/// </para>
/// <para>
/// Forced <c>tool_choice</c> (<c>any</c> / <c>tool</c>) is rejected, so structured
/// output goes through <c>auto</c> plus an instruction (see
/// <see cref="AnthropicBase.SupportsForcedToolChoice"/>). Non-default
/// <c>temperature</c> / <c>top_p</c> / <c>top_k</c> and assistant prefill are
/// rejected too. Requires 30-day data retention on the Claude API unless the
/// organization is eligible for zero data retention.
/// </para>
/// </remarks>
public class Opus56 : AnthropicFixedSamplingBase<Opus56.ReasonType>, IAgentLlm
{
    /// <summary>
    /// Adaptive-thinking effort levels accepted by Claude Opus 5.6. Numeric
    /// values match <see cref="ReasoningEffort"/> exactly. There is no
    /// <c>None</c> slot — thinking cannot be switched off on this model.
    /// </summary>
    public enum ReasonType
    {
        /// <summary>Light reasoning — fastest, lowest cost.</summary>
        Low = 1,
        /// <summary>Balanced reasoning depth. The server default when <c>Reason</c> is not set.</summary>
        Medium = 2,
        /// <summary>Deep multistep reasoning.</summary>
        High = 3,
        /// <summary>Extra effort — above <see cref="High"/> but below <see cref="Max"/>. Wire value <c>"xhigh"</c>.</summary>
        Extra = 4,
        /// <summary>Maximum thinking budget — slowest, highest accuracy.</summary>
        Max = 5,
    }

    /// <inheritdoc />
    public override string Name => "claude-opus-5-6";

    /// <inheritdoc />
    public override decimal PriceInput => 4.00m;

    /// <inheritdoc />
    public override decimal PriceOutput => 20.00m;

    /// <inheritdoc />
    /// <remarks>5-minute TTL (1.25× input). The 1-hour TTL is $8 (2× input), derived by the base.</remarks>
    public override decimal PriceCachedWrite => 5.00m;

    /// <inheritdoc />
    /// <remarks>0.05× input, as on Opus 5.5.</remarks>
    public override decimal PriceCachedRead => 0.20m;

    /// <inheritdoc />
    public override int MaxInputTokens => 1_000_000;

    /// <inheritdoc />
    public override int MaxOutputTokens => 128_000;

    /// <inheritdoc />
    public override ChannelType Input { get; } = ChannelType.Text | ChannelType.Image;

    /// <inheritdoc />
    public override ChannelType Output { get; } = ChannelType.Text;

    /// <inheritdoc />
    protected internal override bool SupportsForcedToolChoice => false;

    /// <inheritdoc />
    public override ToolsType SupportedTools => ToolsType.WebSearch | ToolsType.MCP;

    /// <inheritdoc />
    public override EndpointsType SupportedEndpoints => EndpointsType.Chat | EndpointsType.Response;

    /// <inheritdoc />
    public override FeaturesType SupportedFeatures =>
        FeaturesType.Streaming |
        FeaturesType.FunctionCalling |
        FeaturesType.Reasoning;
}
