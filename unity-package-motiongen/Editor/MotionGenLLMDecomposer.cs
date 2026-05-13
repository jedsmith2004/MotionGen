#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Motion;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public static class MotionGenLLMDecomposer
{
    private const string PromptAssetPath = "Packages/com.jedsmith.motiongen/Editor/Resources/MotionGenCompositionPlannerPrompt.txt";
    private static readonly int[] RemotePlannerMaxTokenBudgets = { 768 };
    private static readonly int[] LocalPlannerMaxTokenBudgets = { 896, 1280, 1792 };
    private static readonly MotionModel[] MdmMomaskT2mPriority = { MotionModel.Mdm, MotionModel.Momask, MotionModel.T2MGpt };
    private static readonly MotionModel[] MdmT2mMomaskPriority = { MotionModel.Mdm, MotionModel.T2MGpt, MotionModel.Momask };

    private enum MotionPlannerRoutingBucket
    {
        General,
        RoutineLocomotion,
        SimpleInteractionPosture,
        IdleContinuity,
        ExpressiveRhythmic,
        HighAmplitudeAthletic,
        MartialAbrupt,
    }

    [Serializable]
    private sealed class ChatCompletionsRequest
    {
        public string model;
        public ChatMessage[] messages;
        public float temperature;
        public ChatResponseFormat response_format;
    }

    [Serializable]
    private sealed class ChatResponseFormat
    {
        public string type;
    }

    [Serializable]
    private sealed class ChatMessage
    {
        public string role;
        public string content;
    }

    [Serializable]
    private sealed class ChatCompletionsResponse
    {
        public ChatChoice[] choices;
        public ChatError error;
    }

    [Serializable]
    private sealed class ChatChoice
    {
        public ChatMessage message;
        public string finish_reason;
    }

    [Serializable]
    private sealed class ChatError
    {
        public string message;
    }

    [Serializable]
    private sealed class MotionCompositionPlanWire
    {
        public string sequenceSummary;
        public string styleContext;
        public MotionCompositionSegmentWire[] segments;
        public MotionCompositionTransitionWire[] transitions;
        public MotionCompositionCreatedAnchorWire[] createdAnchors;
    }

    [Serializable]
    private sealed class MotionCompositionSegmentWire
    {
        public int id;
        public string type;
        public string model;
        public string prompt;
        public float durationHintSeconds;
        public string anchorStart;
        public string anchorEnd;
        public string anchorStay;
    }

    [Serializable]
    private sealed class MotionCompositionTransitionWire
    {
        public int afterSegmentId;
        public string prompt;
        public float durationHintSeconds;
    }

    [Serializable]
    private sealed class MotionCompositionCreatedAnchorWire
    {
        public string name;
        public float[] position;
        public float[] approachDirection;
    }

    public static async Task<(bool ok, MotionCompositionPlan plan, string error)> TryDecomposeAsync(
        string prompt,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        MotionGenEditorSettings settings,
        MotionGenModelStatusSnapshot modelStatus = null,
        Action<string> onProgress = null)
    {
        if (settings == null)
            return (false, null, "MotionGen settings are unavailable.");

        if (string.IsNullOrWhiteSpace(prompt))
            return (false, null, "Enter a composition prompt first.");

        if (string.IsNullOrWhiteSpace(settings.llmEndpoint))
            return (false, null, "No LLM endpoint is configured. Use manual composition mode or add an endpoint in Settings.");

        var endpoint = ResolveChatCompletionsEndpoint(settings.llmEndpoint);
        var isLocalPlanner = MotionGenLocalLlmManager.IsLocalPlannerEndpoint(settings.llmEndpoint, settings);
        var availableModels = ResolveAvailableModels(settings, modelStatus);
        var systemPrompt = BuildSystemPrompt(anchors, settings, availableModels, isLocalPlanner);
        var userPrompt = BuildUserPrompt(prompt, anchors);
        var requestedModel = isLocalPlanner
            ? MotionGenLocalLlmManager.ResolvePlannerModelName(settings)
            : (string.IsNullOrWhiteSpace(settings.llmModelName) ? "gpt-4o-mini" : settings.llmModelName.Trim());

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(isLocalPlanner ? 180 : 60) };
        var authToken = ResolveAuthorizationToken(settings, endpoint);
        if (!string.IsNullOrWhiteSpace(authToken))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authToken);

        var maxTokenBudgets = ResolveMaxTokenBudgets(isLocalPlanner);
        string lastError = null;

        for (var attemptIndex = 0; attemptIndex < maxTokenBudgets.Length; attemptIndex++)
        {
            var maxTokens = maxTokenBudgets[attemptIndex];
            if (isLocalPlanner)
                onProgress?.Invoke(BuildLocalPlannerWaitMessage(attemptIndex + 1, maxTokenBudgets.Length, maxTokens));

            var body = BuildChatCompletionsRequestJson(requestedModel, systemPrompt, userPrompt, availableModels, useSchema: true, isLocalPlanner, maxTokens);
            var responseResult = await SendChatCompletionsRequestAsync(
                client,
                endpoint,
                body,
                isLocalPlanner ? onProgress : null,
                isLocalPlanner
                    ? elapsed => BuildLocalPlannerStillWaitingMessage(attemptIndex + 1, maxTokenBudgets.Length, maxTokens, elapsed)
                    : null);
            if (!responseResult.ok && !isLocalPlanner && ShouldRetryWithoutSchema(responseResult.statusCode, responseResult.responseText))
            {
                body = BuildChatCompletionsRequestJson(requestedModel, systemPrompt, userPrompt, availableModels, useSchema: false, isLocalPlanner: false, maxTokens);
                responseResult = await SendChatCompletionsRequestAsync(client, endpoint, body);
            }

            if (!responseResult.ok)
                return (false, null, responseResult.errorMessage);

            var responseText = responseResult.responseText;

            ChatCompletionsResponse completion;
            try
            {
                completion = JsonUtility.FromJson<ChatCompletionsResponse>(responseText);
            }
            catch (Exception ex)
            {
                return (false, null, $"Could not parse the LLM response envelope: {ex.Message}");
            }

            if (completion?.error != null && !string.IsNullOrWhiteSpace(completion.error.message))
                return (false, null, completion.error.message);

            var choice = completion?.choices?.FirstOrDefault();
            var content = choice?.message?.content;
            if (string.IsNullOrWhiteSpace(content))
                return (false, null, "The LLM returned an empty plan.");

            var json = NormalizePlanJsonKeys(ExtractJsonObject(content));
            MotionCompositionPlanWire wirePlan;
            try
            {
                wirePlan = JsonUtility.FromJson<MotionCompositionPlanWire>(json);
            }
            catch (Exception ex)
            {
                if (CanRetryTruncatedPlan(isLocalPlanner, attemptIndex, maxTokenBudgets.Length, choice?.finish_reason, content))
                {
                    lastError = BuildTruncatedPlanRetryMessage(maxTokens);
                    onProgress?.Invoke(lastError);
                    continue;
                }

                return (false, null, $"Could not parse the LLM plan JSON: {ex.Message}\n{json}");
            }

            if (wirePlan?.segments == null || wirePlan.segments.Length == 0)
            {
                if (CanRetryTruncatedPlan(isLocalPlanner, attemptIndex, maxTokenBudgets.Length, choice?.finish_reason, content))
                {
                    lastError = BuildTruncatedPlanRetryMessage(maxTokens);
                    onProgress?.Invoke(lastError);
                    continue;
                }

                return (false, null, "The LLM did not return any composition segments.");
            }

            var plan = new MotionCompositionPlan
            {
                sequenceSummary = wirePlan.sequenceSummary ?? string.Empty,
                styleContext = wirePlan.styleContext ?? string.Empty,
                segments = wirePlan.segments.Select(segment => MapSegment(segment, settings.model, availableModels)).ToList(),
                transitions = wirePlan.transitions != null
                    ? wirePlan.transitions.Select(MapTransition).ToList()
                    : new List<MotionCompositionTransition>(),
                createdAnchors = wirePlan.createdAnchors != null
                    ? wirePlan.createdAnchors.Select(MapCreatedAnchor).Where(a => a != null).ToList()
                    : new List<MotionCompositionCreatedAnchor>()
            };

            PropagateAnchors(plan);
            NormalizePlanPrompts(plan, anchors);
            MotionCompositionPlanUtility.EnsureIds(plan);
            return (true, plan, null);
        }

        return (false, null, lastError ?? "The local planner returned an invalid plan.");
    }

    public static async Task<(bool ok, string message)> WarmupLocalPlannerAsync(MotionGenEditorSettings settings)
    {
        if (settings == null)
            return (false, "MotionGen settings are unavailable.");

        MotionGenLocalLlmManager.ApplyLocalPlannerSettings(settings);

        var endpoint = ResolveChatCompletionsEndpoint(MotionGenLocalLlmManager.BuildPlannerBaseUrl(settings));
        var availableModels = Enum.GetValues(typeof(MotionModel)).Cast<MotionModel>().ToArray();
        var anchors = new Dictionary<string, MotionAnchorSnapshot>();
        var systemPrompt = BuildSystemPrompt(anchors, settings, availableModels, isLocalPlanner: true);
        var userPrompt = BuildUserPrompt("stand still briefly", anchors);
        var requestedModel = MotionGenLocalLlmManager.ResolvePlannerModelName(settings);

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var body = BuildChatCompletionsRequestJson(
            requestedModel,
            systemPrompt,
            userPrompt,
            availableModels,
            useSchema: true,
            isLocalPlanner: true,
            maxTokens: 96);

        var responseResult = await SendChatCompletionsRequestAsync(client, endpoint, body);
        if (!responseResult.ok && ShouldRetryWithoutSchema(responseResult.statusCode, responseResult.responseText))
        {
            body = BuildChatCompletionsRequestJson(
                requestedModel,
                systemPrompt,
                userPrompt,
                availableModels,
                useSchema: false,
                isLocalPlanner: true,
                maxTokens: 96);
            responseResult = await SendChatCompletionsRequestAsync(client, endpoint, body);
        }

        if (!responseResult.ok)
            return (false, $"Local planner is ready, but the background chat warm-up failed. {responseResult.errorMessage}");

        try
        {
            var completion = JsonUtility.FromJson<ChatCompletionsResponse>(responseResult.responseText);
            if (completion?.error != null && !string.IsNullOrWhiteSpace(completion.error.message))
                return (false, $"Local planner is ready, but the background chat warm-up returned an API error: {completion.error.message}");
        }
        catch
        {
            // The warm-up only needs a successful completion round-trip; payload parsing is not critical here.
        }

        return (true, "Local planner ready and chat-warmed.");
    }

    private static string ResolveChatCompletionsEndpoint(string endpoint)
    {
        var normalized = endpoint.Trim().TrimEnd('/');
        return normalized.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : normalized + "/chat/completions";
    }

    private static async Task<(bool ok, int statusCode, string responseText, string errorMessage)> SendChatCompletionsRequestAsync(
        HttpClient client,
        string endpoint,
        string requestBody,
        Action<string> onHeartbeat = null,
        Func<TimeSpan, string> heartbeatMessageFactory = null)
    {
        using var payload = new StringContent(requestBody, Encoding.UTF8, "application/json");
        var responseTask = client.PostAsync(endpoint, payload);

        if (onHeartbeat != null && heartbeatMessageFactory != null)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!responseTask.IsCompleted)
            {
                var completedTask = await Task.WhenAny(responseTask, Task.Delay(TimeSpan.FromSeconds(15)));
                if (completedTask == responseTask)
                    break;

                onHeartbeat(heartbeatMessageFactory(stopwatch.Elapsed));
            }
        }

        using var response = await responseTask;
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            return (
                false,
                (int)response.StatusCode,
                responseText,
                $"LLM request failed: {(int)response.StatusCode} {response.ReasonPhrase}\n{responseText}");
        }

        return (true, (int)response.StatusCode, responseText, null);
    }

    private static bool ShouldRetryWithoutSchema(int statusCode, string responseText)
    {
        if (statusCode != 400 && statusCode != 404 && statusCode != 415 && statusCode != 422)
            return false;

        return !string.IsNullOrWhiteSpace(responseText)
            && (responseText.IndexOf("response_format", StringComparison.OrdinalIgnoreCase) >= 0
                || responseText.IndexOf("json_schema", StringComparison.OrdinalIgnoreCase) >= 0
                || responseText.IndexOf("schema", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static string ResolveAuthorizationToken(MotionGenEditorSettings settings, string endpoint)
    {
        if (settings == null)
            return null;

        if (MotionGenLocalLlmManager.IsLocalPlannerEndpoint(endpoint, settings))
        {
            if (settings.localLlmUseApiKey && !string.IsNullOrWhiteSpace(settings.localLlmApiKey))
                return settings.localLlmApiKey.Trim();

            return null;
        }

        return string.IsNullOrWhiteSpace(settings.llmApiKey)
            ? null
            : settings.llmApiKey.Trim();
    }

    private static string BuildChatCompletionsRequestJson(
        string model,
        string systemPrompt,
        string userPrompt,
        IReadOnlyList<MotionModel> availableModels,
        bool useSchema,
        bool isLocalPlanner,
        int maxTokens)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "model", model, true);
        builder.Append(',');
        AppendMessagesJson(builder, systemPrompt, userPrompt);
        builder.Append(",\"temperature\":0.1");
        builder.Append(",\"max_tokens\":").Append(maxTokens.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"response_format\":");
        builder.Append(BuildResponseFormatJson(availableModels, useSchema));

        if (isLocalPlanner)
        {
            builder.Append(",\"reasoning_format\":\"none\"");
            builder.Append(",\"thinking_budget_tokens\":0");
            builder.Append(",\"chat_template_kwargs\":{\"enable_thinking\":false}");
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildResponseFormatJson(IReadOnlyList<MotionModel> availableModels, bool useSchema)
    {
        if (!useSchema)
            return "{\"type\":\"json_object\"}";

        return "{\"type\":\"json_object\",\"schema\":" + BuildPlanJsonSchemaJson(availableModels) + "}";
    }

    private static string BuildPlanJsonSchemaJson(IReadOnlyList<MotionModel> availableModels)
    {
        var allowedModels = (availableModels != null && availableModels.Count > 0
                ? availableModels
                : Enum.GetValues(typeof(MotionModel)).Cast<MotionModel>().ToArray())
            .Select(GetPlannerModelToken)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "object", true);
        AppendJsonRawProperty(builder, "properties", BuildTopLevelSchemaPropertiesJson(allowedModels));
        AppendJsonRawProperty(builder, "required", BuildJsonStringArray("sequenceSummary", "styleContext", "segments", "transitions", "createdAnchors"));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildTopLevelSchemaPropertiesJson(string[] allowedModels)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonRawProperty(builder, "sequenceSummary", BuildSimpleTypeSchemaJson("string"), true);
        AppendJsonRawProperty(builder, "styleContext", BuildSimpleTypeSchemaJson("string"));
        AppendJsonRawProperty(builder, "segments", BuildSegmentsSchemaJson(allowedModels));
        AppendJsonRawProperty(builder, "transitions", BuildTransitionsSchemaJson());
        AppendJsonRawProperty(builder, "createdAnchors", BuildCreatedAnchorsSchemaJson());
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildSegmentsSchemaJson(string[] allowedModels)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "array", true);
        AppendJsonRawProperty(builder, "items", BuildSegmentSchemaItemJson(allowedModels));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildSegmentSchemaItemJson(string[] allowedModels)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "object", true);
        AppendJsonRawProperty(builder, "properties", BuildSegmentSchemaPropertiesJson(allowedModels));
        AppendJsonRawProperty(builder, "required", BuildJsonStringArray("id", "type", "model", "prompt", "durationHintSeconds"));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildSegmentSchemaPropertiesJson(string[] allowedModels)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonRawProperty(builder, "id", BuildSimpleTypeSchemaJson("integer"), true);
        AppendJsonRawProperty(builder, "type", BuildEnumSchemaJson("LOCOMOTION", "INTERACTION", "IDLE"));
        AppendJsonRawProperty(builder, "model", BuildEnumSchemaJson(allowedModels));
        AppendJsonRawProperty(builder, "prompt", BuildSimpleTypeSchemaJson("string"));
        AppendJsonRawProperty(builder, "durationHintSeconds", BuildSimpleTypeSchemaJson("number"));
        AppendJsonRawProperty(builder, "anchorStart", BuildNullableStringSchemaJson());
        AppendJsonRawProperty(builder, "anchorEnd", BuildNullableStringSchemaJson());
        AppendJsonRawProperty(builder, "anchorStay", BuildNullableStringSchemaJson());
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildTransitionsSchemaJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "array", true);
        AppendJsonRawProperty(builder, "items", BuildTransitionSchemaItemJson());
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildTransitionSchemaItemJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "object", true);
        AppendJsonRawProperty(builder, "properties", BuildTransitionSchemaPropertiesJson());
        AppendJsonRawProperty(builder, "required", BuildJsonStringArray("afterSegmentId", "prompt", "durationHintSeconds"));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildTransitionSchemaPropertiesJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonRawProperty(builder, "afterSegmentId", BuildSimpleTypeSchemaJson("integer"), true);
        AppendJsonRawProperty(builder, "prompt", BuildSimpleTypeSchemaJson("string"));
        AppendJsonRawProperty(builder, "durationHintSeconds", BuildSimpleTypeSchemaJson("number"));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildCreatedAnchorsSchemaJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "array", true);
        AppendJsonRawProperty(builder, "items", BuildCreatedAnchorSchemaItemJson());
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildCreatedAnchorSchemaItemJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "object", true);
        AppendJsonRawProperty(builder, "properties", BuildCreatedAnchorSchemaPropertiesJson());
        AppendJsonRawProperty(builder, "required", BuildJsonStringArray("name", "position", "approachDirection"));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildCreatedAnchorSchemaPropertiesJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonRawProperty(builder, "name", BuildSimpleTypeSchemaJson("string"), true);
        AppendJsonRawProperty(builder, "position", BuildNumberArraySchemaJson());
        AppendJsonRawProperty(builder, "approachDirection", BuildNumberArraySchemaJson());
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildNumberArraySchemaJson()
    {
        return "{\"type\":\"array\",\"items\":{\"type\":\"number\"}}";
    }

    private static string BuildSimpleTypeSchemaJson(string type)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", type, true);
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildNullableStringSchemaJson()
    {
        return "{\"type\":[\"string\",\"null\"]}";
    }

    private static string BuildEnumSchemaJson(params string[] values)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendJsonStringProperty(builder, "type", "string", true);
        AppendJsonRawProperty(builder, "enum", BuildJsonStringArray(values));
        builder.Append('}');
        return builder.ToString();
    }

    private static string BuildJsonStringArray(params string[] values)
    {
        var builder = new StringBuilder();
        builder.Append('[');
        for (var index = 0; index < values.Length; index++)
        {
            if (index > 0)
                builder.Append(',');
            AppendJsonStringValue(builder, values[index] ?? string.Empty);
        }
        builder.Append(']');
        return builder.ToString();
    }

    private static void AppendMessagesJson(StringBuilder builder, string systemPrompt, string userPrompt)
    {
        builder.Append("\"messages\":[");
        builder.Append('{');
        AppendJsonStringProperty(builder, "role", "system", true);
        AppendJsonStringProperty(builder, "content", systemPrompt);
        builder.Append('}');
        builder.Append(',');
        builder.Append('{');
        AppendJsonStringProperty(builder, "role", "user", true);
        AppendJsonStringProperty(builder, "content", userPrompt);
        builder.Append('}');
        builder.Append(']');
    }

    private static void AppendJsonStringProperty(StringBuilder builder, string name, string value, bool isFirst = false)
    {
        if (!isFirst)
            builder.Append(',');

        AppendJsonStringValue(builder, name);
        builder.Append(':');
        AppendJsonStringValue(builder, value ?? string.Empty);
    }

    private static void AppendJsonRawProperty(StringBuilder builder, string name, string rawJson, bool isFirst = false)
    {
        if (!isFirst)
            builder.Append(',');

        AppendJsonStringValue(builder, name);
        builder.Append(':');
        builder.Append(rawJson);
    }

    private static void AppendJsonStringValue(StringBuilder builder, string value)
    {
        builder.Append('"');
        if (!string.IsNullOrEmpty(value))
        {
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (char.IsControl(ch))
                            builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            builder.Append(ch);
                        break;
                }
            }
        }
        builder.Append('"');
    }

    private static string BuildSystemPrompt(
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        MotionGenEditorSettings settings,
        IReadOnlyList<MotionModel> availableModels,
        bool isLocalPlanner)
    {
        var promptAsset = LoadPromptAsset();
        var template = promptAsset != null && !string.IsNullOrWhiteSpace(promptAsset.text)
            ? promptAsset.text
            : "You are a motion sequence planner. Output only valid JSON.";
        var allowedModelsText = string.Join(", ", availableModels.Select(GetPlannerModelToken));
        var prompt = template
            .Replace("{anchor_dict}", BuildAnchorDictionaryText(anchors))
            .Replace("{model_guidance}", BuildModelGuidanceText(availableModels))
            .Replace("{available_models}", allowedModelsText)
            .Replace("{default_model}", GetPlannerModelToken(settings != null ? settings.model : MotionModel.T2MGpt));

        if (isLocalPlanner)
        {
            prompt += "\n\nLOCAL RUNTIME CONSTRAINTS:\n"
                + "28. Be concise to keep local inference fast, but do not collapse distinct beats.\n"
                + "29. Keep sequenceSummary under 18 words and styleContext under 12 words.\n"
                + "30. Keep each segment prompt under 12 words using compact model-friendly phrasing.\n"
                + "31. Keep each transition prompt under 8 words.\n"
                + "32. Do not omit required segments or transitions just to save tokens.\n"
                + "33. Preserve each major beat from the user prompt as its own segment unless two beats are truly the same body action.\n"
                + "34. Prefer null for unused anchors and avoid repeating anchors inside locomotion prompts.\n"
                + "35. Emit minified JSON on a single line without indentation or extra whitespace.";
        }

        return prompt;
    }

    private static TextAsset LoadPromptAsset()
    {
        var promptAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(PromptAssetPath);
        if (promptAsset != null)
            return promptAsset;

        var guids = AssetDatabase.FindAssets("MotionGenCompositionPlannerPrompt t:TextAsset");
        foreach (var guid in guids)
        {
            var assetPath = AssetDatabase.GUIDToAssetPath(guid);
            promptAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);
            if (promptAsset != null)
                return promptAsset;
        }

        return null;
    }

    private static IReadOnlyList<MotionModel> ResolveAvailableModels(
        MotionGenEditorSettings settings,
        MotionGenModelStatusSnapshot modelStatus)
    {
        var resolved = new List<MotionModel>();
        var seen = new HashSet<MotionModel>();

        if (modelStatus?.models != null)
        {
            foreach (var model in modelStatus.models)
            {
                if (model == null
                    || !string.Equals(model.status, "installed", StringComparison.OrdinalIgnoreCase)
                    || !TryParseMotionModel(model.id, out var parsedModel)
                    || !seen.Add(parsedModel))
                {
                    continue;
                }

                resolved.Add(parsedModel);
            }
        }

        if (resolved.Count > 0)
            return resolved;

        if (settings != null && seen.Add(settings.model))
            resolved.Add(settings.model);

        if (resolved.Count == 0)
            resolved.Add(MotionModel.T2MGpt);

        return resolved;
    }

    private static string BuildModelGuidanceText(IReadOnlyList<MotionModel> availableModels)
    {
        var models = availableModels != null && availableModels.Count > 0
            ? availableModels
            : Enum.GetValues(typeof(MotionModel)).Cast<MotionModel>().ToArray();

        var builder = new StringBuilder();
        builder.AppendLine("Allowed model values: " + string.Join(", ", models.Select(GetPlannerModelToken)) + ".");

        if (models.Count == 1)
        {
            builder.AppendLine("Only one model is currently available, so every segment must use " + GetPlannerModelToken(models[0]) + ".");
            return builder.ToString().TrimEnd();
        }

        builder.AppendLine("Routing below is derived from the internal model-fit study and must adapt to the models that are currently installed.");
        builder.AppendLine("For each segment family, choose the first installed model in the listed order.");
        builder.AppendLine("- Routine locomotion and other simple travel beats: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.RoutineLocomotion, models) + " Use this for walking, jogging, running, stepping, circling, or other plain direction-stated locomotion prompts such as \"a person walks forward\".");
        builder.AppendLine("- Simple interactions and posture beats: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.SimpleInteractionPosture, models) + " Use this for sitting down, standing up, bowing, reaching, pushing, pulling, waving, picking up, or other clean single-verb interaction prompts.");
        builder.AppendLine("- Nuanced idle, recovery, and continuity-sensitive beats: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.IdleContinuity, models) + " Use this for standing still, breathing, settling, recovering balance, pausing, or other softer flow-sensitive prompts.");
        builder.AppendLine("- Expressive or rhythmic full-body motion: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.ExpressiveRhythmic, models) + " Use this for dance-like, rhythmic, shaking, warm-up, groove, or other expressive prompts where full-body style matters.");
        builder.AppendLine("- High-amplitude athletic or acrobatic motion: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.HighAmplitudeAthletic, models) + " Use this for jumps, rolls, handstands, cartwheels, kip-ups, vaults, dives, full turn-arounds, 180-degree turns, spins, or other rare whole-body athletic beats.");
        builder.AppendLine("- Martial or abrupt impact-style actions: " + BuildRoutingGuidanceLine(MotionPlannerRoutingBucket.MartialAbrupt, models) + " Use this for punches, kicks, blocks, jabs, strikes, guard shifts, or other abrupt combat-like beats.");
        builder.AppendLine("If a higher-priority model for a segment family is unavailable, fall through to the next installed model in that same order.");
        builder.AppendLine("Choose the best model for each segment independently. Mixing models inside one plan is valid and often preferred.");
        builder.AppendLine("Do not force one model across the whole plan unless every segment genuinely belongs to the same motion regime.");
        return builder.ToString().TrimEnd();
    }

    private static string BuildRoutingGuidanceLine(MotionPlannerRoutingBucket bucket, IReadOnlyList<MotionModel> availableModels)
    {
        var order = GetAvailablePriorityOrder(bucket, availableModels);
        if (order.Length == 0)
            return "use the closest installed model for that family.";

        if (order.Length == 1)
            return "use " + GetPlannerModelToken(order[0]) + " because it is the only installed option.";

        return "use the first installed model in this order: " + string.Join(" -> ", order.Select(GetPlannerModelToken)) + ".";
    }

    private static MotionPlannerRoutingBucket ClassifyRoutingBucket(
        MotionCompositionSegmentKind segmentType,
        string prompt)
    {
        var normalizedPrompt = NormalizeWhitespace(prompt);

        if (ContainsAnyTerm(normalizedPrompt, "handstand", "cartwheel", "handspring", "roll", "forward roll", "backward roll", "somersault", "flip", "backflip", "kip up", "kip-up", "vault", "dive", "tumble", "aerial", "spin", "spins", "full turn", "turn around", "turns around", "180 degree", "180-degree", "180 degrees", "jump", "jump and land", "jump land", "land", "leap"))
            return MotionPlannerRoutingBucket.HighAmplitudeAthletic;

        if (ContainsAnyTerm(normalizedPrompt, "martial", "punch", "punches", "jab", "jabs", "kick", "kicks", "block", "blocks", "strike", "strikes", "guard", "parry", "elbow", "knee strike"))
            return MotionPlannerRoutingBucket.MartialAbrupt;

        if (ContainsAnyTerm(normalizedPrompt, "dance", "dances", "salsa", "rhythm", "rhythmic", "groove", "grooves", "warmup", "warm-up", "shake", "shakes", "skip rope", "bounces in place", "expressive"))
            return MotionPlannerRoutingBucket.ExpressiveRhythmic;

        if (ContainsAnyTerm(normalizedPrompt, "idle", "pause", "wait", "hold", "stand still", "breathe", "breathing", "recover", "recovery", "linger", "settle", "steady", "stays still", "rests"))
            return MotionPlannerRoutingBucket.IdleContinuity;

        return segmentType switch
        {
            MotionCompositionSegmentKind.Locomotion => MotionPlannerRoutingBucket.RoutineLocomotion,
            MotionCompositionSegmentKind.Interaction => MotionPlannerRoutingBucket.SimpleInteractionPosture,
            MotionCompositionSegmentKind.Idle => MotionPlannerRoutingBucket.IdleContinuity,
            _ => MotionPlannerRoutingBucket.General,
        };
    }

    private static MotionModel[] GetStudyPriorityOrder(MotionPlannerRoutingBucket bucket)
    {
        return bucket switch
        {
            MotionPlannerRoutingBucket.ExpressiveRhythmic => MdmT2mMomaskPriority,
            MotionPlannerRoutingBucket.HighAmplitudeAthletic => MdmT2mMomaskPriority,
            MotionPlannerRoutingBucket.MartialAbrupt => MdmT2mMomaskPriority,
            _ => MdmMomaskT2mPriority,
        };
    }

    private static MotionModel[] GetAvailablePriorityOrder(
        MotionPlannerRoutingBucket bucket,
        IReadOnlyList<MotionModel> availableModels)
    {
        if (availableModels == null || availableModels.Count == 0)
            return Array.Empty<MotionModel>();

        return GetStudyPriorityOrder(bucket)
            .Where(availableModels.Contains)
            .Distinct()
            .ToArray();
    }

    private static MotionModel ResolvePreferredAvailableModel(
        MotionPlannerRoutingBucket bucket,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        var preferredOrder = GetAvailablePriorityOrder(bucket, availableModels);
        if (preferredOrder.Length > 0)
            return preferredOrder[0];

        if (availableModels != null && availableModels.Count > 0)
        {
            if (availableModels.Contains(defaultModel))
                return defaultModel;

            return availableModels[0];
        }

        return defaultModel;
    }

    private static string GetPlannerModelToken(MotionModel model)
    {
        return model switch
        {
            MotionModel.T2MGpt => "T2M_GPT",
            MotionModel.Momask => "MOMASK",
            MotionModel.Mdm => "MDM",
            _ => model.ToString().ToUpperInvariant(),
        };
    }

    private static string BuildUserPrompt(string prompt, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        var referencedAnchors = ExtractReferencedAnchors(prompt)
            .Where(name => anchors == null || anchors.ContainsKey(name))
            .ToArray();

        var builder = new StringBuilder();
        builder.AppendLine("USER PROMPT:");
        builder.AppendLine(prompt.Trim());
        if (referencedAnchors.Length > 0)
        {
            builder.AppendLine();
            builder.AppendLine("REFERENCED ANCHORS:");
            foreach (var anchorName in referencedAnchors)
                builder.AppendLine("- " + anchorName);
        }

        return builder.ToString().Trim();
    }

    private static string BuildAnchorDictionaryText(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (anchors == null || anchors.Count == 0)
            return "{}";

        var builder = new StringBuilder();
        foreach (var entry in anchors.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var anchor = entry.Value;
            builder.Append(entry.Key)
                .Append(": position=")
                .Append(FormatVector(anchor.worldPosition))
                .Append(", approach=")
                .Append(FormatVector(anchor.approachDirection))
                .AppendLine();
        }
        return builder.ToString().TrimEnd();
    }

    private static string FormatVector(Vector3 value)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "({0:0.###}, {1:0.###}, {2:0.###})",
            value.x,
            value.y,
            value.z);
    }

    private static string[] ExtractReferencedAnchors(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return Array.Empty<string>();

        var names = new List<string>();
        var index = 0;
        while (index < prompt.Length)
        {
            var start = prompt.IndexOf('[', index);
            if (start < 0)
                break;

            var end = prompt.IndexOf(']', start + 1);
            if (end < 0)
                break;

            var name = prompt.Substring(start + 1, end - start - 1).Trim();
            if (!string.IsNullOrWhiteSpace(name))
                names.Add(name);
            index = end + 1;
        }

        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static MotionCompositionSegment MapSegment(
        MotionCompositionSegmentWire wireSegment,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        var segmentType = RefineSegmentType(MapSegmentType(wireSegment?.type), wireSegment?.prompt);
        return new MotionCompositionSegment
        {
            id = wireSegment?.id ?? 0,
            type = segmentType,
            model = ResolveSegmentModel(wireSegment, segmentType, defaultModel, availableModels),
            prompt = wireSegment?.prompt ?? string.Empty,
            durationHintSeconds = Mathf.Clamp(wireSegment == null || wireSegment.durationHintSeconds <= 0f ? 2.0f : wireSegment.durationHintSeconds, 0.25f, 8.0f),
            anchorStart = NormalizePlannerAnchorName(wireSegment?.anchorStart),
            anchorEnd = NormalizePlannerAnchorName(wireSegment?.anchorEnd),
            anchorStay = NormalizePlannerAnchorName(wireSegment?.anchorStay),
        };
    }

    private static MotionCompositionSegmentKind RefineSegmentType(MotionCompositionSegmentKind segmentType, string prompt)
    {
        var normalizedPrompt = NormalizeWhitespace(prompt);
        if (string.IsNullOrWhiteSpace(normalizedPrompt))
            return segmentType;

        if (segmentType == MotionCompositionSegmentKind.Idle
            && ContainsAnyTerm(normalizedPrompt, "sit", "sit down", "settle into", "lower into", "stand up", "open", "close", "grab", "pick up", "place", "push", "pull", "reach", "touch", "press", "crouch", "kneel"))
        {
            return MotionCompositionSegmentKind.Interaction;
        }

        return segmentType;
    }

    private static MotionModel ResolveSegmentModel(
        MotionCompositionSegmentWire wireSegment,
        MotionCompositionSegmentKind segmentType,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        var routingBucket = ClassifyRoutingBucket(segmentType, wireSegment?.prompt);

        if (wireSegment != null && TryParseMotionModel(wireSegment.model, out var explicitModel))
            return ConstrainToAvailableModels(explicitModel, routingBucket, defaultModel, availableModels);

        var inferredModel = InferSegmentModel(segmentType, wireSegment?.prompt, defaultModel);
        return ConstrainToAvailableModels(inferredModel, routingBucket, defaultModel, availableModels);
    }

    private static MotionModel InferSegmentModel(
        MotionCompositionSegmentKind segmentType,
        string prompt,
        MotionModel defaultModel)
    {
        var routingBucket = ClassifyRoutingBucket(segmentType, prompt);
        var preferredOrder = GetStudyPriorityOrder(routingBucket);
        return preferredOrder.Length > 0 ? preferredOrder[0] : defaultModel;
    }

    private static bool ContainsAnyTerm(string text, params string[] terms)
    {
        if (string.IsNullOrWhiteSpace(text) || terms == null)
            return false;

        foreach (var term in terms)
        {
            if (!string.IsNullOrWhiteSpace(term)
                && text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static MotionModel ConstrainToAvailableModels(
        MotionModel candidate,
        MotionPlannerRoutingBucket routingBucket,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        if (availableModels == null || availableModels.Count == 0 || availableModels.Contains(candidate))
            return candidate;

        return ResolvePreferredAvailableModel(routingBucket, defaultModel, availableModels);
    }

    private static bool TryParseMotionModel(string value, out MotionModel model)
    {
        var normalized = Regex.Replace(value ?? string.Empty, @"[^A-Za-z0-9]+", string.Empty, RegexOptions.CultureInvariant)
            .Trim()
            .ToLowerInvariant();

        switch (normalized)
        {
            case "t2mgpt":
            case "t2m":
            case "t2mgenerator":
                model = MotionModel.T2MGpt;
                return true;
            case "momask":
            case "mask":
                model = MotionModel.Momask;
                return true;
            case "mdm":
            case "motiondiffusionmodel":
                model = MotionModel.Mdm;
                return true;
            default:
                model = MotionModel.T2MGpt;
                return false;
        }
    }

    private static void PropagateAnchors(MotionCompositionPlan plan)
    {
        if (plan?.segments == null || plan.segments.Count < 2)
            return;

        for (var index = 1; index < plan.segments.Count; index++)
        {
            var current = plan.segments[index];
            var previous = plan.segments[index - 1];
            if (current == null || previous == null)
                continue;

            if (current.type != MotionCompositionSegmentKind.Locomotion)
                continue;

            if (!string.IsNullOrWhiteSpace(current.anchorStart))
                continue;

            if (string.IsNullOrWhiteSpace(current.anchorEnd))
                continue;

            var previousAnchor = ResolveEndAnchor(previous);
            if (!string.IsNullOrWhiteSpace(previousAnchor))
                current.anchorStart = previousAnchor.Trim();
        }
    }

    private static string ResolveEndAnchor(MotionCompositionSegment segment)
    {
        if (!string.IsNullOrWhiteSpace(segment.anchorEnd))
            return segment.anchorEnd;
        if (!string.IsNullOrWhiteSpace(segment.anchorStay))
            return segment.anchorStay;
        return null;
    }

    private static void NormalizePlanPrompts(MotionCompositionPlan plan, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (plan?.segments == null)
            return;

        foreach (var segment in plan.segments)
        {
            if (segment == null)
                continue;

            segment.prompt = SimplifySegmentPrompt(segment, anchors);
        }

        if (plan.transitions == null)
            return;

        foreach (var transition in plan.transitions)
        {
            if (transition == null)
                continue;

            transition.prompt = NormalizeWhitespace(transition.prompt);
        }
    }

    private static string SimplifySegmentPrompt(MotionCompositionSegment segment, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (segment == null)
            return string.Empty;

        var originalPrompt = NormalizeWhitespace(segment.prompt);
        if (string.IsNullOrWhiteSpace(originalPrompt))
            return DefaultPromptForSegment(segment.type, string.Empty);

        var prompt = originalPrompt;
        prompt = Regex.Replace(prompt, @"^\s*(then|next|after that|afterwards)\s+", string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        prompt = Regex.Replace(prompt, @"\[[^\]]+\]", string.Empty, RegexOptions.CultureInvariant);
        prompt = Regex.Replace(prompt, @"\bforwards\s+roll\b", "forward roll", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        prompt = Regex.Replace(prompt, @"\bfront\s+roll\b", "forward roll", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        prompt = Regex.Replace(
            prompt,
            @"\b(walk(?:s|ing)?|run(?:s|ning)?|jog(?:s|ging)?|shuffle(?:s|ing)?|crawl(?:s|ing)?|step(?:s|ping)?)\s+up\b",
            "$1 forward",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (segment.type == MotionCompositionSegmentKind.Interaction)
            prompt = SimplifyInteractionPrompt(prompt);

        if (segment.type == MotionCompositionSegmentKind.Idle)
            prompt = SimplifyIdlePrompt(prompt);

        if (segment.type == MotionCompositionSegmentKind.Locomotion)
        {
            foreach (var anchorName in CollectRelevantAnchorNames(segment, anchors))
                prompt = RemoveAnchorContext(prompt, anchorName);

            prompt = Regex.Replace(
                prompt,
                @"\b(?:up\s+to|to|toward|towards|through|into|inside(?:\s+of)?|past|around|across|from|near|by|at|onto|over|under)\b\s+(?:the|a|an|my|their)\s+(?:door|gate|table|chair|room|hallway|corridor|opening|entrance|exit|stairs|staircase)\b",
                string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            prompt = EnsureExplicitForwardLocomotionPrompt(prompt);
        }

        prompt = NormalizeWhitespace(prompt.Trim(' ', ',', '.', ';', ':', '-'));
        return string.IsNullOrWhiteSpace(prompt)
            ? DefaultPromptForSegment(segment.type, originalPrompt)
            : prompt;
    }

    private static string SimplifyInteractionPrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return prompt;

        var simplified = Regex.Replace(
            prompt,
            @"\b(sit(?:s|ting)?\s+down)(?:\s+and)?\s+settle(?:s|d|ing)?(?:\s+(?:into|onto|on))?(?:\s+(?:the|a|an))?\s+(?:chair|seat|stool|bench|sofa|couch)\b",
            "$1",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        simplified = Regex.Replace(
            simplified,
            @"\b(sit(?:s|ting)?\s+down)(?:\s+(?:into|onto|on))(?:\s+(?:the|a|an))?\s+(?:chair|seat|stool|bench|sofa|couch)\b",
            "$1",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        simplified = Regex.Replace(
            simplified,
            @"\bsettle(?:s|d|ing)?(?:\s+(?:into|onto|on))(?:\s+(?:the|a|an))?\s+(?:chair|seat|stool|bench|sofa|couch)\b",
            "sit down",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        return simplified;
    }

    private static string SimplifyIdlePrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return prompt;

        if (ContainsAnyTerm(prompt, "stand still", "stands still"))
            return "a person stands still";

        if (ContainsAnyTerm(prompt, "wait", "waits", "waiting", "stay", "stays", "staying", "remain still", "remains still", "holds still", "hold still", "pause", "pauses", "paused", "pause briefly"))
            return "a person stands still";

        return prompt;
    }

    private static string EnsureExplicitForwardLocomotionPrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return prompt;

        if (ContainsAnyTerm(prompt, "forward", "backward", "backwards", "sideways", "left", "right", "in place", "in-place", "clockwise", "counterclockwise", "upstairs", "downstairs"))
            return prompt;

        var match = Regex.Match(
            prompt,
            @"\b(walk(?:s|ing)?|run(?:s|ning)?|jog(?:s|ging)?|shuffle(?:s|ing)?|crawl(?:s|ing)?|step(?:s|ping)?|move(?:s|ing)?)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success)
            return prompt;

        return prompt.Insert(match.Index + match.Length, " forward");
    }

    private static IEnumerable<string> CollectRelevantAnchorNames(MotionCompositionSegment segment, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(segment.anchorStart))
            names.Add(segment.anchorStart.Trim());
        if (!string.IsNullOrWhiteSpace(segment.anchorEnd))
            names.Add(segment.anchorEnd.Trim());
        if (!string.IsNullOrWhiteSpace(segment.anchorStay))
            names.Add(segment.anchorStay.Trim());

        if (anchors != null)
        {
            foreach (var entry in anchors.Keys)
            {
                if (!string.IsNullOrWhiteSpace(entry) && segment.prompt?.IndexOf(entry, StringComparison.OrdinalIgnoreCase) >= 0)
                    names.Add(entry.Trim());
            }
        }

        return names;
    }

    private static string RemoveAnchorContext(string prompt, string anchorName)
    {
        if (string.IsNullOrWhiteSpace(prompt) || string.IsNullOrWhiteSpace(anchorName))
            return prompt;

        var escapedAnchorName = Regex.Escape(anchorName.Trim());
        return Regex.Replace(
            prompt,
            $@"\b(?:up\s+to|to|toward|towards|through|into|inside(?:\s+of)?|past|around|across|from|near|by|at|onto|over|under)\b\s+(?:the|a|an|my|their)?\s*{escapedAnchorName}\b",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string DefaultPromptForSegment(MotionCompositionSegmentKind type, string sourcePrompt)
    {
        var prompt = sourcePrompt ?? string.Empty;
        if (type == MotionCompositionSegmentKind.Locomotion)
        {
            if (ContainsWord(prompt, "roll"))
                return "a person does a forward roll";
            if (ContainsWord(prompt, "run"))
                return "a person runs forward";
            if (ContainsWord(prompt, "jog"))
                return "a person jogs forward";
            if (ContainsWord(prompt, "shuffle"))
                return "a person shuffles forward";
            if (ContainsWord(prompt, "crawl"))
                return "a person crawls forward";
            if (ContainsWord(prompt, "walk"))
                return "a person walks forward";
            return "a person moves forward";
        }

        if (type == MotionCompositionSegmentKind.Interaction)
        {
            if (ContainsAnyTerm(prompt, "sit", "sit down", "settle into"))
                return "a person sits down";
            if (ContainsAnyTerm(prompt, "stand up", "rise"))
                return "a person stands up";
            return "a person interacts with an object";
        }

        return "a person stands still";
    }

    private static string NormalizePlannerAnchorName(string value)
    {
        var normalized = NormalizeWhitespace(value);
        if (string.IsNullOrWhiteSpace(normalized))
            return null;

        return normalized.ToUpperInvariant() switch
        {
            "NONE" => null,
            "NULL" => null,
            "NIL" => null,
            "N/A" => null,
            "NA" => null,
            "UNSET" => null,
            "NO ANCHOR" => null,
            _ => normalized,
        };
    }

    private static bool ContainsWord(string text, string word)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(word))
            return false;

        return Regex.IsMatch(
            text,
            $@"\b{Regex.Escape(word)}\w*\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string NormalizeWhitespace(string value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.Trim(), @"\s+", " ", RegexOptions.CultureInvariant);
    }

    private static MotionCompositionTransition MapTransition(MotionCompositionTransitionWire wireTransition)
    {
        return new MotionCompositionTransition
        {
            afterSegmentId = wireTransition.afterSegmentId,
            prompt = string.IsNullOrWhiteSpace(wireTransition.prompt) ? "transition" : wireTransition.prompt.Trim(),
            durationHintSeconds = Mathf.Clamp(wireTransition.durationHintSeconds <= 0f ? 0.6f : wireTransition.durationHintSeconds, 0f, 1.5f),
        };
    }

    private static MotionCompositionCreatedAnchor MapCreatedAnchor(MotionCompositionCreatedAnchorWire wire)
    {
        if (wire == null || string.IsNullOrWhiteSpace(wire.name))
            return null;

        var position = wire.position != null && wire.position.Length >= 3
            ? new Vector3(wire.position[0], wire.position[1], wire.position[2])
            : Vector3.zero;

        var approach = wire.approachDirection != null && wire.approachDirection.Length >= 3
            ? new Vector3(wire.approachDirection[0], wire.approachDirection[1], wire.approachDirection[2])
            : Vector3.forward;

        if (approach.sqrMagnitude < 0.0001f)
            approach = Vector3.forward;

        return new MotionCompositionCreatedAnchor
        {
            name = wire.name.Trim(),
            position = position,
            approachDirection = approach.normalized,
        };
    }

    private static MotionCompositionSegmentKind MapSegmentType(string value)
    {
        return (value ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "INTERACTION" => MotionCompositionSegmentKind.Interaction,
            "IDLE" => MotionCompositionSegmentKind.Idle,
            _ => MotionCompositionSegmentKind.Locomotion,
        };
    }

    private static string ExtractJsonObject(string content)
    {
        var trimmed = StripMarkdownCodeFences(content).Trim();
        if (TryExtractBalancedJsonObject(trimmed, out var json))
            return json;

        return trimmed;
    }

    private static int[] ResolveMaxTokenBudgets(bool isLocalPlanner)
    {
        return isLocalPlanner
            ? LocalPlannerMaxTokenBudgets
            : RemotePlannerMaxTokenBudgets;
    }

    private static bool CanRetryTruncatedPlan(
        bool isLocalPlanner,
        int attemptIndex,
        int attemptCount,
        string finishReason,
        string content)
    {
        return isLocalPlanner
            && attemptIndex < attemptCount - 1
            && IsLikelyTruncatedPlanResponse(finishReason, content);
    }

    private static string BuildTruncatedPlanRetryMessage(int maxTokens)
    {
        return $"Local planner response was cut off at the {maxTokens}-token limit. Retrying with a larger output budget...";
    }

    private static string BuildLocalPlannerWaitMessage(int attemptNumber, int attemptCount, int maxTokens)
    {
        return $"Waiting for local planner response... attempt {attemptNumber}/{attemptCount} (up to {maxTokens} output tokens).";
    }

    private static string BuildLocalPlannerStillWaitingMessage(int attemptNumber, int attemptCount, int maxTokens, TimeSpan elapsed)
    {
        var elapsedSeconds = Math.Max(1, (int)Math.Round(elapsed.TotalSeconds));
        return $"Still waiting for local planner response... attempt {attemptNumber}/{attemptCount}, {elapsedSeconds}s elapsed (up to {maxTokens} output tokens).";
    }

    private static bool IsLikelyTruncatedPlanResponse(string finishReason, string content)
    {
        if (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
            return true;

        var trimmed = StripMarkdownCodeFences(content).Trim();
        if (trimmed.IndexOf('{') < 0)
            return false;

        return !TryExtractBalancedJsonObject(trimmed, out _);
    }

    private static string StripMarkdownCodeFences(string content)
    {
        var trimmed = (content ?? string.Empty).Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0)
            return trimmed;

        var withoutHeader = trimmed.Substring(firstNewline + 1);
        var lastFence = withoutHeader.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0
            ? withoutHeader.Substring(0, lastFence)
            : withoutHeader;
    }

    private static bool TryExtractBalancedJsonObject(string content, out string json)
    {
        json = null;
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var startIndex = content.IndexOf('{');
        if (startIndex < 0)
            return false;

        var depth = 0;
        var inString = false;
        var isEscaped = false;

        for (var index = startIndex; index < content.Length; index++)
        {
            var ch = content[index];
            if (isEscaped)
            {
                isEscaped = false;
                continue;
            }

            if (inString)
            {
                if (ch == '\\')
                {
                    isEscaped = true;
                    continue;
                }

                if (ch == '"')
                    inString = false;

                continue;
            }

            if (ch == '"')
            {
                inString = true;
                continue;
            }

            if (ch == '{')
            {
                depth++;
                continue;
            }

            if (ch != '}')
                continue;

            depth--;
            if (depth == 0)
            {
                json = content.Substring(startIndex, index - startIndex + 1);
                return true;
            }

            if (depth < 0)
                return false;
        }

        return false;
    }

    private static string NormalizePlanJsonKeys(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return json;

        var normalized = json;
        normalized = ReplaceJsonKey(normalized, "sequence_summary", "sequenceSummary");
        normalized = ReplaceJsonKey(normalized, "style_context", "styleContext");
        normalized = ReplaceJsonKey(normalized, "duration_hint_s", "durationHintSeconds");
        normalized = ReplaceJsonKey(normalized, "duration_hint_seconds", "durationHintSeconds");
        normalized = ReplaceJsonKey(normalized, "after_segment_id", "afterSegmentId");
        normalized = ReplaceJsonKey(normalized, "anchor_start", "anchorStart");
        normalized = ReplaceJsonKey(normalized, "anchor_end", "anchorEnd");
        normalized = ReplaceJsonKey(normalized, "anchor_stay", "anchorStay");
        normalized = ReplaceJsonKey(normalized, "motion_model", "model");
        normalized = ReplaceJsonKey(normalized, "model_name", "model");
        normalized = ReplaceJsonKey(normalized, "backend", "model");
        normalized = ReplaceJsonKey(normalized, "generator", "model");
        normalized = ReplaceJsonKey(normalized, "created_anchors", "createdAnchors");
        normalized = ReplaceJsonKey(normalized, "approach_direction", "approachDirection");
        return normalized;
    }

    private static string ReplaceJsonKey(string json, string fromKey, string toKey)
    {
        return Regex.Replace(
            json,
            $"\"{Regex.Escape(fromKey)}\"\\s*:",
            $"\"{toKey}\":",
            RegexOptions.CultureInvariant);
    }
}
#endif