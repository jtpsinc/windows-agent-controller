using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace AgentController
{
    public static class CliProgram
    {
        public static int Main(string[] args)
        {
            DesktopController.EnsureDpiAwareness();
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args == null || args.Length == 0)
            {
                PrintHelp();
                return 0;
            }

            string cmd = args[0].Trim().ToLowerInvariant();
            if (cmd == "help" || cmd == "-h" || cmd == "--help")
            {
                PrintHelp();
                return 0;
            }

            Dictionary<string, string> opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> positionals = new List<string>();
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                if (a.StartsWith("--"))
                {
                    string key = a.Substring(2);
                    int eq = key.IndexOf('=');
                    if (eq >= 0)
                    {
                        opts[key.Substring(0, eq)] = key.Substring(eq + 1);
                    }
                    else if (IsFlagOption(key))
                    {
                        opts[key] = "true";
                    }
                    else if (i + 1 < args.Length)
                    {
                        opts[key] = args[i + 1];
                        i++;
                    }
                    else
                    {
                        opts[key] = "true";
                    }
                }
                else
                {
                    positionals.Add(a);
                }
            }

            bool jsonOut = GetFlag(opts, "json");
            bool direct = GetFlag(opts, "direct");
            int portOverride = GetInt(opts, "port", 0);

            AppConfig config = AppConfig.Load();
            int apiPort = portOverride > 0 ? portOverride : config.ApiPort;
            string apiUrl = string.Format("http://127.0.0.1:{0}", apiPort);
            bool useApi = !direct && cmd != "serve" && IsApiAlive(apiUrl);

            try
            {
                if (cmd == "status")
                {
                    if (useApi)
                    {
                        string resp = ApiGet(apiUrl + "/api/status");
                        Console.WriteLine(resp);
                        return 0;
                    }
                    JobManager jobs = new JobManager(config);
                    SystemStatus st = EnvironmentDetector.GetSystemStatus(config, jobs, false, "");
                    if (jsonOut)
                    {
                        Console.WriteLine(JsonHelper.Serialize(st));
                    }
                    else
                    {
                        Console.WriteLine("Claude CLI:     " + (st.claudeCli.installed ? st.claudeCli.path : "Not found"));
                        Console.WriteLine("Codex CLI:      " + (st.codexCli.installed ? st.codexCli.path : "Not found"));
                        Console.WriteLine("Claude Desktop: " + (st.claudeDesktop.running ? "Running (" + st.claudeDesktop.windows.Count + ")" : "Closed"));
                        Console.WriteLine("Codex Desktop:  " + (st.codexDesktop.running ? "Running (" + st.codexDesktop.windows.Count + ")" : "Closed"));
                        Console.WriteLine("Local API:      " + (IsApiAlive(apiUrl) ? apiUrl : "Not running"));
                        Console.WriteLine("Jobs tracked:   " + st.totalJobCount);
                    }
                    return 0;
                }

                if (cmd == "chats")
                {
                    string agentFilter = GetStr(opts, "agent", "");
                    int limit = GetInt(opts, "limit", 40);
                    bool includeDesktop = !GetFlag(opts, "no-desktop");

                    if (useApi)
                    {
                        string qs = string.Format("?limit={0}&includeDesktop={1}", limit, includeDesktop ? "true" : "false");
                        if (!string.IsNullOrEmpty(agentFilter))
                        {
                            qs += "&agent=" + Uri.EscapeDataString(agentFilter);
                        }
                        string resp = ApiGet(apiUrl + "/api/chats" + qs);
                        if (jsonOut)
                        {
                            Console.WriteLine(resp);
                        }
                        else
                        {
                            PrintChatsFromJson(resp);
                        }
                        return 0;
                    }

                    JobManager jobs = new JobManager(config);
                    List<ChatSummary> chats = ChatActivityTracker.GetAllChats(config, jobs, agentFilter, includeDesktop, limit);
                    if (jsonOut)
                    {
                        Console.WriteLine(JsonHelper.Serialize(chats));
                    }
                    else
                    {
                        PrintChats(chats);
                    }
                    return 0;
                }

                if (cmd == "cli")
                {
                    CliRunRequest req = BuildCliRequest(opts, config);
                    if (useApi)
                    {
                        string resp = ApiPost(apiUrl + "/api/cli/run", JsonHelper.Serialize(req));
                        if (jsonOut)
                        {
                            Console.WriteLine(resp);
                        }
                        else
                        {
                            PrintJobsResponse(resp);
                        }
                        return ComputeExitCodeFromApiJobsResponse(resp);
                    }

                    JobManager jobs = new JobManager(config);
                    List<JobRecord> started = jobs.StartCliJobs(req);
                    if (req.wait)
                    {
                        List<string> ids = new List<string>();
                        for (int i = 0; i < started.Count; i++) ids.Add(started[i].id);
                        List<JobRecord> finished = jobs.WaitForJobs(ids, req.timeoutSec);
                        Dictionary<string, object> payload = new Dictionary<string, object>();
                        payload["ok"] = true;
                        payload["jobs"] = finished;
                        if (jsonOut)
                        {
                            Console.WriteLine(JsonHelper.Serialize(payload));
                        }
                        else
                        {
                            for (int i = 0; i < finished.Count; i++) PrintSingleJob(finished[i]);
                        }
                        for (int i = 0; i < finished.Count; i++)
                        {
                            if (finished[i].status != "completed") return 1;
                        }
                        return 0;
                    }
                    else
                    {
                        Dictionary<string, object> payload = new Dictionary<string, object>();
                        payload["ok"] = true;
                        payload["jobs"] = started;
                        Console.WriteLine(JsonHelper.Serialize(payload));
                        return 0;
                    }
                }

                if (cmd == "desktop")
                {
                    string sub = positionals.Count > 0 ? positionals[0].ToLowerInvariant() : "list";
                    string target = GetStr(opts, "target", "claude");
                    long hwnd = GetLong(opts, "hwnd", 0);

                    if (sub == "list")
                    {
                        if (useApi)
                        {
                            Console.WriteLine(ApiGet(apiUrl + "/api/desktop/windows"));
                            return 0;
                        }
                        List<DesktopWindowInfo> wins = DesktopController.ListWindows(config);
                        if (jsonOut)
                        {
                            Console.WriteLine(JsonHelper.Serialize(wins));
                        }
                        else
                        {
                            for (int i = 0; i < wins.Count; i++)
                            {
                                Console.WriteLine(string.Format("[{0}] {1}", wins[i].hwnd, wins[i].ToString()));
                            }
                        }
                        return 0;
                    }

                    if (sub == "launch")
                    {
                        if (useApi)
                        {
                            Dictionary<string, object> body = new Dictionary<string, object>();
                            body["target"] = target;
                            string resp = ApiPost(apiUrl + "/api/desktop/launch", JsonHelper.Serialize(body));
                            Console.WriteLine(resp);
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.LaunchApp(target, config);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.message : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    if (sub == "focus")
                    {
                        if (useApi)
                        {
                            Dictionary<string, object> body = new Dictionary<string, object>();
                            body["target"] = target;
                            body["hwnd"] = hwnd;
                            Console.WriteLine(ApiPost(apiUrl + "/api/desktop/focus", JsonHelper.Serialize(body)));
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.FocusTarget(target, hwnd, config);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.message : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    if (sub == "send")
                    {
                        DesktopActionRequest dReq = new DesktopActionRequest();
                        dReq.target = target;
                        dReq.hwnd = hwnd;
                        dReq.prompt = ReadPromptArg(opts);
                        dReq.submit = !GetFlag(opts, "no-submit");
                        dReq.newChat = GetFlag(opts, "new-chat");
                        dReq.source = "cli";
                        if (useApi)
                        {
                            Console.WriteLine(ApiPost(apiUrl + "/api/desktop/send", JsonHelper.Serialize(dReq)));
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.SendPrompt(dReq, config);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.message : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    if (sub == "read")
                    {
                        if (useApi)
                        {
                            Dictionary<string, object> body = new Dictionary<string, object>();
                            body["target"] = target;
                            body["hwnd"] = hwnd;
                            Console.WriteLine(ApiPost(apiUrl + "/api/desktop/read", JsonHelper.Serialize(body)));
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.ReadVisibleText(target, hwnd, config, 20000);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.text : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    if (sub == "inspect")
                    {
                        if (useApi)
                        {
                            Dictionary<string, object> body = new Dictionary<string, object>();
                            body["target"] = target;
                            body["hwnd"] = hwnd;
                            Console.WriteLine(ApiPost(apiUrl + "/api/desktop/inspect", JsonHelper.Serialize(body)));
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.InspectControls(target, hwnd, config);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.text : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    if (sub == "hotkey")
                    {
                        DesktopActionRequest dReq = new DesktopActionRequest();
                        dReq.target = target;
                        dReq.hwnd = hwnd;
                        dReq.hotkeyAction = GetStr(opts, "action", "");
                        dReq.source = "cli";
                        if (useApi)
                        {
                            Console.WriteLine(ApiPost(apiUrl + "/api/desktop/hotkey", JsonHelper.Serialize(dReq)));
                            return 0;
                        }
                        DesktopActionResult res = DesktopController.SendHotkeyAction(dReq, config);
                        Console.WriteLine(jsonOut ? JsonHelper.Serialize(res) : (res.ok ? res.message : "Error: " + res.error));
                        return res.ok ? 0 : 1;
                    }

                    Console.Error.WriteLine("Unknown desktop subcommand: " + sub);
                    return 2;
                }

                if (cmd == "jobs")
                {
                    if (useApi)
                    {
                        Console.WriteLine(ApiGet(apiUrl + "/api/jobs"));
                        return 0;
                    }
                    JobManager jobs = new JobManager(config);
                    Console.WriteLine(JsonHelper.Serialize(jobs.ListJobs(100)));
                    return 0;
                }

                if (cmd == "job")
                {
                    if (positionals.Count == 0)
                    {
                        Console.Error.WriteLine("Usage: agentctl job <id>");
                        return 2;
                    }
                    string id = positionals[0];
                    if (useApi)
                    {
                        Console.WriteLine(ApiGet(apiUrl + "/api/jobs/" + Uri.EscapeDataString(id)));
                        return 0;
                    }
                    JobManager jobs = new JobManager(config);
                    JobRecord rec = jobs.GetJob(id);
                    if (rec == null)
                    {
                        Console.Error.WriteLine("Job not found: " + id);
                        return 1;
                    }
                    Console.WriteLine(JsonHelper.Serialize(rec));
                    return 0;
                }

                if (cmd == "stop")
                {
                    if (positionals.Count == 0)
                    {
                        Console.Error.WriteLine("Usage: agentctl stop <id>");
                        return 2;
                    }
                    string id = positionals[0];
                    if (useApi)
                    {
                        Console.WriteLine(ApiPost(apiUrl + "/api/jobs/" + Uri.EscapeDataString(id) + "/stop", "{}"));
                        return 0;
                    }
                    Console.Error.WriteLine("No running AgentController API server found to stop job " + id);
                    return 1;
                }

                if (cmd == "serve")
                {
                    JobManager jobs = new JobManager(config);
                    LocalApiServer api = new LocalApiServer(config, jobs, portOverride);
                    if (!api.Start())
                    {
                        Console.Error.WriteLine("Failed to start API: " + api.LastError);
                        return 2;
                    }
                    Console.WriteLine("API listening at " + api.BaseUrl);
                    ManualResetEvent done = new ManualResetEvent(false);
                    Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        done.Set();
                    };
                    done.WaitOne();
                    api.Stop();
                    jobs.StopAllRunning();
                    return 0;
                }

                Console.Error.WriteLine("Unknown command: " + cmd);
                PrintHelp();
                return 2;
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                try
                {
                    if (wex.Response != null)
                    {
                        using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            detail = sr.ReadToEnd();
                        }
                    }
                }
                catch
                {
                }
                Console.Error.WriteLine(detail);
                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        private static bool IsFlagOption(string key)
        {
            string k = key.ToLowerInvariant();
            return k == "json" || k == "direct" || k == "continue" || k == "raw" ||
                   k == "no-skip-git" || k == "no-wait" || k == "no-submit" || k == "new-chat" || k == "no-desktop";
        }

        private static CliRunRequest BuildCliRequest(Dictionary<string, string> opts, AppConfig config)
        {
            CliRunRequest r = new CliRunRequest();
            r.target = GetStr(opts, "target", "claude");
            r.prompt = ReadPromptArg(opts);
            r.workingDir = GetStr(opts, "cwd", config.DefaultWorkingDir);
            r.model = GetStr(opts, "model", "");
            r.claudePermissionMode = GetStr(opts, "mode", "default");
            r.codexSandboxMode = GetStr(opts, "sandbox", "workspace-write");
            r.continueLast = GetFlag(opts, "continue");
            r.sessionId = GetStr(opts, "session", "");
            r.rawOutput = GetFlag(opts, "raw");
            r.skipGitRepoCheck = !GetFlag(opts, "no-skip-git");
            r.extraArgs = GetStr(opts, "extra", "");
            r.wait = !GetFlag(opts, "no-wait");
            r.timeoutSec = GetInt(opts, "timeout", 300);
            r.source = "cli";
            return r;
        }

        private static string ReadPromptArg(Dictionary<string, string> opts)
        {
            string directPrompt = GetStr(opts, "prompt", "");
            if (opts.ContainsKey("prompt"))
            {
                return directPrompt;
            }
            string filePath = GetStr(opts, "prompt-file", "");
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                return File.ReadAllText(filePath, Encoding.UTF8);
            }
            if (Console.IsInputRedirected)
            {
                return Console.In.ReadToEnd();
            }
            return "";
        }

        private static bool IsApiAlive(string baseUrl)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(baseUrl + "/api/health");
                req.Method = "GET";
                req.Timeout = 300;
                req.ReadWriteTimeout = 300;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.StatusCode == HttpStatusCode.OK;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string ApiGet(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 30000;
            req.Headers["X-AgentController-Token"] = AppConfig.EnsureApiToken();
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static string ApiPost(string url, string jsonBody)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.Timeout = 600000;
            req.ServicePoint.Expect100Continue = false;
            req.ContentType = "application/json; charset=utf-8";
            req.Headers["X-AgentController-Token"] = AppConfig.EnsureApiToken();
            byte[] bytes = new UTF8Encoding(false).GetBytes(jsonBody ?? "{}");
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(bytes, 0, bytes.Length);
            }
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static void PrintJobsResponse(string json)
        {
            Dictionary<string, object> dict = JsonHelper.DeserializeDict(json);
            System.Collections.ArrayList jobs = JsonHelper.GetList(dict, "jobs");
            if (jobs == null)
            {
                Console.WriteLine(json);
                return;
            }
            for (int i = 0; i < jobs.Count; i++)
            {
                Dictionary<string, object> j = jobs[i] as Dictionary<string, object>;
                if (j == null) continue;
                Console.WriteLine(string.Format("=== {0} [{1}] ===", JsonHelper.GetString(j, "agent", "").ToUpperInvariant(), JsonHelper.GetString(j, "status", "")));
                string sid = JsonHelper.GetString(j, "sessionId", "");
                if (!string.IsNullOrEmpty(sid)) Console.WriteLine("Session: " + sid);
                string formatted = JsonHelper.GetString(j, "formattedOutput", "");
                if (!string.IsNullOrEmpty(formatted)) Console.WriteLine(formatted);
                string err = JsonHelper.GetString(j, "errorMessage", "");
                if (!string.IsNullOrEmpty(err)) Console.WriteLine("Error: " + err);
            }
        }

        private static int ComputeExitCodeFromApiJobsResponse(string json)
        {
            Dictionary<string, object> dict = JsonHelper.DeserializeDict(json);
            System.Collections.ArrayList jobs = JsonHelper.GetList(dict, "jobs");
            if (jobs == null) return 0;
            for (int i = 0; i < jobs.Count; i++)
            {
                Dictionary<string, object> j = jobs[i] as Dictionary<string, object>;
                if (j == null) continue;
                string st = JsonHelper.GetString(j, "status", "");
                if (st != "completed" && st != "running" && st != "queued") return 1;
            }
            return 0;
        }

        private static void PrintChats(List<ChatSummary> chats)
        {
            if (chats == null || chats.Count == 0)
            {
                Console.WriteLine("No active or recent chats found.");
                return;
            }
            for (int i = 0; i < chats.Count; i++)
            {
                ChatSummary c = chats[i];
                Console.WriteLine(string.Format("[{0}] {1} ({2}) | {3} | {4} | Working on: {5} ({6})",
                    c.state.ToUpperInvariant(),
                    (c.agent ?? "").ToUpperInvariant(),
                    c.sourceLabel,
                    c.projectOrWindow,
                    c.topic,
                    c.currentActivity,
                    c.updatedAgo));
            }
        }

        private static void PrintChatsFromJson(string json)
        {
            List<ChatSummary> chats = JsonHelper.Deserialize<List<ChatSummary>>(json);
            PrintChats(chats);
        }

        private static void PrintSingleJob(JobRecord j)
        {
            Console.WriteLine(string.Format("=== {0} [{1}] ===", (j.agent ?? "").ToUpperInvariant(), j.status));
            if (!string.IsNullOrEmpty(j.sessionId)) Console.WriteLine("Session: " + j.sessionId);
            if (!string.IsNullOrEmpty(j.formattedOutput)) Console.WriteLine(j.formattedOutput);
            if (!string.IsNullOrEmpty(j.errorMessage)) Console.WriteLine("Error: " + j.errorMessage);
        }

        private static string GetStr(Dictionary<string, string> opts, string key, string fallback)
        {
            string v;
            return opts.TryGetValue(key, out v) ? v : fallback;
        }

        private static bool GetFlag(Dictionary<string, string> opts, string key)
        {
            string v;
            if (!opts.TryGetValue(key, out v)) return false;
            return string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "1";
        }

        private static int GetInt(Dictionary<string, string> opts, string key, int fallback)
        {
            string v;
            int parsed;
            if (opts.TryGetValue(key, out v) && int.TryParse(v, out parsed)) return parsed;
            return fallback;
        }

        private static long GetLong(Dictionary<string, string> opts, string key, long fallback)
        {
            string v;
            long parsed;
            if (opts.TryGetValue(key, out v) && long.TryParse(v, out parsed)) return parsed;
            return fallback;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("agentctl — CLI companion for Agent Controller (Claude Code & OpenAI Codex)");
            Console.WriteLine("");
            Console.WriteLine("Commands:");
            Console.WriteLine("  status [--json]");
            Console.WriteLine("  chats [--agent claude|codex] [--limit N] [--no-desktop] [--direct] [--json]");
            Console.WriteLine("  cli --target claude|codex|both [--prompt \"...\"] [--prompt-file path] [--cwd dir]");
            Console.WriteLine("      [--model m] [--mode default|acceptEdits|dontAsk|auto|bypass]");
            Console.WriteLine("      [--sandbox default|read-only|workspace-write|workspace-write-auto|danger-full-access]");
            Console.WriteLine("      [--continue] [--session id] [--raw] [--no-skip-git] [--extra \"...\"] [--no-wait] [--timeout sec]");
            Console.WriteLine("      [--direct] [--json]");
            Console.WriteLine("  desktop list [--json]");
            Console.WriteLine("  desktop launch --target claude|codex");
            Console.WriteLine("  desktop focus --target claude|codex [--hwnd n]");
            Console.WriteLine("  desktop send --target claude|codex [--prompt \"...\"] [--no-submit] [--new-chat] [--hwnd n] [--json]");
            Console.WriteLine("  desktop read --target claude|codex [--hwnd n] [--json]");
            Console.WriteLine("  desktop inspect --target claude|codex [--hwnd n]");
            Console.WriteLine("  desktop hotkey --target claude|codex --action new_chat|stop|copy_all [--hwnd n]");
            Console.WriteLine("  jobs [--json]");
            Console.WriteLine("  job <id> [--json]");
            Console.WriteLine("  stop <id>");
            Console.WriteLine("  serve [--port p]");
        }
    }
}
