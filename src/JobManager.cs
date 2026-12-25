using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AgentController
{
    public class JobManager
    {
        private readonly object SyncRoot = new object();
        private readonly Dictionary<string, JobRecord> Jobs = new Dictionary<string, JobRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> JobOrder = new List<string>();
        private readonly Dictionary<string, CancellationTokenSource> Cancellers = new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);
        private readonly AppConfig Config;
        private int Counter = 0;

        public event Action<JobRecord> JobChanged;
        public event Action<string, string, string> JobOutputAppended;

        public JobManager(AppConfig config)
        {
            Config = config;
            LoadHistory();
        }

        private string NextJobId()
        {
            int seq = Interlocked.Increment(ref Counter);
            return string.Format("{0}-{1:D4}", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), seq % 10000);
        }

        public int GetActiveJobCount()
        {
            lock (SyncRoot)
            {
                int count = 0;
                for (int i = 0; i < JobOrder.Count; i++)
                {
                    JobRecord rec;
                    if (Jobs.TryGetValue(JobOrder[i], out rec) && (rec.status == "running" || rec.status == "queued"))
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public int GetTotalJobCount()
        {
            lock (SyncRoot)
            {
                return JobOrder.Count;
            }
        }

        public JobRecord GetJob(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }
            lock (SyncRoot)
            {
                JobRecord rec;
                if (Jobs.TryGetValue(id.Trim(), out rec))
                {
                    return rec.Clone();
                }
                return null;
            }
        }

        public List<JobRecord> ListJobs(int limit)
        {
            if (limit <= 0) limit = 100;
            lock (SyncRoot)
            {
                List<JobRecord> list = new List<JobRecord>();
                for (int i = JobOrder.Count - 1; i >= 0 && list.Count < limit; i--)
                {
                    JobRecord rec;
                    if (Jobs.TryGetValue(JobOrder[i], out rec))
                    {
                        list.Add(rec.Clone());
                    }
                }
                return list;
            }
        }

        public List<JobRecord> StartCliJobs(CliRunRequest req)
        {
            if (req == null)
            {
                throw new ArgumentNullException("req");
            }
            string target = (req.target ?? "claude").Trim().ToLowerInvariant();
            List<string> agents = new List<string>();
            if (target == "both")
            {
                agents.Add("claude");
                agents.Add("codex");
            }
            else if (target == "claude" || target == "codex")
            {
                agents.Add(target);
            }
            else
            {
                throw new ArgumentException("Invalid target '" + target + "'. Use claude, codex, or both.");
            }

            string cwd = string.IsNullOrWhiteSpace(req.workingDir) ? Config.DefaultWorkingDir : req.workingDir.Trim();
            if (!string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd))
            {
                lock (SyncRoot)
                {
                    Config.AddRecentWorkingDir(cwd);
                    try { Config.Save(); } catch { }
                }
            }

            List<JobRecord> started = new List<JobRecord>();
            for (int i = 0; i < agents.Count; i++)
            {
                string agent = agents[i];
                CliRunRequest perAgent = CloneRequest(req);
                perAgent.target = agent;
                perAgent.workingDir = cwd;
                // Only apply an explicit sessionId when running a single agent
                if (agents.Count > 1)
                {
                    perAgent.sessionId = "";
                }
                started.Add(StartSingleCliJob(agent, perAgent));
            }
            return started;
        }

        private CliRunRequest CloneRequest(CliRunRequest req)
        {
            CliRunRequest c = new CliRunRequest();
            c.target = req.target;
            c.prompt = req.prompt;
            c.workingDir = req.workingDir;
            c.model = req.model;
            c.claudePermissionMode = req.claudePermissionMode;
            c.codexSandboxMode = req.codexSandboxMode;
            c.codexApprovalPolicy = req.codexApprovalPolicy;
            c.skipGitRepoCheck = req.skipGitRepoCheck;
            c.continueLast = req.continueLast;
            c.sessionId = req.sessionId;
            c.rawOutput = req.rawOutput;
            c.extraArgs = req.extraArgs;
            c.wait = req.wait;
            c.timeoutSec = req.timeoutSec;
            c.source = req.source;
            return c;
        }

        private JobRecord StartSingleCliJob(string agent, CliRunRequest req)
        {
            JobRecord job = new JobRecord();
            job.id = NextJobId();
            job.createdUtc = DateTime.UtcNow.ToString("o");
            job.agent = agent;
            job.kind = "cli";
            job.source = string.IsNullOrWhiteSpace(req.source) ? "gui" : req.source;
            job.status = "running";
            job.workingDir = req.workingDir ?? "";
            job.prompt = req.prompt ?? "";
            job.topic = ExtractTopic(req.prompt);
            job.currentActivity = "Starting...";
            job.lastUpdateUtc = job.createdUtc;

            CliToolInfo tool = agent == "claude"
                ? EnvironmentDetector.DetectClaudeCli(Config)
                : EnvironmentDetector.DetectCodexCli(Config);

            if (!tool.installed)
            {
                job.status = "failed";
                job.finishedUtc = DateTime.UtcNow.ToString("o");
                job.lastUpdateUtc = job.finishedUtc;
                job.errorMessage = string.Format("{0} CLI not found on this computer. Install it or set its path in Settings.", agent == "claude" ? "Claude Code" : "OpenAI Codex");
                job.currentActivity = "Failed: CLI not found";
                job.commandPreview = agent + " (not found)";
                SaveJobRecord(job);
                RaiseJobChanged(job);
                PersistHistorySafe();
                return job.Clone();
            }

            string cliArgs = agent == "claude"
                ? CliRunner.BuildClaudeArgs(req)
                : CliRunner.BuildCodexArgs(req, job.workingDir);
            job.commandPreview = string.Format("\"{0}\" {1}", Path.GetFileName(tool.path), cliArgs);

            CancellationTokenSource cts = new CancellationTokenSource();
            lock (SyncRoot)
            {
                Jobs[job.id] = job;
                JobOrder.Add(job.id);
                Cancellers[job.id] = cts;
            }
            RaiseJobChanged(job);

            Thread worker = new Thread(delegate()
            {
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    CliRunner.Execute(
                        agent,
                        tool.path,
                        cliArgs,
                        job.workingDir,
                        req.prompt ?? "",
                        req.rawOutput,
                        cts.Token,
                        delegate(int pid)
                        {
                            lock (SyncRoot)
                            {
                                job.pid = pid;
                            }
                            RaiseJobChanged(job);
                        },
                        delegate(string sid)
                        {
                            if (string.IsNullOrEmpty(sid)) return;
                            lock (SyncRoot)
                            {
                                job.sessionId = sid;
                                job.lastUpdateUtc = DateTime.UtcNow.ToString("o");
                                if (agent == "claude") Config.LastClaudeSessionId = sid;
                                else Config.LastCodexSessionId = sid;
                                try { Config.Save(); } catch { }
                            }
                            RaiseJobChanged(job);
                        },
                        delegate(string activity)
                        {
                            if (string.IsNullOrWhiteSpace(activity)) return;
                            lock (SyncRoot)
                            {
                                job.currentActivity = activity;
                                job.lastUpdateUtc = DateTime.UtcNow.ToString("o");
                                AppendRecentStep(job.recentSteps, activity);
                            }
                            RaiseJobChanged(job);
                        },
                        delegate(string stream, string text)
                        {
                            if (string.IsNullOrEmpty(text)) return;
                            lock (SyncRoot)
                            {
                                if (stream == "formatted") job.formattedOutput += text;
                                else if (stream == "raw") job.rawStdout += text;
                                else if (stream == "stderr") job.stderr += text;
                                job.lastUpdateUtc = DateTime.UtcNow.ToString("o");
                            }
                            RaiseJobOutput(job.id, stream, text);
                        });

                    sw.Stop();
                    lock (SyncRoot)
                    {
                        job.status = "completed";
                        job.exitCode = 0;
                        job.durationMs = sw.ElapsedMilliseconds;
                        job.finishedUtc = DateTime.UtcNow.ToString("o");
                        job.lastUpdateUtc = job.finishedUtc;
                        if (string.IsNullOrEmpty(job.currentActivity) || job.currentActivity == "Starting...")
                        {
                            job.currentActivity = "Completed";
                        }
                        Cancellers.Remove(job.id);
                    }
                }
                catch (OperationCanceledException)
                {
                    sw.Stop();
                    lock (SyncRoot)
                    {
                        job.status = "cancelled";
                        job.errorMessage = "Cancelled by user.";
                        job.currentActivity = "Cancelled";
                        job.durationMs = sw.ElapsedMilliseconds;
                        job.finishedUtc = DateTime.UtcNow.ToString("o");
                        job.lastUpdateUtc = job.finishedUtc;
                        Cancellers.Remove(job.id);
                    }
                }
                catch (CliExitException cex)
                {
                    sw.Stop();
                    lock (SyncRoot)
                    {
                        job.status = "failed";
                        job.exitCode = cex.ExitCode;
                        job.errorMessage = cex.Message;
                        job.currentActivity = "Failed: " + cex.Message;
                        job.durationMs = sw.ElapsedMilliseconds;
                        job.finishedUtc = DateTime.UtcNow.ToString("o");
                        job.lastUpdateUtc = job.finishedUtc;
                        Cancellers.Remove(job.id);
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    lock (SyncRoot)
                    {
                        job.status = "failed";
                        job.errorMessage = ex.Message;
                        job.currentActivity = "Failed: " + ex.Message;
                        job.durationMs = sw.ElapsedMilliseconds;
                        job.finishedUtc = DateTime.UtcNow.ToString("o");
                        job.lastUpdateUtc = job.finishedUtc;
                        Cancellers.Remove(job.id);
                    }
                }
                finally
                {
                    cts.Dispose();
                }

                RaiseJobChanged(job);
                PersistHistorySafe();
            });
            worker.IsBackground = true;
            worker.Start();

            return job.Clone();
        }

        public List<JobRecord> WaitForJobs(List<string> ids, int timeoutSec)
        {
            if (timeoutSec <= 0) timeoutSec = 300;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < timeoutSec)
            {
                bool allDone = true;
                for (int i = 0; i < ids.Count; i++)
                {
                    JobRecord rec = GetJob(ids[i]);
                    if (rec != null && (rec.status == "running" || rec.status == "queued"))
                    {
                        allDone = false;
                        break;
                    }
                }
                if (allDone)
                {
                    break;
                }
                Thread.Sleep(150);
            }

            List<JobRecord> results = new List<JobRecord>();
            for (int i = 0; i < ids.Count; i++)
            {
                JobRecord rec = GetJob(ids[i]);
                if (rec != null)
                {
                    results.Add(rec);
                }
            }
            return results;
        }

        public JobRecord RecordDesktopJob(string agent, string action, string source, string prompt, DesktopActionResult result)
        {
            JobRecord job = new JobRecord();
            job.id = NextJobId();
            job.createdUtc = DateTime.UtcNow.ToString("o");
            job.finishedUtc = job.createdUtc;
            job.agent = string.IsNullOrEmpty(agent) ? "desktop" : agent;
            job.kind = "desktop";
            job.source = string.IsNullOrEmpty(source) ? "gui" : source;
            job.status = (result != null && result.ok) ? "completed" : "failed";
            job.commandPreview = "desktop:" + action;
            job.prompt = prompt ?? "";
            job.topic = ExtractTopic(prompt);
            job.lastUpdateUtc = job.createdUtc;
            job.exitCode = (result != null && result.ok) ? 0 : 1;
            if (result != null)
            {
                if (!string.IsNullOrEmpty(result.text))
                {
                    job.formattedOutput = result.text;
                }
                else
                {
                    job.formattedOutput = result.message ?? "";
                }
                job.errorMessage = result.error ?? "";
                job.currentActivity = result.ok ? (result.message ?? "Completed") : ("Failed: " + (result.error ?? "error"));
                job.workingDir = result.windowTitle ?? "";
            }
            SaveJobRecord(job);
            RaiseJobChanged(job);
            PersistHistorySafe();
            return job.Clone();
        }

        public bool StopJob(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }
            CancellationTokenSource cts = null;
            lock (SyncRoot)
            {
                Cancellers.TryGetValue(id.Trim(), out cts);
            }
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        public void StopAllRunning()
        {
            List<CancellationTokenSource> active = new List<CancellationTokenSource>();
            lock (SyncRoot)
            {
                foreach (KeyValuePair<string, CancellationTokenSource> kv in Cancellers)
                {
                    active.Add(kv.Value);
                }
            }
            for (int i = 0; i < active.Count; i++)
            {
                try { active[i].Cancel(); } catch { }
            }
        }

        private void SaveJobRecord(JobRecord job)
        {
            lock (SyncRoot)
            {
                if (!Jobs.ContainsKey(job.id))
                {
                    JobOrder.Add(job.id);
                }
                Jobs[job.id] = job;
            }
        }

        private void RaiseJobChanged(JobRecord job)
        {
            Action<JobRecord> handler = JobChanged;
            if (handler != null)
            {
                try { handler(job.Clone()); } catch { }
            }
        }

        private void RaiseJobOutput(string jobId, string stream, string text)
        {
            Action<string, string, string> handler = JobOutputAppended;
            if (handler != null)
            {
                try { handler(jobId, stream, text); } catch { }
            }
        }

        private void LoadHistory()
        {
            try
            {
                string path = StoragePaths.HistoryPath;
                if (!File.Exists(path))
                {
                    return;
                }
                string json = File.ReadAllText(path, new UTF8Encoding(false));
                List<JobRecord> loaded = JsonHelper.Deserialize<List<JobRecord>>(json);
                if (loaded == null)
                {
                    return;
                }
                lock (SyncRoot)
                {
                    for (int i = 0; i < loaded.Count; i++)
                    {
                        JobRecord rec = loaded[i];
                        if (rec == null || string.IsNullOrEmpty(rec.id)) continue;
                        if (rec.status == "running" || rec.status == "queued")
                        {
                            rec.status = "cancelled";
                            rec.errorMessage = "Session ended while job was running.";
                        }
                        if (!Jobs.ContainsKey(rec.id))
                        {
                            Jobs[rec.id] = rec;
                            JobOrder.Add(rec.id);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void PersistHistorySafe()
        {
            try
            {
                List<JobRecord> toSave = new List<JobRecord>();
                lock (SyncRoot)
                {
                    int start = Math.Max(0, JobOrder.Count - 100);
                    for (int i = start; i < JobOrder.Count; i++)
                    {
                        JobRecord orig;
                        if (!Jobs.TryGetValue(JobOrder[i], out orig)) continue;
                        JobRecord copy = orig.Clone();
                        copy.formattedOutput = Truncate(copy.formattedOutput, 200000);
                        copy.rawStdout = Truncate(copy.rawStdout, 100000);
                        copy.stderr = Truncate(copy.stderr, 100000);
                        toSave.Add(copy);
                    }
                }
                StoragePaths.EnsureDataDir();
                File.WriteAllText(StoragePaths.HistoryPath, JsonHelper.Serialize(toSave), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        public static string ExtractTopic(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return "";
            string snip = CliRunner.FirstLineSnippet(prompt, 95);
            return snip;
        }

        public static void AppendRecentStep(List<string> steps, string step)
        {
            if (steps == null || string.IsNullOrWhiteSpace(step)) return;
            string cleaned = CliRunner.TruncateOneLine(step, 120);
            if (steps.Count > 0 && string.Equals(steps[steps.Count - 1], cleaned, StringComparison.Ordinal))
            {
                return;
            }
            steps.Add(cleaned);
            if (steps.Count > 10)
            {
                steps.RemoveRange(0, steps.Count - 10);
            }
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max)
            {
                return s ?? "";
            }
            return s.Substring(0, max) + "\r\n...[truncated]";
        }
    }
}
