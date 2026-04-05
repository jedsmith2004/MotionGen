#if UNITY_EDITOR
using System;
using System.Linq;
using System.Threading.Tasks;
using Motion;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class SettingsPanel
{
    private readonly MotionGenWindowV2 _window;
    private VisualElement _root;

    // Connection
    private TextField _hostField;
    private IntegerField _portField;
    private Label _backendStatusLabel;

    // Local backend
    private TextField _backendRoot;
    private TextField _manifestPath;
    private TextField _pythonExe;
    private TextField _modelBaseUrl;

    // Models
    private VisualElement _modelsContainer;
    private Label _installerStatus;
    private MotionGenModelStatusSnapshot _modelStatus;
    private bool _isBusy;

    // Generation defaults
    private EnumField _defaultModel;
    private TextField _defaultExport;
    private TextField _mirrorRoot;
    private TextField _namePrefix;
    private IntegerField _defaultVersions;
    private Toggle _autoApply;

    // LLM
    private TextField _llmEndpoint;
    private TextField _llmModel;
    private TextField _llmApiKey;

    public SettingsPanel(MotionGenWindowV2 window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindowV2.LoadUxml("SettingsPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        // Connection
        _hostField = _root.Q<TextField>("settings__host");
        _portField = _root.Q<IntegerField>("settings__port");
        _backendStatusLabel = _root.Q<Label>("settings__backend-status");

        // Local backend
        _backendRoot = _root.Q<TextField>("settings__backend-root");
        _manifestPath = _root.Q<TextField>("settings__manifest-path");
        _pythonExe = _root.Q<TextField>("settings__python-exe");
        _modelBaseUrl = _root.Q<TextField>("settings__model-base-url");

        // Models
        _modelsContainer = _root.Q("settings__models-container");
        _installerStatus = _root.Q<Label>("settings__installer-status");

        // Defaults
        _defaultModel = _root.Q<EnumField>("settings__default-model");
        _defaultExport = _root.Q<TextField>("settings__default-export");
        _mirrorRoot = _root.Q<TextField>("settings__mirror-root");
        _namePrefix = _root.Q<TextField>("settings__name-prefix");
        _defaultVersions = _root.Q<IntegerField>("settings__default-versions");
        _autoApply = _root.Q<Toggle>("settings__auto-apply");

        // LLM
        _llmEndpoint = _root.Q<TextField>("settings__llm-endpoint");
        _llmModel = _root.Q<TextField>("settings__llm-model");
        _llmApiKey = _root.Q<TextField>("settings__llm-api-key");

        LoadFromSettings();

        // Init enum field
        _defaultModel?.Init(_window.Settings.model);

        // Buttons
        _root.Q<Button>("settings__ping-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = PingAsync(); });
        _root.Q<Button>("settings__start-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = StartBackendAsync(); });
        _root.Q<Button>("settings__stop-btn")?.RegisterCallback<ClickEvent>(evt => StopBackend());
        _root.Q<Button>("settings__refresh-models-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = RefreshModelsAsync(); });
        _root.Q<Button>("settings__install-t2mgpt-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = InstallModelAsync("t2m_gpt"); });
        _root.Q<Button>("settings__install-momask-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = InstallModelAsync("momask"); });
        _root.Q<Button>("settings__install-mdm-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = InstallModelAsync("mdm"); });
        _root.Q<Button>("settings__save-btn")?.RegisterCallback<ClickEvent>(evt => Save());
        _root.Q<Button>("settings__close-btn")?.RegisterCallback<ClickEvent>(_ => _window.HideSettings());
    }

    private void LoadFromSettings()
    {
        var s = _window.Settings;
        if (s == null) return;

        if (_hostField != null) _hostField.value = s.serverHost ?? "127.0.0.1";
        if (_portField != null) _portField.value = s.serverPort;
        if (_backendRoot != null) _backendRoot.value = s.backendRootPath ?? "";
        if (_manifestPath != null) _manifestPath.value = s.backendManifestPath ?? "";
        if (_pythonExe != null) _pythonExe.value = s.backendPythonExecutable ?? "";
        if (_modelBaseUrl != null) _modelBaseUrl.value = s.modelDownloadBaseUrl ?? "";
        if (_defaultExport != null) _defaultExport.value = s.defaultExportDirectory ?? "";
        if (_mirrorRoot != null) _mirrorRoot.value = s.defaultMirrorRootAssetPath ?? "";
        if (_namePrefix != null) _namePrefix.value = s.defaultGenerationNamePrefix ?? "";
        if (_defaultVersions != null) _defaultVersions.value = s.versionCount;
        if (_autoApply != null) _autoApply.value = s.autoApplyOnGenerate;
        if (_llmEndpoint != null) _llmEndpoint.value = s.llmEndpoint ?? "";
        if (_llmModel != null) _llmModel.value = s.llmModelName ?? "";
        if (_llmApiKey != null) _llmApiKey.value = s.llmApiKey ?? "";
    }

    private void Save()
    {
        var s = _window.Settings;
        if (s == null) return;

        s.serverHost = _hostField?.value ?? s.serverHost;
        s.serverPort = _portField?.value ?? s.serverPort;
        s.backendRootPath = _backendRoot?.value ?? s.backendRootPath;
        s.backendManifestPath = _manifestPath?.value ?? s.backendManifestPath;
        s.backendPythonExecutable = _pythonExe?.value ?? s.backendPythonExecutable;
        s.modelDownloadBaseUrl = _modelBaseUrl?.value ?? s.modelDownloadBaseUrl;
        if (_defaultModel?.value is MotionModel m) s.model = m;
        s.defaultExportDirectory = _defaultExport?.value ?? s.defaultExportDirectory;
        s.defaultMirrorRootAssetPath = _mirrorRoot?.value ?? s.defaultMirrorRootAssetPath;
        s.defaultGenerationNamePrefix = _namePrefix?.value ?? s.defaultGenerationNamePrefix;
        s.versionCount = Mathf.Max(1, _defaultVersions?.value ?? s.versionCount);
        s.autoApplyOnGenerate = _autoApply?.value ?? s.autoApplyOnGenerate;
        s.llmEndpoint = _llmEndpoint?.value ?? s.llmEndpoint;
        s.llmModelName = _llmModel?.value ?? s.llmModelName;
        s.llmApiKey = _llmApiKey?.value ?? s.llmApiKey;

        s.EnsureDefaults();
        s.Save();

        SetInstallerStatus("Settings saved.");
    }

    // Backend operations

    private async Task PingAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetBackendStatus("Pinging...");

        SaveConnectionFields();
        var result = await MotionGenLocalBackendManager.PingBackendAsync(_window.Settings);
        SetBackendStatus(result.message);
        _window.SetBackendStatus(result.ok ? true : false);
        _isBusy = false;
    }

    private async Task StartBackendAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetBackendStatus("Starting local backend...");

        SaveConnectionFields();
        var result = await MotionGenLocalBackendManager.StartBackendAndWaitForHealthAsync(_window.Settings);
        SetBackendStatus(result.message);
        _window.SetBackendStatus(result.ok ? true : false);
        _isBusy = false;
    }

    private void StopBackend()
    {
        var result = MotionGenLocalBackendManager.StopBackendProcess();
        SetBackendStatus(result.message);
        _window.SetBackendStatus(false);
    }

    private async Task RefreshModelsAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetInstallerStatus("Querying model status...");

        SaveConnectionFields();
        var result = await MotionGenLocalBackendManager.QueryModelStatusAsync(_window.Settings);
        if (result.ok)
        {
            _modelStatus = result.snapshot;
            PopulateModels();
            SetInstallerStatus("Model status refreshed.");
        }
        else
        {
            SetInstallerStatus(result.message);
        }

        _isBusy = false;
    }

    private async Task InstallModelAsync(string modelId)
    {
        if (_isBusy) return;
        _isBusy = true;
        SetInstallerStatus($"Installing '{modelId}'...");

        SaveConnectionFields();
        var result = await MotionGenLocalBackendManager.InstallModelAsync(
            _window.Settings, modelId,
            progress => { SetInstallerStatus(progress); });

        SetInstallerStatus(result.message);
        _isBusy = false;

        var statusResult = await MotionGenLocalBackendManager.QueryModelStatusAsync(_window.Settings);
        if (statusResult.ok)
        {
            _modelStatus = statusResult.snapshot;
            PopulateModels();
        }
    }

    private void PopulateModels()
    {
        if (_modelsContainer == null || _modelStatus?.models == null) return;
        _modelsContainer.Clear();

        foreach (var model in _modelStatus.models)
        {
            if (model == null) continue;
            var card = new VisualElement();
            card.AddToClassList("mg-model-row");

            var nameLabel = new Label(model.display_name ?? model.id ?? "model");
            nameLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            card.Add(nameLabel);

            var statusLabel = new Label($"Status: {model.status ?? "unknown"}");
            card.Add(statusLabel);

            if (model.missing_files != null && model.missing_files.Length > 0)
                card.Add(new Label($"Missing: {string.Join(", ", model.missing_files)}"));

            _modelsContainer.Add(card);
        }
    }

    private void SaveConnectionFields()
    {
        var s = _window.Settings;
        s.serverHost = _hostField?.value ?? s.serverHost;
        s.serverPort = _portField?.value ?? s.serverPort;
        s.backendRootPath = _backendRoot?.value ?? s.backendRootPath;
        s.backendManifestPath = _manifestPath?.value ?? s.backendManifestPath;
        s.backendPythonExecutable = _pythonExe?.value ?? s.backendPythonExecutable;
    }

    private void SetBackendStatus(string msg)
    {
        if (_backendStatusLabel != null) _backendStatusLabel.text = msg ?? "";
    }

    private void SetInstallerStatus(string msg)
    {
        if (_installerStatus == null) return;
        _installerStatus.text = msg ?? "";
        _installerStatus.RemoveFromClassList("mg-hidden");
    }
}
#endif
