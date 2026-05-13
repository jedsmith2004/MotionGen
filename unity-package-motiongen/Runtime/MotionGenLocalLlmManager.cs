#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
namespace MotionGen;


public static class MotionGenLocalLlmManager
{
    private const string DefaultRepo = "ggml-org/gemma-4-E2B-it-GGUF";
    private const string DefaultAlias = "motiongen-gemma-local";
    private const int DefaultPort = 8080;
    private const int DefaultContextSize = 8192;
    private const int DefaultGpuLayerCount = 999;
    private const int DefaultPromptCacheReuseTokens = 256;
    private const int DefaultPromptCacheRamMiB = 8192;
    private const string PlannerManifestRelativePath = "packaging/local_llm_manifest.json";
    private const string PlannerModelId = "gemma_4_e2b_local_planner";
    private const string ManagedRuntimeRelativePath = "tools/local-llm/runtime/llama-server.exe";
    private const string ManagedModelsDirectoryRelativePath = "tools/local-llm/models";
    private const string ManagedModelRelativePath = "tools/local-llm/models/gemma-4-E2B-it-Q4_K_M.gguf";
    private const string CudaBackendLibraryName = "ggml-cuda.dll";

    private static readonly string[] ManagedModelFileNamePriority =
    {
        "gemma-4-E2B-it-Q4_K_M.gguf",
        "gemma-4-e2b-it-Q4_K_M.gguf",
        "gemma-4-E2B-it-Q5_K_M.gguf",
        "gemma-4-e2b-it-Q5_K_M.gguf",
        "gemma-4-E2B-it-IQ4_NL.gguf",
        "gemma-4-e2b-it-IQ4_NL.gguf",
        "gemma-4-E2B-it-IQ4_XS.gguf",
        "gemma-4-e2b-it-IQ4_XS.gguf",
        "gemma-4-E2B-it-Q6_K.gguf",
        "gemma-4-e2b-it-Q6_K.gguf",
        "gemma-4-E2B-it-Q8_0.gguf",
        "gemma-4-e2b-it-Q8_0.gguf",
    };

    private static Process _plannerProcess;
    private static string _lastPlannerLogLine;
    private static Task _backgroundPreloadTask;
    private static string _backgroundPreloadStatus;
    private static bool _hasCompletedChatWarmup;

    [Serializable]
    private sealed class LocalPlannerHealthResponse
    {
        public string status;
    }

    [Serializable]
    private sealed class LocalPlannerErrorEnvelope
    {
        public LocalPlannerError error;
    }

    [Serializable]
    private sealed class LocalPlannerError
    {
        public int code;
        public string message;
        public string type;
    }

    [Serializable]
    private sealed class LocalPlannerModelsResponse
    {
        public LocalPlannerModelInfo[] data;
    }

    [Serializable]
    private sealed class LocalPlannerModelInfo
    {
        public string id;
    }

    public static string LastPlannerLogLine => _lastPlannerLogLine;

    public static string BackgroundPreloadStatus => _backgroundPreloadStatus;

    public static bool IsPlannerProcessRunning => _plannerProcess != null && !_plannerProcess.HasExited;

    public static bool IsBackgroundPreloadInProgress => _backgroundPreloadTask != null && !_backgroundPreloadTask.IsCompleted;

    public static bool HasCompletedChatWarmup => _hasCompletedChatWarmup;

    public static string GetDefaultRepo()
    {
        return DefaultRepo;
    }

    public static string GetDefaultAlias()
    {
        return DefaultAlias;
    }

    public static int GetDefaultPort()
    {
        return DefaultPort;
    }

    public static int GetDefaultContextSize()
    {
        return DefaultContextSize;
    }

    public static string GetPlannerRuntimeModelId()
    {
        return PlannerModelId;
    }

    public static string ResolvePlannerManifestPath(MotionGenEditorSettings settings)
    {
        return BuildBackendRelativePath(settings, PlannerManifestRelativePath);
    }

    public static async Task<(bool ok, MotionGenModelStatusItem model, string message)> QueryLocalPlannerRuntimeStatusAsync(MotionGenEditorSettings settings)
    {
        var result = await MotionGenLocalBackendManager.QueryManifestStatusAsync(settings, ResolvePlannerManifestPath(settings));
        if (!result.ok)
            return (false, null, result.message);

        var model = result.snapshot?.models != null
            ? Array.Find(result.snapshot.models, entry => entry != null && string.Equals(entry.id, PlannerModelId, StringComparison.OrdinalIgnoreCase))
            : null;

        if (model == null)
            return (false, null, "Local planner manifest did not define the expected runtime package.");

        return (true, model, result.message);
    }

    public static async Task<(bool ok, string message)> InstallLocalPlannerRuntimeAsync(MotionGenEditorSettings settings, Action<string> onOutput)
    {
        StopLocalPlannerProcess();
        return await MotionGenLocalBackendManager.InstallManifestModelAsync(
            settings,
            ResolvePlannerManifestPath(settings),
            PlannerModelId,
            onOutput);
    }

    public static async Task<(bool ok, string message)> UninstallLocalPlannerRuntimeAsync(MotionGenEditorSettings settings, Action<string> onOutput)
    {
        StopLocalPlannerProcess();
        return await MotionGenLocalBackendManager.UninstallManifestModelAsync(
            settings,
            ResolvePlannerManifestPath(settings),
            PlannerModelId,
            onOutput);
    }

    public static bool IsLocalPlannerRuntimeInstalled(MotionGenEditorSettings settings)
    {
        return File.Exists(ResolveManagedLlamaServerExecutable(settings))
            && File.Exists(ResolveManagedModelPath(settings));
    }

    public static string GetDetectedLlamaServerExecutable()
    {
        var unityProjectRoot = MotionGenLocalBackendManager.GetUnityProjectRoot();
        var repoRoot = Path.GetFullPath(Path.Combine(unityProjectRoot, ".."));
        var repoParent = Path.GetFullPath(Path.Combine(repoRoot, ".."));

        var searchRoots = new[]
        {
            unityProjectRoot,
            repoRoot,
            repoParent,
        };

        var relativeCandidates = new[]
        {
            "llama-server.exe",
            Path.Combine("bin", "llama-server.exe"),
            Path.Combine("llama.cpp", "llama-server.exe"),
            Path.Combine("llama.cpp", "bin", "llama-server.exe"),
            Path.Combine("llama.cpp", "build", "bin", "llama-server.exe"),
            Path.Combine("llama.cpp", "build", "bin", "Release", "llama-server.exe"),
            Path.Combine("llama.cpp", "build", "bin", "RelWithDebInfo", "llama-server.exe"),
            Path.Combine("tools", "llama.cpp", "llama-server.exe"),
            Path.Combine("tools", "llama.cpp", "bin", "llama-server.exe"),
            Path.Combine("tools", "llama.cpp", "build", "bin", "llama-server.exe"),
            Path.Combine("tools", "llama.cpp", "build", "bin", "Release", "llama-server.exe"),
            Path.Combine("motion-backend", "tools", "local-llm", "runtime", "llama-server.exe"),
            Path.Combine("vendor", "llama.cpp", "llama-server.exe"),
            Path.Combine("vendor", "llama.cpp", "build", "bin", "llama-server.exe"),
            Path.Combine("vendor", "llama.cpp", "build", "bin", "Release", "llama-server.exe"),
        };

        foreach (var root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            foreach (var relativeCandidate in relativeCandidates)
            {
                var candidate = Path.GetFullPath(Path.Combine(root, relativeCandidate));
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return string.Empty;
    }

    public static string ResolveLlamaServerExecutable(MotionGenEditorSettings settings)
    {
        var explicitPath = (settings?.localLlmExecutablePath ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        var managedPath = ResolveManagedLlamaServerExecutable(settings);
        if (File.Exists(managedPath))
            return managedPath;

        return GetDetectedLlamaServerExecutable();
    }

    public static string BuildPlannerBaseUrl(MotionGenEditorSettings settings)
    {
        var port = settings != null ? Mathf.Clamp(settings.localLlmPort <= 0 ? DefaultPort : settings.localLlmPort, 1, 65535) : DefaultPort;
        return $"http://127.0.0.1:{port}/v1";
    }

    public static string BuildPlannerHealthUrl(MotionGenEditorSettings settings)
    {
        return BuildPlannerBaseUrl(settings).TrimEnd('/') + "/health";
    }

    public static string BuildPlannerModelsUrl(MotionGenEditorSettings settings)
    {
        return BuildPlannerBaseUrl(settings).TrimEnd('/') + "/models";
    }

    public static string ResolvePlannerModelName(MotionGenEditorSettings settings)
    {
        var alias = (settings?.localLlmModelAlias ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(alias) ? DefaultAlias : alias;
    }

    public static bool IsLocalPlannerEndpoint(string endpoint, MotionGenEditorSettings settings)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return false;

        var normalizedEndpoint = NormalizeUrl(endpoint);
        var normalizedLocalBase = NormalizeUrl(BuildPlannerBaseUrl(settings));
        if (string.Equals(normalizedEndpoint, normalizedLocalBase, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(normalizedEndpoint, normalizedLocalBase + "/chat/completions", StringComparison.OrdinalIgnoreCase))
            return true;

        return normalizedEndpoint.StartsWith(normalizedLocalBase + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static void ApplyLocalPlannerSettings(MotionGenEditorSettings settings)
    {
        if (settings == null)
            return;

        settings.localLlmPort = Mathf.Clamp(settings.localLlmPort <= 0 ? DefaultPort : settings.localLlmPort, 1, 65535);
        settings.localLlmContextSize = Mathf.Max(2048, settings.localLlmContextSize <= 0 ? DefaultContextSize : settings.localLlmContextSize);
        if (string.IsNullOrWhiteSpace(settings.localLlmHfRepo))
            settings.localLlmHfRepo = DefaultRepo;
        if (string.IsNullOrWhiteSpace(settings.localLlmModelAlias))
            settings.localLlmModelAlias = DefaultAlias;

        settings.llmEndpoint = BuildPlannerBaseUrl(settings);
        settings.llmModelName = ResolvePlannerModelName(settings);
    }

    public static async Task<(bool ok, string message)> PingLocalPlannerAsync(MotionGenEditorSettings settings, double timeoutSeconds = 5)
    {
        var safeTimeoutSeconds = Math.Max(0.5, timeoutSeconds);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(safeTimeoutSeconds) };

        try
        {
            using var response = await client.GetAsync(BuildPlannerHealthUrl(settings));
            var responseText = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode)
            {
                var modelDescription = await TryDescribeLoadedModelAsync(client, settings);
                return (true, string.IsNullOrWhiteSpace(modelDescription)
                    ? "Local planner is ready."
                    : $"Local planner is ready ({modelDescription}).");
            }

            if ((int)response.StatusCode == 503)
            {
                var loadingMessage = TryExtractApiErrorMessage(responseText);
                return (false, string.IsNullOrWhiteSpace(loadingMessage)
                    ? "Local planner is still loading."
                    : $"Local planner is still loading: {loadingMessage}");
            }

            return (false, $"Local planner health check failed: {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        catch (Exception ex)
        {
            return (false, $"Local planner is not reachable: {ex.Message}");
        }
    }

    public static async Task<(bool ok, string message)> StartLocalPlannerAndWaitForHealthAsync(MotionGenEditorSettings settings)
    {
        if (Application.platform != RuntimePlatform.WindowsEditor)
            return (false, "Local llama.cpp startup is currently Windows-only.");

        ApplyLocalPlannerSettings(settings);

        var executablePath = ResolveLlamaServerExecutable(settings);
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return (false, "Local planner runtime is not installed. Open Settings and install Gemma 4 E2B.");

        if (!IsPlannerProcessRunning)
        {
            var startResult = StartLocalPlannerProcess(settings, executablePath);
            if (!startResult.ok)
                return startResult;
        }

        var timeoutAt = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < timeoutAt)
        {
            if (_plannerProcess != null && _plannerProcess.HasExited)
            {
                var exitCode = _plannerProcess.ExitCode;
                return (false, string.IsNullOrWhiteSpace(_lastPlannerLogLine)
                    ? $"Local planner exited before becoming ready (exit code {exitCode})."
                    : $"Local planner exited before becoming ready: {_lastPlannerLogLine}");
            }

            var ping = await PingLocalPlannerAsync(settings);
            if (ping.ok)
                return (true, ping.message);

            await Task.Delay(1500);
        }

        return (false, "Timed out waiting for the local planner to finish loading the model.");
    }

    public static void RequestBackgroundPreload(MotionGenEditorSettings settings, Action<string> onStatus = null)
    {
        if (!ShouldBackgroundPreload(settings))
            return;

        if (_backgroundPreloadTask != null && !_backgroundPreloadTask.IsCompleted)
        {
            onStatus?.Invoke(_backgroundPreloadStatus);
            return;
        }

        ApplyLocalPlannerSettings(settings);
        _backgroundPreloadTask = PreloadLocalPlannerInBackgroundAsync(settings, onStatus);
    }

    public static (bool ok, string message) StopLocalPlannerProcess()
    {
        if (_plannerProcess == null)
            return (true, "Local planner is not running.");

        try
        {
            if (!_plannerProcess.HasExited)
                _plannerProcess.Kill();

            _plannerProcess.Dispose();
            _plannerProcess = null;
            _hasCompletedChatWarmup = false;
            _lastPlannerLogLine = "Local planner stopped.";
            return (true, "Stopped local planner.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to stop local planner: {ex.Message}");
        }
    }

    private static (bool ok, string message) StartLocalPlannerProcess(MotionGenEditorSettings settings, string executablePath)
    {
        var args = BuildLaunchArguments(settings, executablePath);
        var workingDirectory = Path.GetDirectoryName(executablePath) ?? MotionGenLocalBackendManager.GetUnityProjectRoot();

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = args,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            _hasCompletedChatWarmup = false;
            _plannerProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _plannerProcess.OutputDataReceived += (_, eventArgs) => CapturePlannerLog(eventArgs.Data);
            _plannerProcess.ErrorDataReceived += (_, eventArgs) => CapturePlannerLog(eventArgs.Data);
            _plannerProcess.Exited += (_, __) => CapturePlannerLog("Local planner process exited.");

            _plannerProcess.Start();
            _plannerProcess.BeginOutputReadLine();
            _plannerProcess.BeginErrorReadLine();
            _lastPlannerLogLine = "Starting local planner process...";
            return (true, "Starting local planner process...");
        }
        catch (Exception ex)
        {
            _plannerProcess = null;
            return (false, $"Failed to start local planner: {ex.Message}");
        }
    }

    private static bool ShouldBackgroundPreload(MotionGenEditorSettings settings)
    {
        return settings != null
            && Application.platform == RuntimePlatform.WindowsEditor
            && settings.localLlmEnabled
            && settings.localLlmAutoStart
            && IsLocalPlannerRuntimeInstalled(settings);
    }

    private static async Task PreloadLocalPlannerInBackgroundAsync(MotionGenEditorSettings settings, Action<string> onStatus)
    {
        try
        {
            var startingMessage = IsPlannerProcessRunning
                ? "Checking local planner readiness in the background..."
                : "Preloading local planner in the background...";
            _backgroundPreloadStatus = startingMessage;
            CapturePlannerLog(startingMessage);
            onStatus?.Invoke(startingMessage);

            var pingResult = await PingLocalPlannerAsync(settings);
            if (!pingResult.ok)
            {
                var preloadResult = await StartLocalPlannerAndWaitForHealthAsync(settings);
                _backgroundPreloadStatus = preloadResult.message;
                if (!string.IsNullOrWhiteSpace(preloadResult.message))
                    CapturePlannerLog(preloadResult.message);
                onStatus?.Invoke(preloadResult.message);

                if (!preloadResult.ok)
                {
                    UnityEngine.Debug.LogWarning($"[MotionGen] Background local planner preload failed: {preloadResult.message}");
                    return;
                }

                pingResult = preloadResult;
            }

            if (_hasCompletedChatWarmup)
            {
                var readyMessage = string.IsNullOrWhiteSpace(pingResult.message)
                    ? "Local planner ready and chat-warmed."
                    : pingResult.message;
                _backgroundPreloadStatus = readyMessage;
                CapturePlannerLog(readyMessage);
                onStatus?.Invoke(readyMessage);
                return;
            }

            const string warmupStartingMessage = "Local planner ready. Warming the chat path in the background...";
            _backgroundPreloadStatus = warmupStartingMessage;
            CapturePlannerLog(warmupStartingMessage);
            onStatus?.Invoke(warmupStartingMessage);

            var warmupResult = await MotionGenLLMDecomposer.WarmupLocalPlannerAsync(settings);
            _hasCompletedChatWarmup = warmupResult.ok;
            _backgroundPreloadStatus = warmupResult.message;
            if (!string.IsNullOrWhiteSpace(warmupResult.message))
                CapturePlannerLog(warmupResult.message);
            onStatus?.Invoke(warmupResult.message);

            if (!warmupResult.ok)
                UnityEngine.Debug.LogWarning($"[MotionGen] Background local planner chat warm-up failed: {warmupResult.message}");
        }
        catch (Exception ex)
        {
            var failureMessage = $"Background local planner preload failed: {ex.Message}";
            _backgroundPreloadStatus = failureMessage;
            CapturePlannerLog(failureMessage);
            onStatus?.Invoke(failureMessage);
            UnityEngine.Debug.LogWarning($"[MotionGen] {failureMessage}");
        }
    }

    private static string BuildLaunchArguments(MotionGenEditorSettings settings, string executablePath)
    {
        var alias = ResolvePlannerModelName(settings);
        var port = Mathf.Clamp(settings.localLlmPort <= 0 ? DefaultPort : settings.localLlmPort, 1, 65535);
        var contextSize = Mathf.Max(2048, settings.localLlmContextSize <= 0 ? DefaultContextSize : settings.localLlmContextSize);
        var modelPath = ResolveManagedModelPath(settings);

        var args = new StringBuilder();
        if (File.Exists(modelPath))
        {
            args.Append("-m ").Append(Quote(modelPath));
        }
        else
        {
            var repo = string.IsNullOrWhiteSpace(settings.localLlmHfRepo) ? DefaultRepo : settings.localLlmHfRepo.Trim();
            args.Append("--hf-repo ").Append(Quote(repo));

            if (!string.IsNullOrWhiteSpace(settings.localLlmHfToken))
                args.Append(" --hf-token ").Append(Quote(settings.localLlmHfToken.Trim()));
        }

        args.Append(" --alias ").Append(Quote(alias));
        args.Append(" --ctx-size ").Append(contextSize);
        args.Append(" --parallel 1");
        args.Append(" --host 127.0.0.1");
        args.Append(" --port ").Append(port);
        args.Append(" --no-webui");
        args.Append(" --jinja");
        args.Append(" --reasoning off");
        args.Append(" --reasoning-budget 0");
        args.Append(" --cache-prompt");
        args.Append(" --cache-reuse ").Append(DefaultPromptCacheReuseTokens);
        args.Append(" --cache-ram ").Append(DefaultPromptCacheRamMiB);

        if (ShouldEnableCudaOffload(executablePath))
        {
            args.Append(" --n-gpu-layers ").Append(DefaultGpuLayerCount);
            args.Append(" --flash-attn auto");
        }

        if (settings.localLlmUseApiKey && !string.IsNullOrWhiteSpace(settings.localLlmApiKey))
            args.Append(" --api-key ").Append(Quote(settings.localLlmApiKey.Trim()));

        return args.ToString();
    }

    private static bool ShouldEnableCudaOffload(string executablePath)
    {
        if (Application.platform != RuntimePlatform.WindowsEditor)
            return false;

        var runtimeDirectory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
            return false;

        return File.Exists(Path.Combine(runtimeDirectory, CudaBackendLibraryName));
    }

    private static void CapturePlannerLog(string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
            _lastPlannerLogLine = line;
    }

    private static async Task<string> TryDescribeLoadedModelAsync(HttpClient client, MotionGenEditorSettings settings)
    {
        try
        {
            using var response = await client.GetAsync(BuildPlannerModelsUrl(settings));
            if (!response.IsSuccessStatusCode)
                return string.Empty;

            var responseText = await response.Content.ReadAsStringAsync();
            var models = JsonUtility.FromJson<LocalPlannerModelsResponse>(responseText);
            var loadedModel = models?.data != null
                ? Array.Find(models.data, entry => entry != null && !string.IsNullOrWhiteSpace(entry.id))
                : null;
            return loadedModel?.id ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string TryExtractApiErrorMessage(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
            return string.Empty;

        try
        {
            var errorEnvelope = JsonUtility.FromJson<LocalPlannerErrorEnvelope>(responseText);
            if (errorEnvelope?.error != null && !string.IsNullOrWhiteSpace(errorEnvelope.error.message))
                return errorEnvelope.error.message;

            var health = JsonUtility.FromJson<LocalPlannerHealthResponse>(responseText);
            return health?.status ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string NormalizeUrl(string url)
    {
        return string.IsNullOrWhiteSpace(url)
            ? string.Empty
            : url.Trim().TrimEnd('/');
    }

    private static string ResolveManagedLlamaServerExecutable(MotionGenEditorSettings settings)
    {
        return BuildBackendRelativePath(settings, ManagedRuntimeRelativePath);
    }

    private static string ResolveManagedModelPath(MotionGenEditorSettings settings)
    {
        var preferredPath = BuildBackendRelativePath(settings, ManagedModelRelativePath);
        if (File.Exists(preferredPath))
            return preferredPath;

        var modelsDirectory = BuildBackendRelativePath(settings, ManagedModelsDirectoryRelativePath);
        if (!Directory.Exists(modelsDirectory))
            return preferredPath;

        foreach (var fileName in ManagedModelFileNamePriority)
        {
            var candidate = Path.Combine(modelsDirectory, fileName);
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (var candidate in Directory.GetFiles(modelsDirectory, "*.gguf"))
        {
            var fileName = Path.GetFileName(candidate);
            if (string.IsNullOrWhiteSpace(fileName)
                || fileName.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
                || fileName.IndexOf("gemma-4", StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            return candidate;
        }

        return preferredPath;
    }

    private static string BuildBackendRelativePath(MotionGenEditorSettings settings, string relativePath)
    {
        return Path.GetFullPath(Path.Combine(
            MotionGenLocalBackendManager.ResolveBackendRoot(settings),
            (relativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string Quote(string value)
    {
        return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
    }
}
#endif