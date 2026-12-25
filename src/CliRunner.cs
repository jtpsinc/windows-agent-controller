using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AgentController
{
    public static class CliRunner
    {
        public static string BuildClaudeArgs(CliRunRequest req)
        {
            List<string> args = new List<string>();
            args.Add("-p");

            if (!req.rawOutput)
            {
                args.Add("--output-format");
                args.Add("stream-json");
                args.Add("--verbose");
            }

            if (!string.IsNullOrWhiteSpace(req.model))
            {
                args.Add("--model");
                args.Add(QuoteArg(req.model.Trim()));
            }

            string mode = (req.claudePermissionMode ?? "default").Trim();
            if (mode == "acceptEdits")
            {
                args.Add("--permission-mode");
                args.Add("acceptEdits");
            }
            else if (mode == "dontAsk")
            {
                args.Add("--permission-mode");
                args.Add("dontAsk");
            }
            else if (mode == "auto")
            {
                args.Add("--permission-mode");
                args.Add("auto");
            }
            else if (mode == "bypass")
            {
                args.Add("--dangerously-skip-permissions");
            }

            if (!string.IsNullOrWhiteSpace(req.sessionId))
            {
                args.Add("--resume");
                args.Add(QuoteArg(req.sessionId.Trim()));
            }
            else if (req.continueLast)
            {
                args.Add("--continue");
            }

            if (!string.IsNullOrWhiteSpace(req.extraArgs))
            {
                args.Add(req.extraArgs.Trim());
            }

            return string.Join(" ", args.ToArray());
        }

        public static string BuildCodexArgs(CliRunRequest req, string workingDir)
        {
            List<string> args = new List<string>();
            bool isResumeId = !string.IsNullOrWhiteSpace(req.sessionId);
            bool isResumeLast = !isResumeId && req.continueLast;

            args.Add("exec");
            if (isResumeId || isResumeLast)
            {
                args.Add("resume");
            }

            if (!isResumeId && !isResumeLast && !string.IsNullOrWhiteSpace(workingDir))
            {
                args.Add("-C");
                args.Add(QuoteArg(workingDir));
            }

            if (!req.rawOutput)
            {
                args.Add("--json");
            }

            if (req.skipGitRepoCheck)
            {
                args.Add("--skip-git-repo-check");
            }

            if (!string.IsNullOrWhiteSpace(req.model))
            {
                args.Add("-m");
                args.Add(QuoteArg(req.model.Trim()));
            }

            string sandbox = (req.codexSandboxMode ?? "workspace-write").Trim();
            if (sandbox == "read-only")
            {
                args.Add("-s");
                args.Add("read-only");
            }
            else if (sandbox == "workspace-write")
            {
                args.Add("-s");
                args.Add("workspace-write");
            }
            else if (sandbox == "workspace-write-auto")
            {
                args.Add("-s");
                args.Add("workspace-write");
                args.Add("-c");
                args.Add("approval_policy=\"never\"");
            }
            else if (sandbox == "danger-full-access")
            {
                args.Add("--dangerously-bypass-approvals-and-sandbox");
            }

            if (!string.IsNullOrWhiteSpace(req.codexApprovalPolicy) && sandbox != "workspace-write-auto" && sandbox != "danger-full-access")
            {
                args.Add("-c");
                args.Add(string.Format("approval_policy=\"{0}\"", req.codexApprovalPolicy.Trim()));
            }

            if (!string.IsNullOrWhiteSpace(req.extraArgs))
            {
                args.Add(req.extraArgs.Trim());
            }

            if (isResumeId)
            {
                args.Add(QuoteArg(req.sessionId.Trim()));
            }
            else if (isResumeLast)
            {
                args.Add("--last");
            }

            args.Add("-");
            return string.Join(" ", args.ToArray());
        }

        public static string QuoteArg(string arg)
        {
            if (arg == null)
            {
                return "\"\"";
            }
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0)
            {
                return arg;
            }
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static ProcessStartInfo CreateStartInfo(string exePath, string args, string workingDir)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            string ext = Path.GetExtension(exePath) ?? "";
            if (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = string.Format("/d /s /c \"\"{0}\" {1}\"", exePath, args);
            }
            else
            {
                psi.FileName = exePath;
                psi.Arguments = args;
            }

            if (!string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
            {
                psi.WorkingDirectory = workingDir;
            }
            else
            {
                psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            return psi;
        }

        public static void Execute(
            string agent,
            string exePath,
            string cliArgs,
            string workingDir,
            string prompt,
            bool rawOutput,
            CancellationToken cancelToken,
            Action<int> onStarted,
            Action<string> onSessionId,
            Action<string> onActivity,
            Action<string, string> onOutput)
        {
            ProcessStartInfo psi = CreateStartInfo(exePath, cliArgs, workingDir);
            int pid = 0;
            bool claudeSawAssistantText = false;

            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.EnableRaisingEvents = true;

                object stateLock = new object();

                proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null)
                    {
                        return;
                    }
                    string line = e.Data;
                    onOutput("raw", line + Environment.NewLine);

                    if (rawOutput)
                    {
                        onOutput("formatted", line + Environment.NewLine);
                        return;
                    }

                    string sessionId = null;
                    string activity = null;
                    string formatted = null;
                    lock (stateLock)
                    {
                        if (agent == "claude")
                        {
                            formatted = ParseClaudeJsonLine(line, ref claudeSawAssistantText, out sessionId, out activity);
                        }
                        else
                        {
                            formatted = ParseCodexJsonLine(line, out sessionId, out activity);
                        }
                    }

                    if (!string.IsNullOrEmpty(sessionId))
                    {
                        onSessionId(sessionId);
                    }
                    if (!string.IsNullOrEmpty(activity) && onActivity != null)
                    {
                        onActivity(activity);
                    }
                    if (!string.IsNullOrEmpty(formatted))
                    {
                        onOutput("formatted", formatted);
                    }
                };

                proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null)
                    {
                        return;
                    }
                    onOutput("stderr", e.Data + Environment.NewLine);
                };

                if (!proc.Start())
                {
                    throw new InvalidOperationException("Failed to start process: " + exePath);
                }

                pid = proc.Id;
                if (onStarted != null)
                {
                    onStarted(pid);
                }

                using (CancellationTokenRegistration reg = cancelToken.Register(delegate()
                {
                    KillProcessTree(pid, proc);
                }))
                {
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    try
                    {
                        byte[] promptBytes = new UTF8Encoding(false).GetBytes(prompt ?? "");
                        proc.StandardInput.BaseStream.Write(promptBytes, 0, promptBytes.Length);
                        proc.StandardInput.BaseStream.Flush();
                        proc.StandardInput.BaseStream.Close();
                    }
                    catch
                    {
                        try { proc.StandardInput.Close(); } catch { }
                    }

                    proc.WaitForExit();
                    try { proc.WaitForExit(); } catch { }

                    if (cancelToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException("Job cancelled by user.");
                    }

                    if (proc.ExitCode != 0)
                    {
                        throw new CliExitException(proc.ExitCode, string.Format("{0} exited with code {1}.", agent, proc.ExitCode));
                    }
                }
            }
        }

        public static string SummarizeToolUse(string toolName, Dictionary<string, object> input)
        {
            string name = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName.Trim();
            string lower = name.ToLowerInvariant();
            if (input != null)
            {
                if (lower == "read" || lower == "view" || lower == "read_file")
                {
                    string p = JsonHelper.GetString(input, "file_path", JsonHelper.GetString(input, "path", ""));
                    if (!string.IsNullOrEmpty(p)) return "Reading " + ShortPath(p);
                }
                else if (lower == "edit" || lower == "write" || lower == "multiedit" || lower == "notebookedit" || lower == "write_file" || lower == "edit_file")
                {
                    string p = JsonHelper.GetString(input, "file_path", JsonHelper.GetString(input, "path", ""));
                    if (!string.IsNullOrEmpty(p)) return "Editing " + ShortPath(p);
                }
                else if (lower == "bash" || lower == "shell" || lower == "exec" || lower == "run_command" || lower == "powershell")
                {
                    string cmd = JsonHelper.GetString(input, "command", JsonHelper.GetString(input, "cmd", ""));
                    if (!string.IsNullOrEmpty(cmd)) return "Running: " + TruncateOneLine(cmd, 65);
                }
                else if (lower == "grep" || lower == "glob" || lower == "search")
                {
                    string pat = JsonHelper.GetString(input, "pattern", JsonHelper.GetString(input, "query", ""));
                    if (!string.IsNullOrEmpty(pat)) return "Searching: " + TruncateOneLine(pat, 55);
                }
                else if (lower == "websearch" || lower == "webfetch" || lower == "web_search")
                {
                    string q = JsonHelper.GetString(input, "query", JsonHelper.GetString(input, "url", ""));
                    if (!string.IsNullOrEmpty(q)) return "Web: " + TruncateOneLine(q, 55);
                }
            }
            return "Using tool: " + name;
        }

        public static string ShortPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string normalized = path.Trim().Replace('/', '\\');
            int lastSlash = normalized.LastIndexOf('\\');
            if (lastSlash >= 0 && lastSlash < normalized.Length - 1)
            {
                return normalized.Substring(lastSlash + 1);
            }
            return TruncateOneLine(normalized, 55);
        }

        public static string FirstLineSnippet(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length > 0)
                {
                    return TruncateOneLine(t, maxLen);
                }
            }
            return "";
        }

        public static string TruncateOneLine(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string one = text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            while (one.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                one = one.Replace("  ", " ");
            }
            if (maxLen > 3 && one.Length > maxLen)
            {
                return one.Substring(0, maxLen - 3) + "...";
            }
            return one;
        }

        public static string ParseClaudeJsonLine(string line, ref bool sawAssistantText, out string sessionId)
        {
            string activity;
            return ParseClaudeJsonLine(line, ref sawAssistantText, out sessionId, out activity);
        }

        public static string ParseClaudeJsonLine(string line, ref bool sawAssistantText, out string sessionId, out string activity)
        {
            sessionId = null;
            activity = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                return "";
            }
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("{"))
            {
                return line + Environment.NewLine;
            }

            Dictionary<string, object> obj = null;
            try
            {
                obj = JsonHelper.DeserializeDict(trimmed);
            }
            catch
            {
                return line + Environment.NewLine;
            }

            if (obj == null)
            {
                return line + Environment.NewLine;
            }

            string sid = JsonHelper.GetString(obj, "session_id", "");
            if (!string.IsNullOrEmpty(sid))
            {
                sessionId = sid;
            }

            string type = JsonHelper.GetString(obj, "type", "");
            StringBuilder sb = new StringBuilder();

            if (type == "system")
            {
                string subtype = JsonHelper.GetString(obj, "subtype", "");
                if (subtype == "init")
                {
                    activity = "Initializing Claude session...";
                }
            }
            else if (type == "assistant")
            {
                Dictionary<string, object> msg = JsonHelper.GetDict(obj, "message");
                ArrayList content = msg != null ? JsonHelper.GetList(msg, "content") : null;
                if (content != null)
                {
                    for (int i = 0; i < content.Count; i++)
                    {
                        Dictionary<string, object> block = content[i] as Dictionary<string, object>;
                        if (block == null)
                        {
                            continue;
                        }
                        string btype = JsonHelper.GetString(block, "type", "");
                        if (btype == "text")
                        {
                            string text = JsonHelper.GetString(block, "text", "");
                            if (!string.IsNullOrEmpty(text))
                            {
                                sawAssistantText = true;
                                string snip = FirstLineSnippet(text, 75);
                                if (!string.IsNullOrEmpty(snip))
                                {
                                    activity = "Responding: " + snip;
                                }
                                sb.Append(text);
                                if (!text.EndsWith("\n"))
                                {
                                    sb.Append(Environment.NewLine);
                                }
                            }
                        }
                        else if (btype == "tool_use")
                        {
                            string name = JsonHelper.GetString(block, "name", "tool");
                            Dictionary<string, object> input = JsonHelper.GetDict(block, "input");
                            string summary = SummarizeToolUse(name, input);
                            activity = summary;
                            sb.Append(string.Format("[Tool: {0}]{1}", summary, Environment.NewLine));
                        }
                        else if (btype == "thinking")
                        {
                            string text = JsonHelper.GetString(block, "thinking", "");
                            string snip = FirstLineSnippet(text, 70);
                            activity = string.IsNullOrEmpty(snip) ? "Thinking..." : ("Thinking: " + snip);
                        }
                    }
                }
            }
            else if (type == "result")
            {
                string resultText = JsonHelper.GetString(obj, "result", "");
                bool isError = JsonHelper.GetBool(obj, "is_error", false);
                if (isError && !string.IsNullOrEmpty(resultText))
                {
                    activity = "Error: " + FirstLineSnippet(resultText, 75);
                    sb.Append(string.Format("[Error: {0}]{1}", resultText, Environment.NewLine));
                }
                else
                {
                    string snip = FirstLineSnippet(resultText, 75);
                    activity = string.IsNullOrEmpty(snip) ? "Completed" : ("Completed: " + snip);
                    if (!sawAssistantText && !string.IsNullOrEmpty(resultText))
                    {
                        sb.Append(resultText);
                        if (!resultText.EndsWith("\n"))
                        {
                            sb.Append(Environment.NewLine);
                        }
                    }
                }
            }
            else if (type == "error")
            {
                string msg = JsonHelper.GetString(obj, "message", trimmed);
                activity = "Error: " + TruncateOneLine(msg, 75);
                sb.Append(string.Format("[Error: {0}]{1}", msg, Environment.NewLine));
            }
            else if (type == "content_block_delta")
            {
                Dictionary<string, object> delta = JsonHelper.GetDict(obj, "delta");
                if (delta != null && JsonHelper.GetString(delta, "type", "") == "text_delta")
                {
                    string text = JsonHelper.GetString(delta, "text", "");
                    if (!string.IsNullOrEmpty(text))
                    {
                        sawAssistantText = true;
                        sb.Append(text);
                    }
                }
            }

            return sb.ToString();
        }

        public static string ParseCodexJsonLine(string line, out string sessionId)
        {
            string activity;
            return ParseCodexJsonLine(line, out sessionId, out activity);
        }

        public static string ParseCodexJsonLine(string line, out string sessionId, out string activity)
        {
            sessionId = null;
            activity = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                return "";
            }
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("{"))
            {
                return line + Environment.NewLine;
            }

            Dictionary<string, object> obj = null;
            try
            {
                obj = JsonHelper.DeserializeDict(trimmed);
            }
            catch
            {
                return line + Environment.NewLine;
            }

            if (obj == null)
            {
                return line + Environment.NewLine;
            }

            string tid = JsonHelper.GetString(obj, "thread_id", "");
            if (!string.IsNullOrEmpty(tid))
            {
                sessionId = tid;
            }
            string sid = JsonHelper.GetString(obj, "session_id", "");
            if (string.IsNullOrEmpty(sessionId) && !string.IsNullOrEmpty(sid))
            {
                sessionId = sid;
            }

            string type = JsonHelper.GetString(obj, "type", "");
            StringBuilder sb = new StringBuilder();

            if (type == "thread.started")
            {
                activity = "Codex session started...";
            }
            else if (type == "turn.started")
            {
                activity = "Thinking...";
            }
            else if (type == "turn.completed")
            {
                activity = "Turn completed";
            }
            else if (type == "item.started" || type == "item.completed" || type == "item.updated")
            {
                Dictionary<string, object> item = JsonHelper.GetDict(obj, "item");
                if (item != null)
                {
                    string itemType = JsonHelper.GetString(item, "type", "");
                    if (itemType == "agent_message" || itemType == "message")
                    {
                        string text = JsonHelper.GetString(item, "text", "");
                        if (string.IsNullOrEmpty(text))
                        {
                            ArrayList content = JsonHelper.GetList(item, "content");
                            if (content != null)
                            {
                                for (int i = 0; i < content.Count; i++)
                                {
                                    Dictionary<string, object> part = content[i] as Dictionary<string, object>;
                                    if (part != null)
                                    {
                                        string ptext = JsonHelper.GetString(part, "text", "");
                                        if (!string.IsNullOrEmpty(ptext))
                                        {
                                            text += ptext;
                                        }
                                    }
                                }
                            }
                        }
                        if (!string.IsNullOrEmpty(text))
                        {
                            string snip = FirstLineSnippet(text, 75);
                            if (!string.IsNullOrEmpty(snip)) activity = "Responding: " + snip;
                            if (type != "item.started")
                            {
                                sb.Append(text);
                                if (!text.EndsWith("\n"))
                                {
                                    sb.Append(Environment.NewLine);
                                }
                            }
                        }
                    }
                    else if (itemType == "command_execution")
                    {
                        string cmd = JsonHelper.GetString(item, "command", "");
                        if (!string.IsNullOrEmpty(cmd))
                        {
                            activity = "Running: " + TruncateOneLine(cmd, 65);
                            if (type == "item.completed")
                            {
                                sb.Append(string.Format("[Command: {0}]{1}", cmd, Environment.NewLine));
                            }
                        }
                    }
                    else if (itemType == "file_change")
                    {
                        string path = JsonHelper.GetString(item, "path", "");
                        if (string.IsNullOrEmpty(path))
                        {
                            ArrayList changes = JsonHelper.GetList(item, "changes");
                            if (changes != null && changes.Count > 0)
                            {
                                Dictionary<string, object> first = changes[0] as Dictionary<string, object>;
                                if (first != null) path = JsonHelper.GetString(first, "path", "");
                            }
                        }
                        activity = string.IsNullOrEmpty(path) ? "Editing files..." : ("Editing " + ShortPath(path));
                    }
                    else if (itemType == "mcp_tool_call" || itemType == "function_call")
                    {
                        string toolName = JsonHelper.GetString(item, "tool", JsonHelper.GetString(item, "name", "tool"));
                        activity = "Calling tool: " + toolName;
                    }
                    else if (itemType == "web_search")
                    {
                        string q = JsonHelper.GetString(item, "query", "");
                        activity = string.IsNullOrEmpty(q) ? "Searching web..." : ("Searching web: " + TruncateOneLine(q, 55));
                    }
                    else if (itemType == "reasoning")
                    {
                        string text = JsonHelper.GetString(item, "text", "");
                        string snip = FirstLineSnippet(text, 70);
                        activity = string.IsNullOrEmpty(snip) ? "Thinking..." : ("Thinking: " + snip);
                        if (type == "item.completed" && !string.IsNullOrEmpty(text))
                        {
                            sb.Append(string.Format("[Reasoning] {0}{1}", text, Environment.NewLine));
                        }
                    }
                }
            }
            else if (type == "error" || type == "turn.failed")
            {
                string msg = JsonHelper.GetString(obj, "message", "");
                if (string.IsNullOrEmpty(msg))
                {
                    Dictionary<string, object> err = JsonHelper.GetDict(obj, "error");
                    if (err != null)
                    {
                        msg = JsonHelper.GetString(err, "message", "");
                    }
                }
                if (string.IsNullOrEmpty(msg))
                {
                    msg = trimmed;
                }
                activity = "Error: " + TruncateOneLine(msg, 75);
                sb.Append(string.Format("[Error: {0}]{1}", msg, Environment.NewLine));
            }
            else if (type == "message")
            {
                string role = JsonHelper.GetString(obj, "role", "");
                if (role == "assistant")
                {
                    ArrayList content = JsonHelper.GetList(obj, "content");
                    if (content != null)
                    {
                        for (int i = 0; i < content.Count; i++)
                        {
                            Dictionary<string, object> part = content[i] as Dictionary<string, object>;
                            if (part != null)
                            {
                                string text = JsonHelper.GetString(part, "text", "");
                                if (!string.IsNullOrEmpty(text))
                                {
                                    string snip = FirstLineSnippet(text, 75);
                                    if (!string.IsNullOrEmpty(snip)) activity = "Responding: " + snip;
                                    sb.Append(text);
                                    if (!text.EndsWith("\n"))
                                    {
                                        sb.Append(Environment.NewLine);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return sb.ToString();
        }

        public static void KillProcessTree(int pid, Process proc)
        {
            if (pid > 0)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = "taskkill";
                    psi.Arguments = string.Format("/PID {0} /T /F", pid);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    using (Process killer = Process.Start(psi))
                    {
                        if (killer != null)
                        {
                            killer.WaitForExit(3000);
                        }
                    }
                }
                catch
                {
                }
            }
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill();
                }
            }
            catch
            {
            }
        }
    }

    public class CliExitException : Exception
    {
        public int ExitCode { get; private set; }

        public CliExitException(int exitCode, string message) : base(message)
        {
            ExitCode = exitCode;
        }
    }
}
