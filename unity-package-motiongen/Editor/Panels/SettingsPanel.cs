#if UNITY_EDITOR
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Motion;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class SettingsPanel
{
    private readonly MotionGenWindow _window;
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
    private TextField _githubToken;

    // Models
    private VisualElement _modelsContainer;
    private Label _installerStatus;
    private ProgressBar _progressBar;
    private MotionGenModelStatusSnapshot _modelStatus;
    private MotionGenModelStatusItem _localLlmRuntimeModel;
    private bool _isBusy;

    // Generation defaults
    private EnumField _defaultModel;
    private TextField _defaultExport;
    private TextField _mirrorRoot;
    private TextField _namePrefix;
    private IntegerField _defaultVersions;
    private Toggle _autoApply;

    // Quality ranking
    private Toggle _qualityAuto;
    private Slider _qualityContactHeight;
    private Slider _qualityGroundPenetration;
    private Slider _qualityWeightSkating;
    private Slider _qualityWeightJerk;
    private Slider _qualityWeightDrift;
    private Slider _qualityWeightPenetration;

    // Local LLM
    private Toggle _localLlmEnabled;
    private Toggle _localLlmAutoStart;
    private TextField _localLlmExecutable;
    private TextField _localLlmRepo;
    private IntegerField _localLlmPort;
    private IntegerField _localLlmContext;
    private TextField _localLlmAlias;
    private Toggle _localLlmUseAuth;
    private TextField _localLlmApiKey;
    private TextField _localLlmHfToken;
    private Label _localLlmInstallerStatus;
    private ProgressBar _localLlmProgressBar;
    private VisualElement _localLlmRuntimeContainer;
    private Label _localLlmStatus;

    // LLM
    private TextField _llmEndpoint;
    private TextField _llmModel;
    private TextField _llmApiKey;

    private static readonly Regex ProgressRegex = new Regex(
        @"(\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    public SettingsPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindow.LoadUxml("SettingsPanel");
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
        _githubToken = _root.Q<TextField>("settings__github-token");

        // Models
        _modelsContainer = _root.Q("settings__models-container");
        _installerStatus = _root.Q<Label>("settings__installer-status");
        _progressBar = _root.Q<ProgressBar>("settings__progress-bar");

        // Defaults
        _defaultModel = _root.Q<EnumField>("settings__default-model");
        _defaultExport = _root.Q<TextField>("settings__default-export");
        _mirrorRoot = _root.Q<TextField>("settings__mirror-root");
        _namePrefix = _root.Q<TextField>("settings__name-prefix");
        _defaultVersions = _root.Q<IntegerField>("settings__default-versions");
        _autoApply = _root.Q<Toggle>("settings__auto-apply");

        // Quality ranking
        _qualityAuto = _root.Q<Toggle>("settings__quality-auto");
        _qualityContactHeight = _root.Q<Slider>("settings__quality-contact-height");
        _qualityGroundPenetration = _root.Q<Slider>("settings__quality-ground-penetration");
        _qualityWeightSkating = _root.Q<Slider>("settings__quality-weight-skating");
        _qualityWeightJerk = _root.Q<Slider>("settings__quality-weight-jerk");
        _qualityWeightDrift = _root.Q<Slider>("settings__quality-weight-drift");
        _qualityWeightPenetration = _root.Q<Slider>("settings__quality-weight-penetration");

        ConfigureSlider(_qualityContactHeight);
        ConfigureSlider(_qualityGroundPenetration);
        ConfigureSlider(_qualityWeightSkating);
        ConfigureSlider(_qualityWeightJerk);
        ConfigureSlider(_qualityWeightDrift);
        ConfigureSlider(_qualityWeightPenetration);

        // Local LLM
        _localLlmEnabled = _root.Q<Toggle>("settings__local-llm-enabled");
        _localLlmAutoStart = _root.Q<Toggle>("settings__local-llm-auto-start");
        _localLlmExecutable = _root.Q<TextField>("settings__local-llm-exe");
        _localLlmRepo = _root.Q<TextField>("settings__local-llm-repo");
        _localLlmPort = _root.Q<IntegerField>("settings__local-llm-port");
        _localLlmContext = _root.Q<IntegerField>("settings__local-llm-context");
        _localLlmAlias = _root.Q<TextField>("settings__local-llm-alias");
        _localLlmUseAuth = _root.Q<Toggle>("settings__local-llm-use-auth");
        _localLlmApiKey = _root.Q<TextField>("settings__local-llm-api-key");
        _localLlmHfToken = _root.Q<TextField>("settings__local-llm-hf-token");
        _localLlmInstallerStatus = _root.Q<Label>("settings__local-llm-installer-status");
        _localLlmProgressBar = _root.Q<ProgressBar>("settings__local-llm-progress-bar");
        _localLlmRuntimeContainer = _root.Q("settings__local-llm-runtime-container");
        _localLlmStatus = _root.Q<Label>("settings__local-llm-status");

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
        _root.Q<Button>("settings__local-llm-ping-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = PingLocalPlannerAsync(); });
        _root.Q<Button>("settings__local-llm-start-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = StartLocalPlannerAsync(); });
        _root.Q<Button>("settings__local-llm-stop-btn")?.RegisterCallback<ClickEvent>(evt => StopLocalPlanner());
        _root.Q<Button>("settings__local-llm-apply-btn")?.RegisterCallback<ClickEvent>(evt => ApplyLocalPlannerDefaults());
        _root.Q<Button>("settings__save-btn")?.RegisterCallback<ClickEvent>(evt => Save());
        _root.Q<Button>("settings__close-btn")?.RegisterCallback<ClickEvent>(_ => _window.HideSettings());

        _localLlmUseAuth?.RegisterValueChangedCallback(evt => UpdateLocalPlannerFieldStates());

        // Auto-refresh model status on open
        _ = RefreshModelsAsync();
        UpdateLocalPlannerFieldStates();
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
        if (_githubToken != null) _githubToken.value = s.githubToken ?? "";
        if (_defaultExport != null) _defaultExport.value = s.defaultExportDirectory ?? "";
        if (_mirrorRoot != null) _mirrorRoot.value = s.defaultMirrorRootAssetPath ?? "";
        if (_namePrefix != null) _namePrefix.value = s.defaultGenerationNamePrefix ?? "";
        if (_defaultVersions != null) _defaultVersions.value = s.versionCount;
        if (_autoApply != null) _autoApply.value = s.autoApplyOnGenerate;

        var qualitySettings = s.qualitySettings ??= new MotionQualitySettings();
        qualitySettings.EnsureDefaults();
        if (_qualityAuto != null) _qualityAuto.value = qualitySettings.enableAutoAnalysis;
        if (_qualityContactHeight != null) _qualityContactHeight.value = qualitySettings.contactHeightThreshold;
        if (_qualityGroundPenetration != null) _qualityGroundPenetration.value = qualitySettings.groundPenetrationEpsilon;
        if (_qualityWeightSkating != null) _qualityWeightSkating.value = qualitySettings.weightSkating;
        if (_qualityWeightJerk != null) _qualityWeightJerk.value = qualitySettings.weightJerk;
        if (_qualityWeightDrift != null) _qualityWeightDrift.value = qualitySettings.weightDrift;
        if (_qualityWeightPenetration != null) _qualityWeightPenetration.value = qualitySettings.weightPenetration;

        if (_localLlmEnabled != null) _localLlmEnabled.value = s.localLlmEnabled;
        if (_localLlmAutoStart != null) _localLlmAutoStart.value = s.localLlmAutoStart;
        if (_localLlmExecutable != null) _localLlmExecutable.value = s.localLlmExecutablePath ?? "";
        if (_localLlmRepo != null) _localLlmRepo.value = s.localLlmHfRepo ?? "";
        if (_localLlmPort != null) _localLlmPort.value = s.localLlmPort;
        if (_localLlmContext != null) _localLlmContext.value = s.localLlmContextSize;
        if (_localLlmAlias != null) _localLlmAlias.value = s.localLlmModelAlias ?? "";
        if (_localLlmUseAuth != null) _localLlmUseAuth.value = s.localLlmUseApiKey;
        if (_localLlmApiKey != null) _localLlmApiKey.value = s.localLlmApiKey ?? "";
        if (_localLlmHfToken != null) _localLlmHfToken.value = s.localLlmHfToken ?? "";
        if (_localLlmStatus != null) _localLlmStatus.text = s.localLlmEnabled
            ? $"Local planner endpoint: {MotionGenLocalLlmManager.BuildPlannerBaseUrl(s)}"
            : "Local planner disabled.";

        if (_llmEndpoint != null) _llmEndpoint.value = s.llmEndpoint ?? "";
        if (_llmModel != null) _llmModel.value = s.llmModelName ?? "";
        if (_llmApiKey != null) _llmApiKey.value = s.llmApiKey ?? "";

        UpdateLocalPlannerFieldStates();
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
        s.githubToken = _githubToken?.value ?? s.githubToken;
        if (_defaultModel?.value is MotionModel m) s.model = m;
        s.defaultExportDirectory = _defaultExport?.value ?? s.defaultExportDirectory;
        s.defaultMirrorRootAssetPath = _mirrorRoot?.value ?? s.defaultMirrorRootAssetPath;
        s.defaultGenerationNamePrefix = _namePrefix?.value ?? s.defaultGenerationNamePrefix;
        s.versionCount = Mathf.Max(1, _defaultVersions?.value ?? s.versionCount);
        s.autoApplyOnGenerate = _autoApply?.value ?? s.autoApplyOnGenerate;

        var qualitySettings = s.qualitySettings ??= new MotionQualitySettings();
        qualitySettings.enableAutoAnalysis = _qualityAuto?.value ?? qualitySettings.enableAutoAnalysis;
        qualitySettings.contactHeightThreshold = _qualityContactHeight?.value ?? qualitySettings.contactHeightThreshold;
        qualitySettings.groundPenetrationEpsilon = _qualityGroundPenetration?.value ?? qualitySettings.groundPenetrationEpsilon;
        qualitySettings.weightSkating = _qualityWeightSkating?.value ?? qualitySettings.weightSkating;
        qualitySettings.weightJerk = _qualityWeightJerk?.value ?? qualitySettings.weightJerk;
        qualitySettings.weightDrift = _qualityWeightDrift?.value ?? qualitySettings.weightDrift;
        qualitySettings.weightPenetration = _qualityWeightPenetration?.value ?? qualitySettings.weightPenetration;

        s.localLlmEnabled = _localLlmEnabled?.value ?? s.localLlmEnabled;
        s.localLlmAutoStart = _localLlmAutoStart?.value ?? s.localLlmAutoStart;
        s.localLlmExecutablePath = _localLlmExecutable?.value ?? s.localLlmExecutablePath;
        s.localLlmHfRepo = _localLlmRepo?.value ?? s.localLlmHfRepo;
        s.localLlmPort = Mathf.Clamp(_localLlmPort?.value ?? s.localLlmPort, 1, 65535);
        s.localLlmContextSize = Mathf.Max(2048, _localLlmContext?.value ?? s.localLlmContextSize);
        s.localLlmModelAlias = _localLlmAlias?.value ?? s.localLlmModelAlias;
        s.localLlmUseApiKey = _localLlmUseAuth?.value ?? s.localLlmUseApiKey;
        s.localLlmApiKey = _localLlmApiKey?.value ?? s.localLlmApiKey;
        s.localLlmHfToken = _localLlmHfToken?.value ?? s.localLlmHfToken;

        s.llmEndpoint = _llmEndpoint?.value ?? s.llmEndpoint;
        s.llmModelName = _llmModel?.value ?? s.llmModelName;
        s.llmApiKey = _llmApiKey?.value ?? s.llmApiKey;

        if (s.localLlmEnabled)
            MotionGenLocalLlmManager.ApplyLocalPlannerSettings(s);

        s.EnsureDefaults();
        s.Save();
        LoadFromSettings();

        SetInstallerStatus("Settings saved.");
        if (s.localLlmEnabled)
            SetLocalLlmStatus($"Local planner defaults applied: {s.llmEndpoint} ({s.llmModelName})");

        RequestLocalPlannerPreloadInBackground();
    }

    private static void ConfigureSlider(Slider slider)
    {
        if (slider != null)
            slider.showInputField = true;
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
        SetLocalLlmInstallerStatus("Querying local planner runtime...");
        ShowProgress(false);
        ShowLocalLlmProgress(false);

        SaveConnectionFields();
        try
        {
            var result = await MotionGenLocalBackendManager.QueryModelStatusAsync(_window.Settings);
            if (result.ok)
            {
                _modelStatus = result.snapshot;
                PopulateModels();
                SetInstallerStatus("");
            }
            else
            {
                SetInstallerStatus(result.message);
            }

            var plannerResult = await MotionGenLocalLlmManager.QueryLocalPlannerRuntimeStatusAsync(_window.Settings);
            if (plannerResult.ok)
            {
                _localLlmRuntimeModel = plannerResult.model;
                PopulateLocalPlannerRuntime();
                SetLocalLlmInstallerStatus(string.Empty);
            }
            else
            {
                _localLlmRuntimeModel = null;
                PopulateLocalPlannerRuntime();
                SetLocalLlmInstallerStatus(plannerResult.message);
            }
        }
        catch (Exception ex)
        {
            SetInstallerStatus($"Refresh failed: {ex.Message}");
            SetLocalLlmInstallerStatus($"Refresh failed: {ex.Message}");
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task PingLocalPlannerAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetLocalLlmStatus("Checking local planner...");

        SaveConnectionFields();
        var result = await MotionGenLocalLlmManager.PingLocalPlannerAsync(_window.Settings);
        SetLocalLlmStatus(result.message);
        _isBusy = false;
    }

    private async Task StartLocalPlannerAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetLocalLlmStatus("Starting local planner...");

        SaveConnectionFields();
        var result = await MotionGenLocalLlmManager.StartLocalPlannerAndWaitForHealthAsync(_window.Settings);
        if (result.ok)
            MotionGenLocalLlmManager.ApplyLocalPlannerSettings(_window.Settings);
        SetLocalLlmStatus(result.message);
        _isBusy = false;
    }

    private void StopLocalPlanner()
    {
        var result = MotionGenLocalLlmManager.StopLocalPlannerProcess();
        SetLocalLlmStatus(result.message);
    }

    private void ApplyLocalPlannerDefaults()
    {
        SaveConnectionFields();
        MotionGenLocalLlmManager.ApplyLocalPlannerSettings(_window.Settings);
        LoadFromSettings();
        SetLocalLlmStatus($"Using local planner endpoint {_window.Settings.llmEndpoint}.");
        RequestLocalPlannerPreloadInBackground();
    }

    private async Task InstallModelAsync(string modelId)
    {
        if (_isBusy) return;
        _isBusy = true;
        SetAllModelButtonsEnabled(false);
        SetAllLocalPlannerButtonsEnabled(false);
        SetInstallerStatus($"Installing '{modelId}'...");
        ShowProgress(true, 0f, $"Preparing to install {modelId}...");

        SaveConnectionFields();
        try
        {
            var result = await MotionGenLocalBackendManager.InstallModelAsync(
                _window.Settings, modelId,
                progress =>
                {
                    // OutputDataReceived fires on a background thread;
                    // schedule UI updates on the main thread.
                    EditorApplication.delayCall += () =>
                    {
                        UpdateProgress(progress);
                        SetInstallerStatus(progress);
                    };
                });

            SetInstallerStatus(result.ok
                ? $"Installed '{modelId}' successfully."
                : $"Install failed: {result.message}");
        }
        catch (Exception ex)
        {
            SetInstallerStatus($"Install failed: {ex.Message}");
        }
        finally
        {
            ShowProgress(false);
            _isBusy = false;
            await RefreshAndRebuildModels();
        }
    }

    private async Task UninstallModelAsync(string modelId)
    {
        if (_isBusy) return;
        if (!EditorUtility.DisplayDialog(
                "Uninstall Model",
                $"Remove all files for '{modelId}'? This cannot be undone.",
                "Uninstall",
                "Cancel"))
            return;

        _isBusy = true;
        SetAllModelButtonsEnabled(false);
        SetAllLocalPlannerButtonsEnabled(false);
        SetInstallerStatus($"Uninstalling '{modelId}'...");
        ShowProgress(true, -1f, $"Removing {modelId}...");

        SaveConnectionFields();
        try
        {
            var result = await MotionGenLocalBackendManager.UninstallModelAsync(
                _window.Settings, modelId,
                progress =>
                {
                    EditorApplication.delayCall += () => { SetInstallerStatus(progress); };
                });

            SetInstallerStatus(result.ok
                ? $"Uninstalled '{modelId}' successfully."
                : $"Uninstall failed: {result.message}");
        }
        catch (Exception ex)
        {
            SetInstallerStatus($"Uninstall failed: {ex.Message}");
        }
        finally
        {
            ShowProgress(false);
            _isBusy = false;
            await RefreshAndRebuildModels();
        }
    }

    private async Task RefreshAndRebuildModels()
    {
        try
        {
            SaveConnectionFields();
            var statusResult = await MotionGenLocalBackendManager.QueryModelStatusAsync(_window.Settings);
            if (statusResult.ok)
            {
                _modelStatus = statusResult.snapshot;
                PopulateModels();
            }

            var plannerResult = await MotionGenLocalLlmManager.QueryLocalPlannerRuntimeStatusAsync(_window.Settings);
            _localLlmRuntimeModel = plannerResult.ok ? plannerResult.model : null;
            PopulateLocalPlannerRuntime();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotionGen] Post-operation refresh failed: {ex.Message}");
        }
    }

    private void PopulateModels()
    {
        if (_modelsContainer == null || _modelStatus?.models == null) return;
        _modelsContainer.Clear();

        foreach (var model in _modelStatus.models)
        {
            if (model == null) continue;
            _modelsContainer.Add(BuildModelCard(model));
        }

        _window.UpdateInstalledModels(_modelStatus);
    }

    private void PopulateLocalPlannerRuntime()
    {
        if (_localLlmRuntimeContainer == null)
            return;

        _localLlmRuntimeContainer.Clear();
        if (_localLlmRuntimeModel == null)
            return;

        _localLlmRuntimeContainer.Add(BuildLocalPlannerRuntimeCard(_localLlmRuntimeModel));
    }

    private VisualElement BuildModelCard(MotionGenModelStatusItem model)
    {
        var card = new VisualElement();
        card.AddToClassList("mg-model-row");
        card.style.flexDirection = FlexDirection.Column;
        card.style.paddingTop = 6;
        card.style.paddingBottom = 6;

        // Top row: name + status badge + action button
        var topRow = new VisualElement();
        topRow.style.flexDirection = FlexDirection.Row;
        topRow.style.alignItems = Align.Center;

        var nameLabel = new Label(model.display_name ?? model.id ?? "model");
        nameLabel.AddToClassList("mg-model-row__name");
        topRow.Add(nameLabel);

        var status = (model.status ?? "unknown").ToLowerInvariant();
        var isInstalled = status == "installed";

        var statusLabel = new Label(isInstalled ? "Installed" : status == "corrupt" ? "Corrupt" : "Not Installed");
        statusLabel.AddToClassList("mg-model-row__status");
        statusLabel.AddToClassList(isInstalled ? "mg-model-row__status--installed" : "mg-model-row__status--missing");
        topRow.Add(statusLabel);

        var modelId = model.id ?? "";
        if (isInstalled)
        {
            var uninstallBtn = new Button(() => { var __ = UninstallModelAsync(modelId); });
            uninstallBtn.text = "Uninstall";
            uninstallBtn.AddToClassList("mg-btn-danger");
            topRow.Add(uninstallBtn);
        }
        else
        {
            var installBtn = new Button(() => { var __ = InstallModelAsync(modelId); });
            installBtn.text = "Install";
            installBtn.AddToClassList("mg-btn-primary");
            installBtn.style.marginTop = 0;
            installBtn.style.marginBottom = 0;
            installBtn.style.height = 24;
            topRow.Add(installBtn);
        }

        card.Add(topRow);

        // Only show detail rows for corrupt models, not simply uninstalled ones
        if (status == "corrupt")
        {
            if (model.missing_files != null && model.missing_files.Length > 0)
            {
                var missingLabel = new Label($"Missing: {string.Join(", ", model.missing_files)}");
                missingLabel.AddToClassList("mg-model-row__status");
                missingLabel.AddToClassList("mg-model-row__status--missing");
                missingLabel.style.fontSize = 10;
                missingLabel.style.whiteSpace = WhiteSpace.Normal;
                card.Add(missingLabel);
            }

            if (model.corrupt_files != null && model.corrupt_files.Length > 0)
            {
                var corruptLabel = new Label($"Corrupt: {string.Join(", ", model.corrupt_files)}");
                corruptLabel.AddToClassList("mg-model-row__status");
                corruptLabel.AddToClassList("mg-model-row__status--missing");
                corruptLabel.style.fontSize = 10;
                corruptLabel.style.whiteSpace = WhiteSpace.Normal;
                card.Add(corruptLabel);
            }
        }

        return card;
    }

    private VisualElement BuildLocalPlannerRuntimeCard(MotionGenModelStatusItem model)
    {
        var card = new VisualElement();
        card.AddToClassList("mg-model-row");
        card.style.flexDirection = FlexDirection.Column;
        card.style.paddingTop = 6;
        card.style.paddingBottom = 6;

        var topRow = new VisualElement();
        topRow.style.flexDirection = FlexDirection.Row;
        topRow.style.alignItems = Align.Center;

        var nameLabel = new Label(model.display_name ?? model.id ?? "local-planner");
        nameLabel.AddToClassList("mg-model-row__name");
        topRow.Add(nameLabel);

        var status = (model.status ?? "unknown").ToLowerInvariant();
        var isInstalled = status == "installed";

        var statusLabel = new Label(isInstalled ? "Installed" : status == "corrupt" ? "Corrupt" : "Not Installed");
        statusLabel.AddToClassList("mg-model-row__status");
        statusLabel.AddToClassList(isInstalled ? "mg-model-row__status--installed" : "mg-model-row__status--missing");
        topRow.Add(statusLabel);

        if (isInstalled)
        {
            var uninstallBtn = new Button(() => { var __ = UninstallLocalPlannerRuntimeAsync(); });
            uninstallBtn.text = "Uninstall";
            uninstallBtn.AddToClassList("mg-btn-danger");
            topRow.Add(uninstallBtn);
        }
        else
        {
            var installBtn = new Button(() => { var __ = InstallLocalPlannerRuntimeAsync(); });
            installBtn.text = "Install";
            installBtn.AddToClassList("mg-btn-primary");
            installBtn.style.marginTop = 0;
            installBtn.style.marginBottom = 0;
            installBtn.style.height = 24;
            topRow.Add(installBtn);
        }

        card.Add(topRow);

        if (!string.IsNullOrWhiteSpace(model.install_root))
        {
            var pathLabel = new Label(model.install_root);
            pathLabel.AddToClassList("mg-model-row__status");
            pathLabel.style.fontSize = 10;
            pathLabel.style.whiteSpace = WhiteSpace.Normal;
            card.Add(pathLabel);
        }

        if ((model.status ?? string.Empty).Equals("corrupt", StringComparison.OrdinalIgnoreCase))
        {
            if (model.missing_files != null && model.missing_files.Length > 0)
            {
                var missingLabel = new Label($"Missing: {string.Join(", ", model.missing_files)}");
                missingLabel.AddToClassList("mg-model-row__status");
                missingLabel.AddToClassList("mg-model-row__status--missing");
                missingLabel.style.fontSize = 10;
                missingLabel.style.whiteSpace = WhiteSpace.Normal;
                card.Add(missingLabel);
            }

            if (model.corrupt_files != null && model.corrupt_files.Length > 0)
            {
                var corruptLabel = new Label($"Corrupt: {string.Join(", ", model.corrupt_files)}");
                corruptLabel.AddToClassList("mg-model-row__status");
                corruptLabel.AddToClassList("mg-model-row__status--missing");
                corruptLabel.style.fontSize = 10;
                corruptLabel.style.whiteSpace = WhiteSpace.Normal;
                card.Add(corruptLabel);
            }
        }

        if (model.notes != null && model.notes.Length > 0)
        {
            var notesLabel = new Label(string.Join(" ", model.notes));
            notesLabel.AddToClassList("mg-model-row__status");
            notesLabel.style.fontSize = 10;
            notesLabel.style.whiteSpace = WhiteSpace.Normal;
            card.Add(notesLabel);
        }

        return card;
    }

    private void SetAllModelButtonsEnabled(bool enabled)
    {
        var refreshBtn = _root?.Q<Button>("settings__refresh-models-btn");
        if (refreshBtn != null) refreshBtn.SetEnabled(enabled);

        if (_modelsContainer == null) return;
        foreach (var btn in _modelsContainer.Query<Button>().ToList())
            btn.SetEnabled(enabled);
    }

    private void SetAllLocalPlannerButtonsEnabled(bool enabled)
    {
        if (_localLlmRuntimeContainer == null) return;
        foreach (var btn in _localLlmRuntimeContainer.Query<Button>().ToList())
            btn.SetEnabled(enabled);
    }

    private void ShowProgress(bool visible, float value = 0f, string title = "")
    {
        if (_progressBar == null) return;

        if (!visible)
        {
            _progressBar.AddToClassList("mg-hidden");
            return;
        }

        _progressBar.RemoveFromClassList("mg-hidden");
        _progressBar.title = title;

        if (value < 0f)
        {
            // Indeterminate - just show the bar with the title
            _progressBar.value = 0f;
        }
        else
        {
            _progressBar.value = value;
        }
    }

    private void UpdateProgress(string progressText)
    {
        if (_progressBar == null || string.IsNullOrEmpty(progressText)) return;

        var match = ProgressRegex.Match(progressText);
        if (match.Success && float.TryParse(match.Groups[1].Value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var pct))
        {
            _progressBar.RemoveFromClassList("mg-hidden");
            _progressBar.value = pct;

            if (progressText.StartsWith("Extracting"))
                _progressBar.title = $"Extracting... {pct:0.0}%";
            else
                _progressBar.title = $"Downloading... {pct:0.0}%";
        }
    }

    private async Task InstallLocalPlannerRuntimeAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        SetAllModelButtonsEnabled(false);
        SetAllLocalPlannerButtonsEnabled(false);
        SetLocalLlmInstallerStatus("Installing Gemma 4 E2B local planner...");
        ShowLocalLlmProgress(true, 0f, "Preparing planner install...");

        SaveConnectionFields();
        try
        {
            var result = await MotionGenLocalLlmManager.InstallLocalPlannerRuntimeAsync(
                _window.Settings,
                progress =>
                {
                    EditorApplication.delayCall += () =>
                    {
                        UpdateLocalLlmProgress(progress);
                        SetLocalLlmInstallerStatus(progress);
                    };
                });

            SetLocalLlmInstallerStatus(result.ok
                ? "Installed Gemma 4 E2B local planner successfully."
                : $"Install failed: {result.message}");

            if (result.ok)
                RequestLocalPlannerPreloadInBackground();
        }
        catch (Exception ex)
        {
            SetLocalLlmInstallerStatus($"Install failed: {ex.Message}");
        }
        finally
        {
            ShowLocalLlmProgress(false);
            _isBusy = false;
            await RefreshAndRebuildModels();
        }
    }

    private async Task UninstallLocalPlannerRuntimeAsync()
    {
        if (_isBusy) return;
        if (!EditorUtility.DisplayDialog(
                "Uninstall Local Planner",
                "Remove the installed Gemma 4 E2B local planner runtime and weights? This cannot be undone.",
                "Uninstall",
                "Cancel"))
            return;

        _isBusy = true;
        SetAllModelButtonsEnabled(false);
        SetAllLocalPlannerButtonsEnabled(false);
        SetLocalLlmInstallerStatus("Uninstalling Gemma 4 E2B local planner...");
        ShowLocalLlmProgress(true, -1f, "Removing planner runtime...");

        SaveConnectionFields();
        try
        {
            var result = await MotionGenLocalLlmManager.UninstallLocalPlannerRuntimeAsync(
                _window.Settings,
                progress =>
                {
                    EditorApplication.delayCall += () => { SetLocalLlmInstallerStatus(progress); };
                });

            if (result.ok)
            {
                _window.Settings.localLlmEnabled = false;
                _window.Settings.Save();
                SetLocalLlmStatus("Local planner uninstalled.");
            }

            SetLocalLlmInstallerStatus(result.ok
                ? "Uninstalled Gemma 4 E2B local planner successfully."
                : $"Uninstall failed: {result.message}");
        }
        catch (Exception ex)
        {
            SetLocalLlmInstallerStatus($"Uninstall failed: {ex.Message}");
        }
        finally
        {
            ShowLocalLlmProgress(false);
            _isBusy = false;
            await RefreshAndRebuildModels();
        }
    }

    private void ShowLocalLlmProgress(bool visible, float value = 0f, string title = "")
    {
        if (_localLlmProgressBar == null) return;

        if (!visible)
        {
            _localLlmProgressBar.AddToClassList("mg-hidden");
            return;
        }

        _localLlmProgressBar.RemoveFromClassList("mg-hidden");
        _localLlmProgressBar.title = title;
        _localLlmProgressBar.value = value < 0f ? 0f : value;
    }

    private void UpdateLocalLlmProgress(string progressText)
    {
        if (_localLlmProgressBar == null || string.IsNullOrEmpty(progressText)) return;

        var match = ProgressRegex.Match(progressText);
        if (match.Success && float.TryParse(match.Groups[1].Value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var pct))
        {
            _localLlmProgressBar.RemoveFromClassList("mg-hidden");
            _localLlmProgressBar.value = pct;

            if (progressText.StartsWith("Extracting"))
                _localLlmProgressBar.title = $"Extracting... {pct:0.0}%";
            else
                _localLlmProgressBar.title = $"Downloading... {pct:0.0}%";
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
        s.localLlmEnabled = _localLlmEnabled?.value ?? s.localLlmEnabled;
        s.localLlmAutoStart = _localLlmAutoStart?.value ?? s.localLlmAutoStart;
        s.localLlmExecutablePath = _localLlmExecutable?.value ?? s.localLlmExecutablePath;
        s.localLlmHfRepo = _localLlmRepo?.value ?? s.localLlmHfRepo;
        s.localLlmPort = Mathf.Clamp(_localLlmPort?.value ?? s.localLlmPort, 1, 65535);
        s.localLlmContextSize = Mathf.Max(2048, _localLlmContext?.value ?? s.localLlmContextSize);
        s.localLlmModelAlias = _localLlmAlias?.value ?? s.localLlmModelAlias;
        s.localLlmUseApiKey = _localLlmUseAuth?.value ?? s.localLlmUseApiKey;
        s.localLlmApiKey = _localLlmApiKey?.value ?? s.localLlmApiKey;
        s.localLlmHfToken = _localLlmHfToken?.value ?? s.localLlmHfToken;
    }

    private void RequestLocalPlannerPreloadInBackground()
    {
        MotionGenLocalLlmManager.RequestBackgroundPreload(
            _window.Settings,
            message =>
            {
                EditorApplication.delayCall += () =>
                {
                    if (!string.IsNullOrWhiteSpace(message))
                        SetLocalLlmStatus(message);
                };
            });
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

    private void SetLocalLlmInstallerStatus(string msg)
    {
        if (_localLlmInstallerStatus == null) return;

        _localLlmInstallerStatus.text = msg ?? string.Empty;
        if (string.IsNullOrWhiteSpace(msg))
            _localLlmInstallerStatus.AddToClassList("mg-hidden");
        else
            _localLlmInstallerStatus.RemoveFromClassList("mg-hidden");
    }

    private void SetLocalLlmStatus(string msg)
    {
        if (_localLlmStatus != null)
            _localLlmStatus.text = msg ?? "";
    }

    private void UpdateLocalPlannerFieldStates()
    {
        var useAuth = _localLlmUseAuth?.value ?? false;
        _localLlmApiKey?.SetEnabled(useAuth);
    }
}
#endif
