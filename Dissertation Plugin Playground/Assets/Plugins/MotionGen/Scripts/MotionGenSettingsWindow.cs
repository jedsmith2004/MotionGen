#if UNITY_EDITOR
using System;
using System.IO;
using Motion;
using UnityEditor;
using UnityEngine;

public class MotionGenSettingsWindow : EditorWindow
{
    private MotionGenEditorSettings _settings;
    private string _backendStatus = "Idle";
    private string _installerStatus = "";
    private bool _isBusy;
    private string _busyModelId;
    private Vector2 _modelStatusScroll;
    private MotionGenModelStatusSnapshot _modelStatus;
    private MotionGenModelStatusItem _localPlannerRuntimeModel;

    private static readonly Color InstalledColor = new Color(0.2f, 0.72f, 0.35f);
    private static readonly Color MissingColor = new Color(0.85f, 0.55f, 0.15f);
    private static readonly Color CorruptColor = new Color(0.9f, 0.25f, 0.25f);

    public static void ShowWindow(MotionGenEditorSettings settings)
    {
        var window = GetWindow<MotionGenSettingsWindow>(true, "MotionGen Settings");
        window._settings = settings;
        window.minSize = new Vector2(520f, 600f);
        window.ShowUtility();
        window.KickAutoRefresh();
    }

    private void KickAutoRefresh()
    {
        if (_settings == null || _isBusy)
            return;
        _ = RefreshModelStatusAsync();
    }

    private void OnGUI()
    {
        if (_settings == null)
            return;

        EditorGUILayout.LabelField("Backend Connection", EditorStyles.boldLabel);
        _settings.serverHost = EditorGUILayout.TextField("Host", _settings.serverHost);
        _settings.serverPort = EditorGUILayout.IntField("Port", _settings.serverPort);

        EditorGUILayout.Space();
        DrawLocalBackendSection();

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Generation Defaults", EditorStyles.boldLabel);
        _settings.model = (MotionModel)EditorGUILayout.EnumPopup("Default Model", _settings.model);
        _settings.defaultExportDirectory = EditorGUILayout.TextField("Default Export Path", _settings.defaultExportDirectory);
        _settings.defaultMirrorRootAssetPath = EditorGUILayout.TextField("Mirror Asset Root", _settings.defaultMirrorRootAssetPath);
        _settings.defaultGenerationNamePrefix = EditorGUILayout.TextField("Default Name Prefix", _settings.defaultGenerationNamePrefix);
        _settings.versionCount = Mathf.Max(1, EditorGUILayout.IntField("Default Versions", _settings.versionCount));
        _settings.autoApplyOnGenerate = EditorGUILayout.ToggleLeft("Auto-apply generated clip", _settings.autoApplyOnGenerate);

        EditorGUILayout.HelpBox("Mirror Asset Root must stay under Assets/ so Unity can import and preview generated clips.", MessageType.Info);

        EditorGUILayout.Space();
        DrawQualitySettingsSection();

        EditorGUILayout.Space();
        DrawLocalPlannerSection();

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Composition & LLM", EditorStyles.boldLabel);
        _settings.compositionPrompt = EditorGUILayout.TextField("Last Compose Prompt", _settings.compositionPrompt);
        _settings.llmEndpoint = EditorGUILayout.TextField("LLM Endpoint", _settings.llmEndpoint);
        _settings.llmModelName = EditorGUILayout.TextField("LLM Model", _settings.llmModelName);
        _settings.llmApiKey = EditorGUILayout.PasswordField("LLM API Key", _settings.llmApiKey);
        EditorGUILayout.HelpBox(
            "Use an OpenAI-compatible chat completions endpoint. Leave the endpoint blank to use manual composition mode only.",
            MessageType.Info);

        EditorGUILayout.Space();
        if (GUILayout.Button("Save"))
        {
            _settings.EnsureDefaults();
            _settings.Save();
            MotionGenLocalLlmManager.RequestBackgroundPreload(_settings);
            Close();
        }
    }

    private void DrawQualitySettingsSection()
    {
        var qualitySettings = _settings.qualitySettings ??= new MotionQualitySettings();

        EditorGUILayout.LabelField("Quality Ranking", EditorStyles.boldLabel);
        qualitySettings.enableAutoAnalysis = EditorGUILayout.ToggleLeft(
            "Auto-analyse and rank generated variants",
            qualitySettings.enableAutoAnalysis);
        qualitySettings.contactHeightThreshold = EditorGUILayout.Slider(
            "Contact Height Threshold",
            qualitySettings.contactHeightThreshold,
            0.01f,
            0.15f);
        qualitySettings.groundPenetrationEpsilon = EditorGUILayout.Slider(
            "Ground Penetration Epsilon",
            qualitySettings.groundPenetrationEpsilon,
            -0.05f,
            0f);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Metric Weights", EditorStyles.miniBoldLabel);
        qualitySettings.weightSkating = EditorGUILayout.Slider("Foot Skating", qualitySettings.weightSkating, 0f, 1f);
        qualitySettings.weightJerk = EditorGUILayout.Slider("Motion Jerk", qualitySettings.weightJerk, 0f, 1f);
        qualitySettings.weightDrift = EditorGUILayout.Slider("Root Drift", qualitySettings.weightDrift, 0f, 1f);
        qualitySettings.weightPenetration = EditorGUILayout.Slider("Ground Penetration", qualitySettings.weightPenetration, 0f, 1f);

        EditorGUILayout.HelpBox(
            "Composite scores are normalized within each generated batch, so the ranking is relative to the current session rather than globally comparable.",
            MessageType.None);
    }

    private void DrawLocalPlannerSection()
    {
        EditorGUILayout.LabelField("Local Planner (Gemma 4 E2B)", EditorStyles.boldLabel);
        _settings.localLlmEnabled = EditorGUILayout.ToggleLeft("Use local llama.cpp planner", _settings.localLlmEnabled);
        _settings.localLlmAutoStart = EditorGUILayout.ToggleLeft("Auto-start local planner before decomposition", _settings.localLlmAutoStart);
        if (!string.IsNullOrWhiteSpace(_installerStatus) && _busyModelId == MotionGenLocalLlmManager.GetPlannerRuntimeModelId())
            EditorGUILayout.LabelField(_installerStatus, EditorStyles.wordWrappedLabel);

        if (_localPlannerRuntimeModel == null)
        {
            EditorGUILayout.HelpBox(
                _isBusy
                    ? "Loading local planner runtime status..."
                    : "No local planner runtime information available yet.",
                MessageType.Info);
        }
        else
        {
            DrawLocalPlannerRuntimeCard(_localPlannerRuntimeModel);
        }

        EditorGUILayout.LabelField("Planner Status", MotionGenLocalLlmManager.IsPlannerProcessRunning ? "Running" : "Idle");
        if (!string.IsNullOrWhiteSpace(MotionGenLocalLlmManager.LastPlannerLogLine))
            EditorGUILayout.LabelField("Planner Log", MotionGenLocalLlmManager.LastPlannerLogLine, EditorStyles.wordWrappedMiniLabel);

        EditorGUILayout.HelpBox(
            "Install once, then the planner starts automatically when composition needs it. The runtime uses the official llama.cpp Windows CUDA build and the official ggml-org Gemma 4 E2B GGUF files.",
            MessageType.Info);
    }

    private void DrawLocalBackendSection()
    {
        EditorGUILayout.LabelField("Local Backend (Windows)", EditorStyles.boldLabel);
        _settings.backendRootPath = EditorGUILayout.TextField("Backend Root", _settings.backendRootPath);
        _settings.backendManifestPath = EditorGUILayout.TextField("Manifest Path", _settings.backendManifestPath);
        _settings.backendPythonExecutable = EditorGUILayout.TextField("Python Executable", _settings.backendPythonExecutable);
        _settings.modelDownloadBaseUrl = EditorGUILayout.TextField("Model Base URL (optional)", _settings.modelDownloadBaseUrl);

        EditorGUILayout.HelpBox(
            "Model artifacts are manifest-driven. Set artifact URLs in backend_manifest.json, or provide a base URL for output-path based downloads.",
            MessageType.Info);

        EditorGUILayout.BeginHorizontal();
        using (new EditorGUI.DisabledScope(_isBusy))
        {
            if (GUILayout.Button("Ping Backend"))
                _ = PingBackendAsync();
            if (GUILayout.Button("Start Local Backend"))
                _ = StartBackendAsync();
            if (GUILayout.Button("Stop Local Backend"))
                StopBackend();
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.LabelField("Backend Status", _backendStatus);
        if (!string.IsNullOrWhiteSpace(MotionGenLocalBackendManager.LastBackendLogLine))
            EditorGUILayout.LabelField("Backend Log", MotionGenLocalBackendManager.LastBackendLogLine);

        EditorGUILayout.Space();
        DrawModelManagementSection();
    }

    private void DrawModelManagementSection()
    {
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Model Management", EditorStyles.boldLabel);
        using (new EditorGUI.DisabledScope(_isBusy))
        {
            if (GUILayout.Button("Refresh", GUILayout.Width(70f)))
                _ = RefreshModelStatusAsync();
        }
        EditorGUILayout.EndHorizontal();

        if (!string.IsNullOrWhiteSpace(_installerStatus))
            EditorGUILayout.LabelField(_installerStatus, EditorStyles.wordWrappedLabel);

        if (_modelStatus?.models == null || _modelStatus.models.Length == 0)
        {
            EditorGUILayout.HelpBox(
                _isBusy
                    ? "Loading model status..."
                    : "No model information available. Click Refresh to query status.",
                MessageType.Info);
            return;
        }

        _modelStatusScroll = EditorGUILayout.BeginScrollView(_modelStatusScroll, GUILayout.MinHeight(160f), GUILayout.MaxHeight(400f));
        foreach (var model in _modelStatus.models)
        {
            if (model == null)
                continue;
            DrawModelCard(model);
        }
        EditorGUILayout.EndScrollView();
    }

    private void DrawModelCard(MotionGenModelStatusItem model)
    {
        EditorGUILayout.BeginVertical("box");

        // Header row: name + status badge + action button
        EditorGUILayout.BeginHorizontal();

        var displayName = model.display_name ?? model.id ?? "model";
        EditorGUILayout.LabelField(displayName, EditorStyles.boldLabel, GUILayout.ExpandWidth(true));

        DrawStatusBadge(model.status);

        var isThisModelBusy = _isBusy && _busyModelId == (model.id ?? "");
        using (new EditorGUI.DisabledScope(_isBusy))
        {
            var status = (model.status ?? "unknown").ToLowerInvariant();
            if (status == "installed")
            {
                if (GUILayout.Button("Uninstall", GUILayout.Width(80f)))
                    _ = UninstallModelAsync(model.id);
            }
            else
            {
                if (GUILayout.Button("Install", GUILayout.Width(80f)))
                    _ = InstallModelAsync(model.id);
            }
        }

        EditorGUILayout.EndHorizontal();

        // Progress indicator for active operation
        if (isThisModelBusy && !string.IsNullOrWhiteSpace(_installerStatus))
        {
            EditorGUILayout.LabelField(_installerStatus, EditorStyles.miniLabel);
        }

        // Details (collapsed when installed and nothing to report)
        var hasMissing = model.missing_files != null && model.missing_files.Length > 0;
        var hasCorrupt = model.corrupt_files != null && model.corrupt_files.Length > 0;
        var hasNotes = model.notes != null && model.notes.Length > 0;

        if (!string.IsNullOrWhiteSpace(model.install_root))
            EditorGUILayout.LabelField("Path", model.install_root, EditorStyles.miniLabel);

        if (hasMissing)
        {
            var prev = GUI.color;
            GUI.color = MissingColor;
            EditorGUILayout.LabelField("Missing", string.Join(", ", model.missing_files), EditorStyles.miniLabel);
            GUI.color = prev;
        }

        if (hasCorrupt)
        {
            var prev = GUI.color;
            GUI.color = CorruptColor;
            EditorGUILayout.LabelField("Corrupt", string.Join(", ", model.corrupt_files), EditorStyles.miniLabel);
            GUI.color = prev;
        }

        if (hasNotes)
            EditorGUILayout.LabelField("Notes", string.Join(" | ", model.notes), EditorStyles.miniLabel);

        EditorGUILayout.EndVertical();
    }

    private void DrawLocalPlannerRuntimeCard(MotionGenModelStatusItem model)
    {
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.BeginHorizontal();

        EditorGUILayout.LabelField(model.display_name ?? model.id ?? "local-planner", EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
        DrawStatusBadge(model.status);

        using (new EditorGUI.DisabledScope(_isBusy))
        {
            var status = (model.status ?? "unknown").ToLowerInvariant();
            if (status == "installed")
            {
                if (GUILayout.Button("Uninstall", GUILayout.Width(80f)))
                    _ = UninstallLocalPlannerRuntimeAsync();
            }
            else
            {
                if (GUILayout.Button("Install", GUILayout.Width(80f)))
                    _ = InstallLocalPlannerRuntimeAsync();
            }
        }

        EditorGUILayout.EndHorizontal();

        if (!string.IsNullOrWhiteSpace(model.install_root))
            EditorGUILayout.LabelField("Path", model.install_root, EditorStyles.miniLabel);

        if (model.notes != null && model.notes.Length > 0)
            EditorGUILayout.LabelField("Notes", string.Join(" | ", model.notes), EditorStyles.miniLabel);

        EditorGUILayout.EndVertical();
    }

    private void DrawStatusBadge(string status)
    {
        var normalized = (status ?? "unknown").ToLowerInvariant();
        Color badgeColor;
        string label;

        switch (normalized)
        {
            case "installed":
                badgeColor = InstalledColor;
                label = "Installed";
                break;
            case "corrupt":
                badgeColor = CorruptColor;
                label = "Corrupt";
                break;
            case "missing":
                badgeColor = MissingColor;
                label = "Not Installed";
                break;
            default:
                badgeColor = Color.grey;
                label = normalized;
                break;
        }

        var prev = GUI.backgroundColor;
        GUI.backgroundColor = badgeColor;
        GUILayout.Label(label, EditorStyles.miniButton, GUILayout.Width(90f));
        GUI.backgroundColor = prev;
    }

    private async System.Threading.Tasks.Task PingBackendAsync()
    {
        _isBusy = true;
        _backendStatus = "Pinging backend...";
        SafeRepaint();

        var result = await MotionGenLocalBackendManager.PingBackendAsync(_settings);
        _backendStatus = result.message;
        _isBusy = false;
        SafeRepaint();
    }

    private async System.Threading.Tasks.Task StartBackendAsync()
    {
        _isBusy = true;
        _backendStatus = "Starting local backend...";
        SafeRepaint();

        var result = await MotionGenLocalBackendManager.StartBackendAndWaitForHealthAsync(_settings);
        _backendStatus = result.message;
        _isBusy = false;
        SafeRepaint();
    }

    private void StopBackend()
    {
        var result = MotionGenLocalBackendManager.StopBackendProcess();
        _backendStatus = result.message;
        SafeRepaint();
    }

    private async System.Threading.Tasks.Task RefreshModelStatusAsync()
    {
        _isBusy = true;
        _installerStatus = "Querying model status...";
        SafeRepaint();

        var result = await MotionGenLocalBackendManager.QueryModelStatusAsync(_settings);
        if (result.ok)
        {
            _modelStatus = result.snapshot;
            var plannerResult = await MotionGenLocalLlmManager.QueryLocalPlannerRuntimeStatusAsync(_settings);
            _localPlannerRuntimeModel = plannerResult.ok ? plannerResult.model : null;
            _installerStatus = plannerResult.ok ? "Model status refreshed." : plannerResult.message;
        }
        else
        {
            _installerStatus = result.message;
        }

        _isBusy = false;
        SafeRepaint();
    }

    private async System.Threading.Tasks.Task InstallModelAsync(string modelId)
    {
        _isBusy = true;
        _busyModelId = modelId;
        _installerStatus = $"Installing '{modelId}'...";
        SafeRepaint();

        var result = await MotionGenLocalBackendManager.InstallModelAsync(
            _settings,
            modelId,
            progress =>
            {
                _installerStatus = progress;
                SafeRepaint();
            });

        _installerStatus = result.message;
        _isBusy = false;
        _busyModelId = null;
        SafeRepaint();

        await RefreshModelStatusSilentAsync();
    }

    private async System.Threading.Tasks.Task UninstallModelAsync(string modelId)
    {
        if (!EditorUtility.DisplayDialog(
                "Uninstall Model",
                $"Remove all files for '{modelId}'? This cannot be undone.",
                "Uninstall",
                "Cancel"))
            return;

        _isBusy = true;
        _busyModelId = modelId;
        _installerStatus = $"Uninstalling '{modelId}'...";
        SafeRepaint();

        var result = await MotionGenLocalBackendManager.UninstallModelAsync(
            _settings,
            modelId,
            progress =>
            {
                _installerStatus = progress;
                SafeRepaint();
            });

        _installerStatus = result.message;
        _isBusy = false;
        _busyModelId = null;
        SafeRepaint();

        await RefreshModelStatusSilentAsync();
    }

    private async System.Threading.Tasks.Task InstallLocalPlannerRuntimeAsync()
    {
        _isBusy = true;
        _busyModelId = MotionGenLocalLlmManager.GetPlannerRuntimeModelId();
        _installerStatus = "Installing Gemma 4 E2B local planner...";
        SafeRepaint();

        var result = await MotionGenLocalLlmManager.InstallLocalPlannerRuntimeAsync(
            _settings,
            progress =>
            {
                _installerStatus = progress;
                SafeRepaint();
            });

        _installerStatus = result.message;
        _isBusy = false;
        _busyModelId = null;
        SafeRepaint();

        if (result.ok)
            MotionGenLocalLlmManager.RequestBackgroundPreload(_settings, message =>
            {
                EditorApplication.delayCall += () =>
                {
                    _installerStatus = message;
                    Repaint();
                };
            });

        await RefreshModelStatusSilentAsync();
    }

    private async System.Threading.Tasks.Task UninstallLocalPlannerRuntimeAsync()
    {
        if (!EditorUtility.DisplayDialog(
                "Uninstall Local Planner",
                "Remove the installed Gemma 4 E2B local planner runtime and weights? This cannot be undone.",
                "Uninstall",
                "Cancel"))
            return;

        _isBusy = true;
        _busyModelId = MotionGenLocalLlmManager.GetPlannerRuntimeModelId();
        _installerStatus = "Uninstalling Gemma 4 E2B local planner...";
        SafeRepaint();

        var result = await MotionGenLocalLlmManager.UninstallLocalPlannerRuntimeAsync(
            _settings,
            progress =>
            {
                _installerStatus = progress;
                SafeRepaint();
            });

        if (result.ok)
            _settings.localLlmEnabled = false;

        _installerStatus = result.message;
        _isBusy = false;
        _busyModelId = null;
        SafeRepaint();

        await RefreshModelStatusSilentAsync();
    }

    private async System.Threading.Tasks.Task RefreshModelStatusSilentAsync()
    {
        var statusResult = await MotionGenLocalBackendManager.QueryModelStatusAsync(_settings);
        if (statusResult.ok)
            _modelStatus = statusResult.snapshot;

        var plannerResult = await MotionGenLocalLlmManager.QueryLocalPlannerRuntimeStatusAsync(_settings);
        _localPlannerRuntimeModel = plannerResult.ok ? plannerResult.model : null;
        SafeRepaint();
    }

    private void SafeRepaint()
    {
        EditorApplication.delayCall += Repaint;
    }
}

public class MotionGenEditorSettings : ScriptableObject
{
    public string prompt = "walk forward";
    public int fps = 20;
    public float durationSeconds = 2.0f;
    public string seedText = "";
    public string generationName = "";
    public int versionCount = 1;
    public MotionModel model = MotionModel.T2MGpt;
    public string serverHost = "127.0.0.1";
    public int serverPort = 50051;
    public bool autoApplyOnGenerate = true;
    public string defaultExportDirectory = "";
    public string defaultMirrorRootAssetPath = "Assets/MotionGen/Generated/Mirrored";
    public string defaultGenerationNamePrefix = "motiongen";
    public string backendRootPath = "";
    public string backendManifestPath = "";
    public string backendPythonExecutable = "";
    public string modelDownloadBaseUrl = "";
    public MotionQualitySettings qualitySettings = new MotionQualitySettings();
    public string compositionPrompt = "";
    public string llmEndpoint = "";
    public string llmApiKey = "";
    public string llmModelName = "gpt-4o-mini";
    public bool localLlmEnabled = false;
    public bool localLlmAutoStart = true;
    public string localLlmExecutablePath = "";
    public string localLlmHfRepo = "ggml-org/gemma-4-E2B-it-GGUF";
    public string localLlmHfToken = "";
    public int localLlmPort = 8080;
    public int localLlmContextSize = 8192;
    public string localLlmModelAlias = "motiongen-gemma-local";
    public bool localLlmUseApiKey = false;
    public string localLlmApiKey = "";
    public string githubToken = "";

    private const string AssetPath = "Assets/MotionGen/Editor/MotionGenEditorSettings.asset";

    public static MotionGenEditorSettings GetOrCreate()
    {
        var settings = AssetDatabase.LoadAssetAtPath<MotionGenEditorSettings>(AssetPath);
        if (settings != null)
            return settings;

        if (!AssetDatabase.IsValidFolder("Assets/MotionGen"))
            AssetDatabase.CreateFolder("Assets", "MotionGen");
        if (!AssetDatabase.IsValidFolder("Assets/MotionGen/Editor"))
            AssetDatabase.CreateFolder("Assets/MotionGen", "Editor");

        settings = CreateInstance<MotionGenEditorSettings>();
        settings.EnsureDefaults();
        AssetDatabase.CreateAsset(settings, AssetPath);
        AssetDatabase.SaveAssets();
        return settings;
    }

    public void EnsureDefaults()
    {
        if (string.IsNullOrWhiteSpace(prompt))
            prompt = "walk forward";

        if (string.IsNullOrWhiteSpace(compositionPrompt))
            compositionPrompt = prompt;

        if (!Enum.IsDefined(typeof(MotionModel), model))
            model = MotionModel.T2MGpt;

        fps = Mathf.Max(1, fps);
        durationSeconds = Mathf.Max(0.1f, durationSeconds);
        versionCount = Mathf.Max(1, versionCount);

        if (string.IsNullOrWhiteSpace(defaultGenerationNamePrefix))
            defaultGenerationNamePrefix = "motiongen";

        if (string.IsNullOrWhiteSpace(defaultMirrorRootAssetPath) || !defaultMirrorRootAssetPath.Replace("\\", "/").StartsWith("Assets/"))
            defaultMirrorRootAssetPath = "Assets/MotionGen/Generated/Mirrored";

        defaultMirrorRootAssetPath = defaultMirrorRootAssetPath.Replace("\\", "/").TrimEnd('/');

        if (string.IsNullOrWhiteSpace(defaultExportDirectory))
        {
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            defaultExportDirectory = Path.Combine(projectRoot, "MotionGenExports");
        }

        backendRootPath = MotionGenLocalBackendManager.ResolveBackendRoot(this);
        backendManifestPath = MotionGenLocalBackendManager.ResolveManifestPath(this);

        if (string.IsNullOrWhiteSpace(backendPythonExecutable) || !File.Exists(backendPythonExecutable))
        {
            var envVenvPython = Path.Combine(backendRootPath, "env", ".venv", "Scripts", "python.exe");
            if (File.Exists(envVenvPython))
                backendPythonExecutable = envVenvPython;
        }

        if (string.IsNullOrWhiteSpace(llmModelName))
            llmModelName = "gpt-4o-mini";

        localLlmPort = Mathf.Clamp(localLlmPort <= 0 ? MotionGenLocalLlmManager.GetDefaultPort() : localLlmPort, 1, 65535);
        localLlmContextSize = Mathf.Max(2048, localLlmContextSize <= 0 ? MotionGenLocalLlmManager.GetDefaultContextSize() : localLlmContextSize);

        if (string.IsNullOrWhiteSpace(localLlmHfRepo))
            localLlmHfRepo = MotionGenLocalLlmManager.GetDefaultRepo();

        if (string.IsNullOrWhiteSpace(localLlmModelAlias))
            localLlmModelAlias = MotionGenLocalLlmManager.GetDefaultAlias();

        if (!string.IsNullOrWhiteSpace(localLlmExecutablePath))
        {
            var normalizedExecutablePath = Path.GetFullPath(localLlmExecutablePath.Trim());
            localLlmExecutablePath = File.Exists(normalizedExecutablePath) ? normalizedExecutablePath : string.Empty;
        }

        if (string.IsNullOrWhiteSpace(localLlmExecutablePath))
        {
            var resolvedExecutablePath = MotionGenLocalLlmManager.ResolveLlamaServerExecutable(this);
            localLlmExecutablePath = File.Exists(resolvedExecutablePath) ? resolvedExecutablePath : string.Empty;
        }

        if (localLlmEnabled)
        {
            MotionGenLocalLlmManager.ApplyLocalPlannerSettings(this);
        }
        else
        {
            // Local planner is disabled – make sure neither the endpoint nor the
            // model name still point at the local planner (ApplyLocalPlannerSettings
            // overwrites both when the planner is enabled).
            if (MotionGenLocalLlmManager.IsLocalPlannerEndpoint(llmEndpoint, this))
            {
                llmEndpoint = !string.IsNullOrWhiteSpace(llmApiKey)
                    ? "https://api.openai.com/v1"
                    : "";
            }

            var localModelName = MotionGenLocalLlmManager.ResolvePlannerModelName(this);
            if (string.Equals(llmModelName, localModelName, System.StringComparison.OrdinalIgnoreCase))
                llmModelName = "gpt-4o-mini";
        }

        qualitySettings ??= new MotionQualitySettings();
        qualitySettings.EnsureDefaults();
    }

    public void Save()
    {
        EnsureDefaults();
        EditorUtility.SetDirty(this);
        AssetDatabase.SaveAssets();
    }
}
#endif