using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AgentController
{
    public static class ChatActivityTracker
    {
        private const int HeadReadBytes = 16384;
        private const int TailReadBytes = 49152;
        private const int MaxSessionFiles = 25;

        public static string GetClaudeProjectsDir()
        {
            string env = Environment.GetEnvironmentVariable("AGENTCTL_CLAUDE_DIR");
            if (!string.IsNullOrWhiteSpace(env))
            {
                return env.Trim();
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".claude\\projects");
        }

        public static string GetCodexSessionsDir()
        {
            string env = Environment.GetEnvironmentVariable("AGENTCTL_CODEX_DIR");
            if (!string.IsNullOrWhiteSpace(env))
            {
                return env.Trim();
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".codex\\sessions");
        }

        public static List<ChatSummary> GetAllChats(AppConfig cfg, JobManager jobs, string agentFilter, bool includeDesktop, int limit)
        {
            if (limit <= 0) limit = 40;
            string normFilter = (agentFilter ?? "").Trim().ToLowerInvariant();
            if (normFilter == "all") normFilter = "";

            List<ChatSummary> all = new List<ChatSummary>();
            Dictionary<string, ChatSummary> managedBySessionId = new Dictionary<string, ChatSummary>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, JobRecord> latestDesktopSendByAgent = new Dictionary<string, JobRecord>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, JobRecord> latestDesktopSendByWindow = new Dictionary<string, JobRecord>(StringComparer.OrdinalIgnoreCase);

            // 1. Managed jobs from JobManager
            if (jobs != null)
            {
                List<JobRecord> recentJobs = jobs.ListJobs(50);
                for (int i = 0; i < recentJobs.Count; i++)
                {
                    JobRecord j = recentJobs[i];
                    if (j == null) continue;

                    if (j.kind == "desktop" && j.commandPreview == "desktop:send" && !string.IsNullOrWhiteSpace(j.prompt))
                    {
                        if (!string.IsNullOrEmpty(j.agent) && !latestDesktopSendByAgent.ContainsKey(j.agent))
                        {
                            latestDesktopSendByAgent[j.agent] = j;
                        }
                        if (!string.IsNullOrEmpty(j.workingDir) && !latestDesktopSendByWindow.ContainsKey(j.workingDir))
                        {
                            latestDesktopSendByWindow[j.workingDir] = j;
                        }
                        continue;
                    }

                    if (j.kind != "cli") continue;

                    ChatSummary cs = new ChatSummary();
                    cs.id = "job:" + j.id;
                    cs.jobId = j.id;
                    cs.agent = (j.agent ?? "").ToLowerInvariant();
                    cs.source = "managed-cli";
                    cs.sourceLabel = "CLI Job";
                    cs.state = MapJobStatusToState(j.status);
                    cs.workingDir = j.workingDir ?? "";
                    cs.projectOrWindow = FormatProjectLabel(cs.workingDir, "");
                    cs.sessionId = j.sessionId ?? "";
                    cs.topic = !string.IsNullOrEmpty(j.topic) ? j.topic : JobManager.ExtractTopic(j.prompt);
                    cs.currentActivity = !string.IsNullOrEmpty(j.currentActivity)
                        ? j.currentActivity
                        : (j.status == "running" ? "Running..." : cs.state);
                    cs.recentSteps = j.recentSteps != null ? new List<string>(j.recentSteps) : new List<string>();
                    cs.latestSnippet = BuildTailSnippet(j.formattedOutput, 8, 1200);
                    if (string.IsNullOrEmpty(cs.latestSnippet) && !string.IsNullOrEmpty(j.errorMessage))
                    {
                        cs.latestSnippet = "[Error] " + j.errorMessage;
                    }
                    cs.updatedUtc = !string.IsNullOrEmpty(j.lastUpdateUtc)
                        ? j.lastUpdateUtc
                        : (!string.IsNullOrEmpty(j.finishedUtc) ? j.finishedUtc : j.createdUtc);

                    all.Add(cs);
                    if (!string.IsNullOrEmpty(cs.sessionId) && !managedBySessionId.ContainsKey(cs.sessionId))
                    {
                        managedBySessionId[cs.sessionId] = cs;
                    }
                }
            }

            // 2. Local Claude Code sessions on disk
            if (string.IsNullOrEmpty(normFilter) || normFilter == "claude")
            {
                List<ChatSummary> claudeSessions = ScanClaudeSessions(GetClaudeProjectsDir());
                for (int i = 0; i < claudeSessions.Count; i++)
                {
                    ChatSummary s = claudeSessions[i];
                    ChatSummary managed;
                    if (!string.IsNullOrEmpty(s.sessionId) && managedBySessionId.TryGetValue(s.sessionId, out managed))
                    {
                        if (string.IsNullOrEmpty(managed.gitBranch) && !string.IsNullOrEmpty(s.gitBranch))
                        {
                            managed.gitBranch = s.gitBranch;
                            managed.projectOrWindow = FormatProjectLabel(managed.workingDir, managed.gitBranch);
                        }
                        if (string.IsNullOrEmpty(managed.filePath))
                        {
                            managed.filePath = s.filePath;
                        }
                        continue;
                    }
                    all.Add(s);
                }
            }

            // 3. Local Codex CLI & Desktop sessions on disk
            if (string.IsNullOrEmpty(normFilter) || normFilter == "codex")
            {
                List<ChatSummary> codexSessions = ScanCodexSessions(GetCodexSessionsDir());
                for (int i = 0; i < codexSessions.Count; i++)
                {
                    ChatSummary s = codexSessions[i];
                    ChatSummary managed;
                    if (!string.IsNullOrEmpty(s.sessionId) && managedBySessionId.TryGetValue(s.sessionId, out managed))
                    {
                        if (string.IsNullOrEmpty(managed.filePath))
                        {
                            managed.filePath = s.filePath;
                        }
                        continue;
                    }
                    all.Add(s);
                }
            }

            // 4. Open Desktop app windows
            if (includeDesktop)
            {
                List<DesktopWindowInfo> wins = DesktopController.ListWindows(cfg);
                for (int i = 0; i < wins.Count; i++)
                {
                    DesktopWindowInfo w = wins[i];
                    if (w.matchedAgent != "claude" && w.matchedAgent != "codex")
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(normFilter) && w.matchedAgent != normFilter)
                    {
                        continue;
                    }

                    DesktopWindowActivity act = DesktopController.ProbeWindowActivity(w, cfg);
                    ChatSummary cs = new ChatSummary();
                    cs.id = "hwnd:" + w.hwnd;
                    cs.hwnd = w.hwnd;
                    cs.agent = w.matchedAgent;
                    cs.source = "desktop-window";
                    cs.sourceLabel = "Desktop App";
                    cs.state = act.state;
                    cs.projectOrWindow = w.title;
                    cs.topic = act.topic;
                    cs.currentActivity = act.currentActivity;
                    cs.latestSnippet = act.latestSnippet;
                    cs.updatedUtc = DateTime.UtcNow.ToString("o");

                    JobRecord lastSend = null;
                    if (!latestDesktopSendByWindow.TryGetValue(w.title, out lastSend))
                    {
                        latestDesktopSendByAgent.TryGetValue(w.matchedAgent, out lastSend);
                    }
                    if (lastSend != null)
                    {
                        string sentTopic = !string.IsNullOrEmpty(lastSend.topic) ? lastSend.topic : JobManager.ExtractTopic(lastSend.prompt);
                        if (!string.IsNullOrEmpty(sentTopic))
                        {
                            bool genericTopic = string.Equals(cs.topic, "Claude", StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(cs.topic, "Codex", StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(cs.topic, "ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                                                string.IsNullOrEmpty(cs.topic);
                            if (genericTopic)
                            {
                                cs.topic = sentTopic;
                            }
                            JobManager.AppendRecentStep(cs.recentSteps, "Last sent: " + sentTopic);
                        }
                        if (string.IsNullOrEmpty(cs.latestSnippet) && !string.IsNullOrEmpty(lastSend.prompt))
                        {
                            cs.latestSnippet = "Last prompt sent via Agent Controller:\r\n" + lastSend.prompt;
                        }
                    }

                    all.Add(cs);
                }
            }

            // Apply agent filter & compute relative ages
            DateTime nowUtc = DateTime.UtcNow;
            List<ChatSummary> filtered = new List<ChatSummary>();
            for (int i = 0; i < all.Count; i++)
            {
                ChatSummary cs = all[i];
                if (!string.IsNullOrEmpty(normFilter) && !string.Equals(cs.agent, normFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                DateTime dt;
                if (TryParseUtc(cs.updatedUtc, out dt))
                {
                    long age = (long)Math.Max(0, (nowUtc - dt).TotalSeconds);
                    cs.ageSeconds = age;
                    cs.updatedAgo = FormatAge(age);
                }
                else
                {
                    cs.ageSeconds = 999999;
                    cs.updatedAgo = "-";
                }
                filtered.Add(cs);
            }

            filtered.Sort(delegate(ChatSummary a, ChatSummary b)
            {
                int ra = GetStateSortRank(a.state);
                int rb = GetStateSortRank(b.state);
                if (ra != rb)
                {
                    return ra.CompareTo(rb);
                }
                return a.ageSeconds.CompareTo(b.ageSeconds);
            });

            if (filtered.Count > limit)
            {
                filtered.RemoveRange(limit, filtered.Count - limit);
            }

            return filtered;
        }

        private static int GetStateSortRank(string state)
        {
            if (state == "Working" || state == "Running") return 0;
            if (state == "Active") return 1;
            return 2;
        }

        public static List<ChatSummary> ScanClaudeSessions(string rootDir)
        {
            List<ChatSummary> results = new List<ChatSummary>();
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            {
                return results;
            }

            List<FileInfo> files = SafeEnumerateJsonl(rootDir, "*.jsonl", MaxSessionFiles);
            for (int i = 0; i < files.Count; i++)
            {
                try
                {
                    ChatSummary cs = ParseClaudeSessionFile(files[i]);
                    if (cs != null)
                    {
                        results.Add(cs);
                    }
                }
                catch
                {
                }
            }
            return results;
        }

        public static ChatSummary ParseClaudeSessionFile(FileInfo fi)
        {
            string headText;
            string tailText;
            ReadHeadAndTail(fi.FullName, HeadReadBytes, TailReadBytes, out headText, out tailText);

            string sessionId = Path.GetFileNameWithoutExtension(fi.Name);
            string cwd = "";
            string gitBranch = "";
            string topic = "";
            string currentActivity = "";
            string lastEventKind = "";
            DateTime lastTs = fi.LastWriteTimeUtc;
            List<string> recentSteps = new List<string>();
            List<string> snippetLines = new List<string>();

            // Parse head for metadata & initial user topic
            string[] headLines = headText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < headLines.Length; i++)
            {
                Dictionary<string, object> obj = SafeDeserializeLine(headLines[i]);
                if (obj == null) continue;

                string sid = JsonHelper.GetString(obj, "sessionId", "");
                if (!string.IsNullOrEmpty(sid)) sessionId = sid;
                if (string.IsNullOrEmpty(cwd)) cwd = JsonHelper.GetString(obj, "cwd", "");
                if (string.IsNullOrEmpty(gitBranch)) gitBranch = JsonHelper.GetString(obj, "gitBranch", "");

                if (string.IsNullOrEmpty(topic) && JsonHelper.GetString(obj, "type", "") == "user")
                {
                    string uText = ExtractClaudeUserText(obj);
                    if (!string.IsNullOrEmpty(uText))
                    {
                        topic = CliRunner.FirstLineSnippet(uText, 95);
                    }
                }
            }

            // Parse tail for latest activity, recent steps & snippet
            string[] tailLines = tailText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tailLines.Length; i++)
            {
                Dictionary<string, object> obj = SafeDeserializeLine(tailLines[i]);
                if (obj == null) continue;

                string sid = JsonHelper.GetString(obj, "sessionId", "");
                if (!string.IsNullOrEmpty(sid)) sessionId = sid;
                string c = JsonHelper.GetString(obj, "cwd", "");
                if (!string.IsNullOrEmpty(c)) cwd = c;
                string gb = JsonHelper.GetString(obj, "gitBranch", "");
                if (!string.IsNullOrEmpty(gb)) gitBranch = gb;

                string tsStr = JsonHelper.GetString(obj, "timestamp", "");
                DateTime parsedTs;
                if (TryParseUtc(tsStr, out parsedTs))
                {
                    lastTs = parsedTs;
                }

                string type = JsonHelper.GetString(obj, "type", "");
                if (type == "user")
                {
                    string uText = ExtractClaudeUserText(obj);
                    if (!string.IsNullOrEmpty(uText))
                    {
                        if (string.IsNullOrEmpty(topic))
                        {
                            topic = CliRunner.FirstLineSnippet(uText, 95);
                        }
                        string step = "User: " + CliRunner.FirstLineSnippet(uText, 75);
                        currentActivity = step;
                        lastEventKind = "user";
                        JobManager.AppendRecentStep(recentSteps, step);
                        AppendSnippetLine(snippetLines, "User: " + CliRunner.TruncateOneLine(uText, 180));
                    }
                }
                else if (type == "assistant")
                {
                    Dictionary<string, object> msg = JsonHelper.GetDict(obj, "message");
                    ArrayList content = msg != null ? JsonHelper.GetList(msg, "content") : null;
                    if (content != null)
                    {
                        for (int b = 0; b < content.Count; b++)
                        {
                            Dictionary<string, object> block = content[b] as Dictionary<string, object>;
                            if (block == null) continue;
                            string btype = JsonHelper.GetString(block, "type", "");
                            if (btype == "tool_use")
                            {
                                string name = JsonHelper.GetString(block, "name", "tool");
                                Dictionary<string, object> input = JsonHelper.GetDict(block, "input");
                                string step = CliRunner.SummarizeToolUse(name, input);
                                currentActivity = step;
                                lastEventKind = "tool_use";
                                JobManager.AppendRecentStep(recentSteps, step);
                            }
                            else if (btype == "thinking")
                            {
                                string t = JsonHelper.GetString(block, "thinking", "");
                                string snip = CliRunner.FirstLineSnippet(t, 70);
                                string step = string.IsNullOrEmpty(snip) ? "Thinking..." : ("Thinking: " + snip);
                                currentActivity = step;
                                lastEventKind = "thinking";
                                JobManager.AppendRecentStep(recentSteps, step);
                            }
                            else if (btype == "text")
                            {
                                string t = JsonHelper.GetString(block, "text", "");
                                if (!string.IsNullOrWhiteSpace(t))
                                {
                                    string snip = CliRunner.FirstLineSnippet(t, 75);
                                    currentActivity = "Responding: " + snip;
                                    lastEventKind = "assistant_text";
                                    JobManager.AppendRecentStep(recentSteps, currentActivity);
                                    AppendSnippetLine(snippetLines, "Claude: " + CliRunner.TruncateOneLine(t, 180));
                                }
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(topic) && string.IsNullOrEmpty(currentActivity))
            {
                return null;
            }

            double ageSec = (DateTime.UtcNow - lastTs).TotalSeconds;
            if (ageSec < 0) ageSec = 0;
            string state = "Idle";
            if ((ageSec <= 25 && (lastEventKind == "user" || lastEventKind == "tool_use" || lastEventKind == "thinking")) || ageSec <= 15)
            {
                state = "Working";
            }
            else if (ageSec <= 300)
            {
                state = "Active";
            }

            ChatSummary cs = new ChatSummary();
            cs.id = "claude:" + sessionId;
            cs.agent = "claude";
            cs.source = "claude-session";
            cs.sourceLabel = "Claude Session";
            cs.state = state;
            cs.workingDir = cwd;
            cs.gitBranch = gitBranch;
            cs.projectOrWindow = FormatProjectLabel(cwd, gitBranch);
            cs.sessionId = sessionId;
            cs.topic = string.IsNullOrEmpty(topic) ? "(Untitled Claude session)" : topic;
            cs.currentActivity = string.IsNullOrEmpty(currentActivity) ? cs.state : currentActivity;
            cs.recentSteps = recentSteps;
            cs.latestSnippet = string.Join(Environment.NewLine, snippetLines.ToArray());
            cs.updatedUtc = lastTs.ToString("o");
            cs.filePath = fi.FullName;
            return cs;
        }

        public static List<ChatSummary> ScanCodexSessions(string rootDir)
        {
            List<ChatSummary> results = new List<ChatSummary>();
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            {
                return results;
            }

            List<FileInfo> files = SafeEnumerateJsonl(rootDir, "*.jsonl", MaxSessionFiles);
            for (int i = 0; i < files.Count; i++)
            {
                try
                {
                    ChatSummary cs = ParseCodexSessionFile(files[i]);
                    if (cs != null)
                    {
                        results.Add(cs);
                    }
                }
                catch
                {
                }
            }
            return results;
        }

        public static ChatSummary ParseCodexSessionFile(FileInfo fi)
        {
            string headText;
            string tailText;
            ReadHeadAndTail(fi.FullName, HeadReadBytes, TailReadBytes, out headText, out tailText);

            string sessionId = Path.GetFileNameWithoutExtension(fi.Name);
            string cwd = "";
            string originSource = "";
            string topic = "";
            string currentActivity = "";
            string lastEventKind = "";
            DateTime lastTs = fi.LastWriteTimeUtc;
            List<string> recentSteps = new List<string>();
            List<string> snippetLines = new List<string>();

            // Parse head for session_meta, turn_context, initial prompt
            string[] headLines = headText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < headLines.Length; i++)
            {
                Dictionary<string, object> obj = SafeDeserializeLine(headLines[i]);
                if (obj == null) continue;

                string type = JsonHelper.GetString(obj, "type", "");
                Dictionary<string, object> payload = JsonHelper.GetDict(obj, "payload");
                if (type == "session_meta" && payload != null)
                {
                    string id = JsonHelper.GetString(payload, "id", "");
                    if (!string.IsNullOrEmpty(id)) sessionId = id;
                    string c = JsonHelper.GetString(payload, "cwd", "");
                    if (!string.IsNullOrEmpty(c)) cwd = c;
                    originSource = JsonHelper.GetString(payload, "source", "");
                }
                else if (type == "turn_context" && payload != null)
                {
                    if (string.IsNullOrEmpty(cwd)) cwd = JsonHelper.GetString(payload, "cwd", "");
                }
                else if (string.IsNullOrEmpty(topic))
                {
                    string u = ExtractCodexUserText(type, payload);
                    if (!string.IsNullOrEmpty(u))
                    {
                        topic = CliRunner.FirstLineSnippet(u, 95);
                    }
                }
            }

            // Parse tail for live activity & steps
            string[] tailLines = tailText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tailLines.Length; i++)
            {
                Dictionary<string, object> obj = SafeDeserializeLine(tailLines[i]);
                if (obj == null) continue;

                string tsStr = JsonHelper.GetString(obj, "timestamp", "");
                DateTime parsedTs;
                if (TryParseUtc(tsStr, out parsedTs))
                {
                    lastTs = parsedTs;
                }

                string type = JsonHelper.GetString(obj, "type", "");
                Dictionary<string, object> payload = JsonHelper.GetDict(obj, "payload");
                if (payload == null) continue;

                if (type == "session_meta")
                {
                    string id = JsonHelper.GetString(payload, "id", "");
                    if (!string.IsNullOrEmpty(id)) sessionId = id;
                    string c = JsonHelper.GetString(payload, "cwd", "");
                    if (!string.IsNullOrEmpty(c)) cwd = c;
                    string src = JsonHelper.GetString(payload, "source", "");
                    if (!string.IsNullOrEmpty(src)) originSource = src;
                }
                else if (type == "turn_context")
                {
                    string c = JsonHelper.GetString(payload, "cwd", "");
                    if (!string.IsNullOrEmpty(c)) cwd = c;
                }
                else if (type == "event_msg")
                {
                    string evType = JsonHelper.GetString(payload, "type", "");
                    if (evType == "user_message")
                    {
                        string msg = CleanUserPrompt(JsonHelper.GetString(payload, "message", ""));
                        if (!string.IsNullOrEmpty(msg))
                        {
                            if (string.IsNullOrEmpty(topic)) topic = CliRunner.FirstLineSnippet(msg, 95);
                            string step = "User: " + CliRunner.FirstLineSnippet(msg, 75);
                            currentActivity = step;
                            lastEventKind = "user";
                            JobManager.AppendRecentStep(recentSteps, step);
                            AppendSnippetLine(snippetLines, "User: " + CliRunner.TruncateOneLine(msg, 180));
                        }
                    }
                    else if (evType == "agent_message")
                    {
                        string msg = JsonHelper.GetString(payload, "message", "");
                        if (!string.IsNullOrWhiteSpace(msg))
                        {
                            string step = "Responding: " + CliRunner.FirstLineSnippet(msg, 75);
                            currentActivity = step;
                            lastEventKind = "agent_message";
                            JobManager.AppendRecentStep(recentSteps, step);
                            AppendSnippetLine(snippetLines, "Codex: " + CliRunner.TruncateOneLine(msg, 180));
                        }
                    }
                    else if (evType == "task_complete")
                    {
                        lastEventKind = "task_complete";
                        if (string.IsNullOrEmpty(currentActivity))
                        {
                            currentActivity = "Turn completed";
                        }
                        JobManager.AppendRecentStep(recentSteps, "Turn completed");
                    }
                    else if (evType == "agent_reasoning")
                    {
                        string r = JsonHelper.GetString(payload, "text", "");
                        string snip = CliRunner.FirstLineSnippet(r, 70);
                        currentActivity = string.IsNullOrEmpty(snip) ? "Thinking..." : ("Thinking: " + snip);
                        lastEventKind = "reasoning";
                        JobManager.AppendRecentStep(recentSteps, currentActivity);
                    }
                }
                else if (type == "response_item")
                {
                    string itemType = JsonHelper.GetString(payload, "type", "");
                    if (itemType == "message")
                    {
                        string role = JsonHelper.GetString(payload, "role", "");
                        string text = ExtractContentText(JsonHelper.GetList(payload, "content"));
                        if (role == "user")
                        {
                            string clean = CleanUserPrompt(text);
                            if (!string.IsNullOrEmpty(clean))
                            {
                                if (string.IsNullOrEmpty(topic)) topic = CliRunner.FirstLineSnippet(clean, 95);
                                string step = "User: " + CliRunner.FirstLineSnippet(clean, 75);
                                currentActivity = step;
                                lastEventKind = "user";
                                JobManager.AppendRecentStep(recentSteps, step);
                                AppendSnippetLine(snippetLines, "User: " + CliRunner.TruncateOneLine(clean, 180));
                            }
                        }
                        else if (role == "assistant" && !string.IsNullOrWhiteSpace(text))
                        {
                            string step = "Responding: " + CliRunner.FirstLineSnippet(text, 75);
                            currentActivity = step;
                            lastEventKind = "assistant_message";
                            JobManager.AppendRecentStep(recentSteps, step);
                            AppendSnippetLine(snippetLines, "Codex: " + CliRunner.TruncateOneLine(text, 180));
                        }
                    }
                    else if (itemType == "function_call" || itemType == "custom_tool_call")
                    {
                        string toolName = JsonHelper.GetString(payload, "name", "tool");
                        string argsStr = JsonHelper.GetString(payload, "arguments", "");
                        Dictionary<string, object> argsDict = SafeDeserializeLine(argsStr);
                        string step = CliRunner.SummarizeToolUse(toolName, argsDict);
                        currentActivity = step;
                        lastEventKind = "tool_call";
                        JobManager.AppendRecentStep(recentSteps, step);
                    }
                    else if (itemType == "command_execution")
                    {
                        string cmd = JsonHelper.GetString(payload, "command", "");
                        string step = string.IsNullOrEmpty(cmd) ? "Running command..." : ("Running: " + CliRunner.TruncateOneLine(cmd, 65));
                        currentActivity = step;
                        lastEventKind = "tool_call";
                        JobManager.AppendRecentStep(recentSteps, step);
                    }
                    else if (itemType == "file_change")
                    {
                        string step = "Editing files...";
                        currentActivity = step;
                        lastEventKind = "tool_call";
                        JobManager.AppendRecentStep(recentSteps, step);
                    }
                }
            }

            if (string.IsNullOrEmpty(topic) && string.IsNullOrEmpty(currentActivity))
            {
                return null;
            }

            double ageSec = (DateTime.UtcNow - lastTs).TotalSeconds;
            if (ageSec < 0) ageSec = 0;
            string state = "Idle";
            if (ageSec <= 25 && lastEventKind != "task_complete")
            {
                state = "Working";
            }
            else if (ageSec <= 300)
            {
                state = "Active";
            }

            ChatSummary cs = new ChatSummary();
            cs.id = "codex:" + sessionId;
            cs.agent = "codex";
            cs.source = "codex-session";
            cs.sourceLabel = string.Equals(originSource, "desktop", StringComparison.OrdinalIgnoreCase)
                ? "Codex Desktop"
                : "Codex Session";
            cs.state = state;
            cs.workingDir = cwd;
            cs.projectOrWindow = FormatProjectLabel(cwd, "");
            cs.sessionId = sessionId;
            cs.topic = string.IsNullOrEmpty(topic) ? "(Untitled Codex session)" : topic;
            cs.currentActivity = string.IsNullOrEmpty(currentActivity) ? cs.state : currentActivity;
            cs.recentSteps = recentSteps;
            cs.latestSnippet = string.Join(Environment.NewLine, snippetLines.ToArray());
            cs.updatedUtc = lastTs.ToString("o");
            cs.filePath = fi.FullName;
            return cs;
        }

        private static string ExtractClaudeUserText(Dictionary<string, object> obj)
        {
            Dictionary<string, object> msg = JsonHelper.GetDict(obj, "message");
            if (msg == null) return "";
            object rawContent;
            if (!msg.TryGetValue("content", out rawContent) || rawContent == null) return "";

            string asStr = rawContent as string;
            if (asStr != null)
            {
                return CleanUserPrompt(asStr);
            }

            ArrayList list = JsonHelper.GetList(msg, "content");
            if (list != null)
            {
                return CleanUserPrompt(ExtractContentText(list));
            }
            return "";
        }

        private static string ExtractCodexUserText(string type, Dictionary<string, object> payload)
        {
            if (payload == null) return "";
            if (type == "event_msg" && JsonHelper.GetString(payload, "type", "") == "user_message")
            {
                return CleanUserPrompt(JsonHelper.GetString(payload, "message", ""));
            }
            if (type == "response_item" && JsonHelper.GetString(payload, "type", "") == "message" &&
                JsonHelper.GetString(payload, "role", "") == "user")
            {
                return CleanUserPrompt(ExtractContentText(JsonHelper.GetList(payload, "content")));
            }
            return "";
        }

        private static string ExtractContentText(ArrayList content)
        {
            if (content == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < content.Count; i++)
            {
                Dictionary<string, object> part = content[i] as Dictionary<string, object>;
                if (part == null) continue;
                string pt = JsonHelper.GetString(part, "type", "");
                if (pt == "tool_result") continue;
                string text = JsonHelper.GetString(part, "text", "");
                if (!string.IsNullOrEmpty(text))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(text);
                }
            }
            return sb.ToString();
        }

        private static string CleanUserPrompt(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = text.Trim();
            string[] skipPrefixes = new string[]
            {
                "<system-reminder>", "<ide_opened_file>", "<ide_selection>",
                "<environment_context>", "<user_instructions>", "<local-command"
            };
            for (int i = 0; i < skipPrefixes.Length; i++)
            {
                if (s.StartsWith(skipPrefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    return "";
                }
            }
            return s;
        }

        private static List<FileInfo> SafeEnumerateJsonl(string rootDir, string pattern, int limit)
        {
            List<FileInfo> found = new List<FileInfo>();
            Queue<string> dirs = new Queue<string>();
            dirs.Enqueue(rootDir);

            while (dirs.Count > 0)
            {
                string dir = dirs.Dequeue();
                try
                {
                    string[] files = Directory.GetFiles(dir, pattern);
                    for (int i = 0; i < files.Length; i++)
                    {
                        try
                        {
                            found.Add(new FileInfo(files[i]));
                        }
                        catch
                        {
                        }
                    }
                    string[] subDirs = Directory.GetDirectories(dir);
                    for (int i = 0; i < subDirs.Length; i++)
                    {
                        dirs.Enqueue(subDirs[i]);
                    }
                }
                catch
                {
                }
            }

            found.Sort(delegate(FileInfo a, FileInfo b)
            {
                return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            });

            if (found.Count > limit)
            {
                found.RemoveRange(limit, found.Count - limit);
            }
            return found;
        }

        private static void ReadHeadAndTail(string path, int headBytes, int tailBytes, out string headText, out string tailText)
        {
            headText = "";
            tailText = "";
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                int toReadHead = (int)Math.Min(len, headBytes);
                if (toReadHead > 0)
                {
                    byte[] hBuf = new byte[toReadHead];
                    int read = fs.Read(hBuf, 0, toReadHead);
                    headText = Encoding.UTF8.GetString(hBuf, 0, read);
                }

                if (len <= tailBytes)
                {
                    fs.Seek(0, SeekOrigin.Begin);
                    byte[] tBuf = new byte[(int)len];
                    int read = fs.Read(tBuf, 0, (int)len);
                    tailText = Encoding.UTF8.GetString(tBuf, 0, read);
                }
                else
                {
                    long start = len - tailBytes;
                    fs.Seek(start, SeekOrigin.Begin);
                    byte[] tBuf = new byte[tailBytes];
                    int read = fs.Read(tBuf, 0, tailBytes);
                    string raw = Encoding.UTF8.GetString(tBuf, 0, read);
                    // Drop partial first line when seeking into the middle of a JSONL file
                    int nl = raw.IndexOf('\n');
                    tailText = (nl >= 0 && nl + 1 < raw.Length) ? raw.Substring(nl + 1) : raw;
                }
            }
        }

        private static Dictionary<string, object> SafeDeserializeLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            string t = line.Trim();
            if (!t.StartsWith("{")) return null;
            try
            {
                return JsonHelper.DeserializeDict(t);
            }
            catch
            {
                return null;
            }
        }

        private static string MapJobStatusToState(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            if (s == "running" || s == "queued") return "Running";
            if (s == "completed") return "Completed";
            if (s == "failed") return "Failed";
            if (s == "cancelled") return "Cancelled";
            return "Idle";
        }

        private static string FormatProjectLabel(string cwd, string gitBranch)
        {
            string name = "";
            if (!string.IsNullOrWhiteSpace(cwd))
            {
                string trimmed = cwd.Trim().TrimEnd('\\', '/');
                int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
                name = slash >= 0 && slash < trimmed.Length - 1 ? trimmed.Substring(slash + 1) : trimmed;
            }
            if (string.IsNullOrEmpty(name))
            {
                name = "-";
            }
            if (!string.IsNullOrWhiteSpace(gitBranch))
            {
                return string.Format("{0} ({1})", name, gitBranch.Trim());
            }
            return name;
        }

        private static string BuildTailSnippet(string text, int maxLines, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int start = Math.Max(0, lines.Length - maxLines);
            StringBuilder sb = new StringBuilder();
            for (int i = start; i < lines.Length; i++)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(lines[i]);
            }
            string s = sb.ToString();
            if (s.Length > maxChars)
            {
                s = s.Substring(s.Length - maxChars);
            }
            return s;
        }

        private static void AppendSnippetLine(List<string> lines, string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lines.Add(line);
            if (lines.Count > 6)
            {
                lines.RemoveAt(0);
            }
        }

        private static bool TryParseUtc(string s, out DateTime dt)
        {
            dt = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(s)) return false;
            DateTime parsed;
            if (DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out parsed))
            {
                dt = parsed;
                return true;
            }
            return false;
        }

        private static string FormatAge(long seconds)
        {
            if (seconds < 5) return "Just now";
            if (seconds < 60) return string.Format("{0}s ago", seconds);
            if (seconds < 3600) return string.Format("{0}m ago", seconds / 60);
            if (seconds < 86400) return string.Format("{0}h ago", seconds / 3600);
            return string.Format("{0}d ago", seconds / 86400);
        }
    }
}
