using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zonit.Extensions;
using Zonit.Extensions.Ai.Converters;

namespace Zonit.Extensions.Ai.X;

/// <summary>
/// X (Grok) provider implementation.
/// Uses Responses API (/v1/responses) with Agent Tools for web/X search.
/// </summary>
/// <remarks>
/// Structured output is AOT-safe on the documented <see cref="PromptBase{TResponse}"/>
/// path: the request schema comes from the build-time <c>AiSchemaRegistry</c> and the
/// response is deserialized through a source-generated <c>JsonTypeInfo&lt;TResponse&gt;</c>.
/// No class-level trim/AOT suppression is needed — the only reflection touchpoints are
/// genuinely-gated fallbacks that live behind their own annotations.
/// </remarks>
[AiProvider("x")]
public sealed class XProvider : IModelProvider
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<XProvider> _logger;
    private readonly XOptions _options;
    private readonly AiResilienceOptions _resilience;

    /// <param name="httpClient">Typed client carrying the streaming resilience pipeline.</param>
    /// <param name="options">Provider options (key, base URL).</param>
    /// <param name="logger">Provider logger.</param>
    /// <param name="aiOptions">
    /// Global AI options, for the stream watchdogs and stream retries. Optional so the constructor stays
    /// source-compatible; DI always supplies it (<c>AddAi()</c> registers it).
    /// </param>
    public XProvider(
        HttpClient httpClient,
        IOptions<XOptions> options,
        ILogger<XProvider> logger,
        IOptions<AiOptions>? aiOptions = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _options = options.Value;

        // Dead-stream watchdogs and stream retries for the assembled (non-live) paths — the
        // same knobs the agent loop uses, so both streaming paths stall-detect identically.
        _resilience = aiOptions?.Value.Resilience ?? new AiResilienceOptions();

        ConfigureHttpClient();
    }

    /// <summary>
    /// Issues one <c>POST /v1/responses</c> and returns the finished response body.
    /// </summary>
    /// <remarks>
    /// Goes out as <c>stream: true</c> and comes back reassembled (see
    /// <see cref="ResponsesApiTransport"/>): the buffered form held one HTTP response open for
    /// the whole generation, so with <c>max_output_tokens</c> defaulting to the model's full
    /// 131K capacity a long answer could outlive the per-attempt timeout and be retried from
    /// zero. The caller still receives one finished result.
    /// </remarks>
    private Task<string> SendResponsesAsync(XResponsesRequest request, string operation, CancellationToken cancellationToken)
        => ResponsesApiTransport.SendAsync(
            _httpClient,
            "/v1/responses",
            streaming =>
            {
                request.Stream = streaming ? true : null;
                return JsonSerializer.Serialize(request, XJsonContext.Default.XResponsesRequest);
            },
            _resilience,
            Name,
            operation,
            _logger,
            cancellationToken);

    /// <inheritdoc />
    public string Name => "X";

    /// <inheritdoc />
    public bool SupportsModel(ILlm llm) => llm is XBase;

    /// <inheritdoc />
    public async Task<Result<TResponse>> GenerateAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TResponse>(
        ILlm llm,
        IPrompt<TResponse> prompt,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        var request = BuildRequest(llm, prompt, typeof(TResponse));

        var responseJson = await SendResponsesAsync(request, "GenerateAsync", cancellationToken);

        stopwatch.Stop();

        var xResponse = JsonSerializer.Deserialize(responseJson, XJsonContext.Default.XResponse)!;

        // Responses API uses 'output' array instead of 'choices'
        var textContent = ExtractOutputText(xResponse);

        if (string.IsNullOrEmpty(textContent))
        {
            var (code, reason, _) = XEmptyResponse.Classify(responseJson);
            throw XEmptyResponse.Build("GenerateAsync", llm.Name, code, reason, attempts: 1);
        }

        var result = ParseResponse<TResponse>(textContent);

        // Responses API (POST /v1/responses) returns input_tokens/output_tokens.
        // Chat Completions API (and GET /v1/responses/{id}) returns prompt_tokens/completion_tokens.
        // We read both to stay compatible with either shape.
        var inputTokens = xResponse.Usage?.InputTokens ?? xResponse.Usage?.PromptTokens ?? 0;
        var outputTokens = xResponse.Usage?.OutputTokens ?? xResponse.Usage?.CompletionTokens ?? 0;
        var cachedTokens = xResponse.Usage?.InputTokensDetails?.CachedTokens
            ?? xResponse.Usage?.PromptTokensDetails?.CachedTokens
            ?? 0;
        // Priority Processing is best-effort: bill the tier xAI actually served, not the one
        // asked for — xAI only charges the premium when it echoes "priority" back.
        var fastGranted = AiFastTier.WasGranted(llm, xResponse.ServiceTier, _logger, Name, "GenerateAsync");

        var (inputCost, outputCost) = AiCostCalculator.CalculateCosts(llm, new TokenUsage
        {
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CachedTokens = cachedTokens
        }, fastGranted);

        return new Result<TResponse>
        {
            Value = result,
            MetaData = new MetaData
            {
                Model = llm,
                Provider = Name,
                PromptName = PromptNameResolver.Resolve(prompt),
                Duration = stopwatch.Elapsed,
                RequestId = xResponse.Id,
                Usage = new TokenUsage
                {
                    InputTokens = inputTokens,
                    OutputTokens = outputTokens,
                    CachedTokens = cachedTokens,
                    ReasoningTokens = xResponse.Usage?.OutputTokensDetails?.ReasoningTokens
                        ?? xResponse.Usage?.CompletionTokensDetails?.ReasoningTokens
                        ?? 0,
                    InputCost = inputCost,
                    OutputCost = outputCost
                }
            }
        };
    }

    /// <inheritdoc />
    public async Task<Result<Asset>> GenerateImageAsync(
        IImageLlm llm,
        IPrompt<Asset> prompt,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        var request = new XImageRequest
        {
            Model = llm.Name,
            Prompt = prompt.Text,
            N = 1,
            ResponseFormat = "b64_json"
        };

        if (!string.IsNullOrEmpty(llm.AspectRatioValue))
            request.AspectRatio = llm.AspectRatioValue;

        // resolution / quality exist only on the current Imagine image models,
        // and only when the caller set them — otherwise the API defaults win.
        if (llm is XImagineImageBase imagine)
        {
            if (!string.IsNullOrEmpty(imagine.ResolutionValue))
                request.Resolution = imagine.ResolutionValue;

            if (!string.IsNullOrEmpty(imagine.QualityValue))
                request.Quality = imagine.QualityValue;
        }

        var sourceImage = prompt.Files?.FirstOrDefault(f => f.IsImage);
        if (sourceImage is { HasValue: true } img)
            request.ImageUrl = img.DataUrl;

        var jsonPayload = JsonSerializer.Serialize(request, XJsonContext.Default.XImageRequest);
        _logger.LogDebug("X image generation request: {Payload}", jsonPayload);

        using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync("/v1/images/generations", content, cancellationToken);
        stopwatch.Stop();

        var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("X image generation error: {Status} - {Response}", response.StatusCode, responseJson);
            throw new HttpRequestException($"X Image API failed: {response.StatusCode}: {responseJson}");
        }

        var imageResponse = JsonSerializer.Deserialize(responseJson, XJsonContext.Default.XImageResponse);

        if (imageResponse?.Data == null || imageResponse.Data.Length == 0)
            throw new InvalidOperationException("No image data in response");

        var imageBytes = Convert.FromBase64String(imageResponse.Data[0].B64Json ?? "");
        Asset generatedImage = new(imageBytes, "generated.png");

        var imageCost = llm.GetImageGenerationPrice();

        return new Result<Asset>
        {
            Value = generatedImage,
            MetaData = new MetaData
            {
                Model = llm,
                Provider = Name,
                PromptName = PromptNameResolver.Resolve(prompt),
                Duration = stopwatch.Elapsed,
                Usage = new TokenUsage
                {
                    OutputCost = imageCost
                }
            }
        };
    }

    /// <inheritdoc />
    public async Task<Result<Asset>> GenerateVideoAsync(
        IVideoLlm llm,
        IPrompt<Asset> prompt,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        // Check for source image or video in prompt.Files. Input-modality validation
        // (rejecting media the model can't consume) is handled centrally in core.
        var sourceImage = prompt.Files?.FirstOrDefault(f => f.IsImage);
        var sourceVideo = prompt.Files?.FirstOrDefault(f => f.IsVideo);

        var createRequest = new XVideoRequest
        {
            Model = llm.Name,
            Prompt = prompt.Text,
            Duration = llm.DurationSeconds,
            Resolution = llm.QualityValue,
            AspectRatio = llm.AspectRatioValue
        };

        if (sourceImage is { HasValue: true } img)
            createRequest.Image = new XVideoUrlRef { Url = img.DataUrl };

        if (sourceVideo is { HasValue: true } vid)
            createRequest.Video = new XVideoUrlRef { Url = vid.DataUrl };

        var endpoint = sourceVideo is { HasValue: true } ? "/v1/videos/edits" : "/v1/videos/generations";

        var jsonPayload = JsonSerializer.Serialize(createRequest, XJsonContext.Default.XVideoRequest);
        _logger.LogDebug("X video generation request: {Payload}", jsonPayload);

        using var createContent = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var createResponse = await _httpClient.PostAsync(endpoint, createContent, cancellationToken);

        var createResponseJson = await createResponse.Content.ReadAsStringAsync(cancellationToken);

        if (!createResponse.IsSuccessStatusCode)
        {
            _logger.LogError("X video generation error: {Status} - {Response}", createResponse.StatusCode, createResponseJson);
            throw new HttpRequestException($"X Video API failed: {createResponse.StatusCode}: {createResponseJson}");
        }

        _logger.LogDebug("X video generation response: {Response}", createResponseJson);

        var videoTask = JsonSerializer.Deserialize(createResponseJson, XJsonContext.Default.XVideoTaskResponse);

        // API may return 'id' or 'request_id'
        var taskId = videoTask?.Id ?? videoTask?.RequestId;

        if (string.IsNullOrEmpty(taskId))
            throw new InvalidOperationException($"No task ID in video generation response: {createResponseJson}");

        // Step 2: Poll for completion
        var maxWaitTime = TimeSpan.FromMinutes(10);
        var pollInterval = TimeSpan.FromSeconds(3);
        var elapsed = TimeSpan.Zero;

        XVideoStatusResponse? statusResponse = null;
        while (elapsed < maxWaitTime)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(pollInterval, cancellationToken);
            elapsed += pollInterval;

            // X.ai video status endpoint: GET /v1/videos/{request_id}
            using var statusResp = await _httpClient.GetAsync($"/v1/videos/{taskId}", cancellationToken);
            var statusJson = await statusResp.Content.ReadAsStringAsync(cancellationToken);

            if (!statusResp.IsSuccessStatusCode)
            {
                _logger.LogWarning("X video status check failed: {Status} - {Response}", statusResp.StatusCode, statusJson);
                continue;
            }

            statusResponse = JsonSerializer.Deserialize(statusJson, XJsonContext.Default.XVideoStatusResponse);

            // Check status (API may return 'status' or 'state' field)
            var currentStatus = statusResponse?.State ?? statusResponse?.Status;

            _logger.LogDebug("Video status response: status={Status}, hasVideoUrl={HasVideo}",
                currentStatus, statusResponse?.Video?.Url != null);

            // X.ai API returns video.url when generation is complete (no status field in final response)
            if (!string.IsNullOrEmpty(statusResponse?.Video?.Url))
                break;

            if (currentStatus == "completed" || currentStatus == "succeeded")
                break;

            if (currentStatus == "failed" || currentStatus == "error")
                throw new InvalidOperationException($"Video generation failed: {statusResponse?.Error ?? "Unknown error"}");

            _logger.LogDebug("Video generation in progress, elapsed: {Elapsed}s", elapsed.TotalSeconds);
        }

        stopwatch.Stop();

        // Step 3: Download the video (X.ai returns 'video.url' in completed response)
        var videoUrl = statusResponse?.Video?.Url ?? statusResponse?.Url ?? statusResponse?.Output?.Url ?? statusResponse?.VideoUrl;
        if (string.IsNullOrEmpty(videoUrl))
            throw new InvalidOperationException("No video URL in response");

        using var videoResponse = await _httpClient.GetAsync(videoUrl, cancellationToken);
        videoResponse.EnsureSuccessStatusCode();

        var videoBytes = await videoResponse.Content.ReadAsByteArrayAsync(cancellationToken);
        Asset generatedVideo = new(videoBytes, "generated.mp4");

        var videoCost = llm.GetVideoGenerationPrice();

        return new Result<Asset>
        {
            Value = generatedVideo,
            MetaData = new MetaData
            {
                Model = llm,
                Provider = Name,
                PromptName = PromptNameResolver.Resolve(prompt),
                Duration = stopwatch.Elapsed,
                RequestId = taskId,
                Usage = new TokenUsage
                {
                    OutputCost = videoCost
                }
            }
        };
    }

    /// <inheritdoc />
    public Task<Result<float[]>> EmbedAsync(
        IEmbeddingLlm llm,
        string input,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("X does not support embeddings");
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> StreamAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TResponse>(
        ILlm llm,
        IPrompt<TResponse> prompt,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = BuildRequest(llm, prompt, typeof(TResponse));
        request.Stream = true;

        var jsonPayload = JsonSerializer.Serialize(request, XJsonContext.Default.XResponsesRequest);

        using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, "/v1/responses") { Content = content };
        using var response = await _httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var emittedAny = false;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (string.IsNullOrEmpty(line) || !line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]") break;

            // The Responses API streams text as `response.output_text.delta` with a plain
            // string `delta` — not the buffered output[].content[].text shape, which never
            // appears on a frame and left this loop yielding nothing.
            if (ResponsesStreamAssembler.TryReadTextDelta(data) is { } text)
            {
                emittedAny = true;
                yield return text;
            }
        }

        // A stream that ended without emitting any text is the same empty/data-loss
        // fault as a non-streaming empty response — surface the same typed exception.
        if (!emittedAny && !cancellationToken.IsCancellationRequested)
            throw XEmptyResponse.Build("StreamAsync", llm.Name, AiResponseError.EmptyAfterRetries, reason: null, attempts: 1);
    }

    /// <inheritdoc />
    public async Task<Result<TResponse>> ChatAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TResponse>(
        ILlm llm,
        IPrompt<TResponse> prompt,
        IReadOnlyList<ChatMessage> chat,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        var request = BuildChatRequest(llm, prompt, chat, typeof(TResponse));

        var responseJson = await SendResponsesAsync(request, "ChatAsync", cancellationToken);

        stopwatch.Stop();

        var xResponse = JsonSerializer.Deserialize(responseJson, XJsonContext.Default.XResponse)!;

        var textContent = ExtractOutputText(xResponse);

        if (string.IsNullOrEmpty(textContent))
        {
            var (code, reason, _) = XEmptyResponse.Classify(responseJson);
            throw XEmptyResponse.Build("ChatAsync", llm.Name, code, reason, attempts: 1);
        }

        var result = ParseResponse<TResponse>(textContent);

        var inputTokens = xResponse.Usage?.InputTokens ?? xResponse.Usage?.PromptTokens ?? 0;
        var outputTokens = xResponse.Usage?.OutputTokens ?? xResponse.Usage?.CompletionTokens ?? 0;
        var cachedTokens = xResponse.Usage?.InputTokensDetails?.CachedTokens
            ?? xResponse.Usage?.PromptTokensDetails?.CachedTokens
            ?? 0;
        // Priority Processing is best-effort: bill the tier xAI actually served, not the one
        // asked for — xAI only charges the premium when it echoes "priority" back.
        var fastGranted = AiFastTier.WasGranted(llm, xResponse.ServiceTier, _logger, Name, "ChatAsync");

        var (inputCost, outputCost) = AiCostCalculator.CalculateCosts(llm, new TokenUsage
        {
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CachedTokens = cachedTokens
        }, fastGranted);

        return new Result<TResponse>
        {
            Value = result,
            MetaData = new MetaData
            {
                Model = llm,
                Provider = Name,
                PromptName = PromptNameResolver.Resolve(prompt),
                Duration = stopwatch.Elapsed,
                RequestId = xResponse.Id,
                Usage = new TokenUsage
                {
                    InputTokens = inputTokens,
                    OutputTokens = outputTokens,
                    CachedTokens = cachedTokens,
                    ReasoningTokens = xResponse.Usage?.OutputTokensDetails?.ReasoningTokens
                        ?? xResponse.Usage?.CompletionTokensDetails?.ReasoningTokens
                        ?? 0,
                    InputCost = inputCost,
                    OutputCost = outputCost
                }
            }
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> ChatStreamAsync(
        ILlm llm,
        IPrompt prompt,
        IReadOnlyList<ChatMessage> chat,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = BuildChatRequest<string>(llm, new ChatFallback.PromptShim(prompt), chat, typeof(string));
        request.Stream = true;

        var jsonPayload = JsonSerializer.Serialize(request, XJsonContext.Default.XResponsesRequest);
        using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, "/v1/responses") { Content = content };
        using var response = await _httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var emittedAny = false;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (string.IsNullOrEmpty(line) || !line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]") break;

            // See StreamAsync: the frame shape is `response.output_text.delta` + string delta.
            if (ResponsesStreamAssembler.TryReadTextDelta(data) is { } text)
            {
                emittedAny = true;
                yield return text;
            }
        }

        if (!emittedAny && !cancellationToken.IsCancellationRequested)
            throw XEmptyResponse.Build("ChatStreamAsync", llm.Name, AiResponseError.EmptyAfterRetries, reason: null, attempts: 1);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>POST /v1/stt</c> (multipart). xAI reads the option fields before the audio, and may
    /// ignore fields sent after <c>file</c> on streamable uploads — so <c>file</c> goes last.
    /// </remarks>
    public async Task<Result<string>> TranscribeAsync(
        IAudioLlm llm,
        Asset audioFile,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(llm.Name), "model");
        if (!string.IsNullOrWhiteSpace(language))
            form.Add(new StringContent(language), "language");

        // Same naming as the OpenAI provider: a name without an extension can hide the format,
        // so prefer UniqueName ("{Id}{Extension}") and stamp the detected Content-Type.
        var fileContent = new ByteArrayContent(audioFile.Data);
        if (!string.IsNullOrEmpty(audioFile.MediaType.Value))
            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(audioFile.MediaType.Value);
        var fileName = audioFile.Extension.Length > 0 ? audioFile.UniqueName : audioFile.OriginalName.Value;
        form.Add(fileContent, "file", fileName);

        using var response = await _httpClient.PostAsync("/v1/stt", form, cancellationToken);
        stopwatch.Stop();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("X transcription error: {Status} - {Response}", response.StatusCode, json);
            throw new HttpRequestException($"X STT API failed: {response.StatusCode}: {json}");
        }

        var result = JsonSerializer.Deserialize(json, XJsonContext.Default.XSttResponse);

        // Billed per hour of audio; the response reports the duration in seconds.
        var cost = llm is GrokVoiceTranscribe20 stt && result?.Duration is { } seconds
            ? seconds / 3600m * stt.PricePerHour
            : 0m;

        return new Result<string>
        {
            Value = result?.Text ?? "",
            MetaData = new MetaData
            {
                Model = llm,
                Provider = Name,
                PromptName = "Transcription",
                Duration = stopwatch.Elapsed,
                Usage = new TokenUsage { InputCost = cost }
            }
        };
    }

    /// <inheritdoc />
    public async Task<Result<Asset>> GenerateSpeechAsync(
        ISpeechLlm llm,
        SpeechPrompt prompt,
        CancellationToken cancellationToken = default)
    {
        var request = BuildTtsRequest(llm, prompt, withTimestamps: false);
        var stopwatch = Stopwatch.StartNew();

        using var content = new StringContent(
            JsonSerializer.Serialize(request, XJsonContext.Default.XTtsRequest), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync("/v1/tts", content, cancellationToken);
        stopwatch.Stop();

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("X TTS error: {Status} - {Response}", response.StatusCode, errorBody);
            throw new HttpRequestException($"X TTS API failed: {response.StatusCode}: {errorBody}");
        }

        var audioBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (audioBytes.Length == 0)
            throw new InvalidOperationException("X returned an empty audio payload.");

        return new Result<Asset>
        {
            Value = new Asset(audioBytes, $"speech.{request.OutputFormat!.Codec}"),
            MetaData = SpeechMetaData(llm, prompt, stopwatch.Elapsed)
        };
    }

    /// <inheritdoc />
    public async Task<Result<SpeechTimestamps>> GenerateSpeechWithTimestampsAsync(
        ISpeechLlm llm,
        SpeechPrompt prompt,
        CancellationToken cancellationToken = default)
    {
        var request = BuildTtsRequest(llm, prompt, withTimestamps: true);
        var stopwatch = Stopwatch.StartNew();

        using var content = new StringContent(
            JsonSerializer.Serialize(request, XJsonContext.Default.XTtsRequest), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync("/v1/tts", content, cancellationToken);
        stopwatch.Stop();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("X TTS+timestamps error: {Status} - {Response}", response.StatusCode, json);
            throw new HttpRequestException($"X TTS API failed: {response.StatusCode}: {json}");
        }

        var payload = JsonSerializer.Deserialize(json, XJsonContext.Default.XTtsTimestampsResponse)
            ?? throw new InvalidOperationException("X returned no timestamps payload.");
        if (string.IsNullOrEmpty(payload.Audio))
            throw new InvalidOperationException("X returned an empty audio payload.");

        var audio = new Asset(Convert.FromBase64String(payload.Audio), $"speech.{request.OutputFormat!.Codec}");

        return new Result<SpeechTimestamps>
        {
            Value = new SpeechTimestamps { Audio = audio, Characters = BuildCharacterTimings(payload.AudioTimestamps) },
            MetaData = SpeechMetaData(llm, prompt, stopwatch.Elapsed)
        };
    }

    /// <summary>Validates the request and builds the <c>/v1/tts</c> body.</summary>
    internal static XTtsRequest BuildTtsRequest(ISpeechLlm llm, SpeechPrompt prompt, bool withTimestamps)
    {
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(prompt);

        if (llm is not GrokTts tts)
            throw new NotSupportedException($"'{llm.GetType().Name}' is not an xAI speech model; use GrokTts.");

        var text = prompt.Text;
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Speech synthesis requires non-empty text.", nameof(prompt));
        if (text.Length > GrokTts.MaxCharacters)
            throw new ArgumentException(
                $"Text is {text.Length} characters but xAI TTS accepts at most {GrokTts.MaxCharacters} per request. " +
                "Split the text into smaller chunks.", nameof(prompt));
        if (string.IsNullOrWhiteSpace(tts.Voice))
            throw new InvalidOperationException("GrokTts has no voice set. Assign a voice id (e.g. GrokVoices.Eve).");
        if (string.IsNullOrWhiteSpace(tts.Language))
            throw new InvalidOperationException("GrokTts.Language is required — a BCP-47 code such as \"en\", or \"auto\".");
        if (tts.Speed is < GrokTts.MinSpeed or > GrokTts.MaxSpeed)
            throw new ArgumentException(
                $"GrokTts.Speed must be between {GrokTts.MinSpeed} and {GrokTts.MaxSpeed} (got {tts.Speed}).", nameof(llm));

        // FormatValue is "{codec}_{sampleRate}[_{bitRate}]".
        var parts = tts.FormatValue.Split('_');

        return new XTtsRequest
        {
            Text = text,
            VoiceId = tts.Voice,
            Language = tts.Language,
            OutputFormat = new XTtsOutputFormat
            {
                Codec = parts[0],
                SampleRate = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                BitRate = parts.Length > 2 ? int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : null,
            },
            // Defaults are left off the wire, so the request stays what the API would assume.
            Speed = tts.Speed == 1.0 ? null : tts.Speed,
            TextNormalization = tts.TextNormalization ? true : null,
            WithTimestamps = withTimestamps ? true : null,
        };
    }

    private MetaData SpeechMetaData(ISpeechLlm llm, SpeechPrompt prompt, TimeSpan duration) => new()
    {
        Model = llm,
        Provider = Name,
        PromptName = "Speech",
        Duration = duration,
        Usage = new TokenUsage { OutputCost = llm.GetSpeechGenerationPrice(prompt.Text.Length) }
    };

    /// <summary>Maps xAI's parallel <c>graph_chars</c> / <c>graph_times</c> arrays to character timings.</summary>
    private static IReadOnlyList<CharacterTiming> BuildCharacterTimings(XTtsTimestamps? timestamps)
    {
        var chars = timestamps?.GraphChars;
        var times = timestamps?.GraphTimes;
        if (chars is null || times is null)
            return [];

        var count = Math.Min(chars.Count, times.Count);
        var result = new List<CharacterTiming>(count);
        for (var i = 0; i < count; i++)
        {
            if (times[i] is not { Count: >= 2 } span) continue;
            result.Add(new CharacterTiming(chars[i], TimeSpan.FromSeconds(span[0]), TimeSpan.FromSeconds(span[1])));
        }
        return result;
    }

    private void ConfigureHttpClient()
    {
        var baseUrl = _options.BaseUrl ?? "https://api.x.ai";
        _httpClient.BaseAddress = new Uri(baseUrl);

        if (!string.IsNullOrEmpty(_options.ApiKey))
        {
            _httpClient.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _options.ApiKey);
        }
    }

    private static XResponsesRequest BuildRequest<TResponse>(
        ILlm llm,
        IPrompt<TResponse> prompt,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type responseType)
    {
        var request = new XResponsesRequest
        {
            Model = llm.Name,
            MaxOutputTokens = llm.MaxTokens
        };

        var content = new List<XContentPart>
        {
            new() { Type = "input_text", Text = prompt.Text }
        };

        if (prompt.Files != null)
        {
            foreach (var file in prompt.Files)
            {
                if (file.IsImage)
                    content.Add(new XContentPart { Type = "input_image", ImageUrl = file.DataUrl });
            }
        }

        request.Input = new List<XInputItem>
        {
            new() { Role = "user", Content = content }
        };

        if (llm is XChatBase xLlm)
        {
            if (xLlm.Temperature < 1.0)
                request.Temperature = xLlm.Temperature;
            if (xLlm.TopP < 1.0)
                request.TopP = xLlm.TopP;

            if (xLlm.WebSearch != null && xLlm.WebSearch.Mode != ModeType.Never)
            {
                var tools = BuildAgentTools(xLlm.WebSearch);
                if (tools.Count > 0)
                    request.Tools = tools;
            }
        }

        // Grok models that accept `reasoning.effort` on this endpoint:
        //  - grok-4.7 / grok-4.6: thinking depth (low/medium/high/xhigh, default high).
        //  - grok-4.3: thinking depth (none/low/medium/high/xhigh).
        //  - grok-4.5: thinking depth (low/medium/high, default high).
        //  - grok-4.20-multi-agent: agent count (low/medium/high/xhigh) — same
        //    wire field, different semantics per xAI docs.
#pragma warning disable CS0618 // Grok46 / Grok43 / Grok45 / Grok420MultiAgent are deprecated but still fully supported by this provider.
        if (llm is Grok47 { Reason: { } grok47Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok47Effort) };
        else if (llm is Grok46 { Reason: { } grok46Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok46Effort) };
        else if (llm is Grok43 { Reason: { } grok43Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok43Effort) };
        else if (llm is Grok45 { Reason: { } grok45Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok45Effort) };
        else if (llm is Grok420MultiAgent { Agents: not null } multiAgent)
            request.Reasoning = new XReasoningSpec { Effort = multiAgent.Agents.Value.ToString().ToLowerInvariant() };
#pragma warning restore CS0618

        if (responseType != typeof(string))
        {
            request.Text = new XTextConfig
            {
                Format = new XTextFormat
                {
                    Type = "json_schema",
                    Name = "response",
                    Schema = AiSchemaRegistry.GetSchema(responseType),
                    Strict = true
                }
            };
        }

        ApplyServiceTier(llm, request);

        return request;
    }

    private static XResponsesRequest BuildChatRequest<TResponse>(
        ILlm llm,
        IPrompt<TResponse> prompt,
        IReadOnlyList<ChatMessage> chat,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type responseType)
    {
        var request = new XResponsesRequest
        {
            Model = llm.Name,
            MaxOutputTokens = llm.MaxTokens
        };

        if (!string.IsNullOrEmpty(prompt.Text))
            request.Instructions = prompt.Text;

        var input = new List<XInputItem>();
        var sessionFilesAttached = false;

        foreach (var msg in chat)
        {
            switch (msg)
            {
                case User u:
                {
                    var userContent = new List<XContentPart>
                    {
                        new() { Type = "input_text", Text = u.Text }
                    };
                    if (!sessionFilesAttached && prompt.Files != null)
                    {
                        AppendFiles(userContent, prompt.Files);
                        sessionFilesAttached = true;
                    }
                    if (u.Files != null) AppendFiles(userContent, u.Files);
                    input.Add(new XInputItem { Role = "user", Content = userContent });
                    break;
                }
                case Assistant a:
                    input.Add(new XInputItem
                    {
                        Role = "assistant",
                        Content = new List<XContentPart>
                        {
                            new() { Type = "output_text", Text = a.Text }
                        }
                    });
                    break;
                case Tool t:
                    input.Add(new XInputItem
                    {
                        Type = "function_call_output",
                        CallId = t.ToolCallId,
                        Output = t.ResultJson
                    });
                    break;
            }
        }

        if (input.Count == 0)
        {
            input.Add(new XInputItem
            {
                Role = "user",
                Content = new List<XContentPart>
                {
                    new() { Type = "input_text", Text = string.Empty }
                }
            });
        }

        request.Input = input;

        if (llm is XChatBase xLlm)
        {
            if (xLlm.Temperature < 1.0) request.Temperature = xLlm.Temperature;
            if (xLlm.TopP < 1.0) request.TopP = xLlm.TopP;

            if (xLlm.WebSearch != null && xLlm.WebSearch.Mode != ModeType.Never)
            {
                var tools = BuildAgentTools(xLlm.WebSearch);
                if (tools.Count > 0)
                    request.Tools = tools;
            }
        }

        // Grok models that accept `reasoning.effort` on this endpoint:
        //  - grok-4.7 / grok-4.6: thinking depth (low/medium/high/xhigh, default high).
        //  - grok-4.3: thinking depth (none/low/medium/high/xhigh).
        //  - grok-4.5: thinking depth (low/medium/high, default high).
        //  - grok-4.20-multi-agent: agent count (low/medium/high/xhigh) — same
        //    wire field, different semantics per xAI docs.
#pragma warning disable CS0618 // Grok46 / Grok43 / Grok45 / Grok420MultiAgent are deprecated but still fully supported by this provider.
        if (llm is Grok47 { Reason: { } grok47Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok47Effort) };
        else if (llm is Grok46 { Reason: { } grok46Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok46Effort) };
        else if (llm is Grok43 { Reason: { } grok43Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok43Effort) };
        else if (llm is Grok45 { Reason: { } grok45Effort })
            request.Reasoning = new XReasoningSpec { Effort = XEffortWire.Map((ReasoningEffort)grok45Effort) };
        else if (llm is Grok420MultiAgent { Agents: not null } multiAgent)
            request.Reasoning = new XReasoningSpec { Effort = multiAgent.Agents.Value.ToString().ToLowerInvariant() };
#pragma warning restore CS0618

        if (responseType != typeof(string))
        {
            request.Text = new XTextConfig
            {
                Format = new XTextFormat
                {
                    Type = "json_schema",
                    Name = "response",
                    Schema = AiSchemaRegistry.GetSchema(responseType),
                    Strict = true
                }
            };
        }

        ApplyServiceTier(llm, request);

        if (llm is XBase xb && xb.Tools is { Length: > 0 } native)
        {
#pragma warning disable CS0618 // Grok420MultiAgent is deprecated but still fully supported by this provider.
            var isMultiAgent = llm is Grok420MultiAgent;
#pragma warning restore CS0618
            var tools = request.Tools ?? new List<XTool>();
            foreach (var t in native)
            {
                if (isMultiAgent && t is Tools.FunctionTool)
                    continue; // multi-agent rejects client-side function tools without beta access
                tools.Add(BuildToolForRequest(llm, t));
            }
            if (tools.Count > 0)
                request.Tools = tools;
        }

        return request;
    }

    /// <summary>
    /// Materialises an <see cref="Tools.IXTool"/> as an xAI Responses API
    /// tool descriptor. Each case validates against the model's
    /// <see cref="ILlm.SupportedTools"/> mask so a request build fails fast
    /// when the chosen Grok variant does not advertise the capability
    /// (e.g. <c>Grok41FastNonReasoning</c> exposes WebSearch + XSearch but
    /// not CodeExecution).
    /// </summary>
    /// <summary>
    /// Concatenates <b>every</b> <c>output_text</c> part of <b>every</b> message item, in order.
    /// </summary>
    /// <remarks>
    /// The Responses API returns a sequence of output items, and Grok searching the web emits a
    /// long one — <c>reasoning</c> / <c>web_search_call</c> pairs repeated several times before
    /// the <c>message</c>. Reading only the first part of the first message silently truncates any
    /// answer that arrives in more than one piece.
    /// </remarks>
    private static string? ExtractOutputText(XResponse response)
    {
        if (response.Output is not { Length: > 0 } output)
            return null;

        var parts = output
            .Where(o => o.Type == "message")
            .SelectMany(o => o.Content ?? [])
            .Where(c => c.Type == "output_text" && !string.IsNullOrEmpty(c.Text))
            .Select(c => c.Text)
            .ToList();

        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => string.Concat(parts),
        };
    }

    /// <summary>
    /// Opts the request into xAI Priority Processing when the model asks for it
    /// (<see cref="IFast"/> with <see cref="SpeedType.Fast"/>): higher scheduling
    /// priority — lower time-to-first-token and inter-token latency when xAI is busy —
    /// billed at 2× the standard rate on every token type.
    /// </summary>
    /// <remarks>
    /// xAI's equivalent of OpenAI fast mode, and it shares the wire field name
    /// (<c>service_tier</c>) but not its value: xAI accepts <c>"priority"</c> /
    /// <c>"default"</c>, not <c>"fast"</c>. Priority is best-effort — when the capacity
    /// is not there the request is served at the default tier and the response says so;
    /// <see cref="AiFastTier.WasGranted"/> reads that echo back, warns, and bills the
    /// request at the standard rate.
    /// </remarks>
    private static void ApplyServiceTier(ILlm llm, XResponsesRequest request)
    {
        if (AiFastTier.Requested(llm) == SpeedType.Fast)
            request.ServiceTier = "priority";
    }

    internal static XTool BuildToolForRequest(ILlm llm, Tools.IXTool tool) => tool switch
    {
        Tools.FunctionTool f => new XTool
        {
            Type = "function",
            Name = f.Name,
            Description = f.Description,
            Parameters = f.Parameters,
            Strict = f.Strict,
        },
        Tools.WebSearchTool w => RequireFlag(llm, ToolsType.WebSearch, w) is var _
            ? new XTool
            {
                Type = "web_search",
                AllowedDomains = w.AllowedDomains is null ? null : new List<string>(w.AllowedDomains),
                ExcludedDomains = w.ExcludedDomains is null ? null : new List<string>(w.ExcludedDomains),
                EnableImageUnderstanding = w.EnableImageUnderstanding ? true : null,
            }
            : throw new InvalidOperationException("unreachable"),
        Tools.XSearchTool x => RequireFlag(llm, ToolsType.XSearch, x) is var _
            ? new XTool
            {
                Type = "x_search",
                AllowedXHandles = x.IncludedHandles is null ? null : new List<string>(x.IncludedHandles),
                ExcludedXHandles = x.ExcludedHandles is null ? null : new List<string>(x.ExcludedHandles),
                FromDate = x.FromDate?.ToString("yyyy-MM-dd"),
                ToDate = x.ToDate?.ToString("yyyy-MM-dd"),
            }
            : throw new InvalidOperationException("unreachable"),
        Tools.CodeExecutionTool ce when RequireFlag(llm, ToolsType.CodeExecution, ce) is var _
            => new XTool { Type = "code_interpreter" },
        _ => throw new NotSupportedException(
            $"xAI provider does not yet wire tool '{tool.GetType().FullName}'."),
    };

    /// <summary>
    /// Asserts the model advertises <paramref name="required"/> in its
    /// <see cref="ILlm.SupportedTools"/> mask; throws otherwise. Returns the
    /// flag itself so the caller can use the call inside a switch expression
    /// pattern guard.
    /// </summary>
    private static ToolsType RequireFlag(ILlm llm, ToolsType required, IToolBase tool)
    {
        if (!llm.SupportedTools.HasFlag(required))
        {
            throw new NotSupportedException(
                $"Model '{llm.Name}' does not support tool '{tool.GetType().Name}' "
                + $"(required capability: {required}). The model advertises "
                + $"SupportedTools = {llm.SupportedTools}. Pick a model that lists "
                + $"the required flag, or remove the tool from llm.Tools.");
        }
        return required;
    }

    private static void AppendFiles(List<XContentPart> content, IReadOnlyList<Asset> files)
    {
        foreach (var file in files.Where(f => f.IsImage))
            content.Add(new XContentPart { Type = "input_image", ImageUrl = file.DataUrl });
    }

    private static TResponse ParseResponse<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TResponse>(string json)
    {
        if (typeof(TResponse) == typeof(string))
            return (TResponse)(object)json;

        var jsonContent = ExtractJson(json);

        // AOT-safe deserialize via the source-generated JsonTypeInfo<TResponse>
        // (also unwraps an optional {"result":…} envelope internally).
        return JsonResponseParser.DeserializeStructured<TResponse>(jsonContent);
    }

    /// <summary>
    /// Extracts JSON content from a response that may contain markdown or other text.
    /// </summary>
    private static string ExtractJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var content = text.Trim();

        // If it already starts with { or [, it's likely valid JSON
        if (content.StartsWith('{') || content.StartsWith('['))
            return content;

        // Try to extract from ```json ... ``` blocks
        if (content.Contains("```json"))
        {
            var start = content.IndexOf("```json", StringComparison.Ordinal) + 7;
            var end = content.IndexOf("```", start, StringComparison.Ordinal);
            if (end > start)
                return content[start..end].Trim();
        }

        // Try to extract from ``` ... ``` blocks
        if (content.Contains("```"))
        {
            var start = content.IndexOf("```", StringComparison.Ordinal) + 3;
            var newlinePos = content.IndexOf('\n', start);
            if (newlinePos > start)
                start = newlinePos + 1;
            var end = content.IndexOf("```", start, StringComparison.Ordinal);
            if (end > start)
                return content[start..end].Trim();
        }

        // Try to find JSON object by locating first { and last }
        var firstBrace = content.IndexOf('{');
        var lastBrace = content.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
            return content[firstBrace..(lastBrace + 1)];

        // Try to find JSON array by locating first [ and last ]
        var firstBracket = content.IndexOf('[');
        var lastBracket = content.LastIndexOf(']');
        if (firstBracket >= 0 && lastBracket > firstBracket)
            return content[firstBracket..(lastBracket + 1)];

        return content;
    }

    /// <summary>
    /// Builds agent tools array for the Agent Tools API.
    /// Uses 'live_search' type for /v1/chat/completions endpoint compatibility.
    /// </summary>
    private static List<XTool> BuildAgentTools(Search webSearch)
    {
        var tools = new List<XTool>();

        var hasWebSource = webSearch.Sources?.Any(s => s.Type == SourceType.Web) ?? true;
        var hasXSource = webSearch.Sources?.Any(s => s.Type == SourceType.X) ?? true;

        if (hasWebSource)
        {
            var webSearchConfig = new XTool { Type = "web_search" };

            var webSource = webSearch.Sources?.OfType<WebSearchSource>().FirstOrDefault();
            if (webSource != null)
            {
                if (webSource.AllowedWebsites?.Length > 0)
                    webSearchConfig.AllowedDomains = webSource.AllowedWebsites.Take(5).ToList();
                if (webSource.ExcludedWebsites?.Length > 0)
                    webSearchConfig.ExcludedDomains = webSource.ExcludedWebsites.Take(5).ToList();
            }

            tools.Add(webSearchConfig);
        }

        if (hasXSource)
        {
            var xSearchConfig = new XTool { Type = "x_search" };

            var xSource = webSearch.Sources?.OfType<XSearchSource>().FirstOrDefault();
            if (xSource != null)
            {
                if (xSource.IncludedXHandles?.Length > 0)
                    xSearchConfig.AllowedXHandles = xSource.IncludedXHandles.Take(10).ToList();
                if (xSource.ExcludedXHandles?.Length > 0)
                    xSearchConfig.ExcludedXHandles = xSource.ExcludedXHandles.Take(10).ToList();
            }

            if (webSearch.FromDate.HasValue)
                xSearchConfig.FromDate = webSearch.FromDate.Value.ToString("yyyy-MM-dd");
            if (webSearch.ToDate.HasValue)
                xSearchConfig.ToDate = webSearch.ToDate.Value.ToString("yyyy-MM-dd");

            tools.Add(xSearchConfig);
        }

        return tools;
    }

}

// Response models
// Responses API format
internal sealed class XResponse
{
    public string? Id { get; set; }
    public XOutput[]? Output { get; set; }
    public XUsage? Usage { get; set; }
    public string? Status { get; set; }

    /// <summary>
    /// Tier the request was actually served on — xAI always echoes it. <c>"priority"</c>
    /// confirms Priority Processing was granted (and billed); <c>"default"</c> means
    /// priority capacity was unavailable and the request ran at standard scheduling.
    /// </summary>
    public string? ServiceTier { get; set; }
}

internal sealed class XOutput
{
    public string? Type { get; set; } // "message", "reasoning"
    public XOutputContent[]? Content { get; set; }
}

internal sealed class XOutputContent
{
    public string? Type { get; set; } // "output_text", "summary_text"
    public string? Text { get; set; }
}

internal sealed class XUsage
{
    // Responses API (POST /v1/responses) shape
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public XInputTokensDetails? InputTokensDetails { get; set; }
    public XOutputTokensDetails? OutputTokensDetails { get; set; }

    // Chat Completions API / GET /v1/responses/{id} shape
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public XPromptTokensDetails? PromptTokensDetails { get; set; }
    public XTokenDetails? CompletionTokensDetails { get; set; }
}

internal sealed class XInputTokensDetails
{
    public int CachedTokens { get; set; }
}

internal sealed class XOutputTokensDetails
{
    public int ReasoningTokens { get; set; }
}

internal sealed class XPromptTokensDetails
{
    public int CachedTokens { get; set; }
}

internal sealed class XTokenDetails
{
    public int ReasoningTokens { get; set; }
}

// Image generation response models
internal sealed class XImageResponse
{
    public XImageData[]? Data { get; set; }
}

internal sealed class XImageData
{
    public string? B64Json { get; set; }
    public string? Url { get; set; }
    public string? RevisedPrompt { get; set; }
}

// Video generation response models
internal sealed class XVideoTaskResponse
{
    public string? Id { get; set; }
    public string? RequestId { get; set; }
    public string? Status { get; set; }
}

internal sealed class XVideoStatusResponse
{
    public string? Id { get; set; }
    public string? Status { get; set; }
    public string? State { get; set; }
    public string? Error { get; set; }
    public string? Url { get; set; }
    public string? VideoUrl { get; set; }
    public XVideoOutput? Output { get; set; }
    /// <summary>
    /// X.ai returns video data in this nested object when generation is complete.
    /// </summary>
    public XVideoData? Video { get; set; }
}

/// <summary>
/// X.ai video response data containing URL and metadata.
/// </summary>
internal sealed class XVideoData
{
    public string? Url { get; set; }
    public int? Duration { get; set; }
}

internal sealed class XVideoOutput
{
    public string? Url { get; set; }
}

// Request models (AOT-safe DTO).
internal sealed class XResponsesRequest
{
    public string Model { get; set; } = "";
    public int? MaxOutputTokens { get; set; }
    public string? Instructions { get; set; }
    public List<XInputItem>? Input { get; set; }
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public bool? Stream { get; set; }
    /// <summary>
    /// Scheduling tier. <c>"priority"</c> opts into Priority Processing (lower TTFT and
    /// inter-token latency during high demand) at double the standard token price;
    /// omitted / <c>"default"</c> is standard scheduling. Set from <see cref="IFast"/>
    /// — see <see cref="XProvider.ApplyServiceTier"/>.
    /// </summary>
    public string? ServiceTier { get; set; }
    /// <summary>
    /// Nested reasoning spec used by the Responses API. xAI rejects requests
    /// that send a flat <c>reasoning_effort</c> field on this endpoint, and
    /// any reasoning model other than grok-4.20-multi-agent rejects the
    /// parameter altogether — keep this <c>null</c> for those models.
    /// </summary>
    public XReasoningSpec? Reasoning { get; set; }
    public List<XTool>? Tools { get; set; }
    /// <summary>
    /// Structured-output config for the Responses API. xAI's <c>/v1/responses</c>
    /// uses <c>text.format</c> (mirroring OpenAI's Responses API) and rejects the
    /// Chat Completions <c>response_format</c> field with HTTP 400.
    /// </summary>
    public XTextConfig? Text { get; set; }
    /// <summary>
    /// Conversation-scoped cache key. Routes consecutive requests to the
    /// same xAI server so the prefix prompt-cache stays warm across an agent
    /// session (per <see href="https://docs.x.ai/developers/advanced-api-usage/prompt-caching/maximizing-cache-hits"/>).
    /// </summary>
    public string? PromptCacheKey { get; set; }
}

internal sealed class XReasoningSpec
{
    public string? Effort { get; set; }
}

internal sealed class XInputItem
{
    public string? Role { get; set; }
    public List<XContentPart>? Content { get; set; }
    public string? Type { get; set; }
    public string? CallId { get; set; }
    public string? Output { get; set; }
}

internal sealed class XContentPart
{
    public string Type { get; set; } = "";
    public string? Text { get; set; }
    public string? ImageUrl { get; set; }
}

internal sealed class XTextConfig
{
    public XTextFormat? Format { get; set; }
}

internal sealed class XTextFormat
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public JsonElement Schema { get; set; }
    public bool Strict { get; set; }
}

internal sealed class XTool
{
    public string Type { get; set; } = "";
    public string? Name { get; set; }
    public string? Description { get; set; }
    public JsonElement? Parameters { get; set; }
    public bool? Strict { get; set; }
    public List<string>? AllowedDomains { get; set; }
    public List<string>? ExcludedDomains { get; set; }
    public List<string>? AllowedXHandles { get; set; }
    public List<string>? ExcludedXHandles { get; set; }
    public string? FromDate { get; set; }
    public string? ToDate { get; set; }
    /// <summary>
    /// When set on a <c>web_search</c> tool, lets Grok download and reason
    /// over images attached to result pages. Adds image-token cost.
    /// </summary>
    public bool? EnableImageUnderstanding { get; set; }
}

internal sealed class XImageRequest
{
    public string Model { get; set; } = "";
    public string Prompt { get; set; } = "";
    public int N { get; set; }
    public string ResponseFormat { get; set; } = "b64_json";
    public string? AspectRatio { get; set; }
    public string? Resolution { get; set; }
    public string? Quality { get; set; }
    public string? ImageUrl { get; set; }
}

internal sealed class XVideoRequest
{
    public string Model { get; set; } = "";
    public string Prompt { get; set; } = "";
    public int Duration { get; set; }
    public string Resolution { get; set; } = "";
    public string AspectRatio { get; set; } = "";
    public XVideoUrlRef? Image { get; set; }
    public XVideoUrlRef? Video { get; set; }
}

internal sealed class XVideoUrlRef
{
    public string Url { get; set; } = "";
}

// ---- Speech-to-text (/v1/stt) ----

internal sealed class XSttResponse
{
    public string? Text { get; set; }
    public string? Language { get; set; }

    /// <summary>
    /// Audio length in seconds. Read as <c>decimal</c> because it only feeds the cost: since
    /// .NET 11 <c>(decimal)double</c> is exact, so a <c>double</c> here would carry binary noise
    /// (12.3 → 12.300000000000000710542735760) into the billed amount.
    /// </summary>
    public decimal? Duration { get; set; }
}

// ---- Text-to-speech (/v1/tts) ----

internal sealed class XTtsRequest
{
    public string Text { get; set; } = "";
    public string VoiceId { get; set; } = "";
    public string Language { get; set; } = "auto";
    public XTtsOutputFormat? OutputFormat { get; set; }
    public double? Speed { get; set; }
    public bool? TextNormalization { get; set; }
    public bool? WithTimestamps { get; set; }
}

internal sealed class XTtsOutputFormat
{
    public string Codec { get; set; } = "mp3";
    public int SampleRate { get; set; }
    public int? BitRate { get; set; }
}

internal sealed class XTtsTimestampsResponse
{
    public string? Audio { get; set; }
    public string? ContentType { get; set; }
    public double? Duration { get; set; }
    public XTtsTimestamps? AudioTimestamps { get; set; }
}

internal sealed class XTtsTimestamps
{
    public List<string>? GraphChars { get; set; }
    public List<List<double>>? GraphTimes { get; set; }
}
