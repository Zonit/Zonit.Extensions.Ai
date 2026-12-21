namespace Zonit.Extensions.Ai.Anthropic;

/// <summary>
/// Claude Sonnet 5.6 - Successor to <see cref="Sonnet55"/> and the current Sonnet-tier
/// model, released 21 December 2026. Same $2 / $10 per MTok pricing as Sonnet 5.5
/// (cache reads $0.10). Supports adaptive thinking with five effort levels
/// (see <see cref="ReasonType"/>), including <see cref="ReasonType.Extra"/>.
/// </summary>
/// <remarks>
/// <para>
/// 1M token context window at standard pricing (no long-context surcharge), 128K max
/// output. Unlike Sonnet 5.5, the <c>output-300k-2026-03-24</c> Batch API beta has no
/// effect: batch output stays at 128K. Knowledge cutoff October 2026. No fast mode.
/// </para>
/// <para>
/// <b>Thinking is always on, with no tool-step mode.</b> Sonnet 5.5's
/// <c>thinking: { "type": "between_tools" }</c> (its
/// <see cref="AnthropicToolStepReasoningBase{TReason}.ToolStepReasoning"/>) returns a 400
/// here, as do <c>disabled</c> and <c>budget_tokens</c>. So there is no <c>None</c> level
/// and no <c>ToolStepReasoning</c> switch; leaving
/// <see cref="AnthropicReasoningBase{TReason}.Reason"/> <c>null</c> omits the
/// <c>thinking</c> field and the server thinks adaptively at its default effort,
/// <c>medium</c> — one level below Sonnet 5.5's <c>high</c>. Where Sonnet 5.5 ran with
/// tool-step reasoning, use <see cref="ReasonType.Low"/>.
/// </para>
/// <para>
/// Forced <c>tool_choice</c> (<c>any</c> / <c>tool</c>) is rejected, so structured
/// output goes through <c>auto</c> plus an instruction (see
/// <see cref="AnthropicBase.SupportsForcedToolChoice"/>). Non-default
/// <c>temperature</c> / <c>top_p</c> / <c>top_k</c> and assistant prefill are rejected
/// too.
/// </para>
/// </remarks>
public class Sonnet56 : AnthropicFixedSamplingBase<Sonnet56.ReasonType>, IAgentLlm
{
    /// <summary>
    /// Adaptive-thinking effort levels accepted by Claude Sonnet 5.6. Numeric values
    /// match <see cref="ReasoningEffort"/> exactly. There is no <c>None</c> slot —
    /// thinking cannot be switched off on this model.
    /// </summary>
    public enum ReasonType
    {
        /// <summary>Light reasoning — fastest, lowest cost. The closest this model gets to "thinking off".</summary>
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
    public override string Name => "claude-sonnet-5-6";

    /// <inheritdoc />
    public override decimal PriceInput => 2.00m;

    /// <inheritdoc />
    public override decimal PriceOutput => 10.00m;

    /// <inheritdoc />
    /// <remarks>5-minute TTL (1.25× input). The 1-hour TTL is $4 (2× input), derived by the base.</remarks>
    public override decimal PriceCachedWrite => 2.50m;

    /// <inheritdoc />
    /// <remarks>0.05× input, as on Sonnet 5.5.</remarks>
    public override decimal PriceCachedRead => 0.10m;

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
