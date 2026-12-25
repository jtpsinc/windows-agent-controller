using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AgentController
{
    public static class StoragePaths
    {
        public static string DataDir
        {
            get
            {
                string overrideDir = Environment.GetEnvironmentVariable("AGENTCTL_DATA_DIR");
                if (!string.IsNullOrWhiteSpace(overrideDir))
                {
                    return overrideDir.Trim();
                }
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(DataDir, "config.json"); }
        }

        public static string HistoryPath
        {
            get { return Path.Combine(DataDir, "history.json"); }
        }

        public static string ApiTokenPath
        {
            get { return Path.Combine(DataDir, "api_token.txt"); }
        }

        public static void EnsureDataDir()
        {
            string dir = DataDir;
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
    }

    public static class JsonHelper
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            serializer.RecursionLimit = 100;
            return serializer;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return default(T);
            }
            return CreateSerializer().Deserialize<T>(json);
        }

        public static Dictionary<string, object> DeserializeDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            object parsed = CreateSerializer().DeserializeObject(json);
            return parsed as Dictionary<string, object>;
        }

        public static string GetString(Dictionary<string, object> dict, string key, string defaultValue)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return defaultValue;
            }
            return Convert.ToString(dict[key]);
        }

        public static bool GetBool(Dictionary<string, object> dict, string key, bool defaultValue)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return defaultValue;
            }
            object val = dict[key];
            if (val is bool)
            {
                return (bool)val;
            }
            bool parsed;
            if (bool.TryParse(Convert.ToString(val), out parsed))
            {
                return parsed;
            }
            return defaultValue;
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int defaultValue)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return defaultValue;
            }
            try
            {
                return Convert.ToInt32(dict[key]);
            }
            catch
            {
                int parsed;
                if (int.TryParse(Convert.ToString(dict[key]), out parsed))
                {
                    return parsed;
                }
                return defaultValue;
            }
        }

        public static long GetLong(Dictionary<string, object> dict, string key, long defaultValue)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return defaultValue;
            }
            try
            {
                return Convert.ToInt64(dict[key]);
            }
            catch
            {
                long parsed;
                if (long.TryParse(Convert.ToString(dict[key]), out parsed))
                {
                    return parsed;
                }
                return defaultValue;
            }
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return null;
            }
            return dict[key] as Dictionary<string, object>;
        }

        public static ArrayList GetList(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
            {
                return null;
            }
            object val = dict[key];
            ArrayList al = val as ArrayList;
            if (al != null)
            {
                return al;
            }
            object[] arr = val as object[];
            if (arr != null)
            {
                ArrayList result = new ArrayList();
                result.AddRange(arr);
                return result;
            }
            return null;
        }
    }

    public class AppConfig
    {
        public string ClaudeCliPath { get; set; }
        public string CodexCliPath { get; set; }
        public string ClaudeDesktopLaunchTarget { get; set; }
        public string CodexDesktopLaunchTarget { get; set; }
        public string ClaudeWindowTitleFilter { get; set; }
        public string CodexWindowTitleFilter { get; set; }
        public string DefaultWorkingDir { get; set; }
        public List<string> RecentWorkingDirs { get; set; }
        public bool ApiEnabled { get; set; }
        public int ApiPort { get; set; }
        public bool RequireApiToken { get; set; }
        public string LastClaudeSessionId { get; set; }
        public string LastCodexSessionId { get; set; }

        public AppConfig()
        {
            ClaudeCliPath = "";
            CodexCliPath = "";
            ClaudeDesktopLaunchTarget = "";
            CodexDesktopLaunchTarget = "";
            ClaudeWindowTitleFilter = "Claude";
            CodexWindowTitleFilter = "Codex|ChatGPT";
            DefaultWorkingDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            RecentWorkingDirs = new List<string>();
            ApiEnabled = true;
            ApiPort = 47821;
            RequireApiToken = true;
            LastClaudeSessionId = "";
            LastCodexSessionId = "";
        }

        public static AppConfig Load()
        {
            try
            {
                string path = StoragePaths.ConfigPath;
                if (!File.Exists(path))
                {
                    return new AppConfig();
                }
                string json = File.ReadAllText(path, new UTF8Encoding(false));
                AppConfig cfg = JsonHelper.Deserialize<AppConfig>(json);
                if (cfg == null)
                {
                    return new AppConfig();
                }
                cfg.Normalize();
                return cfg;
            }
            catch
            {
                return new AppConfig();
            }
        }

        public void Normalize()
        {
            if (ClaudeCliPath == null) ClaudeCliPath = "";
            if (CodexCliPath == null) CodexCliPath = "";
            if (ClaudeDesktopLaunchTarget == null) ClaudeDesktopLaunchTarget = "";
            if (CodexDesktopLaunchTarget == null) CodexDesktopLaunchTarget = "";
            if (string.IsNullOrWhiteSpace(ClaudeWindowTitleFilter)) ClaudeWindowTitleFilter = "Claude";
            if (string.IsNullOrWhiteSpace(CodexWindowTitleFilter)) CodexWindowTitleFilter = "Codex|ChatGPT";
            if (string.IsNullOrWhiteSpace(DefaultWorkingDir))
            {
                DefaultWorkingDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            if (RecentWorkingDirs == null) RecentWorkingDirs = new List<string>();
            if (ApiPort < 1024 || ApiPort > 65535) ApiPort = 47821;
            if (LastClaudeSessionId == null) LastClaudeSessionId = "";
            if (LastCodexSessionId == null) LastCodexSessionId = "";
        }

        public void Save()
        {
            StoragePaths.EnsureDataDir();
            Normalize();
            string json = JsonHelper.Serialize(this);
            File.WriteAllText(StoragePaths.ConfigPath, json, new UTF8Encoding(false));
        }

        public void AddRecentWorkingDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }
            string trimmed = dir.Trim();
            for (int i = RecentWorkingDirs.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentWorkingDirs[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    RecentWorkingDirs.RemoveAt(i);
                }
            }
            RecentWorkingDirs.Insert(0, trimmed);
            if (RecentWorkingDirs.Count > 12)
            {
                RecentWorkingDirs.RemoveRange(12, RecentWorkingDirs.Count - 12);
            }
            DefaultWorkingDir = trimmed;
        }

        public static string EnsureApiToken()
        {
            StoragePaths.EnsureDataDir();
            string path = StoragePaths.ApiTokenPath;
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path, new UTF8Encoding(false)).Trim();
                if (existing.Length >= 16)
                {
                    return existing;
                }
            }
            return RegenerateApiToken();
        }

        public static string RegenerateApiToken()
        {
            StoragePaths.EnsureDataDir();
            byte[] bytes = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            StringBuilder sb = new StringBuilder(32);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            string token = sb.ToString();
            File.WriteAllText(StoragePaths.ApiTokenPath, token, new UTF8Encoding(false));
            return token;
        }
    }

    public class CliToolInfo
    {
        public bool installed { get; set; }
        public string path { get; set; }
        public string source { get; set; }

        public CliToolInfo()
        {
            installed = false;
            path = "";
            source = "none";
        }
    }

    public class DesktopWindowInfo
    {
        public long hwnd { get; set; }
        public int processId { get; set; }
        public string processName { get; set; }
        public string title { get; set; }
        public string matchedAgent { get; set; }

        public DesktopWindowInfo()
        {
            hwnd = 0;
            processId = 0;
            processName = "";
            title = "";
            matchedAgent = "";
        }

        public override string ToString()
        {
            string tag = string.IsNullOrEmpty(matchedAgent) ? "" : string.Format("[{0}] ", matchedAgent.ToUpperInvariant());
            return string.Format("{0}{1} ({2})", tag, title, processName);
        }
    }

    public class DesktopAppInfo
    {
        public bool running { get; set; }
        public string launchTarget { get; set; }
        public List<DesktopWindowInfo> windows { get; set; }

        public DesktopAppInfo()
        {
            running = false;
            launchTarget = "";
            windows = new List<DesktopWindowInfo>();
        }
    }

    public class SystemStatus
    {
        public CliToolInfo claudeCli { get; set; }
        public CliToolInfo codexCli { get; set; }
        public DesktopAppInfo claudeDesktop { get; set; }
        public DesktopAppInfo codexDesktop { get; set; }
        public bool apiEnabled { get; set; }
        public bool apiRunning { get; set; }
        public string apiUrl { get; set; }
        public int activeJobCount { get; set; }
        public int totalJobCount { get; set; }
        public string lastClaudeSessionId { get; set; }
        public string lastCodexSessionId { get; set; }

        public SystemStatus()
        {
            claudeCli = new CliToolInfo();
            codexCli = new CliToolInfo();
            claudeDesktop = new DesktopAppInfo();
            codexDesktop = new DesktopAppInfo();
            apiEnabled = false;
            apiRunning = false;
            apiUrl = "";
            activeJobCount = 0;
            totalJobCount = 0;
            lastClaudeSessionId = "";
            lastCodexSessionId = "";
        }
    }

    public class CliRunRequest
    {
        public string target { get; set; }
        public string prompt { get; set; }
        public string workingDir { get; set; }
        public string model { get; set; }
        public string claudePermissionMode { get; set; }
        public string codexSandboxMode { get; set; }
        public string codexApprovalPolicy { get; set; }
        public bool skipGitRepoCheck { get; set; }
        public bool continueLast { get; set; }
        public string sessionId { get; set; }
        public bool rawOutput { get; set; }
        public string extraArgs { get; set; }
        public bool wait { get; set; }
        public int timeoutSec { get; set; }
        public string source { get; set; }

        public CliRunRequest()
        {
            target = "claude";
            prompt = "";
            workingDir = "";
            model = "";
            claudePermissionMode = "default";
            codexSandboxMode = "workspace-write";
            codexApprovalPolicy = "";
            skipGitRepoCheck = true;
            continueLast = false;
            sessionId = "";
            rawOutput = false;
            extraArgs = "";
            wait = true;
            timeoutSec = 300;
            source = "gui";
        }
    }

    public class DesktopActionRequest
    {
        public string target { get; set; }
        public long hwnd { get; set; }
        public string prompt { get; set; }
        public bool submit { get; set; }
        public bool newChat { get; set; }
        public int focusDelayMs { get; set; }
        public string hotkeyAction { get; set; }
        public string source { get; set; }

        public DesktopActionRequest()
        {
            target = "claude";
            hwnd = 0;
            prompt = "";
            submit = true;
            newChat = false;
            focusDelayMs = 350;
            hotkeyAction = "";
            source = "gui";
        }
    }

    public class DesktopActionResult
    {
        public bool ok { get; set; }
        public string target { get; set; }
        public long hwnd { get; set; }
        public string windowTitle { get; set; }
        public string processName { get; set; }
        public bool composerMatched { get; set; }
        public bool submitted { get; set; }
        public string message { get; set; }
        public string text { get; set; }
        public string error { get; set; }

        public DesktopActionResult()
        {
            ok = false;
            target = "";
            hwnd = 0;
            windowTitle = "";
            processName = "";
            composerMatched = false;
            submitted = false;
            message = "";
            text = "";
            error = "";
        }
    }

    public class JobRecord
    {
        public string id { get; set; }
        public string createdUtc { get; set; }
        public string finishedUtc { get; set; }
        public long durationMs { get; set; }
        public string agent { get; set; }
        public string kind { get; set; }
        public string source { get; set; }
        public string status { get; set; }
        public string workingDir { get; set; }
        public string commandPreview { get; set; }
        public string prompt { get; set; }
        public string formattedOutput { get; set; }
        public string rawStdout { get; set; }
        public string stderr { get; set; }
        public string sessionId { get; set; }
        public int exitCode { get; set; }
        public string errorMessage { get; set; }
        public int pid { get; set; }
        public string topic { get; set; }
        public string currentActivity { get; set; }
        public string lastUpdateUtc { get; set; }
        public List<string> recentSteps { get; set; }

        public JobRecord()
        {
            id = "";
            createdUtc = "";
            finishedUtc = "";
            durationMs = 0;
            agent = "";
            kind = "cli";
            source = "gui";
            status = "queued";
            workingDir = "";
            commandPreview = "";
            prompt = "";
            formattedOutput = "";
            rawStdout = "";
            stderr = "";
            sessionId = "";
            exitCode = -1;
            errorMessage = "";
            pid = 0;
            topic = "";
            currentActivity = "";
            lastUpdateUtc = "";
            recentSteps = new List<string>();
        }

        public JobRecord Clone()
        {
            JobRecord copy = new JobRecord();
            copy.id = id;
            copy.createdUtc = createdUtc;
            copy.finishedUtc = finishedUtc;
            copy.durationMs = durationMs;
            copy.agent = agent;
            copy.kind = kind;
            copy.source = source;
            copy.status = status;
            copy.workingDir = workingDir;
            copy.commandPreview = commandPreview;
            copy.prompt = prompt;
            copy.formattedOutput = formattedOutput;
            copy.rawStdout = rawStdout;
            copy.stderr = stderr;
            copy.sessionId = sessionId;
            copy.exitCode = exitCode;
            copy.errorMessage = errorMessage;
            copy.pid = pid;
            copy.topic = topic;
            copy.currentActivity = currentActivity;
            copy.lastUpdateUtc = lastUpdateUtc;
            copy.recentSteps = recentSteps != null ? new List<string>(recentSteps) : new List<string>();
            return copy;
        }
    }

    public class DesktopWindowActivity
    {
        public long hwnd { get; set; }
        public string title { get; set; }
        public string processName { get; set; }
        public string matchedAgent { get; set; }
        public string state { get; set; }
        public string topic { get; set; }
        public string currentActivity { get; set; }
        public string latestSnippet { get; set; }
        public bool detectedGenerating { get; set; }

        public DesktopWindowActivity()
        {
            hwnd = 0;
            title = "";
            processName = "";
            matchedAgent = "";
            state = "Idle";
            topic = "";
            currentActivity = "";
            latestSnippet = "";
            detectedGenerating = false;
        }
    }

    public class ChatSummary
    {
        public string id { get; set; }
        public string agent { get; set; }
        public string source { get; set; }
        public string sourceLabel { get; set; }
        public string state { get; set; }
        public string projectOrWindow { get; set; }
        public string workingDir { get; set; }
        public string gitBranch { get; set; }
        public string sessionId { get; set; }
        public long hwnd { get; set; }
        public string topic { get; set; }
        public string currentActivity { get; set; }
        public string latestSnippet { get; set; }
        public List<string> recentSteps { get; set; }
        public string updatedUtc { get; set; }
        public long ageSeconds { get; set; }
        public string updatedAgo { get; set; }
        public string jobId { get; set; }
        public string filePath { get; set; }

        public ChatSummary()
        {
            id = "";
            agent = "";
            source = "";
            sourceLabel = "";
            state = "Idle";
            projectOrWindow = "";
            workingDir = "";
            gitBranch = "";
            sessionId = "";
            hwnd = 0;
            topic = "";
            currentActivity = "";
            latestSnippet = "";
            recentSteps = new List<string>();
            updatedUtc = "";
            ageSeconds = 0;
            updatedAgo = "";
            jobId = "";
            filePath = "";
        }
    }
}
