using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AgentController
{
    public class JobListItem
    {
        public string id { get; set; }
        public string createdLocal { get; set; }
        public string agent { get; set; }
        public string kind { get; set; }
        public string source { get; set; }
        public string status { get; set; }
        public string durationLabel { get; set; }
        public string currentActivity { get; set; }
        public string promptPreview { get; set; }
    }

    public class ChatListItem
    {
        public string id { get; set; }
        public string agentLabel { get; set; }
        public string sourceLabel { get; set; }
        public string state { get; set; }
        public string projectOrWindow { get; set; }
        public string topic { get; set; }
        public string currentActivity { get; set; }
        public string updatedAgo { get; set; }
        public ChatSummary Summary { get; set; }
    }

    public class DesktopComboOption
    {
        public string Label { get; set; }
        public string Target { get; set; }
        public long Hwnd { get; set; }

        public override string ToString()
        {
            return Label;
        }
    }

    public class MainWindowController
    {
        private readonly Window Win;
        private readonly AppConfig Config;
        private readonly JobManager Jobs;
        private readonly LocalApiServer Api;
        private readonly Dispatcher Dispatcher;

        // Header
        private Border BadgeClaudeCli;
        private TextBlock BadgeClaudeCliText;
        private Border BadgeCodexCli;
        private TextBlock BadgeCodexCliText;
        private Border BadgeClaudeDesktop;
        private TextBlock BadgeClaudeDesktopText;
        private Border BadgeCodexDesktop;
        private TextBlock BadgeCodexDesktopText;
        private Border BadgeApi;
        private TextBlock BadgeApiText;
        private Button RefreshStatusBtn;
        private TabControl MainTabs;

        // Chats & Activity Tab
        private TextBlock ChatsSummaryText;
        private ComboBox ChatsAgentFilterCombo;
        private ComboBox ChatsSourceFilterCombo;
        private CheckBox AutoRefreshChatsCheck;
        private Button RefreshChatsBtn;
        private ListView ChatsListView;
        private TextBlock ChatDetailHeaderText;
        private Button ChatResumeCliBtn;
        private Button ChatFocusDesktopBtn;
        private Button ChatStopBtn;
        private Button ChatCopySummaryBtn;
        private TextBox ChatDetailBox;

        // CLI Tab
        private RadioButton TargetClaudeRadio;
        private RadioButton TargetCodexRadio;
        private RadioButton TargetBothRadio;
        private TextBox WorkingDirBox;
        private Button BrowseDirBtn;
        private ComboBox RecentDirsCombo;
        private TextBox ModelBox;
        private ComboBox ClaudeModeCombo;
        private ComboBox CodexSandboxCombo;
        private CheckBox ContinueSessionCheck;
        private TextBox SessionIdBox;
        private CheckBox SkipGitCheck;
        private CheckBox RawOutputCheck;
        private TextBox ExtraArgsBox;
        private TextBox CliPromptBox;
        private Button RunCliBtn;
        private Button StopCliBtn;
        private Button ClearCliOutBtn;
        private Button CopyCliOutBtn;
        private CheckBox ShowRawStreamCheck;
        private TextBlock CliStatusText;
        private TextBlock CliActivityText;
        private Border SingleOutputGrid;
        private TextBlock SingleOutputHeader;
        private TextBox SingleOutputBox;
        private Grid DualOutputGrid;
        private TextBlock ClaudeOutputHeader;
        private TextBox ClaudeOutputBox;
        private TextBlock CodexOutputHeader;
        private TextBox CodexOutputBox;

        // Desktop Tab
        private TextBlock ClaudeDesktopCardStatus;
        private TextBlock ClaudeDesktopWorkingText;
        private Button LaunchClaudeDesktopBtn;
        private Button FocusClaudeDesktopBtn;
        private Button NewChatClaudeBtn;
        private Button ReadClaudeDesktopBtn;
        private TextBlock CodexDesktopCardStatus;
        private TextBlock CodexDesktopWorkingText;
        private Button LaunchCodexDesktopBtn;
        private Button FocusCodexDesktopBtn;
        private Button NewChatCodexBtn;
        private Button ReadCodexDesktopBtn;
        private ComboBox DesktopTargetCombo;
        private Button RefreshWindowsBtn;
        private Button InspectUiBtn;
        private TextBox DesktopPromptBox;
        private Button SendDesktopBtn;
        private Button StopDesktopGenBtn;
        private CheckBox DesktopAutoSubmitCheck;
        private CheckBox DesktopNewChatCheck;
        private TextBlock DesktopStatusText;
        private TextBox DesktopOutputBox;
        private Button CopyDesktopOutBtn;
        private Button ClearDesktopOutBtn;

        // History Tab
        private ListView JobsListView;
        private Button StopSelectedJobBtn;
        private Button RefreshJobsBtn;
        private TextBlock JobDetailMetaText;
        private Button RerunJobBtn;
        private Button UseSessionBtn;
        private Button CopyJobOutBtn;
        private TextBox JobDetailPromptBox;
        private TextBox JobDetailOutputBox;

        // Settings Tab
        private TextBox SettingsClaudeCliBox;
        private Button BrowseClaudeCliBtn;
        private TextBox SettingsCodexCliBox;
        private Button BrowseCodexCliBtn;
        private TextBox SettingsClaudeDesktopBox;
        private Button BrowseClaudeDesktopBtn;
        private TextBox SettingsCodexDesktopBox;
        private Button BrowseCodexDesktopBtn;
        private TextBox SettingsClaudeTitleBox;
        private TextBox SettingsCodexTitleBox;
        private CheckBox SettingsApiEnabledCheck;
        private TextBox SettingsApiPortBox;
        private CheckBox SettingsRequireTokenCheck;
        private TextBox SettingsApiTokenBox;
        private Button CopyTokenBtn;
        private Button RegenTokenBtn;
        private Button SaveSettingsBtn;
        private TextBlock SettingsStatusText;
        private TextBox ApiUsageExamplesBox;

        private readonly ObservableCollection<JobListItem> JobItems = new ObservableCollection<JobListItem>();
        private readonly ObservableCollection<ChatListItem> ChatItems = new ObservableCollection<ChatListItem>();
        private List<ChatSummary> AllLoadedChats = new List<ChatSummary>();
        private DispatcherTimer ChatsTimer;
        private int ChatsRefreshInFlight = 0;
        private string ActiveSingleJobId = "";
        private string ActiveClaudeJobId = "";
        private string ActiveCodexJobId = "";
        private bool SuppressRecentComboEvent = false;
        private bool SuppressHistoryRefresh = false;

        public MainWindowController(Window window, AppConfig config, JobManager jobs, LocalApiServer api)
        {
            Win = window;
            Config = config;
            Jobs = jobs;
            Api = api;
            Dispatcher = window.Dispatcher;

            BindControls();
            WireEvents();
            LoadSettingsIntoUi();
            RefreshRecentDirs();
            RefreshJobsList();

            ChatsTimer = new DispatcherTimer();
            ChatsTimer.Interval = TimeSpan.FromSeconds(5);
            ChatsTimer.Tick += delegate
            {
                if (AutoRefreshChatsCheck.IsChecked == true && MainTabs.SelectedIndex == 0)
                {
                    RefreshChatsAsync();
                }
            };

            Win.Loaded += delegate
            {
                RefreshStatusAsync(false);
                RefreshChatsAsync();
                ChatsTimer.Start();
            };
        }

        private T Find<T>(string name) where T : class
        {
            object obj = Win.FindName(name);
            T typed = obj as T;
            if (typed == null)
            {
                throw new InvalidOperationException("Missing or mismatched XAML control: " + name);
            }
            return typed;
        }

        private void BindControls()
        {
            BadgeClaudeCli = Find<Border>("BadgeClaudeCli");
            BadgeClaudeCliText = Find<TextBlock>("BadgeClaudeCliText");
            BadgeCodexCli = Find<Border>("BadgeCodexCli");
            BadgeCodexCliText = Find<TextBlock>("BadgeCodexCliText");
            BadgeClaudeDesktop = Find<Border>("BadgeClaudeDesktop");
            BadgeClaudeDesktopText = Find<TextBlock>("BadgeClaudeDesktopText");
            BadgeCodexDesktop = Find<Border>("BadgeCodexDesktop");
            BadgeCodexDesktopText = Find<TextBlock>("BadgeCodexDesktopText");
            BadgeApi = Find<Border>("BadgeApi");
            BadgeApiText = Find<TextBlock>("BadgeApiText");
            RefreshStatusBtn = Find<Button>("RefreshStatusBtn");
            MainTabs = Find<TabControl>("MainTabs");

            ChatsSummaryText = Find<TextBlock>("ChatsSummaryText");
            ChatsAgentFilterCombo = Find<ComboBox>("ChatsAgentFilterCombo");
            ChatsSourceFilterCombo = Find<ComboBox>("ChatsSourceFilterCombo");
            AutoRefreshChatsCheck = Find<CheckBox>("AutoRefreshChatsCheck");
            RefreshChatsBtn = Find<Button>("RefreshChatsBtn");
            ChatsListView = Find<ListView>("ChatsListView");
            ChatDetailHeaderText = Find<TextBlock>("ChatDetailHeaderText");
            ChatResumeCliBtn = Find<Button>("ChatResumeCliBtn");
            ChatFocusDesktopBtn = Find<Button>("ChatFocusDesktopBtn");
            ChatStopBtn = Find<Button>("ChatStopBtn");
            ChatCopySummaryBtn = Find<Button>("ChatCopySummaryBtn");
            ChatDetailBox = Find<TextBox>("ChatDetailBox");

            TargetClaudeRadio = Find<RadioButton>("TargetClaudeRadio");
            TargetCodexRadio = Find<RadioButton>("TargetCodexRadio");
            TargetBothRadio = Find<RadioButton>("TargetBothRadio");
            WorkingDirBox = Find<TextBox>("WorkingDirBox");
            BrowseDirBtn = Find<Button>("BrowseDirBtn");
            RecentDirsCombo = Find<ComboBox>("RecentDirsCombo");
            ModelBox = Find<TextBox>("ModelBox");
            ClaudeModeCombo = Find<ComboBox>("ClaudeModeCombo");
            CodexSandboxCombo = Find<ComboBox>("CodexSandboxCombo");
            ContinueSessionCheck = Find<CheckBox>("ContinueSessionCheck");
            SessionIdBox = Find<TextBox>("SessionIdBox");
            SkipGitCheck = Find<CheckBox>("SkipGitCheck");
            RawOutputCheck = Find<CheckBox>("RawOutputCheck");
            ExtraArgsBox = Find<TextBox>("ExtraArgsBox");
            CliPromptBox = Find<TextBox>("CliPromptBox");
            RunCliBtn = Find<Button>("RunCliBtn");
            StopCliBtn = Find<Button>("StopCliBtn");
            ClearCliOutBtn = Find<Button>("ClearCliOutBtn");
            CopyCliOutBtn = Find<Button>("CopyCliOutBtn");
            ShowRawStreamCheck = Find<CheckBox>("ShowRawStreamCheck");
            CliStatusText = Find<TextBlock>("CliStatusText");
            CliActivityText = Find<TextBlock>("CliActivityText");
            SingleOutputGrid = Find<Border>("SingleOutputGrid");
            SingleOutputHeader = Find<TextBlock>("SingleOutputHeader");
            SingleOutputBox = Find<TextBox>("SingleOutputBox");
            DualOutputGrid = Find<Grid>("DualOutputGrid");
            ClaudeOutputHeader = Find<TextBlock>("ClaudeOutputHeader");
            ClaudeOutputBox = Find<TextBox>("ClaudeOutputBox");
            CodexOutputHeader = Find<TextBlock>("CodexOutputHeader");
            CodexOutputBox = Find<TextBox>("CodexOutputBox");

            ClaudeDesktopCardStatus = Find<TextBlock>("ClaudeDesktopCardStatus");
            ClaudeDesktopWorkingText = Find<TextBlock>("ClaudeDesktopWorkingText");
            LaunchClaudeDesktopBtn = Find<Button>("LaunchClaudeDesktopBtn");
            FocusClaudeDesktopBtn = Find<Button>("FocusClaudeDesktopBtn");
            NewChatClaudeBtn = Find<Button>("NewChatClaudeBtn");
            ReadClaudeDesktopBtn = Find<Button>("ReadClaudeDesktopBtn");
            CodexDesktopCardStatus = Find<TextBlock>("CodexDesktopCardStatus");
            CodexDesktopWorkingText = Find<TextBlock>("CodexDesktopWorkingText");
            LaunchCodexDesktopBtn = Find<Button>("LaunchCodexDesktopBtn");
            FocusCodexDesktopBtn = Find<Button>("FocusCodexDesktopBtn");
            NewChatCodexBtn = Find<Button>("NewChatCodexBtn");
            ReadCodexDesktopBtn = Find<Button>("ReadCodexDesktopBtn");
            DesktopTargetCombo = Find<ComboBox>("DesktopTargetCombo");
            RefreshWindowsBtn = Find<Button>("RefreshWindowsBtn");
            InspectUiBtn = Find<Button>("InspectUiBtn");
            DesktopPromptBox = Find<TextBox>("DesktopPromptBox");
            SendDesktopBtn = Find<Button>("SendDesktopBtn");
            StopDesktopGenBtn = Find<Button>("StopDesktopGenBtn");
            DesktopAutoSubmitCheck = Find<CheckBox>("DesktopAutoSubmitCheck");
            DesktopNewChatCheck = Find<CheckBox>("DesktopNewChatCheck");
            DesktopStatusText = Find<TextBlock>("DesktopStatusText");
            DesktopOutputBox = Find<TextBox>("DesktopOutputBox");
            CopyDesktopOutBtn = Find<Button>("CopyDesktopOutBtn");
            ClearDesktopOutBtn = Find<Button>("ClearDesktopOutBtn");

            JobsListView = Find<ListView>("JobsListView");
            StopSelectedJobBtn = Find<Button>("StopSelectedJobBtn");
            RefreshJobsBtn = Find<Button>("RefreshJobsBtn");
            JobDetailMetaText = Find<TextBlock>("JobDetailMetaText");
            RerunJobBtn = Find<Button>("RerunJobBtn");
            UseSessionBtn = Find<Button>("UseSessionBtn");
            CopyJobOutBtn = Find<Button>("CopyJobOutBtn");
            JobDetailPromptBox = Find<TextBox>("JobDetailPromptBox");
            JobDetailOutputBox = Find<TextBox>("JobDetailOutputBox");

            SettingsClaudeCliBox = Find<TextBox>("SettingsClaudeCliBox");
            BrowseClaudeCliBtn = Find<Button>("BrowseClaudeCliBtn");
            SettingsCodexCliBox = Find<TextBox>("SettingsCodexCliBox");
            BrowseCodexCliBtn = Find<Button>("BrowseCodexCliBtn");
            SettingsClaudeDesktopBox = Find<TextBox>("SettingsClaudeDesktopBox");
            BrowseClaudeDesktopBtn = Find<Button>("BrowseClaudeDesktopBtn");
            SettingsCodexDesktopBox = Find<TextBox>("SettingsCodexDesktopBox");
            BrowseCodexDesktopBtn = Find<Button>("BrowseCodexDesktopBtn");
            SettingsClaudeTitleBox = Find<TextBox>("SettingsClaudeTitleBox");
            SettingsCodexTitleBox = Find<TextBox>("SettingsCodexTitleBox");
            SettingsApiEnabledCheck = Find<CheckBox>("SettingsApiEnabledCheck");
            SettingsApiPortBox = Find<TextBox>("SettingsApiPortBox");
            SettingsRequireTokenCheck = Find<CheckBox>("SettingsRequireTokenCheck");
            SettingsApiTokenBox = Find<TextBox>("SettingsApiTokenBox");
            CopyTokenBtn = Find<Button>("CopyTokenBtn");
            RegenTokenBtn = Find<Button>("RegenTokenBtn");
            SaveSettingsBtn = Find<Button>("SaveSettingsBtn");
            SettingsStatusText = Find<TextBlock>("SettingsStatusText");
            ApiUsageExamplesBox = Find<TextBox>("ApiUsageExamplesBox");

            JobsListView.ItemsSource = JobItems;
            ChatsListView.ItemsSource = ChatItems;
            WorkingDirBox.Text = Config.DefaultWorkingDir;
        }

        private void WireEvents()
        {
            RefreshStatusBtn.Click += delegate { RefreshStatusAsync(true); RefreshChatsAsync(); };

            RefreshChatsBtn.Click += delegate { RefreshChatsAsync(); };
            ChatsAgentFilterCombo.SelectionChanged += delegate { ApplyChatsFilter(); };
            ChatsSourceFilterCombo.SelectionChanged += delegate { ApplyChatsFilter(); };
            ChatsListView.SelectionChanged += delegate { ShowSelectedChatDetail(); };
            ChatResumeCliBtn.Click += delegate { ResumeSelectedChatInCli(); };
            ChatFocusDesktopBtn.Click += delegate { FocusSelectedChatDesktop(); };
            ChatStopBtn.Click += delegate { StopSelectedChat(); };
            ChatCopySummaryBtn.Click += delegate { CopySelectedChatSummary(); };

            TargetClaudeRadio.Checked += delegate { UpdateOutputPaneMode(); };
            TargetCodexRadio.Checked += delegate { UpdateOutputPaneMode(); };
            TargetBothRadio.Checked += delegate { UpdateOutputPaneMode(); };

            BrowseDirBtn.Click += delegate { BrowseFolder(); };
            RecentDirsCombo.SelectionChanged += delegate
            {
                if (SuppressRecentComboEvent) return;
                string selected = RecentDirsCombo.SelectedItem as string;
                if (!string.IsNullOrEmpty(selected))
                {
                    WorkingDirBox.Text = selected;
                }
            };

            RunCliBtn.Click += delegate { RunCliFromUi(); };
            StopCliBtn.Click += delegate { StopActiveCliJobs(); };
            ClearCliOutBtn.Click += delegate { ClearCliOutputs(); };
            CopyCliOutBtn.Click += delegate { CopyCliOutputs(); };
            ShowRawStreamCheck.Checked += delegate { ReloadActiveJobText(); };
            ShowRawStreamCheck.Unchecked += delegate { ReloadActiveJobText(); };

            CliPromptBox.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    e.Handled = true;
                    RunCliFromUi();
                }
            };

            // Desktop Tab
            LaunchClaudeDesktopBtn.Click += delegate { RunDesktopAsync("launch", "claude", 0, "", false, false, ""); };
            FocusClaudeDesktopBtn.Click += delegate { RunDesktopAsync("focus", "claude", 0, "", false, false, ""); };
            NewChatClaudeBtn.Click += delegate { RunDesktopAsync("hotkey", "claude", 0, "", false, false, "new_chat"); };
            ReadClaudeDesktopBtn.Click += delegate { RunDesktopAsync("read", "claude", 0, "", false, false, ""); };

            LaunchCodexDesktopBtn.Click += delegate { RunDesktopAsync("launch", "codex", 0, "", false, false, ""); };
            FocusCodexDesktopBtn.Click += delegate { RunDesktopAsync("focus", "codex", 0, "", false, false, ""); };
            NewChatCodexBtn.Click += delegate { RunDesktopAsync("hotkey", "codex", 0, "", false, false, "new_chat"); };
            ReadCodexDesktopBtn.Click += delegate { RunDesktopAsync("read", "codex", 0, "", false, false, ""); };

            RefreshWindowsBtn.Click += delegate { RefreshStatusAsync(false); };
            InspectUiBtn.Click += delegate
            {
                DesktopComboOption opt = GetSelectedDesktopTarget();
                RunDesktopAsync("inspect", opt.Target, opt.Hwnd, "", false, false, "");
            };
            SendDesktopBtn.Click += delegate { SendDesktopFromUi(); };
            StopDesktopGenBtn.Click += delegate
            {
                DesktopComboOption opt = GetSelectedDesktopTarget();
                RunDesktopAsync("hotkey", opt.Target, opt.Hwnd, "", false, false, "stop");
            };
            DesktopPromptBox.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    e.Handled = true;
                    SendDesktopFromUi();
                }
            };
            CopyDesktopOutBtn.Click += delegate { CopyTextToClipboard(DesktopOutputBox.Text); DesktopStatusText.Text = "Copied."; };
            ClearDesktopOutBtn.Click += delegate { DesktopOutputBox.Text = ""; };

            // History Tab
            RefreshJobsBtn.Click += delegate { RefreshJobsList(); };
            JobsListView.SelectionChanged += delegate { ShowSelectedJobDetail(); };
            StopSelectedJobBtn.Click += delegate
            {
                JobListItem item = JobsListView.SelectedItem as JobListItem;
                if (item != null) Jobs.StopJob(item.id);
            };
            RerunJobBtn.Click += delegate
            {
                JobRecord rec = GetSelectedJobRecord();
                if (rec == null) return;
                if (rec.kind == "desktop")
                {
                    DesktopPromptBox.Text = rec.prompt;
                    MainTabs.SelectedIndex = 2;
                }
                else
                {
                    CliPromptBox.Text = rec.prompt;
                    if (!string.IsNullOrEmpty(rec.workingDir)) WorkingDirBox.Text = rec.workingDir;
                    if (rec.agent == "claude") TargetClaudeRadio.IsChecked = true;
                    else if (rec.agent == "codex") TargetCodexRadio.IsChecked = true;
                    MainTabs.SelectedIndex = 1;
                }
            };
            UseSessionBtn.Click += delegate
            {
                JobRecord rec = GetSelectedJobRecord();
                if (rec != null && !string.IsNullOrEmpty(rec.sessionId))
                {
                    CopyTextToClipboard(rec.sessionId);
                    JobDetailMetaText.Text = "Copied session ID: " + rec.sessionId;
                }
            };
            CopyJobOutBtn.Click += delegate { CopyTextToClipboard(JobDetailOutputBox.Text); };

            // Settings Tab
            BrowseClaudeCliBtn.Click += delegate { BrowseExe(SettingsClaudeCliBox); };
            BrowseCodexCliBtn.Click += delegate { BrowseExe(SettingsCodexCliBox); };
            BrowseClaudeDesktopBtn.Click += delegate { BrowseExe(SettingsClaudeDesktopBox); };
            BrowseCodexDesktopBtn.Click += delegate { BrowseExe(SettingsCodexDesktopBox); };
            CopyTokenBtn.Click += delegate { CopyTextToClipboard(SettingsApiTokenBox.Text); SettingsStatusText.Text = "Token copied."; };
            RegenTokenBtn.Click += delegate
            {
                string tok = AppConfig.RegenerateApiToken();
                Api.ReloadToken();
                SettingsApiTokenBox.Text = tok;
                SettingsStatusText.Text = "Token regenerated.";
                UpdateApiUsageExamples();
            };
            SaveSettingsBtn.Click += delegate { SaveSettingsFromUi(); };

            Jobs.JobChanged += OnJobChanged;
            Jobs.JobOutputAppended += OnJobOutputAppended;
        }

        public void DetachEvents()
        {
            if (ChatsTimer != null)
            {
                ChatsTimer.Stop();
            }
            Jobs.JobChanged -= OnJobChanged;
            Jobs.JobOutputAppended -= OnJobOutputAppended;
        }

        public void RefreshChatsAsync()
        {
            if (Interlocked.CompareExchange(ref ChatsRefreshInFlight, 1, 0) != 0)
            {
                return;
            }
            Thread t = new Thread(delegate()
            {
                try
                {
                    List<ChatSummary> loaded = ChatActivityTracker.GetAllChats(Config, Jobs, "", true, 60);
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        AllLoadedChats = loaded;
                        ApplyChatsFilter();
                        UpdateDesktopCardsFromChats(loaded);
                    }));
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref ChatsRefreshInFlight, 0);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ApplyChatsFilter()
        {
            string selectedId = "";
            ChatListItem prev = ChatsListView.SelectedItem as ChatListItem;
            if (prev != null) selectedId = prev.id;

            string agentFilter = GetSelectedTag(ChatsAgentFilterCombo, "all");
            string sourceFilter = GetSelectedTag(ChatsSourceFilterCombo, "all");

            int workingCount = 0;
            ChatItems.Clear();
            ChatListItem reselect = null;

            for (int i = 0; i < AllLoadedChats.Count; i++)
            {
                ChatSummary c = AllLoadedChats[i];
                if (c.state == "Working" || c.state == "Running") workingCount++;

                if (agentFilter != "all" && !string.Equals(c.agent, agentFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (sourceFilter == "managed-cli" && c.source != "managed-cli") continue;
                if (sourceFilter == "sessions" && c.source != "claude-session" && c.source != "codex-session") continue;
                if (sourceFilter == "desktop-window" && c.source != "desktop-window") continue;

                ChatListItem item = new ChatListItem
                {
                    id = c.id,
                    agentLabel = (c.agent ?? "").ToUpperInvariant(),
                    sourceLabel = c.sourceLabel,
                    state = c.state,
                    projectOrWindow = c.projectOrWindow,
                    topic = c.topic,
                    currentActivity = c.currentActivity,
                    updatedAgo = c.updatedAgo,
                    Summary = c
                };
                ChatItems.Add(item);
                if (item.id == selectedId) reselect = item;
            }

            if (reselect != null)
            {
                ChatsListView.SelectedItem = reselect;
            }
            else if (ChatItems.Count > 0 && ChatsListView.SelectedItem == null)
            {
                ShowSelectedChatDetail();
            }

            ChatsSummaryText.Text = string.Format(
                "{0} working • {1} shown ({2} total)",
                workingCount,
                ChatItems.Count,
                AllLoadedChats.Count);
        }

        private void UpdateDesktopCardsFromChats(List<ChatSummary> chats)
        {
            string claudeWorking = "";
            string codexWorking = "";
            if (chats != null)
            {
                for (int i = 0; i < chats.Count; i++)
                {
                    ChatSummary c = chats[i];
                    if (c.source != "desktop-window") continue;
                    string label = string.Format("[{0}] {1}", c.state, c.currentActivity);
                    if (c.agent == "claude" && string.IsNullOrEmpty(claudeWorking)) claudeWorking = label;
                    if (c.agent == "codex" && string.IsNullOrEmpty(codexWorking)) codexWorking = label;
                }
            }
            ClaudeDesktopWorkingText.Text = string.IsNullOrEmpty(claudeWorking) ? "Working on: -" : ("Working on: " + claudeWorking);
            CodexDesktopWorkingText.Text = string.IsNullOrEmpty(codexWorking) ? "Working on: -" : ("Working on: " + codexWorking);
        }

        private ChatSummary GetSelectedChatSummary()
        {
            ChatListItem item = ChatsListView.SelectedItem as ChatListItem;
            return item != null ? item.Summary : null;
        }

        private void ShowSelectedChatDetail()
        {
            ChatSummary c = GetSelectedChatSummary();
            if (c == null)
            {
                ChatDetailHeaderText.Text = "Select a chat to inspect what it is working on.";
                ChatDetailBox.Text = "";
                ChatResumeCliBtn.IsEnabled = false;
                ChatFocusDesktopBtn.IsEnabled = false;
                ChatStopBtn.IsEnabled = false;
                ChatCopySummaryBtn.IsEnabled = false;
                return;
            }

            ChatDetailHeaderText.Text = string.Format("{0} • {1} • {2} • {3}",
                (c.agent ?? "").ToUpperInvariant(),
                c.sourceLabel,
                c.state,
                c.projectOrWindow);

            ChatResumeCliBtn.IsEnabled = !string.IsNullOrEmpty(c.sessionId) || !string.IsNullOrEmpty(c.workingDir);
            ChatFocusDesktopBtn.IsEnabled = c.hwnd > 0;
            ChatStopBtn.IsEnabled = (!string.IsNullOrEmpty(c.jobId) && c.state == "Running") || (c.hwnd > 0 && c.state == "Working");
            ChatCopySummaryBtn.IsEnabled = true;

            ChatDetailBox.Text = FormatChatDetail(c);
        }

        private static string FormatChatDetail(ChatSummary c)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Topic:       " + (c.topic ?? ""));
            sb.AppendLine("Working On:  " + (c.currentActivity ?? ""));
            sb.AppendLine("State:       " + (c.state ?? "") + "  (" + (c.updatedAgo ?? "") + ")");
            if (!string.IsNullOrEmpty(c.workingDir)) sb.AppendLine("Folder:      " + c.workingDir);
            if (!string.IsNullOrEmpty(c.gitBranch)) sb.AppendLine("Git Branch:  " + c.gitBranch);
            if (!string.IsNullOrEmpty(c.sessionId)) sb.AppendLine("Session ID:  " + c.sessionId);
            if (c.hwnd > 0) sb.AppendLine("Window HWND: " + c.hwnd);
            if (!string.IsNullOrEmpty(c.filePath)) sb.AppendLine("Log File:    " + c.filePath);

            if (c.recentSteps != null && c.recentSteps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Recent Steps:");
                for (int i = 0; i < c.recentSteps.Count; i++)
                {
                    sb.AppendLine(string.Format("  {0}. {1}", i + 1, c.recentSteps[i]));
                }
            }

            if (!string.IsNullOrEmpty(c.latestSnippet))
            {
                sb.AppendLine();
                sb.AppendLine("Latest Snippet:");
                sb.AppendLine(c.latestSnippet);
            }
            return sb.ToString();
        }

        private void ResumeSelectedChatInCli()
        {
            ChatSummary c = GetSelectedChatSummary();
            if (c == null) return;
            if (c.agent == "claude") TargetClaudeRadio.IsChecked = true;
            else if (c.agent == "codex") TargetCodexRadio.IsChecked = true;
            if (!string.IsNullOrEmpty(c.workingDir)) WorkingDirBox.Text = c.workingDir;
            SessionIdBox.Text = c.sessionId ?? "";
            if (!string.IsNullOrEmpty(c.sessionId)) ContinueSessionCheck.IsChecked = false;
            MainTabs.SelectedIndex = 1;
            CliPromptBox.Focus();
        }

        private void FocusSelectedChatDesktop()
        {
            ChatSummary c = GetSelectedChatSummary();
            if (c == null || c.hwnd <= 0) return;
            MainTabs.SelectedIndex = 2;
            RunDesktopAsync("focus", c.agent, c.hwnd, "", false, false, "");
        }

        private void StopSelectedChat()
        {
            ChatSummary c = GetSelectedChatSummary();
            if (c == null) return;
            if (!string.IsNullOrEmpty(c.jobId))
            {
                Jobs.StopJob(c.jobId);
                RefreshChatsAsync();
            }
            else if (c.hwnd > 0)
            {
                RunDesktopAsync("hotkey", c.agent, c.hwnd, "", false, false, "stop");
            }
        }

        private void CopySelectedChatSummary()
        {
            ChatSummary c = GetSelectedChatSummary();
            if (c == null) return;
            CopyTextToClipboard(FormatChatDetail(c));
            ChatDetailHeaderText.Text = "Copied chat summary to clipboard.";
        }

        public void RefreshStatus()
        {
            SystemStatus st = EnvironmentDetector.GetSystemStatus(Config, Jobs, Api.IsRunning, Api.BaseUrl);
            ApplyStatusToUi(st);
            ApplyWindowsToDropdown(DesktopController.ListWindows(Config));
        }

        public void RefreshStatusAsync(bool resetCache)
        {
            Thread t = new Thread(delegate()
            {
                try
                {
                    if (resetCache)
                    {
                        EnvironmentDetector.ResetStartAppsCache();
                    }
                    SystemStatus st = EnvironmentDetector.GetSystemStatus(Config, Jobs, Api.IsRunning, Api.BaseUrl);
                    List<DesktopWindowInfo> wins = DesktopController.ListWindows(Config);
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        ApplyStatusToUi(st);
                        ApplyWindowsToDropdown(wins);
                    }));
                }
                catch
                {
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ApplyStatusToUi(SystemStatus st)
        {
            SetBadge(BadgeClaudeCli, BadgeClaudeCliText, "Claude CLI: " + (st.claudeCli.installed ? "Ready" : "Not found"), st.claudeCli.installed);
            SetBadge(BadgeCodexCli, BadgeCodexCliText, "Codex CLI: " + (st.codexCli.installed ? "Ready" : "Not found"), st.codexCli.installed);
            SetBadge(BadgeClaudeDesktop, BadgeClaudeDesktopText, "Claude App: " + (st.claudeDesktop.running ? "Running" : "Closed"), st.claudeDesktop.running);
            SetBadge(BadgeCodexDesktop, BadgeCodexDesktopText, "Codex App: " + (st.codexDesktop.running ? "Running" : "Closed"), st.codexDesktop.running);

            if (st.apiRunning)
            {
                SetBadge(BadgeApi, BadgeApiText, "API: :" + Api.Port, true);
            }
            else if (Config.ApiEnabled)
            {
                SetBadge(BadgeApi, BadgeApiText, "API: Error", false);
            }
            else
            {
                SetBadge(BadgeApi, BadgeApiText, "API: Off", false);
            }

            ClaudeDesktopCardStatus.Text = st.claudeDesktop.running
                ? string.Format("Running ({0} window{1}) — {2}", st.claudeDesktop.windows.Count, st.claudeDesktop.windows.Count == 1 ? "" : "s", st.claudeDesktop.windows[0].title)
                : "Not running — Launch target: " + st.claudeDesktop.launchTarget;

            CodexDesktopCardStatus.Text = st.codexDesktop.running
                ? string.Format("Running ({0} window{1}) — {2}", st.codexDesktop.windows.Count, st.codexDesktop.windows.Count == 1 ? "" : "s", st.codexDesktop.windows[0].title)
                : "Not running — Launch target: " + st.codexDesktop.launchTarget;
        }

        private static void SetBadge(Border border, TextBlock text, string label, bool ok)
        {
            text.Text = label;
            if (ok)
            {
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));
                text.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
            }
            else
            {
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                text.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            }
        }

        private void UpdateOutputPaneMode()
        {
            bool both = TargetBothRadio.IsChecked == true;
            if (both)
            {
                SingleOutputGrid.Visibility = Visibility.Collapsed;
                DualOutputGrid.Visibility = Visibility.Visible;
            }
            else
            {
                SingleOutputGrid.Visibility = Visibility.Visible;
                DualOutputGrid.Visibility = Visibility.Collapsed;
                SingleOutputHeader.Text = TargetCodexRadio.IsChecked == true ? "OpenAI Codex Output" : "Claude Code Output";
            }
        }

        private void BrowseFolder()
        {
            using (Forms.FolderBrowserDialog dlg = new Forms.FolderBrowserDialog())
            {
                dlg.Description = "Choose working directory for Claude Code / Codex";
                if (!string.IsNullOrWhiteSpace(WorkingDirBox.Text) && Directory.Exists(WorkingDirBox.Text))
                {
                    dlg.SelectedPath = WorkingDirBox.Text;
                }
                if (dlg.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    WorkingDirBox.Text = dlg.SelectedPath;
                }
            }
        }

        private void BrowseExe(TextBox targetBox)
        {
            using (Forms.OpenFileDialog dlg = new Forms.OpenFileDialog())
            {
                dlg.Filter = "Executables & Scripts|*.exe;*.cmd;*.bat|All Files|*.*";
                if (dlg.ShowDialog() == Forms.DialogResult.OK)
                {
                    targetBox.Text = dlg.FileName;
                }
            }
        }

        private void RefreshRecentDirs()
        {
            SuppressRecentComboEvent = true;
            try
            {
                RecentDirsCombo.Items.Clear();
                for (int i = 0; i < Config.RecentWorkingDirs.Count; i++)
                {
                    RecentDirsCombo.Items.Add(Config.RecentWorkingDirs[i]);
                }
            }
            finally
            {
                SuppressRecentComboEvent = false;
            }
        }

        private void RunCliFromUi()
        {
            string prompt = CliPromptBox.Text ?? "";
            if (string.IsNullOrWhiteSpace(prompt))
            {
                CliStatusText.Text = "Please enter a prompt first.";
                return;
            }

            string target = "claude";
            if (TargetBothRadio.IsChecked == true) target = "both";
            else if (TargetCodexRadio.IsChecked == true) target = "codex";

            CliRunRequest req = new CliRunRequest();
            req.target = target;
            req.prompt = prompt;
            req.workingDir = WorkingDirBox.Text.Trim();
            req.model = ModelBox.Text.Trim();
            req.claudePermissionMode = GetSelectedTag(ClaudeModeCombo, "default");
            req.codexSandboxMode = GetSelectedTag(CodexSandboxCombo, "workspace-write");
            req.continueLast = ContinueSessionCheck.IsChecked == true;
            req.sessionId = SessionIdBox.Text.Trim();
            req.skipGitRepoCheck = SkipGitCheck.IsChecked == true;
            req.rawOutput = RawOutputCheck.IsChecked == true;
            req.extraArgs = ExtraArgsBox.Text.Trim();
            req.source = "gui";
            req.wait = false;

            UpdateOutputPaneMode();
            if (target == "both")
            {
                ClaudeOutputBox.Text = "";
                CodexOutputBox.Text = "";
                ActiveSingleJobId = "";
                ActiveClaudeJobId = "";
                ActiveCodexJobId = "";
            }
            else
            {
                SingleOutputBox.Text = "";
                ActiveSingleJobId = "";
                ActiveClaudeJobId = "";
                ActiveCodexJobId = "";
            }

            try
            {
                List<JobRecord> started = Jobs.StartCliJobs(req);
                string immediateError = "";
                for (int i = 0; i < started.Count; i++)
                {
                    JobRecord j = started[i];
                    if (target == "both")
                    {
                        if (j.agent == "claude") ActiveClaudeJobId = j.id;
                        else if (j.agent == "codex") ActiveCodexJobId = j.id;
                    }
                    else
                    {
                        ActiveSingleJobId = j.id;
                    }
                    if (j.status == "failed" && !string.IsNullOrEmpty(j.errorMessage))
                    {
                        string msg = "[Error] " + j.errorMessage + "\r\n";
                        if (target == "both")
                        {
                            if (j.agent == "claude") ClaudeOutputBox.Text = msg;
                            else if (j.agent == "codex") CodexOutputBox.Text = msg;
                        }
                        else
                        {
                            SingleOutputBox.Text = msg;
                        }
                        immediateError = j.errorMessage;
                    }
                }
                RefreshRecentDirs();
                UpdateCliButtons();
                if (!string.IsNullOrEmpty(immediateError))
                {
                    CliStatusText.Text = "Error: " + immediateError;
                }
                else
                {
                    CliStatusText.Text = target == "both" ? "Running Claude & Codex..." : string.Format("Running {0}...", target);
                }
            }
            catch (Exception ex)
            {
                CliStatusText.Text = "Error: " + ex.Message;
            }
        }

        private void StopActiveCliJobs()
        {
            if (!string.IsNullOrEmpty(ActiveSingleJobId)) Jobs.StopJob(ActiveSingleJobId);
            if (!string.IsNullOrEmpty(ActiveClaudeJobId)) Jobs.StopJob(ActiveClaudeJobId);
            if (!string.IsNullOrEmpty(ActiveCodexJobId)) Jobs.StopJob(ActiveCodexJobId);
            CliStatusText.Text = "Stopping...";
        }

        private void ClearCliOutputs()
        {
            SingleOutputBox.Text = "";
            ClaudeOutputBox.Text = "";
            CodexOutputBox.Text = "";
            CliStatusText.Text = "Cleared.";
        }

        private void CopyCliOutputs()
        {
            if (TargetBothRadio.IsChecked == true)
            {
                string combined = "=== CLAUDE CODE ===\r\n" + ClaudeOutputBox.Text + "\r\n\r\n=== OPENAI CODEX ===\r\n" + CodexOutputBox.Text;
                CopyTextToClipboard(combined);
            }
            else
            {
                CopyTextToClipboard(SingleOutputBox.Text);
            }
            CliStatusText.Text = "Copied to clipboard.";
        }

        private void ReloadActiveJobText()
        {
            bool raw = ShowRawStreamCheck.IsChecked == true;
            if (!string.IsNullOrEmpty(ActiveSingleJobId))
            {
                JobRecord j = Jobs.GetJob(ActiveSingleJobId);
                if (j != null) SingleOutputBox.Text = FormatJobText(j, raw);
            }
            if (!string.IsNullOrEmpty(ActiveClaudeJobId))
            {
                JobRecord j = Jobs.GetJob(ActiveClaudeJobId);
                if (j != null) ClaudeOutputBox.Text = FormatJobText(j, raw);
            }
            if (!string.IsNullOrEmpty(ActiveCodexJobId))
            {
                JobRecord j = Jobs.GetJob(ActiveCodexJobId);
                if (j != null) CodexOutputBox.Text = FormatJobText(j, raw);
            }
        }

        private static string FormatJobText(JobRecord j, bool includeRaw)
        {
            if (!includeRaw)
            {
                if (!string.IsNullOrEmpty(j.formattedOutput)) return j.formattedOutput;
                if (!string.IsNullOrEmpty(j.errorMessage)) return "[Error] " + j.errorMessage + "\r\n" + j.stderr;
                return j.stderr ?? "";
            }
            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrEmpty(j.rawStdout)) sb.AppendLine("--- STDOUT ---").AppendLine(j.rawStdout);
            if (!string.IsNullOrEmpty(j.stderr)) sb.AppendLine("--- STDERR ---").AppendLine(j.stderr);
            if (!string.IsNullOrEmpty(j.errorMessage)) sb.AppendLine("--- ERROR ---").AppendLine(j.errorMessage);
            return sb.ToString();
        }

        private void OnJobOutputAppended(string jobId, string stream, string text)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                bool showRaw = ShowRawStreamCheck.IsChecked == true;
                bool shouldShow = (!showRaw && stream == "formatted") || (showRaw && (stream == "raw" || stream == "stderr"));
                if (!shouldShow) return;

                string prefix = (showRaw && stream == "stderr") ? "[STDERR] " : "";
                if (jobId == ActiveSingleJobId)
                {
                    SingleOutputBox.AppendText(prefix + text);
                    SingleOutputBox.ScrollToEnd();
                }
                else if (jobId == ActiveClaudeJobId)
                {
                    ClaudeOutputBox.AppendText(prefix + text);
                    ClaudeOutputBox.ScrollToEnd();
                }
                else if (jobId == ActiveCodexJobId)
                {
                    CodexOutputBox.AppendText(prefix + text);
                    CodexOutputBox.ScrollToEnd();
                }
            }));
        }

        private void OnJobChanged(JobRecord job)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                UpdateCliButtons();
                if (job.id == ActiveSingleJobId)
                {
                    string extra = string.IsNullOrEmpty(job.sessionId) ? "" : " | Session: " + job.sessionId;
                    CliStatusText.Text = string.Format("{0}: {1}{2}", job.agent.ToUpperInvariant(), job.status, extra);
                    CliActivityText.Text = string.IsNullOrEmpty(job.currentActivity) ? "" : ("Working on: " + job.currentActivity);
                    SingleOutputHeader.Text = string.IsNullOrEmpty(job.currentActivity)
                        ? (job.agent == "codex" ? "OpenAI Codex Output" : "Claude Code Output")
                        : string.Format("{0} — {1}", job.agent == "codex" ? "OpenAI Codex" : "Claude Code", job.currentActivity);
                    if (job.status == "failed" && !string.IsNullOrEmpty(job.errorMessage) && string.IsNullOrEmpty(SingleOutputBox.Text))
                    {
                        SingleOutputBox.Text = "[Error] " + job.errorMessage + "\r\n" + job.stderr;
                    }
                }
                else if (job.id == ActiveClaudeJobId)
                {
                    ClaudeOutputHeader.Text = string.IsNullOrEmpty(job.currentActivity)
                        ? string.Format("Claude Code ({0})", job.status)
                        : string.Format("Claude Code ({0}) — {1}", job.status, job.currentActivity);
                    if (job.status == "failed" && !string.IsNullOrEmpty(job.errorMessage) && string.IsNullOrEmpty(ClaudeOutputBox.Text))
                    {
                        ClaudeOutputBox.Text = "[Error] " + job.errorMessage + "\r\n" + job.stderr;
                    }
                }
                else if (job.id == ActiveCodexJobId)
                {
                    CodexOutputHeader.Text = string.IsNullOrEmpty(job.currentActivity)
                        ? string.Format("OpenAI Codex ({0})", job.status)
                        : string.Format("OpenAI Codex ({0}) — {1}", job.status, job.currentActivity);
                    if (job.status == "failed" && !string.IsNullOrEmpty(job.errorMessage) && string.IsNullOrEmpty(CodexOutputBox.Text))
                    {
                        CodexOutputBox.Text = "[Error] " + job.errorMessage + "\r\n" + job.stderr;
                    }
                }

                if (!SuppressHistoryRefresh)
                {
                    RefreshJobsList();
                }
            }));
        }

        private void UpdateCliButtons()
        {
            bool anyRunning = IsJobRunning(ActiveSingleJobId) || IsJobRunning(ActiveClaudeJobId) || IsJobRunning(ActiveCodexJobId);
            StopCliBtn.IsEnabled = anyRunning;
        }

        private bool IsJobRunning(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            JobRecord j = Jobs.GetJob(id);
            return j != null && (j.status == "running" || j.status == "queued");
        }

        private void ApplyWindowsToDropdown(List<DesktopWindowInfo> wins)
        {
            DesktopTargetCombo.Items.Clear();
            DesktopTargetCombo.Items.Add(new DesktopComboOption { Label = "Claude Desktop (Auto-match)", Target = "claude", Hwnd = 0 });
            DesktopTargetCombo.Items.Add(new DesktopComboOption { Label = "OpenAI Codex / ChatGPT Desktop (Auto-match)", Target = "codex", Hwnd = 0 });

            if (wins != null)
            {
                for (int i = 0; i < wins.Count; i++)
                {
                    DesktopWindowInfo w = wins[i];
                    DesktopTargetCombo.Items.Add(new DesktopComboOption
                    {
                        Label = w.ToString(),
                        Target = string.IsNullOrEmpty(w.matchedAgent) ? "window" : w.matchedAgent,
                        Hwnd = w.hwnd
                    });
                }
            }
            if (DesktopTargetCombo.Items.Count > 0)
            {
                DesktopTargetCombo.SelectedIndex = 0;
            }
        }

        private DesktopComboOption GetSelectedDesktopTarget()
        {
            DesktopComboOption opt = DesktopTargetCombo.SelectedItem as DesktopComboOption;
            if (opt != null) return opt;
            return new DesktopComboOption { Label = "Claude Desktop", Target = "claude", Hwnd = 0 };
        }

        private void SendDesktopFromUi()
        {
            string prompt = DesktopPromptBox.Text ?? "";
            if (string.IsNullOrWhiteSpace(prompt))
            {
                DesktopStatusText.Text = "Please enter a prompt first.";
                return;
            }
            DesktopComboOption opt = GetSelectedDesktopTarget();
            RunDesktopAsync("send", opt.Target, opt.Hwnd, prompt, DesktopAutoSubmitCheck.IsChecked == true, DesktopNewChatCheck.IsChecked == true, "");
        }

        private void RunDesktopAsync(string action, string target, long hwnd, string prompt, bool submit, bool newChat, string hotkeyAction)
        {
            DesktopStatusText.Text = string.Format("Running desktop:{0}...", action);
            Thread t = new Thread(delegate()
            {
                DesktopActionResult res = null;
                if (action == "launch")
                {
                    res = DesktopController.LaunchApp(target, Config);
                    Jobs.RecordDesktopJob(target, "launch", "gui", "", res);
                }
                else if (action == "focus")
                {
                    res = DesktopController.FocusTarget(target, hwnd, Config);
                }
                else if (action == "send")
                {
                    DesktopActionRequest req = new DesktopActionRequest();
                    req.target = target;
                    req.hwnd = hwnd;
                    req.prompt = prompt;
                    req.submit = submit;
                    req.newChat = newChat;
                    req.source = "gui";
                    res = DesktopController.SendPrompt(req, Config);
                    Jobs.RecordDesktopJob(target, "send", "gui", prompt, res);
                }
                else if (action == "read")
                {
                    res = DesktopController.ReadVisibleText(target, hwnd, Config, 20000);
                }
                else if (action == "inspect")
                {
                    res = DesktopController.InspectControls(target, hwnd, Config);
                }
                else if (action == "hotkey")
                {
                    DesktopActionRequest req = new DesktopActionRequest();
                    req.target = target;
                    req.hwnd = hwnd;
                    req.hotkeyAction = hotkeyAction;
                    req.source = "gui";
                    res = DesktopController.SendHotkeyAction(req, Config);
                    Jobs.RecordDesktopJob(target, "hotkey:" + hotkeyAction, "gui", "", res);
                }

                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (res == null)
                    {
                        DesktopStatusText.Text = "Unknown action.";
                        return;
                    }
                    if (res.ok)
                    {
                        DesktopStatusText.Text = res.message;
                        if (!string.IsNullOrEmpty(res.text))
                        {
                            DesktopOutputBox.Text = res.text;
                        }
                    }
                    else
                    {
                        DesktopStatusText.Text = "Error: " + res.error;
                        if (!string.IsNullOrEmpty(res.text))
                        {
                            DesktopOutputBox.Text = "[Error] " + res.error + "\r\n\r\n" + res.text;
                        }
                        else
                        {
                            DesktopOutputBox.Text = "[Error] " + res.error;
                        }
                    }
                    if (action == "launch")
                    {
                        RefreshStatusAsync(false);
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void RefreshJobsList()
        {
            string selectedId = "";
            JobListItem prev = JobsListView.SelectedItem as JobListItem;
            if (prev != null) selectedId = prev.id;

            SuppressHistoryRefresh = true;
            try
            {
                List<JobRecord> list = Jobs.ListJobs(100);
                JobItems.Clear();
                JobListItem reselect = null;
                for (int i = 0; i < list.Count; i++)
                {
                    JobRecord j = list[i];
                    string localTime = j.createdUtc;
                    DateTime dt;
                    if (DateTime.TryParse(j.createdUtc, out dt))
                    {
                        localTime = dt.ToLocalTime().ToString("MM/dd HH:mm:ss");
                    }
                    string preview = (j.prompt ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    if (preview.Length > 80) preview = preview.Substring(0, 80) + "...";
                    JobListItem item = new JobListItem
                    {
                        id = j.id,
                        createdLocal = localTime,
                        agent = j.agent,
                        kind = j.kind,
                        source = j.source,
                        status = j.status,
                        durationLabel = j.durationMs > 0 ? string.Format("{0:0.0}s", j.durationMs / 1000.0) : "-",
                        currentActivity = !string.IsNullOrEmpty(j.currentActivity) ? j.currentActivity : (j.status ?? ""),
                        promptPreview = preview
                    };
                    JobItems.Add(item);
                    if (item.id == selectedId) reselect = item;
                }
                if (reselect != null) JobsListView.SelectedItem = reselect;
            }
            finally
            {
                SuppressHistoryRefresh = false;
            }
        }

        private JobRecord GetSelectedJobRecord()
        {
            JobListItem item = JobsListView.SelectedItem as JobListItem;
            if (item == null) return null;
            return Jobs.GetJob(item.id);
        }

        private void ShowSelectedJobDetail()
        {
            JobRecord rec = GetSelectedJobRecord();
            if (rec == null)
            {
                JobDetailMetaText.Text = "Select a job to inspect details.";
                JobDetailPromptBox.Text = "";
                JobDetailOutputBox.Text = "";
                return;
            }
            JobDetailMetaText.Text = string.Format("ID: {0} | Agent: {1} | Status: {2} | Exit: {3} | Session: {4}",
                rec.id, rec.agent, rec.status, rec.exitCode, string.IsNullOrEmpty(rec.sessionId) ? "-" : rec.sessionId);
            JobDetailPromptBox.Text = rec.prompt ?? "";
            string outText = rec.formattedOutput ?? "";
            if (!string.IsNullOrEmpty(rec.errorMessage))
            {
                outText = "[Error] " + rec.errorMessage + "\r\n" + outText;
            }
            if (string.IsNullOrEmpty(outText) && !string.IsNullOrEmpty(rec.stderr))
            {
                outText = rec.stderr;
            }
            JobDetailOutputBox.Text = outText;
        }

        private void LoadSettingsIntoUi()
        {
            SettingsClaudeCliBox.Text = Config.ClaudeCliPath;
            SettingsCodexCliBox.Text = Config.CodexCliPath;
            SettingsClaudeDesktopBox.Text = Config.ClaudeDesktopLaunchTarget;
            SettingsCodexDesktopBox.Text = Config.CodexDesktopLaunchTarget;
            SettingsClaudeTitleBox.Text = Config.ClaudeWindowTitleFilter;
            SettingsCodexTitleBox.Text = Config.CodexWindowTitleFilter;
            SettingsApiEnabledCheck.IsChecked = Config.ApiEnabled;
            SettingsApiPortBox.Text = Config.ApiPort.ToString();
            SettingsRequireTokenCheck.IsChecked = Config.RequireApiToken;
            SettingsApiTokenBox.Text = AppConfig.EnsureApiToken();
            UpdateApiUsageExamples();
        }

        private void UpdateApiUsageExamples()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string ctl = Path.Combine(exeDir, "agentctl.exe");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Check status of CLIs, desktop apps, and local API");
            sb.AppendLine(string.Format("\"{0}\" status --json", ctl));
            sb.AppendLine();
            sb.AppendLine("# See what every Claude & Codex chat is currently working on");
            sb.AppendLine(string.Format("\"{0}\" chats", ctl));
            sb.AppendLine(string.Format("\"{0}\" chats --json", ctl));
            sb.AppendLine();
            sb.AppendLine("# Run Claude Code & OpenAI Codex in parallel (shows up live in GUI)");
            sb.AppendLine(string.Format("\"{0}\" cli --target both --cwd \"C:\\path\\to\\repo\" --prompt \"Review this project\" --json", ctl));
            sb.AppendLine();
            sb.AppendLine("# Send a prompt to Claude Desktop or Codex Desktop");
            sb.AppendLine(string.Format("\"{0}\" desktop send --target claude --prompt \"Summarize this window\"", ctl));
            sb.AppendLine(string.Format("\"{0}\" desktop read --target codex --json", ctl));
            sb.AppendLine();
            sb.AppendLine(string.Format("# Direct HTTP API (loopback only): http://127.0.0.1:{0}/api/status", Config.ApiPort));
            sb.AppendLine(string.Format("# Header: X-AgentController-Token: {0}", SettingsApiTokenBox.Text));
            ApiUsageExamplesBox.Text = sb.ToString();
        }

        private void SaveSettingsFromUi()
        {
            Config.ClaudeCliPath = SettingsClaudeCliBox.Text.Trim();
            Config.CodexCliPath = SettingsCodexCliBox.Text.Trim();
            Config.ClaudeDesktopLaunchTarget = SettingsClaudeDesktopBox.Text.Trim();
            Config.CodexDesktopLaunchTarget = SettingsCodexDesktopBox.Text.Trim();
            Config.ClaudeWindowTitleFilter = SettingsClaudeTitleBox.Text.Trim();
            Config.CodexWindowTitleFilter = SettingsCodexTitleBox.Text.Trim();
            Config.ApiEnabled = SettingsApiEnabledCheck.IsChecked == true;
            Config.RequireApiToken = SettingsRequireTokenCheck.IsChecked == true;

            int parsedPort;
            if (int.TryParse(SettingsApiPortBox.Text.Trim(), out parsedPort) && parsedPort >= 1024 && parsedPort <= 65535)
            {
                Config.ApiPort = parsedPort;
            }
            else
            {
                SettingsStatusText.Text = "Port must be 1024–65535.";
                return;
            }

            Config.Save();
            EnvironmentDetector.ResetStartAppsCache();
            if (Config.ApiEnabled)
            {
                if (!Api.IsRunning) Api.Start();
            }
            else
            {
                Api.Stop();
            }
            RefreshStatusAsync(true);
            UpdateApiUsageExamples();
            SettingsStatusText.Text = "Saved! (Port changes take effect on restart.)";
        }

        private static string GetSelectedTag(ComboBox combo, string fallback)
        {
            ComboBoxItem item = combo.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag != null)
            {
                return Convert.ToString(item.Tag);
            }
            return fallback;
        }

        private static void CopyTextToClipboard(string text)
        {
            try
            {
                Clipboard.SetDataObject(text ?? "", true);
            }
            catch
            {
            }
        }
    }
}
