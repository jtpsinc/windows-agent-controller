using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AgentController
{
    public class LocalApiServer
    {
        private const int MaxHeaderBytes = 65536;
        private const int MaxBodyBytes = 10 * 1024 * 1024;

        private readonly AppConfig Config;
        private readonly JobManager Jobs;
        private TcpListener Listener;
        private Thread AcceptThread;
        private volatile bool Running;
        private string ApiToken;

        public int Port { get; private set; }
        public bool IsRunning { get { return Running; } }
        public string BaseUrl { get { return string.Format("http://127.0.0.1:{0}", Port); } }
        public string LastError { get; private set; }

        public LocalApiServer(AppConfig config, JobManager jobs, int portOverride)
        {
            Config = config;
            Jobs = jobs;
            Port = portOverride > 0 ? portOverride : config.ApiPort;
            ApiToken = AppConfig.EnsureApiToken();
            LastError = "";
        }

        public void ReloadToken()
        {
            ApiToken = AppConfig.EnsureApiToken();
        }

        public bool Start()
        {
            if (Running)
            {
                return true;
            }
            LastError = "";
            try
            {
                Listener = new TcpListener(IPAddress.Loopback, Port);
                Listener.Start();
                Running = true;

                AcceptThread = new Thread(AcceptLoop);
                AcceptThread.IsBackground = true;
                AcceptThread.Start();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Running = false;
                try
                {
                    if (Listener != null)
                    {
                        Listener.Stop();
                        Listener = null;
                    }
                }
                catch
                {
                }
                return false;
            }
        }

        public void Stop()
        {
            Running = false;
            try
            {
                if (Listener != null)
                {
                    Listener.Stop();
                    Listener = null;
                }
            }
            catch
            {
            }
        }

        private void AcceptLoop()
        {
            while (Running)
            {
                TcpClient client = null;
                try
                {
                    if (Listener == null)
                    {
                        break;
                    }
                    client = Listener.AcceptTcpClient();
                }
                catch
                {
                    if (!Running)
                    {
                        break;
                    }
                    continue;
                }

                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    HandleClient(captured);
                });
            }
        }

        private void HandleClient(TcpClient client)
        {
            NetworkStream stream = null;
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                stream = client.GetStream();

                // Read HTTP headers up to \r\n\r\n, preserving any leftover body bytes
                byte[] chunk = new byte[4096];
                byte[] collected = new byte[0];
                int headerEnd = -1;

                using (MemoryStream headerMem = new MemoryStream())
                {
                    while (headerMem.Length < MaxHeaderBytes)
                    {
                        int n = stream.Read(chunk, 0, chunk.Length);
                        if (n <= 0)
                        {
                            break;
                        }
                        headerMem.Write(chunk, 0, n);
                        collected = headerMem.ToArray();
                        headerEnd = FindHeaderEnd(collected);
                        if (headerEnd >= 0)
                        {
                            break;
                        }
                    }
                }

                if (headerEnd < 0)
                {
                    WriteError(stream, 400, "Malformed or oversized HTTP headers.");
                    return;
                }

                string headerText = Encoding.ASCII.GetString(collected, 0, headerEnd);
                string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
                {
                    WriteError(stream, 400, "Empty HTTP request line.");
                    return;
                }

                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2)
                {
                    WriteError(stream, 400, "Invalid HTTP request line.");
                    return;
                }

                string method = reqParts[0].Trim().ToUpperInvariant();
                string rawTarget = reqParts[1].Trim();
                int qIdx = rawTarget.IndexOf('?');
                string path = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;
                string queryString = qIdx >= 0 && qIdx + 1 < rawTarget.Length ? rawTarget.Substring(qIdx + 1) : "";
                Dictionary<string, string> query = ParseQueryString(queryString);
                path = path.TrimEnd('/');
                if (string.IsNullOrEmpty(path)) path = "/";

                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        string hName = line.Substring(0, colon).Trim();
                        string hVal = line.Substring(colon + 1).Trim();
                        headers[hName] = hVal;
                    }
                }

                // Handle Expect: 100-continue before reading the body
                string expectVal;
                if (headers.TryGetValue("Expect", out expectVal) &&
                    expectVal.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                }

                // Read body according to Content-Length
                string body = "";
                string clHeader;
                int contentLength = 0;
                if (headers.TryGetValue("Content-Length", out clHeader))
                {
                    int.TryParse(clHeader, out contentLength);
                }

                if (contentLength > MaxBodyBytes)
                {
                    WriteError(stream, 413, "Request body exceeds maximum size of 10 MB.");
                    return;
                }

                if (contentLength > 0)
                {
                    int bodyStart = headerEnd + 4;
                    int alreadyHave = collected.Length - bodyStart;
                    if (alreadyHave < 0) alreadyHave = 0;
                    if (alreadyHave > contentLength) alreadyHave = contentLength;

                    byte[] bodyBytes = new byte[contentLength];
                    if (alreadyHave > 0)
                    {
                        Buffer.BlockCopy(collected, bodyStart, bodyBytes, 0, alreadyHave);
                    }

                    int offset = alreadyHave;
                    while (offset < contentLength)
                    {
                        int n = stream.Read(bodyBytes, offset, contentLength - offset);
                        if (n <= 0)
                        {
                            break;
                        }
                        offset += n;
                    }

                    body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
                }

                DispatchRequest(stream, method, path, query, headers, body);
            }
            catch (ArgumentException aex)
            {
                try { if (stream != null) WriteError(stream, 400, aex.Message); } catch { }
            }
            catch (Exception ex)
            {
                try { if (stream != null) WriteError(stream, 500, ex.Message); } catch { }
            }
            finally
            {
                try { if (stream != null) stream.Close(); } catch { }
                try { client.Close(); } catch { }
            }
        }

        private void DispatchRequest(NetworkStream stream, string method, string path, Dictionary<string, string> query, Dictionary<string, string> headers, string body)
        {
            if (method == "GET" && path == "/api/health")
            {
                Dictionary<string, object> health = new Dictionary<string, object>();
                health["ok"] = true;
                health["service"] = "AgentController";
                health["port"] = Port;
                WriteJson(stream, 200, health);
                return;
            }

            // Block browser cross-origin requests
            string origin;
            if (headers.TryGetValue("Origin", out origin) && !string.IsNullOrEmpty(origin))
            {
                WriteError(stream, 403, "Cross-origin browser requests are blocked.");
                return;
            }

            if (Config.RequireApiToken)
            {
                string supplied = "";
                headers.TryGetValue("X-AgentController-Token", out supplied);
                if (string.IsNullOrEmpty(supplied))
                {
                    string auth;
                    if (headers.TryGetValue("Authorization", out auth) &&
                        !string.IsNullOrEmpty(auth) &&
                        auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    {
                        supplied = auth.Substring(7).Trim();
                    }
                }
                if (!string.Equals(supplied, ApiToken, StringComparison.Ordinal))
                {
                    WriteError(stream, 401, "Invalid or missing API token.");
                    return;
                }
            }

            if (method == "GET" && path == "/api/status")
            {
                SystemStatus status = EnvironmentDetector.GetSystemStatus(Config, Jobs, IsRunning, BaseUrl);
                WriteJson(stream, 200, status);
                return;
            }

            if (method == "GET" && path == "/api/chats")
            {
                string agentFilter = GetQuery(query, "agent", "");
                int limit = 40;
                int parsedLimit;
                if (int.TryParse(GetQuery(query, "limit", "40"), out parsedLimit) && parsedLimit > 0)
                {
                    limit = Math.Min(parsedLimit, 200);
                }
                bool includeDesktop = true;
                string incStr = GetQuery(query, "includeDesktop", "true");
                if (string.Equals(incStr, "false", StringComparison.OrdinalIgnoreCase) || incStr == "0")
                {
                    includeDesktop = false;
                }
                List<ChatSummary> chats = ChatActivityTracker.GetAllChats(Config, Jobs, agentFilter, includeDesktop, limit);
                WriteJson(stream, 200, chats);
                return;
            }

            if (method == "GET" && path == "/api/jobs")
            {
                List<JobRecord> list = Jobs.ListJobs(100);
                WriteJson(stream, 200, list);
                return;
            }

            if (method == "GET" && path.StartsWith("/api/jobs/", StringComparison.OrdinalIgnoreCase))
            {
                string id = Uri.UnescapeDataString(path.Substring("/api/jobs/".Length));
                JobRecord job = Jobs.GetJob(id);
                if (job == null)
                {
                    WriteError(stream, 404, "Job not found.");
                    return;
                }
                WriteJson(stream, 200, job);
                return;
            }

            if (method == "POST" && path.StartsWith("/api/jobs/", StringComparison.OrdinalIgnoreCase) && path.EndsWith("/stop", StringComparison.OrdinalIgnoreCase))
            {
                string middle = path.Substring("/api/jobs/".Length);
                string id = Uri.UnescapeDataString(middle.Substring(0, middle.Length - "/stop".Length));
                bool stopped = Jobs.StopJob(id);
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["ok"] = stopped;
                payload["id"] = id;
                WriteJson(stream, stopped ? 200 : 404, payload);
                return;
            }

            if (method == "POST" && path == "/api/cli/run")
            {
                CliRunRequest runReq = ParseCliRunRequest(body);
                List<JobRecord> started = Jobs.StartCliJobs(runReq);
                if (runReq.wait)
                {
                    List<string> ids = new List<string>();
                    for (int i = 0; i < started.Count; i++) ids.Add(started[i].id);
                    List<JobRecord> finished = Jobs.WaitForJobs(ids, runReq.timeoutSec);
                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["ok"] = true;
                    payload["jobs"] = finished;
                    WriteJson(stream, 200, payload);
                }
                else
                {
                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["ok"] = true;
                    payload["jobs"] = started;
                    WriteJson(stream, 202, payload);
                }
                return;
            }

            if (method == "GET" && path == "/api/desktop/windows")
            {
                List<DesktopWindowInfo> windows = DesktopController.ListWindows(Config);
                WriteJson(stream, 200, windows);
                return;
            }

            if (method == "POST" && path == "/api/desktop/launch")
            {
                Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
                string target = JsonHelper.GetString(dict, "target", "claude");
                DesktopActionResult result = DesktopController.LaunchApp(target, Config);
                Jobs.RecordDesktopJob(target, "launch", "api", "", result);
                WriteJson(stream, result.ok ? 200 : 500, result);
                return;
            }

            if (method == "POST" && path == "/api/desktop/focus")
            {
                Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
                string target = JsonHelper.GetString(dict, "target", "claude");
                long hwnd = JsonHelper.GetLong(dict, "hwnd", 0);
                DesktopActionResult result = DesktopController.FocusTarget(target, hwnd, Config);
                WriteJson(stream, result.ok ? 200 : 404, result);
                return;
            }

            if (method == "POST" && path == "/api/desktop/send")
            {
                DesktopActionRequest dReq = ParseDesktopRequest(body);
                DesktopActionResult result = DesktopController.SendPrompt(dReq, Config);
                Jobs.RecordDesktopJob(dReq.target, "send", "api", dReq.prompt, result);
                WriteJson(stream, result.ok ? 200 : 500, result);
                return;
            }

            if (method == "POST" && path == "/api/desktop/read")
            {
                Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
                string target = JsonHelper.GetString(dict, "target", "claude");
                long hwnd = JsonHelper.GetLong(dict, "hwnd", 0);
                int maxChars = JsonHelper.GetInt(dict, "maxChars", 20000);
                DesktopActionResult result = DesktopController.ReadVisibleText(target, hwnd, Config, maxChars);
                WriteJson(stream, result.ok ? 200 : 404, result);
                return;
            }

            if (method == "POST" && path == "/api/desktop/hotkey")
            {
                DesktopActionRequest dReq = ParseDesktopRequest(body);
                DesktopActionResult result = DesktopController.SendHotkeyAction(dReq, Config);
                Jobs.RecordDesktopJob(dReq.target, "hotkey:" + dReq.hotkeyAction, "api", "", result);
                WriteJson(stream, result.ok ? 200 : 400, result);
                return;
            }

            if (method == "POST" && path == "/api/desktop/inspect")
            {
                Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
                string target = JsonHelper.GetString(dict, "target", "claude");
                long hwnd = JsonHelper.GetLong(dict, "hwnd", 0);
                DesktopActionResult result = DesktopController.InspectControls(target, hwnd, Config);
                WriteJson(stream, result.ok ? 200 : 404, result);
                return;
            }

            WriteError(stream, 404, "Endpoint not found: " + method + " " + path);
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(query)) return dict;
            string[] pairs = query.Split(new char[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < pairs.Length; i++)
            {
                int eq = pairs[i].IndexOf('=');
                if (eq >= 0)
                {
                    string k = Uri.UnescapeDataString(pairs[i].Substring(0, eq).Replace('+', ' '));
                    string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1).Replace('+', ' '));
                    dict[k] = v;
                }
                else
                {
                    dict[Uri.UnescapeDataString(pairs[i].Replace('+', ' '))] = "true";
                }
            }
            return dict;
        }

        private static string GetQuery(Dictionary<string, string> query, string key, string fallback)
        {
            if (query == null) return fallback;
            string v;
            return query.TryGetValue(key, out v) ? v : fallback;
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                {
                    return i;
                }
            }
            return -1;
        }

        private static CliRunRequest ParseCliRunRequest(string body)
        {
            Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
            CliRunRequest r = new CliRunRequest();
            r.target = JsonHelper.GetString(dict, "target", "claude");
            r.prompt = JsonHelper.GetString(dict, "prompt", "");
            r.workingDir = JsonHelper.GetString(dict, "workingDir", "");
            r.model = JsonHelper.GetString(dict, "model", "");
            r.claudePermissionMode = JsonHelper.GetString(dict, "claudePermissionMode", "default");
            r.codexSandboxMode = JsonHelper.GetString(dict, "codexSandboxMode", "workspace-write");
            r.codexApprovalPolicy = JsonHelper.GetString(dict, "codexApprovalPolicy", "");
            r.skipGitRepoCheck = JsonHelper.GetBool(dict, "skipGitRepoCheck", true);
            r.continueLast = JsonHelper.GetBool(dict, "continueLast", false);
            r.sessionId = JsonHelper.GetString(dict, "sessionId", "");
            r.rawOutput = JsonHelper.GetBool(dict, "rawOutput", false);
            r.extraArgs = JsonHelper.GetString(dict, "extraArgs", "");
            r.wait = JsonHelper.GetBool(dict, "wait", true);
            r.timeoutSec = JsonHelper.GetInt(dict, "timeoutSec", 300);
            r.source = JsonHelper.GetString(dict, "source", "api");
            return r;
        }

        private static DesktopActionRequest ParseDesktopRequest(string body)
        {
            Dictionary<string, object> dict = JsonHelper.DeserializeDict(body);
            DesktopActionRequest r = new DesktopActionRequest();
            r.target = JsonHelper.GetString(dict, "target", "claude");
            r.hwnd = JsonHelper.GetLong(dict, "hwnd", 0);
            r.prompt = JsonHelper.GetString(dict, "prompt", "");
            r.submit = JsonHelper.GetBool(dict, "submit", true);
            r.newChat = JsonHelper.GetBool(dict, "newChat", false);
            r.focusDelayMs = JsonHelper.GetInt(dict, "focusDelayMs", 350);
            r.hotkeyAction = JsonHelper.GetString(dict, "hotkeyAction", JsonHelper.GetString(dict, "action", ""));
            r.source = JsonHelper.GetString(dict, "source", "api");
            return r;
        }

        private static void WriteError(NetworkStream stream, int statusCode, string message)
        {
            Dictionary<string, object> err = new Dictionary<string, object>();
            err["ok"] = false;
            err["error"] = message ?? "Unknown error";
            WriteJson(stream, statusCode, err);
        }

        private static void WriteJson(NetworkStream stream, int statusCode, object payload)
        {
            byte[] bodyBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(payload));
            string reason = GetReasonPhrase(statusCode);
            string header = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                statusCode, reason, bodyBytes.Length);
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private static string GetReasonPhrase(int statusCode)
        {
            switch (statusCode)
            {
                case 200: return "OK";
                case 202: return "Accepted";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 413: return "Payload Too Large";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }
    }
}
