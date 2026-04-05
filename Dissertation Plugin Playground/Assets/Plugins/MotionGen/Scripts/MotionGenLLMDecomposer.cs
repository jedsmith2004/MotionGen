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

public static class MotionGenLLMDecomposer
{
    private const string PromptAssetPath = "Assets/MotionGen/Editor/MotionGenCompositionPlannerPrompt.txt";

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

    public static async Task<(bool ok, MotionCompositionPlan plan, string error)> TryDecomposeAsync(
        string prompt,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        MotionGenEditorSettings settings,
        MotionGenModelStatusSnapshot modelStatus = null)
    {
        if (settings == null)
            return (false, null, "MotionGen settings are unavailable.");

        if (string.IsNullOrWhiteSpace(prompt))
            return (false, null, "Enter a composition prompt first.");

        if (string.IsNullOrWhiteSpace(settings.llmEndpoint))
            return (false, null, "No LLM endpoint is configured. Use manual composition mode or add an endpoint in Settings.");

        var endpoint = ResolveChatCompletionsEndpoint(settings.llmEndpoint);
        var availableModels = ResolveAvailableModels(settings, modelStatus);
        var systemPrompt = BuildSystemPrompt(anchors, settings, availableModels);
        var request = new ChatCompletionsRequest
        {
            model = string.IsNullOrWhiteSpace(settings.llmModelName) ? "gpt-4o-mini" : settings.llmModelName.Trim(),
            temperature = 0.2f,
            response_format = new ChatResponseFormat { type = "json_object" },
            messages = new[]
            {
                new ChatMessage { role = "system", content = systemPrompt },
                new ChatMessage { role = "user", content = BuildUserPrompt(prompt, anchors) }
            }
        };

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        if (!string.IsNullOrWhiteSpace(settings.llmApiKey))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.llmApiKey.Trim());

        var body = JsonUtility.ToJson(request);
        using var payload = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(endpoint, payload);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            return (false, null, $"LLM request failed: {(int)response.StatusCode} {response.ReasonPhrase}\n{responseText}");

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

        var content = completion?.choices?.FirstOrDefault()?.message?.content;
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
            return (false, null, $"Could not parse the LLM plan JSON: {ex.Message}\n{json}");
        }

        if (wirePlan?.segments == null || wirePlan.segments.Length == 0)
            return (false, null, "The LLM did not return any composition segments.");

        var plan = new MotionCompositionPlan
        {
            sequenceSummary = wirePlan.sequenceSummary ?? string.Empty,
            styleContext = wirePlan.styleContext ?? string.Empty,
            segments = wirePlan.segments.Select(segment => MapSegment(segment, settings.model, availableModels)).ToList(),
            transitions = wirePlan.transitions != null
                ? wirePlan.transitions.Select(MapTransition).ToList()
                : new List<MotionCompositionTransition>()
        };

        NormalizePlanPrompts(plan, anchors);
        MotionCompositionPlanUtility.EnsureIds(plan);
        return (true, plan, null);
    }

    private static string ResolveChatCompletionsEndpoint(string endpoint)
    {
        var normalized = endpoint.Trim().TrimEnd('/');
        return normalized.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : normalized + "/chat/completions";
    }

    private static string BuildSystemPrompt(
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        MotionGenEditorSettings settings,
        IReadOnlyList<MotionModel> availableModels)
    {
        var promptAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(PromptAssetPath);
        var template = promptAsset != null && !string.IsNullOrWhiteSpace(promptAsset.text)
            ? promptAsset.text
            : "You are a motion sequence planner. Output only valid JSON.";
        var allowedModelsText = string.Join(", ", availableModels.Select(GetPlannerModelToken));
        return template
            .Replace("{anchor_dict}", BuildAnchorDictionaryText(anchors))
            .Replace("{model_guidance}", BuildModelGuidanceText(availableModels))
            .Replace("{available_models}", allowedModelsText)
            .Replace("{default_model}", GetPlannerModelToken(settings != null ? settings.model : MotionModel.T2MGpt));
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

        foreach (MotionModel model in Enum.GetValues(typeof(MotionModel)))
        {
            if (seen.Add(model))
                resolved.Add(model);
        }

        if (settings != null && seen.Add(settings.model))
            resolved.Insert(0, settings.model);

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

        foreach (var model in models)
        {
            switch (model)
            {
                case MotionModel.T2MGpt:
                    builder.AppendLine("- T2M_GPT: use for straightforward atomic whole-body motion and simple locomotion such as walking, running, jogging, marching, or direct travel beats with one clear verb.");
                    break;
                case MotionModel.Momask:
                    builder.AppendLine("- MOMASK: use for punchy, high-energy, contact-rich, or interaction-heavy motions such as grabbing, opening, throwing, rolling, crouching, dancing, jumping, kicking, or other sharp action beats.");
                    break;
                case MotionModel.Mdm:
                    builder.AppendLine("- MDM: use for smooth natural continuity such as idles, waiting, settling, recovery, cautious motion, turning-in-place, bridge segments, or motions that should feel like in-betweening.");
                    break;
            }
        }

        builder.AppendLine("Choose the best model for each segment independently. Mixing models inside one plan is valid and often preferred.");
        builder.AppendLine("If uncertain: simple locomotion -> T2M_GPT, sharp interaction/action -> MOMASK, smooth idle/bridge/settle -> MDM.");
        return builder.ToString().TrimEnd();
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
        var segmentType = MapSegmentType(wireSegment?.type);
        return new MotionCompositionSegment
        {
            id = wireSegment?.id ?? 0,
            type = segmentType,
            model = ResolveSegmentModel(wireSegment, segmentType, defaultModel, availableModels),
            prompt = wireSegment?.prompt ?? string.Empty,
            durationHintSeconds = Mathf.Clamp(wireSegment == null || wireSegment.durationHintSeconds <= 0f ? 2.0f : wireSegment.durationHintSeconds, 0.25f, 8.0f),
            anchorStart = string.IsNullOrWhiteSpace(wireSegment?.anchorStart) ? null : wireSegment.anchorStart.Trim(),
            anchorEnd = string.IsNullOrWhiteSpace(wireSegment?.anchorEnd) ? null : wireSegment.anchorEnd.Trim(),
            anchorStay = string.IsNullOrWhiteSpace(wireSegment?.anchorStay) ? null : wireSegment.anchorStay.Trim(),
        };
    }

    private static MotionModel ResolveSegmentModel(
        MotionCompositionSegmentWire wireSegment,
        MotionCompositionSegmentKind segmentType,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        if (wireSegment != null && TryParseMotionModel(wireSegment.model, out var explicitModel))
            return ConstrainToAvailableModels(explicitModel, defaultModel, availableModels);

        var inferredModel = InferSegmentModel(segmentType, wireSegment?.prompt, defaultModel);
        return ConstrainToAvailableModels(inferredModel, defaultModel, availableModels);
    }

    private static MotionModel InferSegmentModel(
        MotionCompositionSegmentKind segmentType,
        string prompt,
        MotionModel defaultModel)
    {
        var normalizedPrompt = NormalizeWhitespace(prompt);

        if (ContainsAnyTerm(normalizedPrompt, "idle", "pause", "wait", "hold", "stand still", "look around", "breathe", "settle", "recover", "transition", "ease", "gently", "carefully", "cautiously", "turn in place", "pivot"))
            return MotionModel.Mdm;

        if (ContainsAnyTerm(normalizedPrompt, "grab", "pick up", "place", "open", "close", "push", "pull", "throw", "catch", "roll", "jump", "kick", "punch", "dance", "spin", "twirl", "duck", "crouch", "sit", "stand up", "climb", "vault", "slide"))
            return MotionModel.Momask;

        return segmentType switch
        {
            MotionCompositionSegmentKind.Interaction => MotionModel.Momask,
            MotionCompositionSegmentKind.Idle => MotionModel.Mdm,
            MotionCompositionSegmentKind.Locomotion => MotionModel.T2MGpt,
            _ => defaultModel,
        };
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
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        if (availableModels == null || availableModels.Count == 0 || availableModels.Contains(candidate))
            return candidate;

        if (availableModels.Contains(defaultModel))
            return defaultModel;

        return availableModels[0];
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

        if (segment.type == MotionCompositionSegmentKind.Locomotion)
        {
            foreach (var anchorName in CollectRelevantAnchorNames(segment, anchors))
                prompt = RemoveAnchorContext(prompt, anchorName);

            prompt = Regex.Replace(
                prompt,
                @"\b(?:up\s+to|to|toward|towards|through|into|inside(?:\s+of)?|past|around|across|from|near|by|at|onto|over|under)\b\s+(?:the|a|an|my|their)\s+(?:door|gate|table|chair|room|hallway|corridor|opening|entrance|exit|stairs|staircase)\b",
                string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        prompt = NormalizeWhitespace(prompt.Trim(' ', ',', '.', ';', ':', '-'));
        return string.IsNullOrWhiteSpace(prompt)
            ? DefaultPromptForSegment(segment.type, originalPrompt)
            : prompt;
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
            return "a person interacts with an object";

        return "a person pauses briefly";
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
        var trimmed = content.Trim();
        if (trimmed.StartsWith("```") && trimmed.EndsWith("```", StringComparison.Ordinal))
        {
            var firstBrace = trimmed.IndexOf('{');
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
                return trimmed.Substring(firstBrace, lastBrace - firstBrace + 1);
        }

        return trimmed;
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