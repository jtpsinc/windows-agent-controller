using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AgentController
{
    public static class EnvironmentDetector
    {
        private static readonly object CacheLock = new object();
        private static bool StartAppsLoaded = false;
        private static string CachedClaudeAumid = "";
        private static string CachedCodexAumid = "";

        public static CliToolInfo DetectClaudeCli(AppConfig cfg)
        {
            if (cfg != null && !string.IsNullOrWhiteSpace(cfg.ClaudeCliPath))
            {
                string configured = cfg.ClaudeCliPath.Trim();
                if (File.Exists(configured))
                {
                    CliToolInfo info = new CliToolInfo();
                    info.installed = true;
                    info.path = configured;
                    info.source = "config";
                    return info;
                }
            }

            string fromPath = FindInPath(new string[] { "claude.exe", "claude.cmd", "claude.bat" });
            if (!string.IsNullOrEmpty(fromPath))
            {
                CliToolInfo info = new CliToolInfo();
                info.installed = true;
                info.path = fromPath;
                info.source = "path";
                return info;
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] candidates = new string[]
            {
                Path.Combine(userProfile, ".local\\bin\\claude.exe"),
                Path.Combine(appData, "npm\\claude.cmd"),
                Path.Combine(appData, "npm\\claude.exe"),
                Path.Combine(localAppData, "Programs\\claude\\claude.exe"),
                Path.Combine(userProfile, ".claude\\local\\claude.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    CliToolInfo info = new CliToolInfo();
                    info.installed = true;
                    info.path = candidates[i];
                    info.source = "common";
                    return info;
                }
            }

            return new CliToolInfo();
        }

        public static CliToolInfo DetectCodexCli(AppConfig cfg)
        {
            if (cfg != null && !string.IsNullOrWhiteSpace(cfg.CodexCliPath))
            {
                string configured = cfg.CodexCliPath.Trim();
                if (File.Exists(configured))
                {
                    CliToolInfo info = new CliToolInfo();
                    info.installed = true;
                    info.path = configured;
                    info.source = "config";
                    return info;
                }
            }

            string fromPath = FindInPath(new string[] { "codex.exe", "codex.cmd", "codex.bat" });
            if (!string.IsNullOrEmpty(fromPath))
            {
                CliToolInfo info = new CliToolInfo();
                info.installed = true;
                info.path = fromPath;
                info.source = "path";
                return info;
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] candidates = new string[]
            {
                Path.Combine(appData, "npm\\codex.cmd"),
                Path.Combine(appData, "npm\\codex.exe"),
                Path.Combine(userProfile, ".local\\bin\\codex.exe"),
                Path.Combine(localAppData, "Programs\\codex\\codex.exe"),
                Path.Combine(userProfile, ".cargo\\bin\\codex.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    CliToolInfo info = new CliToolInfo();
                    info.installed = true;
                    info.path = candidates[i];
                    info.source = "common";
                    return info;
                }
            }

            return new CliToolInfo();
        }

        private static string FindInPath(string[] names)
        {
            string pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathVar))
            {
                return "";
            }
            string[] dirs = pathVar.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = dirs[i].Trim().Trim('"');
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }
                for (int j = 0; j < names.Length; j++)
                {
                    try
                    {
                        string candidate = Path.Combine(dir, names[j]);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return "";
        }

        public static string DetectDesktopLaunchTarget(string agent, AppConfig cfg)
        {
            string normalized = (agent ?? "").Trim().ToLowerInvariant();
            if (normalized == "claude")
            {
                if (cfg != null && !string.IsNullOrWhiteSpace(cfg.ClaudeDesktopLaunchTarget))
                {
                    return cfg.ClaudeDesktopLaunchTarget.Trim();
                }

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] paths = new string[]
                {
                    Path.Combine(localAppData, "AnthropicClaude\\claude.exe"),
                    Path.Combine(localAppData, "Programs\\claude-desktop\\Claude.exe"),
                    Path.Combine(localAppData, "Programs\\Claude\\Claude.exe")
                };
                for (int i = 0; i < paths.Length; i++)
                {
                    if (File.Exists(paths[i]))
                    {
                        return paths[i];
                    }
                }

                EnsureStartAppsLoaded();
                lock (CacheLock)
                {
                    if (!string.IsNullOrEmpty(CachedClaudeAumid))
                    {
                        return "shell:AppsFolder\\" + CachedClaudeAumid;
                    }
                }
                return "shell:AppsFolder\\Claude_pzs8sxrjxfjjc!Claude";
            }
            else if (normalized == "codex" || normalized == "chatgpt")
            {
                if (cfg != null && !string.IsNullOrWhiteSpace(cfg.CodexDesktopLaunchTarget))
                {
                    return cfg.CodexDesktopLaunchTarget.Trim();
                }

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] paths = new string[]
                {
                    Path.Combine(localAppData, "Programs\\Codex\\Codex.exe"),
                    Path.Combine(localAppData, "Programs\\ChatGPT\\ChatGPT.exe")
                };
                for (int i = 0; i < paths.Length; i++)
                {
                    if (File.Exists(paths[i]))
                    {
                        return paths[i];
                    }
                }

                EnsureStartAppsLoaded();
                lock (CacheLock)
                {
                    if (!string.IsNullOrEmpty(CachedCodexAumid))
                    {
                        return "shell:AppsFolder\\" + CachedCodexAumid;
                    }
                }
                return "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App";
            }
            return "";
        }

        private static void EnsureStartAppsLoaded()
        {
            lock (CacheLock)
            {
                if (StartAppsLoaded)
                {
                    return;
                }
                StartAppsLoaded = true;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -NonInteractive -Command \"Get-StartApps | Where-Object { $_.Name -match 'Claude|Codex|ChatGPT' -or $_.AppID -match 'Claude|OpenAI' } | ForEach-Object { $_.Name + '|' + $_.AppID }\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        return;
                    }
                    bool exited = proc.WaitForExit(3000);
                    if (!exited)
                    {
                        try { proc.Kill(); } catch { }
                        return;
                    }
                    string output = proc.StandardOutput.ReadToEnd();
                    string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    string claudeHit = "";
                    string codexHit = "";
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string[] parts = lines[i].Split(new char[] { '|' }, 2);
                        if (parts.Length < 2)
                        {
                            continue;
                        }
                        string name = parts[0].Trim();
                        string appId = parts[1].Trim();
                        if (string.IsNullOrEmpty(claudeHit) &&
                            (name.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             appId.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            claudeHit = appId;
                        }
                        if (string.IsNullOrEmpty(codexHit) &&
                            (name.IndexOf("codex", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             appId.IndexOf("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            codexHit = appId;
                        }
                        else if (string.IsNullOrEmpty(codexHit) &&
                            (name.IndexOf("chatgpt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             appId.IndexOf("OpenAI.ChatGPT", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            codexHit = appId;
                        }
                    }

                    lock (CacheLock)
                    {
                        CachedClaudeAumid = claudeHit;
                        CachedCodexAumid = codexHit;
                    }
                }
            }
            catch
            {
            }
        }

        public static void ResetStartAppsCache()
        {
            lock (CacheLock)
            {
                StartAppsLoaded = false;
                CachedClaudeAumid = "";
                CachedCodexAumid = "";
            }
        }

        public static SystemStatus GetSystemStatus(AppConfig cfg, JobManager jobs, bool apiRunning, string apiUrl)
        {
            SystemStatus status = new SystemStatus();
            status.claudeCli = DetectClaudeCli(cfg);
            status.codexCli = DetectCodexCli(cfg);

            List<DesktopWindowInfo> allWindows = DesktopController.ListWindows(cfg);
            status.claudeDesktop.launchTarget = DetectDesktopLaunchTarget("claude", cfg);
            status.codexDesktop.launchTarget = DetectDesktopLaunchTarget("codex", cfg);

            for (int i = 0; i < allWindows.Count; i++)
            {
                DesktopWindowInfo w = allWindows[i];
                if (w.matchedAgent == "claude")
                {
                    status.claudeDesktop.windows.Add(w);
                }
                else if (w.matchedAgent == "codex")
                {
                    status.codexDesktop.windows.Add(w);
                }
            }

            status.claudeDesktop.running = status.claudeDesktop.windows.Count > 0;
            status.codexDesktop.running = status.codexDesktop.windows.Count > 0;
            status.apiEnabled = cfg != null && cfg.ApiEnabled;
            status.apiRunning = apiRunning;
            status.apiUrl = apiUrl ?? "";
            status.activeJobCount = jobs != null ? jobs.GetActiveJobCount() : 0;
            status.totalJobCount = jobs != null ? jobs.GetTotalJobCount() : 0;
            status.lastClaudeSessionId = cfg != null ? cfg.LastClaudeSessionId : "";
            status.lastCodexSessionId = cfg != null ? cfg.LastCodexSessionId : "";
            return status;
        }
    }
}
