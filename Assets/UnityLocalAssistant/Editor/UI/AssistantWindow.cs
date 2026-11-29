using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Dockable editor window ("Window > Unity Local AI Assistant") hosting a
    /// UI Toolkit chat interface backed by a local Ollama server and/or one or
    /// more custom OpenAI-compatible providers.
    ///
    /// Phase 3 additions: read-only project awareness. Each question is
    /// automatically enriched with retrieved project evidence
    /// (ContextRetriever), and the model may additionally call validated
    /// read-only tools (ToolRegistry) in a bounded loop. All network calls are
    /// awaited from the UI thread; Unity's editor synchronisation context
    /// resumes continuations on the main thread, so streamed tokens update
    /// labels directly and the editor stays responsive.
    ///
    /// Phase 8 UI (this revision): the cramped DropdownField + inline Cloud
    /// foldout is replaced by a ZCode-style compact model-selector trigger in
    /// the header. Clicking it opens a floating cascading popover (active
    /// provider row → provider submenu → model list + effort slider); a
    /// "Manage models" entry opens a two-pane Model settings view (provider
    /// list on the left, configuration card on the right). All backend
    /// (HTTP client / Ollama API / tool registry / patching) is untouched —
    /// the provider is resolved at the single decision point (send).
    /// </summary>
    public sealed class AssistantWindow : EditorWindow
    {
        private const string UxmlPath = "Assets/UnityLocalAssistant/Editor/UI/ChatWindow.uxml";
        private const string UssPath = "Assets/UnityLocalAssistant/Editor/UI/ChatWindow.uss";

        private const int ModelRefreshTimeoutMs = 8000;
        private const int ChatTimeoutMs = 300000;
        // Phase 9: MaxToolTurns / MaxToolResultChars moved out of the window —
        // they are now per-turn values from the resolved AssistantBudget
        // (see ProviderStore.EffectiveBudget), which also carries num_ctx,
        // num_predict and the retrieval budget.

        // Phase 4A: tool-activity entries are pruned to the most recent N so
        // the activity strip can never consume the chat area.
        private const int MaxToolActivityEntries = 8;

        // Preferred initial selection when present in the live model list.
        // Discovery itself is always driven by /api/tags — this constant never
        // marks a model as installed.
        public const string PreferredDefaultModel = "qwen3.5:4b";

        private OllamaClient _client;
        // Custom-provider client, rebuilt per active provider so the underlying
        // HttpClient (and its connection pool) is reused across turns of the
        // same provider.
        private OpenAIClient _cloudClient;
        private string _cloudFingerprint;
        private ModelManager _models;
        private CancellationTokenSource _chatCts;
        private List<OllamaChatMessage> _conversation;
        private bool _busy;
        private int _uiGeneration;
        private float _spinnerAngle;

        // Provider state (Phase 8 UI).
        private List<ProviderConfig> _providers;
        private string _activeProviderId;
        private EffortLevel _effort;

        private Label _statusLabel;
        private VisualElement _statusDot;

        // Main views + model selector.
        private VisualElement _chatView;
        private VisualElement _settingsView;
        private Button _modelTrigger;
        private Label _triggerIcon;
        private Label _triggerProvider;
        private Label _triggerModel;

        // Floating model-selector popover.
        private VisualElement _popoverOverlay;
        private VisualElement _popoverProviderRow;
        private Label _ppIcon;
        private Label _ppName;
        private Label _ppBadge;
        private VisualElement _popoverModelsList;
        private Label _effortLevel;
        private SliderInt _effortSlider;
        private VisualElement _providerSubmenu;
        private VisualElement _providerSubmenuList;
        private Button _providerSubmenuManage;

        // Model settings view (two-pane).
        private VisualElement _sidebarLocalList;
        private VisualElement _sidebarCustomList;
        private Label _detailIcon;
        private TextField _detailName;
        private Toggle _detailEnable;
        private Button _detailMenu;
        private TextField _baseUrlField;
        private DropdownField _formatDropdown;
        private Label _fieldApikeyLabel;
        private TextField _apiKeyField;
        private Button _apiKeyToggle;
        private Label _apikeyNote;
        private Button _addModelButton;
        private VisualElement _modelListBox;
        private Button _saveProviderButton;
        private Label _detailStatus;
        private Button _settingsBack;

        // Phase 9: Context & budget foldout in the settings detail panel.
        // 0 in every numeric field means "use the tier default".
        private DropdownField _budgetTierDropdown;
        private IntegerField _budgetNumCtx;
        private IntegerField _budgetNumPredict;
        private IntegerField _budgetMaxToolTurns;
        private IntegerField _budgetMaxToolResultChars;
        private IntegerField _budgetRetrievalChars;
        private Label _budgetEffectiveLabel;

        private ScrollView _history;
        private TextField _input;
        private Button _sendButton;
        private Button _clearButton;
        private VisualElement _busyRow;
        private VisualElement _spinner;

        // View / popover visibility flags.
        private bool _settingsOpen;
        private bool _popoverOpen;
        private string _selectedSettingsId;
        private bool _apiKeyRevealed;

        // Small transient UI helpers.
        private VisualElement _addModelEditor;
        private VisualElement _contextMenu;

        // Lazily created assistant bubble for the current question; reused
        // across tool-loop turns so one answer stays one bubble. _content is
        // the markdown-rendered container inside the bubble; _streamingText
        // is the accumulated raw text it gets re-rendered from (throttled —
        // AssistantMarkdown rebuilds children on every call).
        private VisualElement _content;
        private string _streamingText;

        // Throttled markdown re-render while streaming (UI Toolkit rebuilds
        // are not free; ~16fps is indistinguishable from per-token for chat).
        private const int StreamRenderIntervalMs = 60;
        private DateTime _lastStreamRenderUtc = DateTime.MinValue;

        // Quick-prompt chips in the composer (racing-game presets).
        private static readonly string[] QuickPrompts =
        {
            "Check the console for errors",
            "Outline CarController.cs",
            "Review my car physics handling",
        };

        // Most recent tool-activity entries (Phase 4A: bounded).
        private readonly List<VisualElement> _toolActivity = new List<VisualElement>();

        // Phase 4B: in-memory proposal review panel state.
        private string _selectedProposalId;
        private Foldout _proposalPanel;
        private ScrollView _proposalList;
        private ScrollView _proposalDiff;

        // Image attachments (screenshot / file / clipboard paste) waiting to be
        // sent with the next question. The conversation itself stays pure text —
        // images ride only on the outgoing user message, and the next question
        // starts clean again. Only vision-capable models interpret them.
        private const int MaxImageAttachments = 4;
        private const long MaxImageBytes = 4L * 1024 * 1024; // 4 MB per file
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
        private List<string> _pendingImages = new List<string>();
        private List<string> _pendingImageNames = new List<string>();
        private VisualElement _attachmentStrip;
        private Button _attachButton;

        [MenuItem("Window/Unity Local AI Assistant")]
        public static void ShowWindow()
        {
            GetWindow<AssistantWindow>("Unity Local AI Assistant");
        }

        // Sibling menu path on purpose: a MenuItem cannot be both a command and
        // a submenu — nesting this under "Window/Unity Local AI Assistant/"
        // would shadow the open-window entry.
        [MenuItem("Window/Unity Local AI Assistant Self-Test")]
        private static void RunSelfTestMenu()
        {
            AssistantWindow window = GetWindow<AssistantWindow>("Unity Local AI Assistant");
            window.Focus();
            window.RunChatSelfTest();
        }

        [MenuItem("Window/Unity Local AI Assistant Phase 3 Self-Test")]
        private static void RunPhase3SelfTestMenu()
        {
            GetWindow<AssistantWindow>("Unity Local AI Assistant").Focus();
            RunPhase3SelfTest();
        }

        [MenuItem("Window/Unity Local AI Assistant Phase 4A Self-Test")]
        private static void RunPhase4ASelfTestMenu()
        {
            GetWindow<AssistantWindow>("Unity Local AI Assistant").Focus();
            RunPhase4ASelfTest();
        }

        [MenuItem("Window/Unity Local AI Assistant Phase 4B Self-Test")]
        private static void RunPhase4BSelfTestMenu()
        {
            GetWindow<AssistantWindow>("Unity Local AI Assistant").Focus();
            RunPhase4BSelfTest();
        }

        [MenuItem("Window/Unity Local AI Assistant Phase 4B Stage 2 Self-Test")]
        private static void RunPhase4BStage2SelfTestMenu()
        {
            GetWindow<AssistantWindow>("Unity Local AI Assistant").Focus();
            Stage2SelfTest.StartOrResume();
        }

        private void OnEnable()
        {
            ++_uiGeneration;
            _conversation = NewConversation();
            _client = new OllamaClient();
            _models = new ModelManager(_client);
            _providers = ProviderStore.Load();
            _activeProviderId = ProviderStore.ActiveProviderId;
            if (ProviderStore.Find(_providers, _activeProviderId) == null)
                _activeProviderId = ProviderStore.BuiltInOllamaId;
            _effort = ProviderStore.Effort;
            _streamingText = null;
            _content = null;
            _toolActivity.Clear();
            ProposalApplier.StateChanged += OnApplierStateChanged;
            BuildUi();
            ConnectAsync();
        }

        private void OnDisable()
        {
            ++_uiGeneration; // invalidate pending continuations from the old UI
            ProposalApplier.StateChanged -= OnApplierStateChanged;
            if (_chatCts != null) { _chatCts.Cancel(); _chatCts.Dispose(); _chatCts = null; }
            if (_client != null) { _client.Dispose(); _client = null; }
            if (_cloudClient != null) { _cloudClient.Dispose(); _cloudClient = null; }
            _cloudFingerprint = null;
            _pendingImages.Clear();
            _pendingImageNames.Clear();
        }

        private void OnApplierStateChanged()
        {
            RefreshProposalPanel();
        }

        private void BuildUi()
        {
            // The window can be maximized/docked at any size, but the chrome
            // (header, selector, proposal panel, composer, footer) must never
            // be squeezed out by the chat area: below this size the chat list
            // starts scrolling instead of pushing the interface away.
            minSize = new Vector2(300f, 240f);

            rootVisualElement.Clear();

            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlPath);
            if (tree == null)
            {
                rootVisualElement.Add(MakeErrorLabel($"Missing UI asset: {UxmlPath}"));
                return;
            }

            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(UssPath);
            if (sheet != null) rootVisualElement.styleSheets.Add(sheet);

            tree.CloneTree(rootVisualElement);

            // Views.
            _chatView = rootVisualElement.Q<VisualElement>("chat-view");
            _settingsView = rootVisualElement.Q<VisualElement>("settings-view");

            // Header.
            _statusDot = rootVisualElement.Q<VisualElement>("status-dot");
            _statusLabel = rootVisualElement.Q<Label>("status-label");

            // Model selector trigger.
            _modelTrigger = rootVisualElement.Q<Button>("model-trigger");
            _triggerIcon = rootVisualElement.Q<Label>("trigger-icon");
            _triggerProvider = rootVisualElement.Q<Label>("trigger-provider");
            _triggerModel = rootVisualElement.Q<Label>("trigger-model");

            // Floating popover.
            _popoverOverlay = rootVisualElement.Q<VisualElement>("popover-overlay");
            _popoverProviderRow = rootVisualElement.Q<VisualElement>("popover-provider-row");
            _ppIcon = rootVisualElement.Q<Label>("pp-icon");
            _ppName = rootVisualElement.Q<Label>("pp-name");
            _ppBadge = rootVisualElement.Q<Label>("pp-badge");
            _popoverModelsList = rootVisualElement.Q<VisualElement>("popover-models-list");
            _effortLevel = rootVisualElement.Q<Label>("effort-level");
            _effortSlider = rootVisualElement.Q<SliderInt>("effort-slider");
            _providerSubmenu = rootVisualElement.Q<VisualElement>("provider-submenu");
            _providerSubmenuList = rootVisualElement.Q<VisualElement>("provider-submenu-list");
            _providerSubmenuManage = rootVisualElement.Q<Button>("provider-submenu-manage");

            // Model settings view.
            _sidebarLocalList = rootVisualElement.Q<VisualElement>("sidebar-local-list");
            _sidebarCustomList = rootVisualElement.Q<VisualElement>("sidebar-custom-list");
            _detailIcon = rootVisualElement.Q<Label>("detail-icon");
            _detailName = rootVisualElement.Q<TextField>("detail-name");
            _detailEnable = rootVisualElement.Q<Toggle>("detail-enable");
            _detailMenu = rootVisualElement.Q<Button>("detail-menu");
            _baseUrlField = rootVisualElement.Q<TextField>("base-url-field");
            _formatDropdown = rootVisualElement.Q<DropdownField>("format-dropdown");
            _fieldApikeyLabel = rootVisualElement.Q<Label>("field-apikey-label");
            _apiKeyField = rootVisualElement.Q<TextField>("api-key-field");
            _apiKeyToggle = rootVisualElement.Q<Button>("apikey-toggle");
            _apikeyNote = rootVisualElement.Q<Label>("apikey-note");
            _addModelButton = rootVisualElement.Q<Button>("add-model-button");
            _modelListBox = rootVisualElement.Q<VisualElement>("model-list-box");
            _saveProviderButton = rootVisualElement.Q<Button>("save-provider-button");
            _detailStatus = rootVisualElement.Q<Label>("detail-status");
            _settingsBack = rootVisualElement.Q<Button>("settings-back");

            // Phase 9 context & budget fields (all optional — the UXML may be
            // from a build before the foldout existed).
            _budgetTierDropdown = rootVisualElement.Q<DropdownField>("budget-tier-dropdown");
            _budgetNumCtx = rootVisualElement.Q<IntegerField>("budget-num-ctx");
            _budgetNumPredict = rootVisualElement.Q<IntegerField>("budget-num-predict");
            _budgetMaxToolTurns = rootVisualElement.Q<IntegerField>("budget-max-tool-turns");
            _budgetMaxToolResultChars = rootVisualElement.Q<IntegerField>("budget-max-tool-result-chars");
            _budgetRetrievalChars = rootVisualElement.Q<IntegerField>("budget-retrieval-chars");
            _budgetEffectiveLabel = rootVisualElement.Q<Label>("budget-effective-label");
            if (_budgetTierDropdown != null)
            {
                _budgetTierDropdown.choices = new List<string>
                {
                    "Auto (recommended)", "Compact — small local model", "Large — big / cloud model"
                };
                // Unity 6 Toggle/SliderInt have change events; DropdownField
                // here is read at save time (same pattern as format-dropdown).
                _budgetTierDropdown.RegisterCallback<ChangeEvent<int>>(evt => UpdateBudgetEffectiveLabel());
            }
            foreach (var f in new[] { _budgetNumCtx, _budgetNumPredict, _budgetMaxToolTurns,
                                      _budgetMaxToolResultChars, _budgetRetrievalChars })
            {
                if (f == null) continue;
                f.RegisterCallback<ChangeEvent<int>>(evt => UpdateBudgetEffectiveLabel());
            }

            // Preserved chat elements.
            _history = rootVisualElement.Q<ScrollView>("chat-history");
            _input = rootVisualElement.Q<TextField>("prompt-input");
            _sendButton = rootVisualElement.Q<Button>("send-button");
            _clearButton = rootVisualElement.Q<Button>("clear-button");
            _busyRow = rootVisualElement.Q<VisualElement>("busy-row");
            _spinner = rootVisualElement.Q<VisualElement>("spinner");
            _proposalPanel = rootVisualElement.Q<Foldout>("proposal-panel");
            _proposalList = rootVisualElement.Q<ScrollView>("proposal-list");
            _proposalDiff = rootVisualElement.Q<ScrollView>("proposal-diff");

            if (_statusLabel == null || _modelTrigger == null || _history == null || _input == null || _sendButton == null)
            {
                rootVisualElement.Clear();
                rootVisualElement.Add(MakeErrorLabel(
                    $"UI asset {UxmlPath} is missing expected elements " +
                    "(status-label, model-trigger, chat-history, prompt-input, send-button)."));
                return;
            }

            // ---- wiring ----
            var refreshButton = rootVisualElement.Q<Button>("refresh-button");
            if (refreshButton != null) refreshButton.clicked += HandleRefreshClicked;
            var settingsGear = rootVisualElement.Q<Button>("settings-gear");
            if (settingsGear != null) settingsGear.clicked += OpenSettings;
            if (_settingsBack != null) _settingsBack.clicked += BackToChat;
            var settingsAdd = rootVisualElement.Q<Button>("settings-add-provider");
            if (settingsAdd != null) settingsAdd.clicked += OnAddProvider;
            var settingsRefresh = rootVisualElement.Q<Button>("settings-refresh");
            if (settingsRefresh != null) settingsRefresh.clicked += HandleRefreshClicked;

            _sendButton.clicked += OnSendClicked;
            _clearButton.clicked += OnClearClicked;
            _input.RegisterCallback<KeyDownEvent>(OnInputKeyDown, TrickleDown.TrickleDown);
            // Pasting an image (screenshot) into the composer attaches it
            // instead of inserting text.
            _input.RegisterCallback<KeyDownEvent>(OnInputKeyDownForPaste, TrickleDown.TrickleDown);

            // Image attachment controls (may be absent from an older UXML).
            _attachButton = rootVisualElement.Q<Button>("attach-button");
            if (_attachButton != null) _attachButton.clicked += OnAttachClicked;
            _attachmentStrip = rootVisualElement.Q<VisualElement>("attachment-strip");

            // Model selector + popover.
            _modelTrigger.clicked += TogglePopover;
            if (_popoverProviderRow != null)
            {
                _popoverProviderRow.RegisterCallback<MouseEnterEvent>(_ => ShowProviderSubmenu(true));
                _popoverProviderRow.RegisterCallback<ClickEvent>(e => { e.StopPropagation(); ShowProviderSubmenu(true); });
            }
            if (_providerSubmenuManage != null) _providerSubmenuManage.clicked += OpenSettings;
            if (_popoverOverlay != null) _popoverOverlay.RegisterCallback<ClickEvent>(OnOverlayClicked);

            // Effort slider (live) — SliderInt sends ChangeEvent<int>; the
            // RegisterCallback route is the stable UI Toolkit path (no reliance
            // on the valueChanged event being present in this Editor build).
            if (_effortSlider != null)
            {
                _effortSlider.value = (int)_effort;
                _effortSlider.RegisterCallback<ChangeEvent<int>>(evt =>
                {
                    _effort = (EffortLevel)evt.newValue;
                    ProviderStore.Effort = _effort;
                    UpdateEffortUi();
                });
            }

            // Settings detail wiring.
            if (_detailMenu != null) _detailMenu.clicked += OnDetailMenu;
            if (_apiKeyToggle != null) _apiKeyToggle.clicked += OnApiKeyToggle;
            if (_addModelButton != null) _addModelButton.clicked += OnAddModelOrRefresh;
            if (_saveProviderButton != null) _saveProviderButton.clicked += OnSaveProvider;

            // Window-level shortcut: Ctrl+T cycles the reasoning effort.
            // No TrickleDown arg (defaults to capture phase) so the handler
            // fires on every keydown in the window regardless of which child
            // holds focus — and it sidesteps the TrickleDown.Bubble member.
            rootVisualElement.RegisterCallback<KeyDownEvent>(OnWindowKeyDown);

            // Composer quick-prompt chips: click fills the input (Enter still sends).
            var quick1 = rootVisualElement.Q<Button>("quick-1");
            var quick2 = rootVisualElement.Q<Button>("quick-2");
            var quick3 = rootVisualElement.Q<Button>("quick-3");
            if (quick1 != null) quick1.clicked += () => SendQuickPrompt(QuickPrompts[0]);
            if (quick2 != null) quick2.clicked += () => SendQuickPrompt(QuickPrompts[1]);
            if (quick3 != null) quick3.clicked += () => SendQuickPrompt(QuickPrompts[2]);
            ApplyQuickChipLabels(quick1, quick2, quick3);

            // Spinner animation runs on the element scheduler and only ticks
            // while _busy is true, so nothing animates between chats.
            rootVisualElement.schedule.Execute(() =>
            {
                if (!_busy || _spinner == null) return;
                _spinnerAngle = (_spinnerAngle + 36f) % 360f;
                _spinner.style.rotate = new Rotate(Angle.Degrees(_spinnerAngle));
            }).Every(60);

            // Initial view state: chat visible, settings + popover hidden.
            ShowView(false);
            ShowPopover(false);
            UpdateTrigger();

            SetBusy(false);
            AppendNote("Local Ollama chat — pick a model and type a prompt (Enter to send). " +
                       "Questions are enriched with retrieved project evidence; the model may also " +
                       "run read-only tools (list, search, read, console) and draft code changes as " +
                       "in-memory proposals. The model can never apply changes — you decide: approve a " +
                       "proposal, then use Apply Approved Change (verified backup, compile check, rollback).");
            RefreshProposalPanel();
            if (_proposalPanel != null) _proposalPanel.value = false; // collapsed until a proposal arrives
        }

        private static Label MakeErrorLabel(string text)
        {
            return new Label("[UnityLocalAssistant] " + text)
            {
                style = { color = new Color(0.9f, 0.35f, 0.35f), whiteSpace = WhiteSpace.Normal }
            };
        }

        private void HandleRefreshClicked()
        {
            ScriptSearch.Invalidate(); // pick up scripts edited since the index was built
            ConnectAsync();
        }

        private async void ConnectAsync()
        {
            if (_statusLabel == null || _client == null) return; // UI failed to build
            int generation = _uiGeneration;
            SetStatus("Connecting…", "busy");

            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(ModelRefreshTimeoutMs)))
            {
                bool ok = await _models.RefreshAsync(cts.Token);
                if (generation != _uiGeneration) return; // window rebuilt or closed meanwhile

                if (ok)
                {
                    SetStatus($"Connected — {_models.Models.Count} model(s)", "ok");
                    RefreshOllamaBackedUi();
                }
                else
                {
                    SetStatus("Offline — " + _models.LastError, "fail");
                }
            }
        }

        /// <summary>
        /// Keeps the Ollama-backed UI in sync after a /api/tags refresh: the
        /// built-in provider's selected model stays valid against the live
        /// list, and the trigger / open popover / open settings re-render.
        /// </summary>
        private void RefreshOllamaBackedUi()
        {
            ProviderConfig ollama = ProviderStore.Find(_providers, ProviderStore.BuiltInOllamaId);
            if (ollama != null)
            {
                string resolved = ResolveOllamaModel(ollama);
                if (resolved != null && resolved != ollama.selectedModel)
                {
                    ollama.selectedModel = resolved;
                    ProviderStore.Save(_providers);
                }
            }
            UpdateTrigger();
            if (_popoverOpen) RebuildPopover();
            if (_settingsOpen) RefreshSettingsView();
        }

        // ---- provider selection (ZCode-style) ----

        private void ShowView(bool settings)
        {
            _settingsOpen = settings;
            if (_chatView != null) _chatView.style.display = settings ? DisplayStyle.None : DisplayStyle.Flex;
            if (_settingsView != null) _settingsView.style.display = settings ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OpenSettings()
        {
            ClosePopover();
            ShowView(true);
            if (string.IsNullOrEmpty(_selectedSettingsId)) _selectedSettingsId = _activeProviderId;
            RefreshSettingsView();
        }

        private void BackToChat()
        {
            ShowView(false);
            UpdateTrigger();
        }

        private void TogglePopover()
        {
            ShowPopover(!_popoverOpen);
        }

        private void ShowPopover(bool open)
        {
            _popoverOpen = open;
            if (_popoverOverlay != null) _popoverOverlay.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            if (open)
            {
                RebuildPopover();
                ShowProviderSubmenu(false);
            }
        }

        private void ClosePopover()
        {
            ShowProviderSubmenu(false);
            ShowPopover(false);
        }

        private void OnOverlayClicked(ClickEvent e)
        {
            // Ignore clicks that started on a popover card (they are handled by
            // the card itself); any click on the transparent backdrop closes.
            var v = e.target as VisualElement;
            while (v != null)
            {
                if (v.ClassListContains("model-popover") || v.ClassListContains("provider-submenu")) return;
                v = v.parent;
            }
            ClosePopover();
        }

        private void ShowProviderSubmenu(bool open)
        {
            if (_providerSubmenu == null) return;
            if (open && _providerSubmenuList != null) RebuildProviderSubmenu();
            _providerSubmenu.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void RebuildProviderSubmenu()
        {
            if (_providerSubmenuList == null) return;
            _providerSubmenuList.Clear();
            foreach (ProviderConfig p in _providers)
            {
                bool active = p.id == _activeProviderId;
                _providerSubmenuList.Add(MakeProviderItem(p, active, () => SelectProvider(p.id)));
            }
        }

        private VisualElement MakeProviderItem(ProviderConfig p, bool active, Action onClick)
        {
            var row = new VisualElement();
            row.AddToClassList("provider-item");
            if (active) row.AddToClassList("active");

            var icon = new Label(ProviderIcon(p));
            icon.AddToClassList("pp-icon");
            row.Add(icon);

            var name = new Label(p.name);
            name.AddToClassList("pp-name");
            row.Add(name);

            var badge = new Label("API");
            badge.AddToClassList("badge");
            row.Add(badge);

            if (active)
            {
                var check = new Label("✓");
                check.AddToClassList("model-row-check");
                row.Add(check);
            }

            row.RegisterCallback<ClickEvent>(ev => { ev.StopPropagation(); onClick(); });
            return row;
        }

        private void SelectProvider(string id)
        {
            _activeProviderId = id;
            ProviderStore.ActiveProviderId = id;
            UpdateTrigger();
            RebuildPopover();
        }

        private void RebuildPopover()
        {
            ProviderConfig active = ProviderStore.Find(_providers, _activeProviderId);
            if (active == null) return;
            if (_ppIcon != null) _ppIcon.text = ProviderIcon(active);
            if (_ppName != null) _ppName.text = active.name;
            if (_ppBadge != null) _ppBadge.text = "API";
            RebuildPopoverModels();
            UpdateEffortUi();
        }

        private void RebuildPopoverModels()
        {
            if (_popoverModelsList == null) return;
            _popoverModelsList.Clear();
            ProviderConfig active = ProviderStore.Find(_providers, _activeProviderId);
            if (active == null) return;

            if (active.isBuiltIn)
            {
                if (_models == null || _models.Models.Count == 0)
                {
                    _popoverModelsList.Add(MakePopoverEmpty("No models — is Ollama running? Press ↻ to re-scan."));
                    return;
                }
                foreach (OllamaModelInfo m in _models.Models)
                {
                    var localTags = new List<string> { "Local" };
                    // Phase 9: surface the model size — a ≥4B model auto-resolves
                    // to the Large budget tier, so the badge explains why.
                    if (m.details != null)
                    {
                        string size = (m.details.parameter_size ?? string.Empty).Trim();
                        if (size.Length > 0 && size.Length <= 8)
                            localTags.Add(size.ToUpperInvariant());
                    }
                    bool selected = m.model == active.selectedModel;
                    _popoverModelsList.Add(MakePopoverModelRow(m.name, localTags, selected,
                        () => { active.selectedModel = m.model; ProviderStore.Save(_providers); UpdateTrigger(); RebuildPopover(); }));
                }
            }
            else
            {
                if (active.models == null || active.models.Count == 0)
                {
                    _popoverModelsList.Add(MakePopoverEmpty("No models configured. Open Manage models to add some."));
                    return;
                }
                foreach (ModelEntry me in active.models)
                {
                    bool selected = me.id == active.selectedModel;
                    _popoverModelsList.Add(MakePopoverModelRow(me.id, me.tags ?? new List<string>(), selected,
                        () => { active.selectedModel = me.id; ProviderStore.Save(_providers); UpdateTrigger(); RebuildPopover(); }));
                }
            }
        }

        private VisualElement MakePopoverModelRow(string name, List<string> tags, bool selected, Action onClick)
        {
            var row = new VisualElement();
            row.AddToClassList("model-row-item");
            if (selected) row.AddToClassList("selected");

            var nameLabel = new Label(name);
            nameLabel.AddToClassList("model-row-name");
            row.Add(nameLabel);

            if (tags != null)
            {
                foreach (string tag in tags)
                {
                    if (string.IsNullOrEmpty(tag)) continue;
                    var pill = new Label(tag);
                    pill.AddToClassList("badge");
                    pill.AddToClassList(tag.ToLowerInvariant());
                    row.Add(pill);
                }
            }

            if (selected)
            {
                var check = new Label("✓");
                check.AddToClassList("model-row-check");
                row.Add(check);
            }

            row.RegisterCallback<ClickEvent>(_ => onClick());
            return row;
        }

        private static VisualElement MakePopoverEmpty(string text)
        {
            var l = new Label(text);
            l.AddToClassList("popover-empty");
            return l;
        }

        private void UpdateEffortUi()
        {
            if (_effortSlider != null) _effortSlider.value = (int)_effort;
            if (_effortLevel != null) _effortLevel.text = _effort.ToString();
        }

        private void OnWindowKeyDown(KeyDownEvent evt)
        {
            // Ctrl+T (or Cmd+T) cycles the reasoning effort Low→Medium→High→Max.
            if (evt.keyCode == KeyCode.T && (evt.ctrlKey || evt.commandKey))
            {
                _effort = (EffortLevel)(((int)_effort + 1) % 4);
                ProviderStore.Effort = _effort;
                UpdateEffortUi();
                evt.StopPropagation();
            }
        }

        private void UpdateTrigger()
        {
            if (_modelTrigger == null) return;
            ProviderConfig active = ProviderStore.Find(_providers, _activeProviderId);
            if (active == null) return;
            if (_triggerProvider != null) _triggerProvider.text = active.name;
            if (_triggerIcon != null) _triggerIcon.text = ProviderIcon(active);
            string model = active.isBuiltIn ? ResolveOllamaModel(active) : active.selectedModel;
            if (_triggerModel != null) _triggerModel.text = string.IsNullOrEmpty(model) ? "…" : model;
        }

        private static string ProviderIcon(ProviderConfig p)
        {
            if (p == null) return "◈";
            return p.isBuiltIn ? "⬡" : "◈";
        }

        /// <summary>Resolves the Ollama model to send: the provider's selected
        /// model when it is present in the live list, otherwise the first one.</summary>
        private string ResolveOllamaModel(ProviderConfig p)
        {
            if (_models == null || _models.Models.Count == 0) return null;
            if (!string.IsNullOrEmpty(p.selectedModel))
            {
                foreach (OllamaModelInfo m in _models.Models)
                {
                    if (m.model == p.selectedModel || m.name == p.selectedModel) return m.model;
                }
            }
            return _models.Models[0].model;
        }

        // ---- Model settings view ----

        private void RefreshSettingsView()
        {
            if (_sidebarLocalList == null || _sidebarCustomList == null) return;
            _sidebarLocalList.Clear();
            _sidebarCustomList.Clear();

            foreach (ProviderConfig p in _providers)
            {
                var item = MakeSidebarItem(p, p.id == _selectedSettingsId);
                if (p.isBuiltIn) _sidebarLocalList.Add(item);
                else _sidebarCustomList.Add(item);
            }
            PopulateDetailPanel(_selectedSettingsId);
        }

        private VisualElement MakeSidebarItem(ProviderConfig p, bool selected)
        {
            var row = new VisualElement();
            row.AddToClassList("sidebar-item");
            if (selected) row.AddToClassList("selected");

            var icon = new Label(ProviderIcon(p));
            icon.AddToClassList("pp-icon");
            row.Add(icon);

            var name = new Label(p.name);
            name.AddToClassList("pp-name");
            row.Add(name);

            var dot = new VisualElement();
            dot.AddToClassList("dot");
            dot.AddToClassList(SidebarDotClass(p));
            row.Add(dot);

            row.RegisterCallback<ClickEvent>(_ => { _selectedSettingsId = p.id; RefreshSettingsView(); });
            return row;
        }

        private string SidebarDotClass(ProviderConfig p)
        {
            if (!p.isEnabled) return "disabled";
            if (p.isBuiltIn) return _models != null && _models.IsConnected ? "ready" : "incomplete";
            return ProviderStore.IsReady(p) ? "ready" : "incomplete";
        }

        private void PopulateDetailPanel(string id)
        {
            if (_detailName == null) return;
            _apiKeyRevealed = false;

            ProviderConfig p = ProviderStore.Find(_providers, id);
            if (p == null)
            {
                _detailName.value = string.Empty;
                if (_baseUrlField != null) _baseUrlField.value = string.Empty;
                if (_apiKeyField != null) _apiKeyField.value = string.Empty;
                if (_modelListBox != null) _modelListBox.Clear();
                if (_detailStatus != null) _detailStatus.text = string.Empty;
                PopulateBudgetFields(null);
                return;
            }

            bool isBuiltin = p.isBuiltIn;
            if (_detailIcon != null) _detailIcon.text = ProviderIcon(p);
            _detailName.value = p.name;
            _detailName.SetEnabled(!isBuiltin);
            _detailName.tooltip = isBuiltin ? "Built-in local provider (read-only)" : "Provider name";
            if (_detailEnable != null) { _detailEnable.value = p.isEnabled; _detailEnable.SetEnabled(!isBuiltin); }
            if (_detailMenu != null) _detailMenu.SetEnabled(!isBuiltin);

            if (_baseUrlField != null)
            {
                _baseUrlField.value = p.baseUrl;
                // Note: BaseTextField has no placeholder property in this UI
                // Toolkit build (placeholderValue belongs to DropdownField);
                // the field's UXML label carries the hint instead.
                _baseUrlField.SetEnabled(!isBuiltin);
            }

            if (_formatDropdown != null)
            {
                _formatDropdown.choices = ProviderStore.ApiFormatNames;
                _formatDropdown.index = (int)p.apiFormat;
                _formatDropdown.SetEnabled(!isBuiltin);
            }

            // API key block is hidden for the local Ollama provider.
            bool showKey = !isBuiltin;
            if (_fieldApikeyLabel != null) _fieldApikeyLabel.style.display = showKey ? DisplayStyle.Flex : DisplayStyle.None;
            if (_apiKeyField != null)
            {
                _apiKeyField.value = showKey ? MaskedKey(ProviderStore.EffectiveApiKey(p)) : string.Empty;
                _apiKeyField.isPasswordField = true;
                _apiKeyField.SetEnabled(showKey);
            }
            if (_apiKeyToggle != null)
            {
                _apiKeyToggle.text = "👁";
                _apiKeyToggle.style.display = showKey ? DisplayStyle.Flex : DisplayStyle.None;
            }
            if (_apikeyNote != null) _apikeyNote.style.display = showKey ? DisplayStyle.Flex : DisplayStyle.None;

            if (_addModelButton != null)
            {
                _addModelButton.text = isBuiltin ? "↻ Refresh Ollama Models" : "+ Add model";
                _addModelButton.SetEnabled(!isBuiltin);
            }
            PopulateBudgetFields(p);
            RebuildDetailModelList(p);

            // Phase 9: the save button now also stores the Context & budget
            // foldout for the built-in Ollama provider (its other fields stay
            // disabled/read-only, so saving them is a no-op).
            if (_saveProviderButton != null) _saveProviderButton.SetEnabled(true);
            UpdateDetailStatus(p);
        }

        /// <summary>
        /// Phase 9: the tier the auto-detection would pick for the provider's
        /// currently selected model. Cloud (custom) providers are always
        /// Large; local Ollama models come from their /api/tags
        /// parameter_size (≥4B → Large, below/undeterminable → Compact).
        /// </summary>
        private BudgetTier AutoTierForProvider(ProviderConfig p)
        {
            if (p == null) return BudgetTier.Compact;
            if (!p.isBuiltIn) return BudgetTier.Large;

            OllamaModelInfo m = null;
            if (_models != null && !string.IsNullOrEmpty(p.selectedModel))
            {
                foreach (OllamaModelInfo cand in _models.Models)
                {
                    if (cand.model == p.selectedModel || cand.name == p.selectedModel) { m = cand; break; }
                }
            }
            if (m == null && _models != null && _models.Models.Count > 0) m = _models.Models[0];
            if (m == null || m.details == null) return BudgetTier.Compact;
            float billions = AssistantBudget.ParseParameterSizeB(m.details.parameter_size);
            return AssistantBudget.TierForParameterSize(billions);
        }

        /// <summary>
        /// Writes the detail-panel budget fields from a provider config and
        /// refreshes the "→ effective" line. Called when the selected provider
        /// changes in the settings view.
        /// </summary>
        private void PopulateBudgetFields(ProviderConfig p)
        {
            if (_budgetTierDropdown == null && _budgetNumCtx == null) return;
            if (p == null) { if (_budgetEffectiveLabel != null) _budgetEffectiveLabel.text = string.Empty; return; }

            if (_budgetTierDropdown != null)
            {
                // index 0 = Auto, 1 = Compact, 2 = Large; budgetOverride -1/0/1.
                int idx = p.budgetOverride == 0 ? 1 : p.budgetOverride == 1 ? 2 : 0;
                _budgetTierDropdown.index = idx;
            }
            if (_budgetNumCtx != null) _budgetNumCtx.value = p.numCtx;
            if (_budgetNumPredict != null) _budgetNumPredict.value = p.numPredict;
            if (_budgetMaxToolTurns != null) _budgetMaxToolTurns.value = p.maxToolTurns;
            if (_budgetMaxToolResultChars != null) _budgetMaxToolResultChars.value = p.maxToolResultChars;
            if (_budgetRetrievalChars != null) _budgetRetrievalChars.value = p.retrievalBudgetChars;
            UpdateBudgetEffectiveLabel();
        }

        /// <summary>
        /// Previews the resolved budget from the CURRENT field values (not yet
        /// saved) so the user sees exactly what a turn would use before
        /// clicking Save.
        /// </summary>
        private void UpdateBudgetEffectiveLabel()
        {
            if (_budgetEffectiveLabel == null) return;
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (p == null) { _budgetEffectiveLabel.text = string.Empty; return; }

            BudgetTier auto = AutoTierForProvider(p);
            int overrideVal = _budgetTierDropdown != null ? _budgetTierDropdown.index : 0;
            overrideVal = overrideVal == 0 ? -1 : overrideVal - 1; // 1→0, 2→1
            if (p != null) p.budgetOverride = overrideVal;

            var b = AssistantBudget.Resolve(
                overrideVal >= 0 ? (BudgetTier)overrideVal : auto,
                _budgetNumCtx != null ? _budgetNumCtx.value : p.numCtx,
                _budgetNumPredict != null ? _budgetNumPredict.value : p.numPredict,
                _budgetMaxToolTurns != null ? _budgetMaxToolTurns.value : p.maxToolTurns,
                _budgetMaxToolResultChars != null ? _budgetMaxToolResultChars.value : p.maxToolResultChars,
                _budgetRetrievalChars != null ? _budgetRetrievalChars.value : p.retrievalBudgetChars);

            _budgetEffectiveLabel.text = "→ " + b.NumCtx + " ctx, " + b.NumPredict + " predict, " +
                b.MaxToolTurns + " tool turns, " + b.MaxToolResultChars + " chars/result, " +
                b.RetrievalBudgetChars + " chars retrieval" +
                (p.isBuiltIn ? "  (auto tier: " + ProviderStore.DescribeAutoTier(auto) + ")" : "");
        }

        private void RebuildDetailModelList(ProviderConfig p)
        {
            if (_modelListBox == null) return;
            _modelListBox.Clear();
            _addModelEditor = null;

            if (p.isBuiltIn)
            {
                if (_models == null || _models.Models.Count == 0)
                {
                    _modelListBox.Add(MakeDetailModelEmpty("No models — is Ollama running? Press ↻ Refresh Ollama Models."));
                    return;
                }
                foreach (OllamaModelInfo m in _models.Models)
                {
                    var localTags = new List<string> { "Local" };
                    // Phase 9: same size badge as the model selector popover.
                    if (m.details != null)
                    {
                        string size = (m.details.parameter_size ?? string.Empty).Trim();
                        if (size.Length > 0 && size.Length <= 8)
                            localTags.Add(size.ToUpperInvariant());
                    }
                    _modelListBox.Add(MakeDetailModelItem(m.name, localTags, false, null));
                }
                return;
            }

            if (p.models == null || p.models.Count == 0)
            {
                _modelListBox.Add(MakeDetailModelEmpty("No models are configured. Add a model to use it in chat."));
                return;
            }
            foreach (ModelEntry me in p.models)
            {
                _modelListBox.Add(MakeDetailModelItem(me.id, me.tags, true, () =>
                {
                    p.models.Remove(me);
                    if (p.selectedModel == me.id)
                        p.selectedModel = p.models.Count > 0 ? p.models[0].id : string.Empty;
                    ProviderStore.Save(_providers);
                    RebuildDetailModelList(p);
                    UpdateDetailStatus(p);
                    RefreshSettingsView();
                }));
            }
        }

        private VisualElement MakeDetailModelItem(string name, List<string> tags, bool deletable, Action onDelete)
        {
            var row = new VisualElement();
            row.AddToClassList("provider-model-item");

            var nameLabel = new Label(name);
            nameLabel.AddToClassList("model-row-name");
            row.Add(nameLabel);

            if (tags != null)
            {
                foreach (string tag in tags)
                {
                    if (string.IsNullOrEmpty(tag)) continue;
                    var pill = new Label(tag);
                    pill.AddToClassList("badge");
                    pill.AddToClassList(tag.ToLowerInvariant());
                    row.Add(pill);
                }
            }

            if (deletable && onDelete != null)
            {
                var del = new Button(() => onDelete()) { text = "×" };
                del.AddToClassList("provider-model-del");
                del.tooltip = "Remove model";
                row.Add(del);
            }
            return row;
        }

        private static VisualElement MakeDetailModelEmpty(string text)
        {
            var l = new Label(text);
            l.AddToClassList("model-list-empty");
            return l;
        }

        private void UpdateDetailStatus(ProviderConfig p)
        {
            if (_detailStatus == null) return;
            _detailStatus.RemoveFromClassList("ready");
            _detailStatus.RemoveFromClassList("incomplete");
            _detailStatus.RemoveFromClassList("disabled");
            if (p == null) { _detailStatus.text = string.Empty; return; }

            if (p.isBuiltIn)
            {
                bool connected = _models != null && _models.IsConnected;
                _detailStatus.text = connected ? "Local server connected" : "Local server not reachable — press ↻";
                _detailStatus.AddToClassList(connected ? "ready" : "incomplete");
                return;
            }
            if (!p.isEnabled) { _detailStatus.text = "Disabled"; _detailStatus.AddToClassList("disabled"); return; }

            string msg = ProviderStore.ReadinessMessage(p);
            _detailStatus.text = msg;
            _detailStatus.AddToClassList(msg == "Ready" ? "ready" : "incomplete");
        }

        private void OnSaveProvider()
        {
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (p == null) return;

            // Phase 9: the Context & budget foldout applies to the built-in
            // Ollama provider too, so read it before the built-in early-out.
            if (_budgetTierDropdown != null)
            {
                int idx = _budgetTierDropdown.index; // 0=Auto, 1=Compact, 2=Large
                p.budgetOverride = idx == 0 ? -1 : idx - 1;
            }
            if (_budgetNumCtx != null) p.numCtx = Mathf.Max(0, _budgetNumCtx.value);
            if (_budgetNumPredict != null) p.numPredict = Mathf.Max(0, _budgetNumPredict.value);
            if (_budgetMaxToolTurns != null) p.maxToolTurns = Mathf.Max(0, _budgetMaxToolTurns.value);
            if (_budgetMaxToolResultChars != null) p.maxToolResultChars = Mathf.Max(0, _budgetMaxToolResultChars.value);
            if (_budgetRetrievalChars != null) p.retrievalBudgetChars = Mathf.Max(0, _budgetRetrievalChars.value);

            if (p.isBuiltIn)
            {
                ProviderStore.Save(_providers);
                AppendNote("Ollama budget settings saved.");
                return;
            }

            if (_detailName != null)
                p.name = string.IsNullOrWhiteSpace(_detailName.value) ? "New provider" : _detailName.value.Trim();
            if (_baseUrlField != null) p.baseUrl = _baseUrlField.value.Trim();
            if (_formatDropdown != null) p.apiFormat = (ApiFormat)Mathf.Clamp(_formatDropdown.index, 0, ProviderStore.ApiFormatNames.Count - 1);
            // Unity 6 Toggle has no value-changed event, so read it here at the
            // single decision point (save).
            if (_detailEnable != null) p.isEnabled = _detailEnable.value;

            if (_apiKeyField != null)
            {
                string key = _apiKeyField.value;
                // A masked placeholder ("••••xxxx") means "leave the stored key
                // unchanged"; anything else (including empty) is stored literally.
                if (key.IndexOf("•", StringComparison.Ordinal) < 0) p.apiKey = key;
            }

            ProviderStore.Save(_providers);
            UpdateTrigger();
            RefreshSettingsView();
            AppendNote("Provider '" + p.name + "' saved." +
                       (ProviderStore.IsReady(p) ? "" : " It is still incomplete — see the status below."));
        }

        private void OnAddModelOrRefresh()
        {
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (p == null) return;
            if (p.isBuiltIn) { ConnectAsync(); return; }
            OnAddModel();
        }

        private void OnAddModel()
        {
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (p == null || p.isBuiltIn || _modelListBox == null) return;
            if (_addModelEditor != null) return; // editor already showing

            var editor = new VisualElement();
            editor.AddToClassList("add-model-editor");
            editor.style.flexDirection = FlexDirection.Row;
            editor.style.marginTop = new Length(4);

            // BaseTextField has no placeholder property in this UI Toolkit
            // build, so an inline label carries the hint instead.
            var hint = new Label("model id (e.g. qwen3.5:4b)");
            hint.AddToClassList("add-model-hint");

            var field = new TextField();
            field.style.flexGrow = 1;
            field.style.flexShrink = 1;
            field.style.minWidth = 0;
            editor.Add(hint);
            editor.Add(field);

            var addButton = new Button(() =>
            {
                string id = field.value.Trim();
                if (!string.IsNullOrEmpty(id) && p.models.Find(m => m.id == id) == null)
                {
                    p.models.Add(new ModelEntry(id));
                    if (string.IsNullOrEmpty(p.selectedModel)) p.selectedModel = id;
                    ProviderStore.Save(_providers);
                }
                _addModelEditor = null;
                RebuildDetailModelList(p);
                UpdateDetailStatus(p);
                RefreshSettingsView();
            }) { text = "Add" };

            var cancelButton = new Button(() =>
            {
                _addModelEditor = null;
                RebuildDetailModelList(p);
            }) { text = "Cancel" };

            editor.Add(addButton);
            editor.Add(cancelButton);
            _modelListBox.Add(editor);
            _addModelEditor = editor;
            field.Focus();
        }

        private void OnApiKeyToggle()
        {
            _apiKeyRevealed = !_apiKeyRevealed;
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (_apiKeyField != null)
            {
                string key = p != null ? ProviderStore.EffectiveApiKey(p) : string.Empty;
                _apiKeyField.value = _apiKeyRevealed ? key : MaskedKey(key);
                _apiKeyField.isPasswordField = !_apiKeyRevealed;
            }
            if (_apiKeyToggle != null) _apiKeyToggle.text = _apiKeyRevealed ? "🙈" : "👁";
        }

        private void OnDetailMenu()
        {
            ProviderConfig p = ProviderStore.Find(_providers, _selectedSettingsId);
            if (p == null || p.isBuiltIn || _detailMenu == null) return;
            ShowContextMenu(_detailMenu, new[] { "Duplicate", "Delete" }, idx =>
            {
                if (idx == 0) DuplicateProvider(p);
                else DeleteProvider(p);
            });
        }

        private void OnAddProvider()
        {
            var p = new ProviderConfig
            {
                id = "prov-" + Guid.NewGuid().ToString("N").Substring(0, 12),
                name = "New provider",
                baseUrl = string.Empty,
                apiFormat = ApiFormat.OpenAICompatible,
                apiKey = string.Empty,
                isEnabled = true,
                isBuiltIn = false,
            };
            _providers.Add(p);
            ProviderStore.Save(_providers);
            _selectedSettingsId = p.id;
            RefreshSettingsView();
        }

        private void DuplicateProvider(ProviderConfig src)
        {
            var copy = src.Clone();
            copy.id = "prov-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            copy.name = src.name + " (copy)";
            copy.isBuiltIn = false;
            _providers.Add(copy);
            ProviderStore.Save(_providers);
            _selectedSettingsId = copy.id;
            UpdateTrigger();
            RefreshSettingsView();
        }

        private void DeleteProvider(ProviderConfig p)
        {
            if (p == null || p.isBuiltIn) return;
            bool confirmed = EditorUtility.DisplayDialog(
                "Delete provider",
                "Delete provider '" + p.name + "'? Its configured models will be removed.",
                "Delete", "Cancel");
            if (!confirmed) return;

            _providers.Remove(p);
            ProviderStore.Save(_providers);
            if (_activeProviderId == p.id) _activeProviderId = ProviderStore.BuiltInOllamaId;
            ProviderStore.ActiveProviderId = _activeProviderId;
            if (_selectedSettingsId == p.id) _selectedSettingsId = ProviderStore.BuiltInOllamaId;
            UpdateTrigger();
            RefreshSettingsView();
        }

        // ---- tiny floating context menu (Duplicate / Delete) ----

        private void ShowContextMenu(VisualElement anchor, string[] items, Action<int> onPick)
        {
            HideContextMenu();
            if (anchor == null) return;

            var menu = new VisualElement();
            menu.AddToClassList("context-menu");

            Rect rootRect = rootVisualElement.worldBound;
            Rect anchorRect = anchor.worldBound;
            menu.style.top = new Length(anchorRect.yMax - rootRect.yMin);
            menu.style.left = new Length(anchorRect.xMax - rootRect.xMin - 120);

            for (int i = 0; i < items.Length; i++)
            {
                int idx = i;
                var item = new Button(() =>
                {
                    HideContextMenu();
                    onPick(idx);
                }) { text = items[i] };
                item.AddToClassList("context-menu-item");
                menu.Add(item);
            }
            rootVisualElement.Add(menu);
            _contextMenu = menu;
        }

        private void HideContextMenu()
        {
            if (_contextMenu != null)
            {
                _contextMenu.RemoveFromHierarchy();
                _contextMenu = null;
            }
        }

        private static string MaskedKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            string tail = key.Length <= 4 ? key : key.Substring(key.Length - 4);
            return "••••" + tail;
        }

        // ---- send / generation (provider resolved at the single decision point) ----

        private void ApplyQuickChipLabels(Button quick1, Button quick2, Button quick3)
        {
            if (quick1 != null) quick1.text = "⚠ " + QuickPrompts[0];
            if (quick2 != null) quick2.text = "⌗ " + QuickPrompts[1];
            if (quick3 != null) quick3.text = "🏎 " + QuickPrompts[2];
        }

        private void SendQuickPrompt(string prompt)
        {
            if (_busy) { CancelChat(); return; }
            _input.value = prompt;
            OnSendClicked();
        }

        private void OnSendClicked()
        {
            if (_busy) { CancelChat(); return; }

            string prompt = _input.value;
            if (string.IsNullOrWhiteSpace(prompt) && _pendingImages.Count == 0) return;

            // A text-only model cannot see the attachments: block the send
            // before anything is added to the conversation, so no turn is lost.
            if (_pendingImages.Count > 0 && !ModelLooksVisionCapable())
            {
                AppendError("The selected model is text-only — it cannot read image attachments. " +
                            "Pick a vision model (e.g. llava, minicpm-v, qwen2.5vl) first, or remove the " +
                            "attachment (×).");
                return;
            }

            // Resolve the active provider + model here, once, for the whole turn.
            ProviderConfig active = ProviderStore.Find(_providers, _activeProviderId);
            if (active == null)
            {
                AppendNote("No provider selected — open Model settings (⚙).");
                return;
            }

            string model;
            IChatProvider provider;

            if (active.isBuiltIn)
            {
                model = ResolveOllamaModel(active);
                if (model == null)
                {
                    AppendNote("No model selected — check the Ollama connection, then press ↻.");
                    return;
                }
                provider = _client;
            }
            else
            {
                if (!active.isEnabled)
                {
                    AppendNote("Provider '" + active.name + "' is disabled — enable it in Model settings.");
                    return;
                }
                model = active.selectedModel;
                if (string.IsNullOrEmpty(model))
                {
                    AppendNote("No model selected for '" + active.name + "' — add one in Model settings.");
                    return;
                }
                RebuildCloudClientFor(active);
                if (_cloudClient == null || !_cloudClient.IsConfigured)
                {
                    AppendNote("Provider '" + active.name + "' not configured — set a base URL + API key, then Save.");
                    return;
                }
                provider = _cloudClient;
            }

            _input.value = string.Empty;
            // The visible bubble shows the question text plus a compact
            // attachment summary; the outgoing message carries the raw base64
            // payloads (never rendered in the UI).
            string shownPrompt = _pendingImageNames.Count > 0
                ? prompt + "\n📎 " + string.Join(", ", _pendingImageNames)
                : prompt;
            AppendUserMessage(shownPrompt);

            // Phase 9: resolve the turn's context budget once — from the
            // model's tier (auto or override) plus the provider's per-field
            // overrides — and rebuild the conversation's system prompt with
            // the live num_ctx so the instructions match the request.
            BudgetTier autoTier = AutoTierForProvider(active);
            AssistantBudget budget = ProviderStore.EffectiveBudget(active, autoTier);
            var sys = (OllamaChatMessage)_conversation[0];
            sys.content = SystemPrompts.ForModel(model, budget.NumCtx);

            // Task E: enrich the question with retrieved project evidence. The
            // visible bubble shows the original question; only the message sent
            // to the model carries the evidence block.
            string evidence = ContextRetriever.BuildEvidence(prompt, budget.RetrievalBudgetChars);
            string enriched = evidence != null ? evidence + "\n\nUSER QUESTION: " + prompt : prompt;
            var userMessage = new OllamaChatMessage("user", enriched);

            // Attach the pending images to THIS message only: the payload is
            // read once at send time, and the pending lists are cleared so the
            // next question starts without stale base64 blobs.
            if (_pendingImages.Count > 0)
            {
                userMessage.images = new List<string>(_pendingImages);
                userMessage.content = userMessage.content +
                    "\n\n[The user attached " + _pendingImages.Count + " image(s): " +
                    string.Join(", ", _pendingImageNames) +
                    " — inspect the attached image(s) and reference them in your answer.]";
                Debug.Log("[UnityLocalAssistant] sending " + userMessage.images.Count +
                          " image attachment(s) (" + (userMessage.images[0].Length / 1024) +
                          " KB largest) with the question.");
            }
            _pendingImages.Clear();
            _pendingImageNames.Clear();
            RebuildAttachmentStrip();
            _conversation.Add(userMessage);

            GenerateReplyAsync(model, evidence, provider, budget);
        }

        // ---- image attachments ----

        /// <summary>
        /// Heuristic the UI uses BEFORE sending: the provider's model list is
        /// plain strings (no capability flags on either wire), so the model id
        /// is pattern-matched against known vision families. A mismatch still
        /// gets through to the model — a text model simply ignores the
        /// "images" field — but the common case is caught with a clear message.
        /// </summary>
        private bool ModelLooksVisionCapable()
        {
            ProviderConfig active = ProviderStore.Find(_providers, _activeProviderId);
            string model = active != null
                ? (active.isBuiltIn ? ResolveOllamaModel(active) : active.selectedModel)
                : null;
            if (string.IsNullOrEmpty(model)) return true; // no way to check — let it through

            string lower = model.ToLowerInvariant();
            string[] visionMarkers = { "llava", "llama-3.2-vision", "llama-3.2-11b-vision",
                "llama-3.2-90b-vision", "minicpm-v", "qwen2-vl", "qwen2.5-vl", "qwen2vl",
                "qwen2.5vl", "gemini", "vision", "-v:" };
            foreach (string marker in visionMarkers)
            {
                if (lower.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private void OnAttachClicked()
        {
            if (_busy) return;
            if (_pendingImages.Count >= MaxImageAttachments)
            {
                AppendNote("Up to " + MaxImageAttachments + " image attachments per question.");
                return;
            }

            // Open the dialog in the scene folder if there is one, else the
            // project root — where a Unity dev keeps their screenshots.
            string startDir = string.IsNullOrEmpty(EditorSceneManager.GetActiveScene().path)
                ? Application.dataPath
                : System.IO.Path.GetDirectoryName(EditorSceneManager.GetActiveScene().path);

            string path = EditorUtility.OpenFilePanel(
                "Attach an image", startDir ?? string.Empty, "png;jpg;jpeg;webp;bmp");
            if (string.IsNullOrEmpty(path)) return;
            AddImageAttachment(path);
        }

        private void OnInputKeyDownForPaste(KeyDownEvent evt)
        {
            // Paste while the composer is focused: take the clipboard image
            // (e.g. a Win+Shift+S screenshot) and attach it. Text pastes pass
            // through untouched. KeyDownEvent has no displayString, so detect
            // paste by Ctrl/Cmd+V.
            bool isPaste = (evt.ctrlKey || evt.commandKey) && evt.keyCode == KeyCode.V;
            if (!isPaste) return;
            if (_busy) return;
            if (_pendingImages.Count >= MaxImageAttachments)
            {
                AppendNote("Up to " + MaxImageAttachments + " image attachments per question.");
                return;
            }

            string error;
            byte[] png = ClipboardImage.GetPng(out error);
            if (png == null || png.Length == 0)
            {
                AppendNote("No image on the clipboard — " + (error ?? "nothing was attached.") +
                           " Text pastes still work as usual.");
                return;
            }
            if (png.Length > MaxImageBytes)
            {
                AppendNote("Clipboard image is too large (max " + (MaxImageBytes / 1024 / 1024) + " MB).");
                return;
            }

            _pendingImageNames.Add("clipboard.png");
            _pendingImages.Add(System.Convert.ToBase64String(png));
            RebuildAttachmentStrip();
        }

        private void AddImageAttachment(string path)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (Array.IndexOf(ImageExtensions, ext) < 0)
            {
                AppendError("Not an image file: " + path +
                            " (supported: " + string.Join(", ", ImageExtensions) + ")");
                return;
            }

            byte[] bytes;
            try { bytes = System.IO.File.ReadAllBytes(path); }
            catch (Exception ex)
            {
                AppendError("Could not read " + System.IO.Path.GetFileName(path) + ": " + ex.Message);
                return;
            }
            if (bytes.Length == 0)
            {
                AppendError(System.IO.Path.GetFileName(path) + " is empty.");
                return;
            }
            if (bytes.Length > MaxImageBytes)
            {
                AppendError(System.IO.Path.GetFileName(path) + " is " + (bytes.Length / 1024 / 1024) +
                            " MB — the attachment limit is " + (MaxImageBytes / 1024 / 1024) + " MB.");
                return;
            }

            _pendingImageNames.Add(System.IO.Path.GetFileName(path));
            _pendingImages.Add(System.Convert.ToBase64String(bytes));
            RebuildAttachmentStrip();
            Debug.Log("[UnityLocalAssistant] attached " + System.IO.Path.GetFileName(path) +
                      " (" + (bytes.Length / 1024) + " KB).");
        }

        private void RebuildAttachmentStrip()
        {
            if (_attachmentStrip == null) return;
            _attachmentStrip.Clear();
            _attachmentStrip.style.display = _pendingImageNames.Count > 0
                ? DisplayStyle.Flex : DisplayStyle.None;

            for (int i = 0; i < _pendingImageNames.Count; i++)
            {
                int idx = i;
                string name = _pendingImageNames[i];

                var chip = new VisualElement();
                chip.AddToClassList("attachment-chip");

                var label = new Label("🖼 " + name);
                label.AddToClassList("attachment-name");
                label.tooltip = name;
                chip.Add(label);

                var remove = new Button(() => RemoveImageAttachment(idx)) { text = "×" };
                remove.AddToClassList("attachment-remove");
                remove.tooltip = "Remove attachment";
                chip.Add(remove);

                _attachmentStrip.Add(chip);
            }
        }

        private void RemoveImageAttachment(int index)
        {
            if (index < 0 || index >= _pendingImages.Count) return;
            _pendingImages.RemoveAt(index);
            _pendingImageNames.RemoveAt(index);
            RebuildAttachmentStrip();
        }

        private void ClearAttachments()
        {
            if (_pendingImages.Count == 0 && _pendingImageNames.Count == 0) return;
            _pendingImages.Clear();
            _pendingImageNames.Clear();
            RebuildAttachmentStrip();
        }

        /// <summary>(Re)creates the custom-provider client for <paramref name="p"/>,
        /// reusing the existing HttpClient when the provider has not changed.</summary>
        private void RebuildCloudClientFor(ProviderConfig p)
        {
            string fp = p.id + "|" + p.baseUrl + "|" + ProviderStore.EffectiveApiKey(p);
            if (fp == _cloudFingerprint && _cloudClient != null) return;
            if (_cloudClient != null) { _cloudClient.Dispose(); _cloudClient = null; }
            _cloudClient = new OpenAIClient(p.baseUrl, ProviderStore.EffectiveApiKey(p));
            _cloudFingerprint = fp;
        }

        private async void GenerateReplyAsync(string model, string evidence, IChatProvider provider,
            AssistantBudget budget)
        {
            int generation = _uiGeneration;
            // The provider for this whole turn is fixed at the start so a
            // mid-loop provider switch cannot split one conversation across
            // backends.
            _streamingText = string.Empty;
            _content = null;
            _lastStreamRenderUtc = DateTime.MinValue;
            SetBusy(true);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            _chatCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(ChatTimeoutMs));

            try
            {
                string toolsJson = ToolRegistry.BuildToolsJson();
                int proposalsBefore = ChangeProposalManager.Instance.Count;

                for (int turn = 0; turn < budget.MaxToolTurns; turn++)
                {
                    ChatTurnResult result = await provider.SendChatAsync(
                        model, _conversation, OnStreamingToken, _chatCts.Token, toolsJson,
                        budget.NumCtx, budget.NumPredict);
                    if (generation != _uiGeneration) return;

                    // Jika ternyata respons tersebut berisi JSON tool call mentah,
                    // buang dari streaming text dan kosongkan bubble-nya (akan
                    // di-render ulang oleh streaming token berikutnya).
                    if (_streamingText != null &&
                        _streamingText.Contains("\"name\"") && _streamingText.Contains("\"arguments\""))
                    {
                        _streamingText = string.Empty;
                        if (_content != null) _content.Clear();
                    }
                    FlushStream(); // render the final text of this turn
                    if (result.ToolCalls.Count == 0)
                    {
                        if (result.Content.Length > 0)
                        {
                            _conversation.Add(new OllamaChatMessage("assistant", result.Content));
                        }
                        else
                        {
                            AppendNote($"Model ({model}) mengembalikan respons kosong (0 karakter, {watch.Elapsed.TotalSeconds:0.#}s).");
                        }

                        Debug.Log($"[UnityLocalAssistant] {model} replied ({result.Content.Length} chars, " +
                                  $"{watch.Elapsed.TotalSeconds:0.#}s).");
                        break;
                    }

                    // The model asked for tools: run them (validated, read-only),
                    // surface the activity, then loop for the grounded answer.
                    if (result.Content.Length > 0)
                        _conversation.Add(new OllamaChatMessage("assistant", result.Content));

                    // Record the assistant's tool calls so the cloud provider can
                    // pair each result with its call id on the next turn. (Ollama
                    // ignores tool_calls / tool_call_id on send and pairs by
                    // tool_name, so this is a no-op for local.)
                    var assistantMsg = new OllamaChatMessage("assistant", result.Content);
                    assistantMsg.tool_calls = new List<OllamaToolCall>();
                    foreach (ToolCallRequest call in result.ToolCalls)
                    {
                        var fn = new OllamaToolFunction
                        {
                            name = call.Name,
                            argumentsJson = string.IsNullOrEmpty(call.ArgumentsJson) ? "{}" : call.ArgumentsJson
                        };
                        assistantMsg.tool_calls.Add(new OllamaToolCall
                        {
                            id = call.Id,
                            function = fn
                        });
                    }
                    _conversation.Add(assistantMsg);

                    foreach (ToolCallRequest call in result.ToolCalls)
                    {
                        ToolOutcome outcome;
                        string toolError;
                        bool ok;

                        if (call.Name == "run_unity_tests")
                        {
                            var asyncRes = await ToolRegistry.ExecuteRunUnityTestsAsync(call.ArgumentsJson);
                            if (generation != _uiGeneration) return;
                            ok = asyncRes.ok;
                            outcome = asyncRes.outcome;
                            toolError = asyncRes.error;
                        }
                        else
                        {
                            ok = ToolRegistry.TryExecute(call.Name, call.ArgumentsJson, out outcome, out toolError);
                        }

                        AppendToolActivity(call.Name, ok ? outcome.Display : "failed — " + toolError);
                        string payload = ok ? TruncateForModel(outcome.ForModel, budget.MaxToolResultChars)
                                           : "TOOL ERROR: " + toolError;
                        var toolMessage = new OllamaChatMessage("tool", payload);
                        toolMessage.tool_name = call.Name;
                        toolMessage.name = call.Name;
                        // OpenAI pairing: reference the call this result answers.
                        toolMessage.tool_call_id = !string.IsNullOrEmpty(call.Id) ? call.Id : call.Name;
                        _conversation.Add(toolMessage);
                    }

                    if (turn == budget.MaxToolTurns - 1)
                        AppendNote("Tool loop limit reached (" + budget.MaxToolTurns +
                                   " turns) — answering with what was gathered so far.");

                    // Phase 4B: surface newly registered proposals in the panel.
                    RefreshProposalPanel();
                    if (ChangeProposalManager.Instance.Count > proposalsBefore)
                    {
                        if (_proposalPanel != null) _proposalPanel.value = true;
                        proposalsBefore = ChangeProposalManager.Instance.Count;
                    }
                }

                if (evidence != null && generation == _uiGeneration)
                    AppendEvidenceFoldout(evidence);
            }
            catch (OperationCanceledException)
            {
                if (generation == _uiGeneration) AppendNote("Generation cancelled.");
            }
            catch (Exception ex)
            {
                if (generation != _uiGeneration) return;

                AppendError(ex.Message);
                // Drop the dangling user turn so the next send isn't polluted
                // by an unanswered message in the conversation history.
                if (_conversation[_conversation.Count - 1].role == "user")
                    _conversation.RemoveAt(_conversation.Count - 1);
            }
            finally
            {
                if (generation == _uiGeneration)
                {
                    SetBusy(false);
                    _streamingText = null;
                    _content = null;
                    if (_chatCts != null) { _chatCts.Dispose(); _chatCts = null; }
                    ScrollToEnd();
                }
            }
        }

        private void OnStreamingToken(string token)
        {
            if (_content == null) _content = AppendAssistantMessage();
            _streamingText += token;

            // Throttled re-render: full markdown rebuilds per token are too
            // heavy for UI Toolkit; 60ms keeps the tail visible and cheap.
            var now = DateTime.UtcNow;
            if ((now - _lastStreamRenderUtc).TotalMilliseconds < StreamRenderIntervalMs) return;
            _lastStreamRenderUtc = now;
            FlushStream();
        }

        /// <summary>
        /// Renders _streamingText into _content (clearing it first) and scrolls
        /// to the bottom. Called from the streaming callback (throttled) and
        /// once per tool-loop turn / at turn end (always renders).
        /// </summary>
        private void FlushStream()
        {
            if (_content == null || _streamingText == null) return;
            _content.Clear();
            AssistantMarkdown.RenderInto(_content, _streamingText);
            ScrollToEnd();
        }

        private static string TruncateForModel(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text ?? string.Empty;
            return text.Substring(0, maxChars) + "\n[…truncated to fit model context]";
        }

        private void CancelChat()
        {
            if (_chatCts != null) _chatCts.Cancel();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            if (_busyRow != null) _busyRow.style.display = busy ? DisplayStyle.Flex : DisplayStyle.None;
            _sendButton.text = busy ? "Stop" : "Send";
            _sendButton.tooltip = busy ? "Cancel the running generation" : "Send prompt (Enter)";
            if (_modelTrigger != null) _modelTrigger.SetEnabled(!busy);
            _clearButton.SetEnabled(!busy);
        }

        private void OnClearClicked()
        {
            if (_busy) return; // button is disabled while generating anyway
            _conversation = NewConversation();
            _streamingText = null;
            _content = null;
            _toolActivity.Clear();
            ClearAttachments();
            _history.Clear();
            AppendNote("Conversation cleared.");
        }

        private void OnInputKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
            if (evt.shiftKey) return;
            evt.StopImmediatePropagation();
            OnSendClicked();
        }

        private void SetStatus(string text, string dotClass)
        {
            _statusLabel.text = text;
            _statusDot.RemoveFromClassList("ok");
            _statusDot.RemoveFromClassList("fail");
            _statusDot.RemoveFromClassList("busy");
            if (!string.IsNullOrEmpty(dotClass)) _statusDot.AddToClassList(dotClass);
        }

        private static VisualElement MakeBubble(string cssClass, string roleText)
        {
            var bubble = new VisualElement();
            bubble.AddToClassList("msg");
            bubble.AddToClassList(cssClass);
            if (!string.IsNullOrEmpty(roleText))
            {
                var role = new Label(roleText);
                role.AddToClassList("msg-role");
                bubble.Add(role);
            }
            return bubble;
        }

        private void AppendUserMessage(string text)
        {
            var bubble = MakeBubble("user", "You");
            var content = new Label(text);
            content.AddToClassList("msg-content");
            bubble.Add(content);
            _history.Add(bubble);
            ScrollToEnd();
        }

        private VisualElement AppendAssistantMessage()
        {
            var bubble = MakeBubble("assistant", "Assistant");
            // Assistant replies are rendered as markdown (AssistantMarkdown);
            // _content is the container those elements live in while streaming.
            _content = new VisualElement();
            _content.AddToClassList("msg-content");
            _content.AddToClassList("md-root");
            bubble.Add(_content);
            _history.Add(bubble);
            ScrollToEnd();
            return _content;
        }

        private void AppendNote(string text)
        {
            var bubble = MakeBubble("system", null);
            var content = new Label(text);
            content.AddToClassList("msg-content");
            bubble.Add(content);
            _history.Add(bubble);
            ScrollToEnd();
        }

        private void AppendError(string message)
        {
            AppendNote("⚠ " + message);
        }

        private void AppendToolActivity(string toolName, string display)
        {
            var entry = new Label("🔧 " + toolName + " — " + display);
            entry.AddToClassList("toolact");
            entry.tooltip = "Read-only tool executed inside the Editor";
            _history.Add(entry);
            _toolActivity.Add(entry);
            // Phase 4A: prune older entries so the strip can never take over
            // the chat; the most recent 8 always remain visible.
            if (_toolActivity.Count > MaxToolActivityEntries)
            {
                _toolActivity[0].RemoveFromHierarchy();
                _toolActivity.RemoveAt(0);
            }
            ScrollToEnd();
        }

        private void AppendEvidenceFoldout(string evidence)
        {
            int sections = CountMatches(evidence, " — lines ") + CountMatches(evidence, "### UNITY CONSOLE");
            var foldout = new Foldout { text = $"Retrieved project context ({sections} section(s) sent to the model)" };
            foldout.AddToClassList("foldout-evidence");
            // Phase 4A: collapsed by default, and the excerpt lives in its own
            // bounded scroll so long evidence cannot push the whole chat around.
            foldout.value = false;
            var content = new Label(evidence);
            content.AddToClassList("msg-content");
            var innerScroll = new ScrollView(ScrollViewMode.Vertical);
            innerScroll.style.maxHeight = 240;
            innerScroll.Add(content);
            foldout.Add(innerScroll);
            _history.Add(foldout);
        }

        private static int CountMatches(string text, string needle)
        {
            int count = 0, i = 0;
            while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
            {
                count++;
                i += needle.Length;
            }
            return count;
        }

        // ---- Phase 4B: proposal review panel ----

        private void RefreshProposalPanel()
        {
            if (_proposalPanel == null || _proposalList == null || _proposalDiff == null) return;

            ChangeProposalManager manager = ChangeProposalManager.Instance;
            _proposalPanel.text = $"Change proposals ({manager.Count})";

            _proposalList.Clear();
            if (manager.Count == 0)
            {
                var empty = new Label("No active proposals. Ask for a code change and the model can register one here (in memory only).");
                empty.AddToClassList("proposal-summary");
                _proposalList.Add(empty);
            }

            foreach (ChangeProposal p in manager.All)
            {
                _proposalList.Add(BuildProposalItem(p));
            }

            // Drop the diff view if its proposal no longer exists.
            if (_selectedProposalId != null && manager.GetById(_selectedProposalId) == null)
            {
                _selectedProposalId = null;
                _proposalDiff.Clear();
                _proposalDiff.style.display = DisplayStyle.None;
            }

            // A ScrollView does not auto-size to its content in this layout:
            // with only max-height the viewport collapses to 0px and items
            // cannot be seen or clicked (found by the Phase 4C validation).
            _proposalList.style.height = manager.Count == 0 ? 0f : 150f;
        }

        private VisualElement BuildProposalItem(ChangeProposal p)
        {
            var item = new VisualElement();
            item.AddToClassList("proposal-item");

            var path = new Label("[" + p.Id + "] " + p.ChangeType + "  " + p.FilePath);
            path.AddToClassList("proposal-path");
            item.Add(path);

            if (!string.IsNullOrEmpty(p.Summary))
            {
                var summary = new Label(p.Summary);
                summary.AddToClassList("proposal-summary");
                item.Add(summary);
            }

            // Stage 2 status: state machine state, approval, original hash,
            // backup, compile and rollback outcomes — everything the panel
            // needs to judge whether a change is safe to apply or keep.
            string status = "state: " + p.State + " · approval: " + p.Approval + " · validation: " + p.Validation;
            if (!string.IsNullOrEmpty(p.OriginalHash)) status += " · original@" + ChangeProposalValidator.ShortHash(p.OriginalHash);
            if (!string.IsNullOrEmpty(p.BackupPath)) status += "\nbackup: " + p.BackupPath +
                (!string.IsNullOrEmpty(p.BackupHash) ? " (sha1 " + ChangeProposalValidator.ShortHash(p.BackupHash) + " verified)" : "");
            else status += "\nbackup: none yet";
            status += "\ncompile: " + (p.CompileStatus ?? "n/a") + " · rollback: " + (p.RollbackStatus ?? "none");
            if (!string.IsNullOrEmpty(p.ValidationNotes)) status += "\nnote: " + p.ValidationNotes;
            if (!string.IsNullOrEmpty(p.ApplicationNotes)) status += "\n" + p.ApplicationNotes;

            var statusLabel = new Label(status);
            statusLabel.AddToClassList("proposal-status");
            if (p.State == ProposalAppState.Approved || p.State == ProposalAppState.Applied) statusLabel.AddToClassList("approved");
            else if (p.State == ProposalAppState.Rejected || p.State == ProposalAppState.Failed ||
                     p.State == ProposalAppState.RollbackFailed) statusLabel.AddToClassList("rejected");
            item.Add(statusLabel);

            var buttons = new VisualElement();
            buttons.AddToClassList("proposal-buttons");
            buttons.Add(new Button(() => SelectProposal(p.Id)) { text = "Review" });

            bool busy = ProposalApplier.IsBusy;

            if (p.State == ProposalAppState.Pending)
            {
                Button approve = new Button(() => ApproveProposal(p.Id)) { text = "Approve" };
                approve.SetEnabled(p.Validation == ProposalValidationStatus.Valid);
                buttons.Add(approve);
                buttons.Add(new Button(() => RejectProposal(p.Id)) { text = "Reject" });
                buttons.Add(new Button(() => DiscardProposal(p.Id)) { text = "Discard" });
            }
            else if (p.State == ProposalAppState.Approved)
            {
                // Approval and application stay separate operations; Apply is
                // disabled while ineligible or while another application runs.
                Button apply = new Button(() => ApplyProposal(p.Id)) { text = "Apply Approved Change" };
                apply.SetEnabled(!busy && p.Validation == ProposalValidationStatus.Valid);
                apply.tooltip = busy ? "Another application is in progress" : "Backup → write → compile check → rollback on failure";
                buttons.Add(apply);
                buttons.Add(new Button(() => RejectProposal(p.Id)) { text = "Reject" });
                buttons.Add(new Button(() => DiscardProposal(p.Id)) { text = "Discard" });
            }
            else if (p.IsInFlight)
            {
                var progress = new Label(p.State == ProposalAppState.Applying
                    ? "applying — write verified, watching compilation…"
                    : "rolling back to the verified backup…");
                progress.AddToClassList("proposal-status");
                buttons.Add(progress);
            }
            else
            {
                // Applied / Failed / RolledBack / RollbackFailed / Rejected.
                buttons.Add(new Button(() => DiscardProposal(p.Id)) { text = "Discard" });
            }

            item.Add(buttons);
            return item;
        }

        private void SelectProposal(string id)
        {
            ChangeProposal p = ChangeProposalManager.Instance.GetById(id);
            if (p == null || _proposalDiff == null) return;
            _selectedProposalId = id;

            _proposalDiff.Clear();
            string diffText;
            if (p.ChangeType == ProposedChangeType.Delete)
            {
                diffText = "(delete — the file's current content would be removed in a later stage)\n" +
                           "Original hash: " + (p.OriginalHash ?? "n/a");
            }
            else
            {
                List<DiffLine> diff = DiffPreview.Compute(p.OriginalContent, p.ProposedContent, out bool diffTruncated, out string diffError);
                if (diff == null)
                {
                    diffText = "(file exceeds the inline diff budget — stats only)\n" +
                               $"Proposed content: {p.ProposedContent?.Length ?? 0} chars; original: {p.OriginalContent?.Length ?? 0} chars.";
                }
                else
                {
                    diffText = DiffPreview.FormatBounded(diff, out int added, out int removed) +
                               $"\n\n({p.FilePath}: +{added}/-{removed} lines)";
                    if (diffTruncated) diffText = "(file exceeds the LCS budget — stats only)\n" + diffText;
                }
            }

            var label = new Label(diffText);
            label.AddToClassList("diff-content");
            _proposalDiff.Add(label);
            _proposalDiff.style.height = 240f; // same ScrollView sizing issue as the list
            _proposalDiff.style.display = DisplayStyle.Flex;
        }

        private void ApproveProposal(string id)
        {
            if (ChangeProposalManager.Instance.SetApproval(id, true, out string error))
                AppendNote("Proposal " + id + " APPROVED — nothing written yet. Use Apply Approved Change to " +
                           "write it (verified backup first; a failed compile rolls the change back).");
            else
                AppendError(error);
            RefreshProposalPanel();
        }

        /// <summary>
        /// The ONLY path to disk: an explicit click on Apply Approved Change,
        /// confirmed via a dialog naming the exact target file. Approval and
        /// application are separate operations — this is the second one.
        /// </summary>
        private void ApplyProposal(string id)
        {
            ChangeProposal p = ChangeProposalManager.Instance.GetById(id);
            if (p == null) return;

            string safetyNote = p.ChangeType == ProposedChangeType.Create
                ? "The new file will be written (parent folders created if needed). " +
                  "If compilation produces new errors, the new file is deleted automatically."
                : "A verified backup is created before writing. If compilation produces new errors, " +
                  "the change is rolled back automatically.";

            bool confirmed = EditorUtility.DisplayDialog(
                "Apply approved change",
                "Apply proposal " + p.Id + " to this exact file?\n\n" +
                p.FilePath + "\n\n" +
                "Original SHA-1: " + (p.OriginalHash ?? (p.ChangeType == ProposedChangeType.Create ? "n/a (new file)" : "n/a")) + "\n" +
                "Change: " + (string.IsNullOrEmpty(p.Summary) ? p.ChangeType.ToString() : p.Summary) + "\n\n" +
                safetyNote,
                "Apply", "Cancel");
            if (!confirmed) return;

            if (ProposalApplier.BeginApply(id, out string error))
                AppendNote("Proposal " + p.Id + " — write verified. Watching Unity compilation; the panel and " +
                           "console report Applied or RolledBack when it settles.");
            else
                AppendError("Apply refused: " + error);
            RefreshProposalPanel();
        }

        private void RejectProposal(string id)
        {
            if (ChangeProposalManager.Instance.SetApproval(id, false, out string error))
                AppendNote("Proposal " + id + " REJECTED — it stays listed until discarded; the target file stays blocked for new proposals meanwhile.");
            else
                AppendError(error);
            RefreshProposalPanel();
        }

        private void DiscardProposal(string id)
        {
            if (ChangeProposalManager.Instance.Discard(id, out string error))
                AppendNote("Proposal " + id + " discarded — its target path is free for new proposals again.");
            else
                AppendError(error);
            RefreshProposalPanel();
        }

        private void ScrollToEnd()
        {
            // ScrollTo needs the new element to have been laid out first,
            // so defer the actual scroll by one scheduler tick. The scroll
            // itself also validates via Contains() — which walks the PHYSICAL
            // parent chain — while Add/childCount/[i] route through
            // contentContainer (logical). Bubbles live physically in that
            // content container, so capture it here and guard the scroll
            // against a stale reference (the tick can outlive a conversation
            // clear); a throw here would land on a scheduler tick and spam
            // the console on every streamed token.
            if (_history.childCount == 0) return;
            var last = _history[_history.childCount - 1];
            var content = _history.contentContainer;
            if (content == null) return;
            _history.schedule.Execute(() =>
            {
                if (content.panel != null && content.Contains(last))
                    _history.ScrollTo(last);
            }).ExecuteLater(1);
        }

        private static List<OllamaChatMessage> NewConversation()
        {
            // Phase 9: the system message is (re)written per turn in
            // OnSendClicked via SystemPrompts.ForModel(model, numCtx) once the
            // provider and its resolved budget are known. The default below is
            // the Compact-tier text; it is only visible before the first send.
            return new List<OllamaChatMessage>
            {
                new OllamaChatMessage("system", SystemPrompts.ForContext(8192))
            };
        }

        private async void RunChatSelfTest()
        {
            const string testModel = "qwen2.5-coder:3b";
            const string testPrompt = "Explain what a Unity MonoBehaviour is and provide a simple C# example.";
            int generation = _uiGeneration;

            if (!_models.IsConnected)
            {
                SetStatus("Connecting…", "busy");
                using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(ModelRefreshTimeoutMs)))
                {
                    await _models.RefreshAsync(cts.Token);
                }
                if (generation != _uiGeneration) return;
                if (_models.IsConnected)
                {
                    SetStatus($"Connected — {_models.Models.Count} model(s)", "ok");
                    RefreshOllamaBackedUi();
                }
            }

            OllamaModelInfo target = null;
            foreach (OllamaModelInfo m in _models.Models)
            {
                if (m.name == testModel || m.model == testModel) { target = m; break; }
            }

            if (target == null)
            {
                var names = new List<string>(_models.Models.Count);
                foreach (OllamaModelInfo m in _models.Models) names.Add(m.name);
                Debug.LogError($"[UnityLocalAssistant] Self-test aborted: '{testModel}' not found in Ollama. " +
                               $"Installed: {(names.Count > 0 ? string.Join(", ", names) : "(none — " + _models.LastError + ")")}");
                return;
            }

            Debug.Log($"[UnityLocalAssistant] Self-test: sending the Phase-2 verification prompt to '{testModel}'.");
            ProviderConfig ollama = ProviderStore.Find(_providers, ProviderStore.BuiltInOllamaId);
            ollama.selectedModel = target.model;
            _activeProviderId = ProviderStore.BuiltInOllamaId;
            ProviderStore.ActiveProviderId = _activeProviderId;
            UpdateTrigger();
            _input.value = testPrompt;
            OnSendClicked();
        }

        // ---- Phase 3 self-test: §8 checks against real project evidence ----

        private static void RunPhase3SelfTest()
        {
            Debug.Log("[UA-Phase3] === Phase 3 self-test start ===");
            try
            {
                ToolOutcome outcome;
                string error;

                // 1. Search for CarController.cs by name.
                ToolRegistry.TryExecute("project_search", "{\"query\":\"CarController\"}", out outcome, out error);
                Debug.Log("[UA-Phase3] 1) project_search CarController → " + (error ?? outcome.Display + "\n" + outcome.ForModel));

                // 2. Read it with line references (path resolved from the index, not assumed).
                List<ScriptSearch.SearchHit> carHits = ScriptSearch.Search("CarController", 3);
                if (carHits.Count > 0)
                {
                    int total;
                    string text = ScriptReader.ReadWithLineNumbers(carHits[0].Path, 1, 25, out total, out error);
                    Debug.Log("[UA-Phase3] 2) script_read " + carHits[0].Path + " → " + (error ?? text));
                }
                else
                {
                    Debug.LogError("[UA-Phase3] 2) CarController.cs not found by script_search");
                }

                // 3. Search RoadBuilder / RoadPath.
                List<ScriptSearch.SearchHit> roadHits = ScriptSearch.Search("RoadBuilder", 6);
                Debug.Log("[UA-Phase3] 3a) script_search RoadBuilder → " + FormatHits(roadHits));
                List<ScriptSearch.SearchHit> pathHits = ScriptSearch.Search("RoadPath", 6);
                Debug.Log("[UA-Phase3] 3b) script_search RoadPath → " + FormatHits(pathHits));

                // 4. Camera-related scripts.
                List<ScriptSearch.SearchHit> cameraHits = ScriptSearch.Search("camera", 6);
                Debug.Log("[UA-Phase3] 4) script_search camera → " + FormatHits(cameraHits));

                // 5. Console errors + warnings.
                ToolRegistry.TryExecute("console_read", "{\"max_entries\": 10, \"include_warnings\": 1}", out outcome, out error);
                Debug.Log("[UA-Phase3] 5) console_read → " + (error ?? outcome.Display + "\n" + outcome.ForModel));

                // 6. Context retrieval for a realistic question.
                string evidence = ContextRetriever.BuildEvidence(
                    "Explain how my CarController handles acceleration and braking.");
                Debug.Log("[UA-Phase3] 6) BuildEvidence → " +
                          (evidence != null ? evidence.Length + " chars, " +
                           (evidence.Split(new[] { " — lines " }, StringSplitOptions.None).Length - 1) + " file excerpt(s):\n" +
                           FirstLines(evidence, 600)
                           : "null (no matches)"));
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-Phase3] tool test failed: " + ex);
            }

            RunPhase3ModelRound();
        }

        private static async void RunPhase3ModelRound()
        {
            try
            {
                using (var client = new OllamaClient())
                {
                    string tagsError;
                    List<OllamaModelInfo> models;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(ModelRefreshTimeoutMs)))
                    {
                        try { models = await client.ListModelsAsync(cts.Token); }
                        catch (Exception ex) { tagsError = ex.Message; Debug.LogError("[UA-Phase3] 7) Ollama unreachable: " + tagsError); return; }
                    }

                    string model = null;
                    foreach (var m in models)
                    {
                        if (m.name == PreferredDefaultModel) { model = m.model; break; }
                    }
                    if (model == null && models.Count > 0) model = models[0].model;
                    if (model == null) { Debug.LogError("[UA-Phase3] 7) no models installed"); return; }

                    string question = "Explain how my CarController handles acceleration and braking.";
                    string evidence = ContextRetriever.BuildEvidence(question);
                    var messages = new List<OllamaChatMessage>
                    {
                        new OllamaChatMessage("system", SystemPrompts.ForContext(8192)),
                        new OllamaChatMessage("user", evidence != null ? evidence + "\n\nUSER QUESTION: " + question : question)
                    };

                    using (var chatCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120000)))
                    {
                        ChatTurnResult result = await client.SendChatAsync(model, messages, null, chatCts.Token);
                        Debug.Log("[UA-Phase3] 7) " + model + " answered (" + result.Content.Length + " chars, " +
                                  result.ToolCalls.Count + " tool calls):\n" + FirstLines(result.Content, 700));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-Phase3] model round failed: " + ex.Message);
            }
        }

        private static string FormatHits(List<ScriptSearch.SearchHit> hits)
        {
            if (hits.Count == 0) return "0 hits";
            var parts = new List<string>(hits.Count);
            foreach (var hit in hits)
            {
                parts.Add(hit.Path + (hit.Line > 0 ? ":" + hit.Line : "") + " (" + hit.Kind + ")");
            }
            return hits.Count + " hits: " + string.Join("; ", parts);
        }

        private static string FirstLines(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Length <= maxChars ? text : text.Substring(0, maxChars) + "…";
        }

        // ---- Phase 4A self-test: ceilings, payload guards, query policy, ----
        // ---- truncation, tool-call pairing, console-not-cleared.        ----

        private static void RunPhase4ASelfTest()
        {
            Debug.Log("[UA-4A] === Phase 4A self-test start ===");
            try
            {
                ToolOutcome outcome;
                string error;

                // F1 ceilings — the model asks for huge caps, clamps must hold.
                ToolRegistry.TryExecute("script_search", "{\"query\":\"e\",\"max_results\":999999}", out outcome, out error);
                int scriptHits = error == null ? outcome.ForModel.Split('\n').Length : -1;
                Debug.Log($"[UA-4A] F1 script_search max_results=999999 → {scriptHits} result lines " +
                          $"(ceiling {ToolRegistry.MaxSearchResults}) → {(scriptHits >= 0 && scriptHits <= ToolRegistry.MaxSearchResults ? "PASS" : "FAIL")}");

                ToolRegistry.TryExecute("project_search", "{\"query\":\"Material\",\"max_results\":999999}", out outcome, out error);
                int projHits = error == null ? outcome.ForModel.Split('\n').Length : -1;
                Debug.Log($"[UA-4A] F1 project_search max_results=999999 → {projHits} lines " +
                          $"(ceiling {ToolRegistry.MaxSearchResults}) → {(projHits >= 0 && projHits <= ToolRegistry.MaxSearchResults ? "PASS" : "FAIL")}");

                ToolRegistry.TryExecute("console_read", "{\"max_entries\":999999,\"include_warnings\":1}", out outcome, out error);
                int consoleLines = error == null ? outcome.ForModel.Split('\n').Length : -1;
                Debug.Log($"[UA-4A] F1 console_read max_entries=999999 → {consoleLines} lines " +
                          $"(ceiling {ToolRegistry.MaxConsoleEntries}) → {(consoleLines >= 0 && consoleLines <= ToolRegistry.MaxConsoleEntries ? "PASS" : "FAIL")}");

                // F2 oversized and malformed argument payloads.
                ToolRegistry.TryExecute("script_read", "{\"path\":\"" + new string('x', 5000) + "\"}", out outcome, out error);
                Debug.Log("[UA-4A] F2 oversized args (≈5 KB) → " +
                          (error != null && error.Contains("exceeded") ? "PASS: " + error : "FAIL: " + (error ?? "accepted")));

                ToolRegistry.TryExecute("script_read", "{\"path\":", out outcome, out error);
                Debug.Log("[UA-4A] F2 malformed args → " + (error != null ? "PASS: " + error : "FAIL: accepted"));

                // F3 AssetDatabase filter tokens must be rejected.
                ToolRegistry.TryExecute("project_search", "{\"query\":\"t:MonoScript\"}", out outcome, out error);
                Debug.Log("[UA-4A] F3 query 't:MonoScript' → " +
                          (error != null && error.Contains("filter syntax") ? "PASS: " + error : "FAIL: " + (error ?? outcome.ForModel)));

                ToolRegistry.TryExecute("project_search", "{\"query\":\"glob:**/*.cs\"}", out outcome, out error);
                Debug.Log("[UA-4A] F3 query 'glob:**/*.cs' → " +
                          (error != null && error.Contains("filter syntax") ? "PASS" : "FAIL: " + (error ?? outcome.ForModel)));

                // F4 console first-line truncation: emit a marked long warning
                // (a test artifact in the Console, never cleared afterwards).
                string longWarning = "[UA-4A-TRUNCATION-TEST] " + new string('w', 400);
                Debug.LogWarning(longWarning);
                ToolRegistry.TryExecute("console_read", "{\"max_entries\":50,\"include_warnings\":1}", out outcome, out error);
                bool truncated = error == null && outcome.ForModel.Contains("[UA-4A-TRUNCATION-TEST] ") &&
                                 !outcome.ForModel.Contains(new string('w', 300));
                Debug.Log("[UA-4A] F4 long warning truncated to ≤200 chars → " +
                          (truncated ? "PASS" : "CHECK MANUALLY: " + (error ?? "marker not among the newest 50 entries")));

                // Console must be unchanged by reading (never cleared).
                ToolRegistry.TryExecute("console_read", "{\"max_entries\":50,\"include_warnings\":1}", out outcome, out error);
                int count1 = outcome.ForModel.Split('\n').Length;
                ToolRegistry.TryExecute("console_read", "{\"max_entries\":50,\"include_warnings\":1}", out outcome, out error);
                int count2 = outcome.ForModel.Split('\n').Length;
                Debug.Log($"[UA-4A] console-not-cleared: {count1} → {count2} lines → " +
                          (count2 >= count1 ? "PASS (nothing removed)" : "FAIL"));

                // F5 multiple tool calls keep their own name/arguments pairs.
                string synthetic = "{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[" +
                    "{\"function\":{\"name\":\"script_search\",\"arguments\":{\"query\":\"RoadBuilder\"}}}," +
                    "{\"function\":{\"name\":\"script_read\",\"arguments\":{\"path\":\"Assets/Script/CarController.cs\",\"start_line\":1}}}]},\"done\":true}";
                List<ToolCallRequest> calls = OllamaClient.ExtractToolCalls(synthetic);
                string dump = string.Join(" | ", calls.ConvertAll(c => c.Name + "<-" + c.ArgumentsJson.Replace("\"", "'")));
                bool multiOk = calls.Count == 2 &&
                               calls[0].Name == "script_search" && calls[0].ArgumentsJson.Contains("RoadBuilder") &&
                               calls[1].Name == "script_read" && calls[1].ArgumentsJson.Contains("CarController.cs");
                Debug.Log($"[UA-4A] F5 multi-call parse → {calls.Count} calls: {dump} → {(multiOk ? "PASS" : "FAIL")}");

                // F5 malformed call (no name) must be rejected.
                string nameless = "{\"message\":{\"tool_calls\":[{\"function\":{\"arguments\":{\"query\":\"x\"}}}]},\"done\":true}";
                List<ToolCallRequest> rejected = OllamaClient.ExtractToolCalls(nameless);
                Debug.Log($"[UA-4A] F5 nameless call → {rejected.Count} accepted → {(rejected.Count == 0 ? "PASS" : "FAIL")}");

                // F5 OpenAI-style arguments-as-string variant.
                string stringArgs = "{\"message\":{\"tool_calls\":[" +
                    "{\"function\":{\"name\":\"project_list\",\"arguments\":\"{\\\"path\\\":\\\"Assets\\\"}\"}}]},\"done\":true}";
                List<ToolCallRequest> strCalls = OllamaClient.ExtractToolCalls(stringArgs);
                bool strOk = strCalls.Count == 1 && strCalls[0].Name == "project_list" && strCalls[0].ArgumentsJson.Contains("Assets");
                Debug.Log("[UA-4A] F5 string-arguments variant → " +
                          (strOk ? "PASS: " + strCalls[0].Name + "<-" + strCalls[0].ArgumentsJson : "FAIL"));
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-4A] self-test failed: " + ex);
            }
            Debug.Log("[UA-4A] === Phase 4A self-test end ===");
        }

        // ---- Phase 4B self-test: proposal validation rules, duplicates, ----
        // ---- approval gate, diff sanity, original-file untouched.      ----

        private static void RunPhase4BSelfTest()
        {
            Debug.Log("[UA-4B] === Phase 4B self-test start ===");
            try
            {
                ToolOutcome outcome;
                string error;
                ChangeProposalManager manager = ChangeProposalManager.Instance;
                string carPath = "Assets/Script/CarController.cs";
                string carFullPath = System.IO.Path.GetFullPath(carPath);
                string originalContent = System.IO.File.ReadAllText(carFullPath);

                // 1. Path outside Assets/Script/.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"Assets/Editor/RoadMakerWindow.cs\",\"proposed_content\":\"class X {}\",\"summary\":\"wrong folder\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 1) path outside Assets/Script/ → " +
                          (error != null && error.Contains("restricted") ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 2. Path traversal.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"Assets/Script/../Editor/RoadMakerWindow.cs\",\"proposed_content\":\"class X {}\",\"summary\":\"traversal\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 2) traversal → " +
                          (error != null && error.Contains("traversal") ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 3. Absolute path.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"create\",\"path\":\"C:/Windows/Temp/evil.cs\",\"proposed_content\":\"class X {}\",\"summary\":\"absolute\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 3) absolute path → " +
                          (error != null && (error.Contains("absolute") || error.Contains("restricted") || error.Contains("traversal"))
                              ? "PASS: " + error
                              : "FAIL: " + (error ?? outcome.Display)));

                // 4. Non-C# extension.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"create\",\"path\":\"Assets/Script/notes.txt\",\"proposed_content\":\"hello\",\"summary\":\"not a script\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 4) non-.cs → " +
                          (error != null && error.Contains(".cs") ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 5. Oversized proposed content (300 KB > 256 KB budget).
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\",\"proposed_content\":\"" + new string('x', 300000) + "\",\"summary\":\"too big\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 5) oversized content → " +
                          (error != null && (error.Contains("exceeded") || error.Contains("budget")) ? "PASS: " + error.Substring(0, Math.Min(90, error.Length)) : "FAIL: " + (error ?? "accepted")));

                // 6. Empty proposed content.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\",\"proposed_content\":\"\",\"summary\":\"empty\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 6) empty content → " +
                          (error != null && error.Contains("empty") ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 7. Valid modify proposal (one real field tweaked).
                string tweaked = originalContent.Replace("public float wheelRadius = 0.3f;", "public float wheelRadius = 0.31f;");
                string args1 = "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\"," +
                               "\"summary\":\"Bump wheelRadius default (Phase 4B self-test, never applied)\"," +
                               "\"proposed_content\":" + JsonEscape(tweaked) + "}";
                bool reg1 = ToolRegistry.TryExecute("propose_change", args1, out outcome, out error);
                Debug.Log("[UA-4B] 7) valid modify → " + (reg1 ? "PASS: " + outcome.Display : "FAIL: " + error));

                // 8. Duplicate target must be rejected while the first is active.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\",\"proposed_content\":\"class Dup {}\",\"summary\":\"duplicate\"}",
                    out outcome, out error);
                Debug.Log("[UA-4B] 8) duplicate → " +
                          (error != null && error.Contains("already exists") ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 9. Approve records status only; the original file must be untouched.
                ChangeProposal valid = null;
                foreach (ChangeProposal p in manager.All)
                {
                    if (p.FilePath == carPath) { valid = p; break; }
                }
                bool approveOk = valid != null && manager.SetApproval(valid.Id, true, out error);
                string now = System.IO.File.ReadAllText(carFullPath);
                bool fileUntouched = now == originalContent;
                Debug.Log($"[UA-4B] 9) approve → status={(valid != null ? valid.Approval.ToString() : "n/a")}, " +
                          $"file unchanged={fileUntouched}, mtime={FileInfoUtc2(carPath):o} → " +
                          (approveOk && fileUntouched ? "PASS (approval did not write to disk)" : "FAIL " + error));

                // 10. Reject flips the status the same way.
                bool rejectOk = valid != null && manager.SetApproval(valid.Id, false, out error);
                Debug.Log($"[UA-4B] 10) reject → " +
                          (rejectOk && valid.Approval == ProposalApprovalStatus.Rejected ? "PASS" : "FAIL " + error));

                // 11. A rejected proposal still blocks its path until discarded.
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\",\"proposed_content\":\"class Dup2 {}\",\"summary\":\"blocked\"}",
                    out outcome, out error);
                bool blocked = error != null && error.Contains("already exists");
                Debug.Log("[UA-4B] 11) rejected proposal still blocks path → " + (blocked ? "PASS: " + error : "FAIL: " + (error ?? outcome.Display)));

                // 12. Discard frees the path.
                bool discarded = valid != null && manager.Discard(valid.Id, out error);
                ToolRegistry.TryExecute("propose_change",
                    "{\"change_type\":\"modify\",\"path\":\"" + carPath + "\",\"proposed_content\":\"class Dup3 {}\",\"summary\":\"after discard\"}",
                    out outcome, out error);
                bool refree = discarded && reg_ok(outcome, error);
                Debug.Log("[UA-4B] 12) discard frees path → " + (refree ? "PASS" : "FAIL: " + (error ?? "discard failed")));

                // 13. Diff sanity on a known input.
                List<DiffLine> diff = DiffPreview.Compute("a\nb\nc", "a\nX\nc", out _, out error);
                DiffPreview.FormatBounded(diff, out int added, out int removed);
                bool diffOk = diff != null && added == 1 && removed == 1 && outcome_has(diff, "X");
                Debug.Log($"[UA-4B] 13) diff sanity (a/b/c → a/X/c) → +{added}/-{removed} → " + (diffOk ? "PASS" : "FAIL"));

                // Cleanup: discard everything registered by this test.
                int cleanup = 0;
                for (int i = manager.All.Count - 1; i >= 0; i--)
                {
                    if (manager.Discard(manager.All[i].Id, out _)) cleanup++;
                }
                bool untouched = System.IO.File.ReadAllText(carFullPath) == originalContent;
                Debug.Log($"[UA-4B] 14) cleanup: discarded {cleanup} proposal(s); store now {manager.Count}; " +
                          $"CarController unchanged={untouched} (mtime {FileInfoUtc2(carPath):o}) → " +
                          (untouched && manager.Count == 0 ? "PASS (no disk writes, store empty)" : "CHECK"));
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-4B] self-test failed: " + ex);
            }
            Debug.Log("[UA-4B] === Phase 4B self-test end ===");
        }

        private static bool reg_ok(ToolOutcome outcome, string error)
        {
            return error == null && outcome.Display != null && outcome.Display.Contains("PROP-");
        }

        private static bool outcome_has(List<DiffLine> diff, string needle)
        {
            foreach (DiffLine line in diff)
            {
                if (line.Kind == DiffKind.Added && line.Text == needle) return true;
            }
            return false;
        }

        private static DateTime FileInfoUtc(string projectRelativePath)
        {
            return System.IO.File.GetLastWriteTimeUtc(System.IO.Path.GetFullPath(projectRelativePath));
        }

        private static DateTime FileInfoUtc2(string projectRelativePath)
        {
            return System.IO.File.GetLastWriteTime(System.IO.Path.GetFullPath(projectRelativePath));
        }

        private static string JsonEscape(string text)
        {
            if (text == null) return "null";
            var sb = new System.Text.StringBuilder(text.Length + 16);
            sb.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
// recompile-nudge 2026-11-26 03:14:00
