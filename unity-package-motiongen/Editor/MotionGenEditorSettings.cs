#if UNITY_EDITOR
using System;
using System.IO;
using Motion;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public class MotionGenEditorSettings : ScriptableObject
{
    public const int FixedGenerationFps = 20;

    public string prompt = "walk forward";
    public int fps = FixedGenerationFps;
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

        fps = FixedGenerationFps;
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
