using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace AgentController
{
    public static class DesktopController
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        private const int SW_RESTORE = 9;
        private const int DWMWA_CLOAKED = 14;
        private const uint GA_ROOT = 2;

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;

        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_MENU = 0x12;
        private const ushort VK_RETURN = 0x0D;
        private const ushort VK_ESCAPE = 0x1B;
        private const ushort VK_A = 0x41;
        private const ushort VK_C = 0x43;
        private const ushort VK_N = 0x4E;
        private const ushort VK_V = 0x56;

        private static bool DpiAttempted = false;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
            [FieldOffset(0)]
            public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        private class WindowCandidate
        {
            public DesktopWindowInfo Info;
            public bool ExactProcessMatch;
            public bool IsMinimized;
            public long Area;
        }

        public static void EnsureDpiAwareness()
        {
            if (DpiAttempted)
            {
                return;
            }
            DpiAttempted = true;
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    return;
                }
            }
            catch
            {
            }
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }
        }

        private static bool IsWindowCloaked(IntPtr hWnd)
        {
            try
            {
                int cloaked = 0;
                int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int)));
                return hr == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        public static List<DesktopWindowInfo> ListWindows(AppConfig cfg)
        {
            List<WindowCandidate> candidates = ListWindowCandidates(cfg);
            List<DesktopWindowInfo> results = new List<DesktopWindowInfo>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                results.Add(candidates[i].Info);
            }
            return results;
        }

        private static List<WindowCandidate> ListWindowCandidates(AppConfig cfg)
        {
            List<WindowCandidate> results = new List<WindowCandidate>();
            int ownPid = Process.GetCurrentProcess().Id;
            string claudeFilter = cfg != null ? cfg.ClaudeWindowTitleFilter : "Claude";
            string codexFilter = cfg != null ? cfg.CodexWindowTitleFilter : "Codex|ChatGPT";

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                try
                {
                    if (!IsWindowVisible(hWnd))
                    {
                        return true;
                    }
                    if (IsWindowCloaked(hWnd))
                    {
                        return true;
                    }
                    int len = GetWindowTextLength(hWnd);
                    if (len <= 0)
                    {
                        return true;
                    }
                    StringBuilder sb = new StringBuilder(len + 2);
                    GetWindowText(hWnd, sb, sb.Capacity);
                    string title = sb.ToString().Trim();
                    if (string.IsNullOrEmpty(title))
                    {
                        return true;
                    }

                    bool isMinimized = IsIconic(hWnd);
                    RECT r;
                    long width = 0;
                    long height = 0;
                    if (GetWindowRect(hWnd, out r))
                    {
                        width = Math.Max(0, r.Right - r.Left);
                        height = Math.Max(0, r.Bottom - r.Top);
                    }
                    if (!isMinimized && (width < 120 || height < 80))
                    {
                        return true;
                    }

                    uint pid = 0;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if ((int)pid == ownPid)
                    {
                        return true;
                    }

                    string procName = "";
                    try
                    {
                        using (Process p = Process.GetProcessById((int)pid))
                        {
                            procName = p.ProcessName ?? "";
                        }
                    }
                    catch
                    {
                    }

                    bool exactMatch = false;
                    string matchedAgent = MatchAgent(procName, title, claudeFilter, codexFilter, out exactMatch);

                    DesktopWindowInfo info = new DesktopWindowInfo();
                    info.hwnd = hWnd.ToInt64();
                    info.processId = (int)pid;
                    info.processName = procName;
                    info.title = title;
                    info.matchedAgent = matchedAgent;

                    WindowCandidate wc = new WindowCandidate();
                    wc.Info = info;
                    wc.ExactProcessMatch = exactMatch;
                    wc.IsMinimized = isMinimized;
                    wc.Area = width * height;
                    results.Add(wc);
                }
                catch
                {
                }
                return true;
            }, IntPtr.Zero);

            results.Sort(delegate(WindowCandidate a, WindowCandidate b)
            {
                int aMatched = string.IsNullOrEmpty(a.Info.matchedAgent) ? 1 : 0;
                int bMatched = string.IsNullOrEmpty(b.Info.matchedAgent) ? 1 : 0;
                if (aMatched != bMatched)
                {
                    return aMatched.CompareTo(bMatched);
                }
                if (a.ExactProcessMatch != b.ExactProcessMatch)
                {
                    return a.ExactProcessMatch ? -1 : 1;
                }
                if (a.IsMinimized != b.IsMinimized)
                {
                    return a.IsMinimized ? 1 : -1;
                }
                if (a.Area != b.Area)
                {
                    return b.Area.CompareTo(a.Area);
                }
                return string.Compare(a.Info.title, b.Info.title, StringComparison.OrdinalIgnoreCase);
            });

            return results;
        }

        private static string MatchAgent(string procName, string title, string claudeFilter, string codexFilter, out bool exactProcessMatch)
        {
            exactProcessMatch = false;
            if (string.Equals(procName, "Claude", StringComparison.OrdinalIgnoreCase))
            {
                exactProcessMatch = true;
                return "claude";
            }
            if (string.Equals(procName, "Codex", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "ChatGPT", StringComparison.OrdinalIgnoreCase))
            {
                exactProcessMatch = true;
                return "codex";
            }
            if (MatchesFilterTokens(title, claudeFilter))
            {
                return "claude";
            }
            if (MatchesFilterTokens(title, codexFilter))
            {
                return "codex";
            }
            return "";
        }

        private static bool MatchesFilterTokens(string text, string filter)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(filter))
            {
                return false;
            }
            string[] tokens = filter.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i].Trim();
                if (t.Length > 0 && text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public static DesktopWindowInfo ResolveTargetWindow(string target, long hwnd, AppConfig cfg)
        {
            List<WindowCandidate> candidates = ListWindowCandidates(cfg);
            if (hwnd > 0)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Info.hwnd == hwnd)
                    {
                        return candidates[i].Info;
                    }
                }
                DesktopWindowInfo direct = new DesktopWindowInfo();
                direct.hwnd = hwnd;
                direct.title = string.Format("HWND {0}", hwnd);
                return direct;
            }

            string normalized = (target ?? "").Trim().ToLowerInvariant();
            if (normalized == "chatgpt")
            {
                normalized = "codex";
            }

            // Already sorted: matchedAgent -> exactProcessMatch -> non-minimized -> largest area
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Info.matchedAgent == normalized)
                {
                    return candidates[i].Info;
                }
            }
            return null;
        }

        public static bool IsWindowForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                return false;
            }
            if (fg == hwnd)
            {
                return true;
            }
            IntPtr root = GetAncestor(fg, GA_ROOT);
            if (root == hwnd)
            {
                return true;
            }
            uint targetPid = 0;
            uint fgPid = 0;
            GetWindowThreadProcessId(hwnd, out targetPid);
            GetWindowThreadProcessId(fg, out fgPid);
            return targetPid != 0 && targetPid == fgPid;
        }

        public static bool FocusWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
                Thread.Sleep(180);
            }

            TrySetForegroundWithAttach(hwnd);
            Thread.Sleep(120);
            if (IsWindowForeground(hwnd))
            {
                return true;
            }

            // Unlock Windows foreground restriction with a harmless Alt tap, then retry
            int lastErr;
            SendSingleKey(VK_MENU, out lastErr);
            Thread.Sleep(40);
            TrySetForegroundWithAttach(hwnd);
            Thread.Sleep(150);
            return IsWindowForeground(hwnd);
        }

        private static void TrySetForegroundWithAttach(IntPtr hwnd)
        {
            IntPtr foreground = GetForegroundWindow();
            uint targetPid;
            uint targetThread = GetWindowThreadProcessId(hwnd, out targetPid);
            uint currentThread = GetCurrentThreadId();
            uint fgPid;
            uint fgThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out fgPid) : 0;

            bool attachedTarget = false;
            bool attachedFg = false;
            try
            {
                if (targetThread != 0 && targetThread != currentThread)
                {
                    attachedTarget = AttachThreadInput(currentThread, targetThread, true);
                }
                if (fgThread != 0 && fgThread != currentThread && fgThread != targetThread)
                {
                    attachedFg = AttachThreadInput(currentThread, fgThread, true);
                }
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedFg)
                {
                    AttachThreadInput(currentThread, fgThread, false);
                }
                if (attachedTarget)
                {
                    AttachThreadInput(currentThread, targetThread, false);
                }
            }
        }

        private static void WaitForModifiersReleased(int maxWaitMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxWaitMs)
            {
                bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                if (!ctrlDown && !shiftDown && !altDown)
                {
                    return;
                }
                Thread.Sleep(25);
            }
        }

        public static DesktopActionResult LaunchApp(string target, AppConfig cfg)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = target ?? "";
            string launchTarget = EnvironmentDetector.DetectDesktopLaunchTarget(target, cfg);
            if (string.IsNullOrWhiteSpace(launchTarget))
            {
                result.ok = false;
                result.error = string.Format("No launch target configured or detected for '{0}'. Set it in Settings.", target);
                return result;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = launchTarget;
                psi.UseShellExecute = true;
                Process.Start(psi);
                result.ok = true;
                result.message = "Launched: " + launchTarget;
            }
            catch (Exception ex)
            {
                result.ok = false;
                result.error = string.Format("Failed to launch '{0}': {1}", launchTarget, ex.Message);
            }
            return result;
        }

        public static DesktopActionResult FocusTarget(string target, long hwnd, AppConfig cfg)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = target ?? "";
            DesktopWindowInfo win = ResolveTargetWindow(target, hwnd, cfg);
            if (win == null)
            {
                result.ok = false;
                result.error = string.Format("No open window found for '{0}'. Click Launch or open the app first.", target);
                return result;
            }
            result.hwnd = win.hwnd;
            result.windowTitle = win.title;
            result.processName = win.processName;
            bool focused = FocusWindow(new IntPtr(win.hwnd));
            result.ok = true;
            result.message = focused
                ? string.Format("Focused '{0}'.", win.title)
                : string.Format("Activated '{0}' (foreground lock may limit focus).", win.title);
            return result;
        }

        public static DesktopActionResult SendPrompt(DesktopActionRequest req, AppConfig cfg)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = req != null ? (req.target ?? "") : "";
            StringBuilder trace = new StringBuilder();
            trace.AppendLine("[Desktop Send Trace]");

            if (req == null || string.IsNullOrEmpty(req.prompt))
            {
                result.ok = false;
                result.error = "Prompt cannot be empty.";
                trace.AppendLine("Error: Prompt is empty.");
                result.text = trace.ToString();
                return result;
            }

            DesktopWindowInfo win = ResolveTargetWindow(req.target, req.hwnd, cfg);
            if (win == null)
            {
                result.ok = false;
                result.error = string.Format("No open window found for '{0}'. Click Launch or open the desktop app first.", req.target);
                trace.AppendLine("Window: NOT FOUND for target=" + req.target);
                result.text = trace.ToString();
                return result;
            }

            IntPtr hwnd = new IntPtr(win.hwnd);
            result.hwnd = win.hwnd;
            result.windowTitle = win.title;
            result.processName = win.processName;
            trace.AppendLine(string.Format("Window: \"{0}\" (Proc={1}, PID={2}, HWND={3})", win.title, win.processName, win.processId, win.hwnd));

            WaitForModifiersReleased(500);

            int delay = req.focusDelayMs;
            if (delay < 50) delay = 50;
            if (delay > 3000) delay = 3000;

            bool focused = FocusWindow(hwnd);
            trace.AppendLine("Foreground verified: " + (focused ? "yes" : "no"));
            Thread.Sleep(delay);

            if (req.newChat)
            {
                int newChatErr;
                bool newChatOk = SendKeyCombo(VK_CONTROL, VK_N, out newChatErr);
                trace.AppendLine(string.Format("New chat (Ctrl+N): {0}{1}", newChatOk ? "ok" : "FAILED", newChatOk ? "" : " (Win32 err=" + newChatErr + ")"));
                Thread.Sleep(350);
            }

            string matchDetail;
            bool matched = TryFocusComposerElement(hwnd, IsWindowForeground(hwnd), out matchDetail);
            result.composerMatched = matched;
            trace.AppendLine("Composer: " + matchDetail);

            // Re-verify foreground after clicking/focusing composer
            bool fgBeforePaste = IsWindowForeground(hwnd);
            trace.AppendLine("Foreground before input: " + (fgBeforePaste ? "yes" : "no"));

            bool hadPreviousText = false;
            string previousClipboard = "";
            TryGetClipboardText(out previousClipboard, out hadPreviousText);

            string clipError = SetClipboardTextSafe(req.prompt, 8, 40);
            bool inputOk = false;
            int sendErr = 0;

            if (string.IsNullOrEmpty(clipError))
            {
                Thread.Sleep(70);
                inputOk = SendKeyCombo(VK_CONTROL, VK_V, out sendErr);
                trace.AppendLine(string.Format("Paste (Ctrl+V): {0}{1}", inputOk ? "ok" : "FAILED", inputOk ? "" : " (Win32 err=" + sendErr + ")"));
            }
            else
            {
                trace.AppendLine("Clipboard failed after retries (" + clipError + "); trying KEYEVENTF_UNICODE fallback...");
                inputOk = SendUnicodeText(req.prompt, out sendErr);
                trace.AppendLine(string.Format("Unicode typing fallback: {0}{1}", inputOk ? "ok" : "FAILED", inputOk ? "" : " (Win32 err=" + sendErr + ")"));
            }

            if (!inputOk)
            {
                result.ok = false;
                if (sendErr == 5)
                {
                    result.error = "SendInput blocked (Access Denied / UIPI). If the target desktop app runs as Administrator, run Agent Controller as Administrator too.";
                }
                else
                {
                    result.error = string.Format("SendInput returned 0 (Win32 error {0}). Target window may be elevated (UIPI) or input was blocked.", sendErr);
                }
                trace.AppendLine("Result: FAILED — " + result.error);
                result.text = trace.ToString();
                if (string.IsNullOrEmpty(clipError) && hadPreviousText)
                {
                    SetClipboardTextSafe(previousClipboard, 3, 40);
                }
                return result;
            }

            Thread.Sleep(250);

            if (req.submit)
            {
                int submitErr;
                bool submittedOk = SendSingleKey(VK_RETURN, out submitErr);
                result.submitted = submittedOk;
                trace.AppendLine(string.Format("Submit (Enter): {0}{1}", submittedOk ? "ok" : "FAILED", submittedOk ? "" : " (Win32 err=" + submitErr + ")"));
                if (!submittedOk)
                {
                    result.ok = false;
                    result.error = string.Format("Pasted prompt but Enter key failed (Win32 error {0}).", submitErr);
                    result.text = trace.ToString();
                    return result;
                }
            }
            else
            {
                trace.AppendLine("Submit (Enter): skipped (no-submit)");
            }

            if (string.IsNullOrEmpty(clipError) && hadPreviousText)
            {
                Thread.Sleep(600);
                SetClipboardTextSafe(previousClipboard, 4, 40);
                trace.AppendLine("Clipboard restored: yes");
            }

            result.ok = true;
            result.message = string.Format(
                "Sent prompt to '{0}' (UIA composer: {1}, submitted: {2}).",
                win.title,
                matched ? "yes" : "fallback",
                result.submitted ? "yes" : "no");
            trace.AppendLine("Result: OK — " + result.message);
            result.text = trace.ToString();
            return result;
        }

        private static bool TryFocusComposerElement(IntPtr hwnd, bool isForeground, out string detail)
        {
            detail = "none";
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null)
                {
                    detail = "AutomationElement.FromHandle returned null";
                    return false;
                }

                RECT winRect;
                GetWindowRect(hwnd, out winRect);
                double winWidth = Math.Max(1.0, winRect.Right - winRect.Left);
                double winHeight = Math.Max(1.0, winRect.Bottom - winRect.Top);

                AutomationElement best = null;
                string bestSummary = "";
                int totalScanned = 0;
                int passUsed = 0;

                for (int pass = 1; pass <= 2; pass++)
                {
                    int scanned;
                    string summary;
                    best = FindBestComposerInTree(root, winRect, winWidth, winHeight, out scanned, out summary);
                    totalScanned += scanned;
                    passUsed = pass;
                    bestSummary = summary;
                    if (best != null)
                    {
                        break;
                    }
                    if (pass == 1)
                    {
                        // Wake Chromium/Electron lazy accessibility tree and retry once
                        Thread.Sleep(300);
                    }
                }

                if (best != null)
                {
                    bool setFocusOk = false;
                    try
                    {
                        best.SetFocus();
                        setFocusOk = true;
                    }
                    catch
                    {
                    }

                    bool clicked = false;
                    int clickX = 0;
                    int clickY = 0;
                    try
                    {
                        System.Windows.Rect r = best.Current.BoundingRectangle;
                        if (!r.IsEmpty && r.Width > 10 && r.Height > 10 && isForeground)
                        {
                            // Click left-middle text area to avoid right-side Attach/Model/Send buttons
                            clickX = (int)(r.Left + Math.Min(r.Width * 0.35, 120.0));
                            clickY = (int)(r.Top + Math.Min(r.Height * 0.45, 32.0));
                            if (clickX > winRect.Left && clickX < winRect.Right &&
                                clickY > winRect.Top && clickY < winRect.Bottom)
                            {
                                SetCursorPos(clickX, clickY);
                                Thread.Sleep(45);
                                int clickErr;
                                clicked = SendLeftClick(out clickErr);
                                Thread.Sleep(80);
                            }
                        }
                    }
                    catch
                    {
                    }

                    detail = string.Format(
                        "MATCHED {0} (pass={1}, scanned={2}, SetFocus={3}, click={4})",
                        bestSummary,
                        passUsed,
                        totalScanned,
                        setFocusOk ? "ok" : "skip",
                        clicked ? string.Format("{0},{1}", clickX, clickY) : "skip");
                    return true;
                }

                // Fallback: click lower-center of the main pane when UIA finds 0 composer candidates
                if (isForeground)
                {
                    int fx = winRect.Left + (int)(winWidth * 0.58);
                    int fy = winRect.Bottom - (int)Math.Min(110.0, winHeight * 0.12);
                    if (fx > winRect.Left && fx < winRect.Right && fy > winRect.Top && fy < winRect.Bottom)
                    {
                        SetCursorPos(fx, fy);
                        Thread.Sleep(45);
                        int err;
                        bool ok = SendLeftClick(out err);
                        Thread.Sleep(120);
                        detail = string.Format("Fallback click (lower-center {0},{1}, ok={2}, scanned={3}, passes={4})", fx, fy, ok ? "yes" : "no", totalScanned, passUsed);
                        return false;
                    }
                }

                detail = string.Format("No composer found and fallback skipped (foreground={0}, scanned={1})", isForeground ? "yes" : "no", totalScanned);
            }
            catch (Exception ex)
            {
                detail = "UIA error: " + ex.Message;
            }
            return false;
        }

        private static AutomationElement FindBestComposerInTree(
            AutomationElement root,
            RECT winRect,
            double winWidth,
            double winHeight,
            out int visited,
            out string bestSummary)
        {
            visited = 0;
            bestSummary = "";

            string[] positiveKeywords = new string[]
            {
                "message", "ask", "prompt", "reply", "write", "type",
                "chat", "anything", "how can i help", "composer", "input", "send a message"
            };
            string[] negativeKeywords = new string[] { "search", "filter", "find" };

            Queue<AutomationElement> queue = new Queue<AutomationElement>();
            queue.Enqueue(root);
            TreeWalker walker = TreeWalker.ControlViewWalker;
            Stopwatch sw = Stopwatch.StartNew();

            AutomationElement best = null;
            int bestScore = int.MinValue;

            while (queue.Count > 0 && visited < 3500 && sw.ElapsedMilliseconds < 2500)
            {
                AutomationElement el = queue.Dequeue();
                visited++;

                try
                {
                    ControlType ct = el.Current.ControlType;
                    if (ct == ControlType.Edit || ct == ControlType.Document)
                    {
                        bool isEnabled = el.Current.IsEnabled;
                        bool isOffscreen = el.Current.IsOffscreen;
                        System.Windows.Rect rect = el.Current.BoundingRectangle;

                        if (isEnabled && !isOffscreen && !rect.IsEmpty &&
                            rect.Width >= 50 && rect.Height >= 16 && rect.Height <= winHeight * 0.55)
                        {
                            double centerX = rect.Left + rect.Width * 0.5;
                            double centerY = rect.Top + rect.Height * 0.5;
                            bool centerInside = centerX >= winRect.Left && centerX <= winRect.Right &&
                                                centerY >= winRect.Top && centerY <= winRect.Bottom;

                            bool isFullPageDoc = (ct == ControlType.Document && rect.Height > winHeight * 0.50);

                            bool isReadOnly = false;
                            bool hasWritableValuePattern = false;
                            object vpObj;
                            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                            {
                                ValuePattern vp = vpObj as ValuePattern;
                                if (vp != null)
                                {
                                    isReadOnly = vp.Current.IsReadOnly;
                                    hasWritableValuePattern = !isReadOnly;
                                }
                            }

                            if (centerInside && !isFullPageDoc && !isReadOnly)
                            {
                                int score = ct == ControlType.Edit ? 45 : 10;
                                string name = (el.Current.Name ?? "").ToLowerInvariant();
                                string helpText = "";
                                try { helpText = (el.Current.HelpText ?? "").ToLowerInvariant(); } catch { }
                                string combinedText = name + " " + helpText;

                                for (int k = 0; k < positiveKeywords.Length; k++)
                                {
                                    if (combinedText.Contains(positiveKeywords[k]))
                                    {
                                        score += 45;
                                        break;
                                    }
                                }

                                for (int k = 0; k < negativeKeywords.Length; k++)
                                {
                                    if (combinedText.Contains(negativeKeywords[k]))
                                    {
                                        score -= 70;
                                        break;
                                    }
                                }

                                // Sidebar penalty for narrow left-edge inputs
                                if (rect.Width < winWidth * 0.32 && (rect.Left - winRect.Left) < winWidth * 0.22)
                                {
                                    score -= 35;
                                }

                                double relY = (centerY - winRect.Top) / winHeight;
                                if (relY >= 0.45)
                                {
                                    score += (int)(relY * 50.0);
                                }

                                if (rect.Width >= winWidth * 0.30)
                                {
                                    score += 25;
                                }

                                if (hasWritableValuePattern)
                                {
                                    score += 20;
                                }

                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    best = el;
                                    string typeLabel = ct == ControlType.Edit ? "Edit" : "Document";
                                    string safeName = (el.Current.Name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                                    if (safeName.Length > 40) safeName = safeName.Substring(0, 40) + "...";
                                    bestSummary = string.Format(
                                        "[{0}] Name=\"{1}\" Rect=[{2},{3} {4}x{5}] Score={6}",
                                        typeLabel, safeName, (int)rect.Left, (int)rect.Top, (int)rect.Width, (int)rect.Height, score);
                                }
                            }
                        }
                    }
                }
                catch
                {
                }

                try
                {
                    AutomationElement child = walker.GetFirstChild(el);
                    while (child != null && queue.Count < 4000)
                    {
                        queue.Enqueue(child);
                        child = walker.GetNextSibling(child);
                    }
                }
                catch
                {
                }
            }

            return best;
        }

        public static DesktopActionResult ReadVisibleText(string target, long hwnd, AppConfig cfg, int maxChars)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = target ?? "";

            DesktopWindowInfo win = ResolveTargetWindow(target, hwnd, cfg);
            if (win == null)
            {
                result.ok = false;
                result.error = string.Format("No open window found for '{0}'.", target);
                return result;
            }
            result.hwnd = win.hwnd;
            result.windowTitle = win.title;
            result.processName = win.processName;

            if (maxChars <= 0) maxChars = 20000;

            try
            {
                AutomationElement root = AutomationElement.FromHandle(new IntPtr(win.hwnd));
                if (root == null)
                {
                    result.ok = false;
                    result.error = "Unable to access UI Automation tree for window.";
                    return result;
                }

                Queue<AutomationElement> queue = new Queue<AutomationElement>();
                queue.Enqueue(root);
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                StringBuilder sb = new StringBuilder();
                TreeWalker walker = TreeWalker.RawViewWalker;
                Stopwatch sw = Stopwatch.StartNew();
                int visited = 0;

                while (queue.Count > 0 && visited < 2500 && sw.ElapsedMilliseconds < 3000 && sb.Length < maxChars)
                {
                    AutomationElement current = queue.Dequeue();
                    visited++;

                    try
                    {
                        ControlType ct = current.Current.ControlType;
                        if (ct == ControlType.Text || ct == ControlType.Document || ct == ControlType.Edit || ct == ControlType.ListItem)
                        {
                            string captured = "";
                            object patternObj;
                            if (ct == ControlType.Document && current.TryGetCurrentPattern(TextPattern.Pattern, out patternObj))
                            {
                                TextPattern tp = patternObj as TextPattern;
                                if (tp != null && tp.DocumentRange != null)
                                {
                                    captured = tp.DocumentRange.GetText(maxChars);
                                }
                            }
                            if (string.IsNullOrWhiteSpace(captured) && current.TryGetCurrentPattern(ValuePattern.Pattern, out patternObj))
                            {
                                ValuePattern vp = patternObj as ValuePattern;
                                if (vp != null)
                                {
                                    captured = vp.Current.Value;
                                }
                            }
                            if (string.IsNullOrWhiteSpace(captured))
                            {
                                captured = current.Current.Name;
                            }

                            if (!string.IsNullOrWhiteSpace(captured))
                            {
                                string cleaned = captured.Trim();
                                if (cleaned.Length > 0 && seen.Add(cleaned))
                                {
                                    if (sb.Length > 0) sb.AppendLine();
                                    sb.Append(cleaned);
                                }
                            }
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        AutomationElement child = walker.GetFirstChild(current);
                        while (child != null && queue.Count < 3000)
                        {
                            queue.Enqueue(child);
                            child = walker.GetNextSibling(child);
                        }
                    }
                    catch
                    {
                    }
                }

                string text = sb.ToString();
                if (text.Length > maxChars)
                {
                    text = text.Substring(0, maxChars) + "\r\n...[truncated]";
                }
                result.ok = true;
                result.text = text;
                result.message = string.Format("Read {0} chars ({1} UIA nodes scanned).", text.Length, visited);
            }
            catch (Exception ex)
            {
                result.ok = false;
                result.error = "Failed to read window text: " + ex.Message;
            }
            return result;
        }

        public static DesktopWindowActivity ProbeWindowActivity(DesktopWindowInfo win, AppConfig cfg)
        {
            DesktopWindowActivity act = new DesktopWindowActivity();
            if (win == null)
            {
                return act;
            }
            act.hwnd = win.hwnd;
            act.title = win.title ?? "";
            act.processName = win.processName ?? "";
            act.matchedAgent = win.matchedAgent ?? "";
            act.state = "Idle";

            string titleTrim = act.title.Trim();
            bool titleIsGeneric =
                string.Equals(titleTrim, "Claude", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(titleTrim, "Codex", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(titleTrim, "ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(titleTrim);

            if (!titleIsGeneric)
            {
                act.topic = CliRunner.TruncateOneLine(titleTrim, 95);
            }

            List<string> meaningfulLines = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string activeIndicator = "";

            try
            {
                AutomationElement root = AutomationElement.FromHandle(new IntPtr(win.hwnd));
                if (root == null)
                {
                    act.currentActivity = "Window open (UIA unavailable)";
                    return act;
                }

                Queue<AutomationElement> queue = new Queue<AutomationElement>();
                queue.Enqueue(root);
                TreeWalker walker = TreeWalker.ControlViewWalker;
                Stopwatch sw = Stopwatch.StartNew();
                int visited = 0;

                string[] activeKeywords = new string[]
                {
                    "thinking", "working", "searching", "running", "editing", "reading", "generating"
                };

                while (queue.Count > 0 && visited < 1200 && sw.ElapsedMilliseconds < 900)
                {
                    AutomationElement el = queue.Dequeue();
                    visited++;

                    try
                    {
                        ControlType ct = el.Current.ControlType;
                        bool isEnabled = el.Current.IsEnabled;
                        if (ct == ControlType.Button && isEnabled)
                        {
                            string bName = (el.Current.Name ?? "").Trim().ToLowerInvariant();
                            if ((bName.Contains("stop generating") || bName.Contains("stop response") ||
                                 bName == "stop" || bName.StartsWith("stop ") || bName == "cancel" ||
                                 bName.Contains("interrupt")) &&
                                !bName.Contains("stop sharing") && !bName.Contains("desktop"))
                            {
                                act.detectedGenerating = true;
                            }
                        }
                        else if (ct == ControlType.Text || ct == ControlType.ListItem || ct == ControlType.Document)
                        {
                            string text = "";
                            if (ct == ControlType.Document)
                            {
                                object tpObj;
                                if (el.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                                {
                                    TextPattern tp = tpObj as TextPattern;
                                    if (tp != null && tp.DocumentRange != null)
                                    {
                                        string docText = tp.DocumentRange.GetText(1500);
                                        if (!string.IsNullOrWhiteSpace(docText))
                                        {
                                            string[] docLines = docText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                                            for (int d = 0; d < docLines.Length; d++)
                                            {
                                                AddMeaningfulDesktopLine(docLines[d], meaningfulLines, seen, act.title);
                                            }
                                        }
                                    }
                                }
                            }
                            else
                            {
                                text = el.Current.Name ?? "";
                                if (!string.IsNullOrWhiteSpace(text))
                                {
                                    string lower = text.Trim().ToLowerInvariant();
                                    if (string.IsNullOrEmpty(activeIndicator))
                                    {
                                        for (int k = 0; k < activeKeywords.Length; k++)
                                        {
                                            string kw = activeKeywords[k];
                                            if (lower == kw || lower.StartsWith(kw + ".") || lower.StartsWith(kw + " ") || lower.StartsWith(kw + ":") || lower.StartsWith(kw + "\u2026"))
                                            {
                                                if (text.Trim().Length <= 65)
                                                {
                                                    activeIndicator = CliRunner.TruncateOneLine(text.Trim(), 65);
                                                }
                                                break;
                                            }
                                        }
                                    }
                                    AddMeaningfulDesktopLine(text, meaningfulLines, seen, act.title);
                                }
                            }
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        AutomationElement child = walker.GetFirstChild(el);
                        while (child != null && queue.Count < 1500)
                        {
                            queue.Enqueue(child);
                            child = walker.GetNextSibling(child);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            if (string.IsNullOrEmpty(act.topic))
            {
                if (meaningfulLines.Count > 0)
                {
                    act.topic = CliRunner.TruncateOneLine(meaningfulLines[0], 95);
                }
                else
                {
                    act.topic = act.title;
                }
            }

            if (act.detectedGenerating)
            {
                act.state = "Working";
                act.currentActivity = string.IsNullOrEmpty(activeIndicator)
                    ? "Generating..."
                    : ("Generating — " + activeIndicator);
            }
            else if (!string.IsNullOrEmpty(activeIndicator))
            {
                act.state = "Idle";
                act.currentActivity = activeIndicator;
            }
            else if (meaningfulLines.Count > 0)
            {
                act.state = "Idle";
                act.currentActivity = "Latest: " + CliRunner.TruncateOneLine(meaningfulLines[meaningfulLines.Count - 1], 85);
            }
            else
            {
                act.state = "Idle";
                act.currentActivity = "Window open (no readable UIA text)";
            }

            if (meaningfulLines.Count > 0)
            {
                int start = Math.Max(0, meaningfulLines.Count - 6);
                StringBuilder sb = new StringBuilder();
                for (int i = start; i < meaningfulLines.Count; i++)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(meaningfulLines[i]);
                }
                string snip = sb.ToString();
                if (snip.Length > 1200) snip = snip.Substring(snip.Length - 1200);
                act.latestSnippet = snip;
            }

            return act;
        }

        private static void AddMeaningfulDesktopLine(string raw, List<string> target, HashSet<string> seen, string windowTitle)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string cleaned = CliRunner.TruncateOneLine(raw, 220);
            if (cleaned.Length < 3) return;

            string lower = cleaned.ToLowerInvariant();
            if (lower == "claude" || lower == "codex" || lower == "chatgpt" ||
                lower == "new chat" || lower == "search" || lower == "send" || lower == "attach" ||
                lower == "copy" || lower == "edit" || lower == "retry" || lower == "share" ||
                lower.Contains("claude can make mistakes") ||
                lower.Contains("chatgpt can make mistakes") ||
                lower.Contains("message claude") ||
                lower.Contains("ask anything") ||
                lower.Contains("reply to claude") ||
                lower == (windowTitle ?? "").Trim().ToLowerInvariant())
            {
                return;
            }

            if (seen.Add(cleaned))
            {
                target.Add(cleaned);
                if (target.Count > 40)
                {
                    target.RemoveAt(0);
                }
            }
        }

        public static DesktopActionResult InspectControls(string target, long hwnd, AppConfig cfg)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = target ?? "";

            DesktopWindowInfo win = ResolveTargetWindow(target, hwnd, cfg);
            if (win == null)
            {
                result.ok = false;
                result.error = string.Format("No open window found for '{0}'.", target);
                return result;
            }
            result.hwnd = win.hwnd;
            result.windowTitle = win.title;
            result.processName = win.processName;

            try
            {
                AutomationElement root = AutomationElement.FromHandle(new IntPtr(win.hwnd));
                if (root == null)
                {
                    result.ok = false;
                    result.error = "Unable to access UI Automation tree.";
                    return result;
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine(string.Format("Window: {0} ({1}, HWND {2})", win.title, win.processName, win.hwnd));
                sb.AppendLine("--- Controls (up to 40) ---");

                Queue<AutomationElement> queue = new Queue<AutomationElement>();
                queue.Enqueue(root);
                TreeWalker walker = TreeWalker.RawViewWalker;
                Stopwatch sw = Stopwatch.StartNew();
                int visited = 0;
                int shown = 0;

                while (queue.Count > 0 && visited < 2000 && shown < 40 && sw.ElapsedMilliseconds < 2500)
                {
                    AutomationElement el = queue.Dequeue();
                    visited++;
                    try
                    {
                        ControlType ct = el.Current.ControlType;
                        bool interesting = (ct == ControlType.Edit || ct == ControlType.Document || ct == ControlType.Button || ct == ControlType.ComboBox)
                            && el.Current.IsEnabled;
                        if (interesting)
                        {
                            string name = (el.Current.Name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                            if (name.Length > 60) name = name.Substring(0, 60) + "...";
                            string aid = el.Current.AutomationId ?? "";
                            System.Windows.Rect r = el.Current.BoundingRectangle;
                            string rectText = r.IsEmpty ? "empty" : string.Format("{0},{1} {2}x{3}", (int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height);
                            string typeName = ct != null ? ct.ProgrammaticName.Replace("ControlType.", "") : "Unknown";
                            sb.AppendLine(string.Format("{0,2}. [{1}] Name=\"{2}\" AutoId=\"{3}\" Rect=[{4}]", shown + 1, typeName, name, aid, rectText));
                            shown++;
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        AutomationElement child = walker.GetFirstChild(el);
                        while (child != null && queue.Count < 2500)
                        {
                            queue.Enqueue(child);
                            child = walker.GetNextSibling(child);
                        }
                    }
                    catch
                    {
                    }
                }

                result.ok = true;
                result.text = sb.ToString();
                result.message = string.Format("Inspected {0} controls ({1} nodes scanned).", shown, visited);
            }
            catch (Exception ex)
            {
                result.ok = false;
                result.error = "Failed to inspect controls: " + ex.Message;
            }
            return result;
        }

        public static DesktopActionResult SendHotkeyAction(DesktopActionRequest req, AppConfig cfg)
        {
            DesktopActionResult result = new DesktopActionResult();
            result.target = req != null ? (req.target ?? "") : "";
            string action = req != null ? (req.hotkeyAction ?? "").Trim().ToLowerInvariant() : "";

            DesktopWindowInfo win = ResolveTargetWindow(req != null ? req.target : "", req != null ? req.hwnd : 0, cfg);
            if (win == null)
            {
                result.ok = false;
                result.error = string.Format("No open window found for '{0}'.", req != null ? req.target : "");
                return result;
            }

            result.hwnd = win.hwnd;
            result.windowTitle = win.title;
            result.processName = win.processName;

            WaitForModifiersReleased(500);
            FocusWindow(new IntPtr(win.hwnd));
            Thread.Sleep(250);

            int err;
            if (action == "new_chat")
            {
                bool ok = SendKeyCombo(VK_CONTROL, VK_N, out err);
                result.ok = ok;
                if (ok) result.message = "Sent Ctrl+N (New Chat) to " + win.title;
                else result.error = string.Format("Failed to send Ctrl+N (Win32 error {0}).", err);
            }
            else if (action == "stop")
            {
                bool ok = SendSingleKey(VK_ESCAPE, out err);
                result.ok = ok;
                if (ok) result.message = "Sent Esc (Stop) to " + win.title;
                else result.error = string.Format("Failed to send Esc (Win32 error {0}).", err);
            }
            else if (action == "copy_all")
            {
                bool okA = SendKeyCombo(VK_CONTROL, VK_A, out err);
                Thread.Sleep(120);
                bool okC = okA && SendKeyCombo(VK_CONTROL, VK_C, out err);
                Thread.Sleep(200);
                string copied;
                bool hasText;
                TryGetClipboardText(out copied, out hasText);
                result.ok = okC;
                result.text = hasText ? copied : "";
                if (okC) result.message = string.Format("Copied {0} chars from {1}.", result.text.Length, win.title);
                else result.error = string.Format("Failed to send Ctrl+A/Ctrl+C (Win32 error {0}).", err);
            }
            else
            {
                result.ok = false;
                result.error = string.Format("Unknown hotkey action '{0}'. Use new_chat, stop, or copy_all.", action);
            }

            return result;
        }

        private static bool SendKeyCombo(ushort modifierVk, ushort keyVk, out int lastError)
        {
            lastError = 0;
            INPUT[] step = new INPUT[1];
            int sz = Marshal.SizeOf(typeof(INPUT));

            step[0] = CreateKeyInput(modifierVk, false);
            if (SendInput(1, step, sz) == 0) { lastError = Marshal.GetLastWin32Error(); return false; }
            Thread.Sleep(35);

            step[0] = CreateKeyInput(keyVk, false);
            if (SendInput(1, step, sz) == 0)
            {
                lastError = Marshal.GetLastWin32Error();
                step[0] = CreateKeyInput(modifierVk, true);
                SendInput(1, step, sz);
                return false;
            }
            Thread.Sleep(35);

            step[0] = CreateKeyInput(keyVk, true);
            if (SendInput(1, step, sz) == 0)
            {
                lastError = Marshal.GetLastWin32Error();
                step[0] = CreateKeyInput(modifierVk, true);
                SendInput(1, step, sz);
                return false;
            }
            Thread.Sleep(35);

            step[0] = CreateKeyInput(modifierVk, true);
            if (SendInput(1, step, sz) == 0) { lastError = Marshal.GetLastWin32Error(); return false; }
            return true;
        }

        private static bool SendSingleKey(ushort vk, out int lastError)
        {
            lastError = 0;
            INPUT[] step = new INPUT[1];
            int sz = Marshal.SizeOf(typeof(INPUT));

            step[0] = CreateKeyInput(vk, false);
            if (SendInput(1, step, sz) == 0) { lastError = Marshal.GetLastWin32Error(); return false; }
            Thread.Sleep(35);

            step[0] = CreateKeyInput(vk, true);
            if (SendInput(1, step, sz) == 0) { lastError = Marshal.GetLastWin32Error(); return false; }
            return true;
        }

        private static bool SendLeftClick(out int lastError)
        {
            lastError = 0;
            int sz = Marshal.SizeOf(typeof(INPUT));
            INPUT[] inputs = new INPUT[2];
            inputs[0] = new INPUT();
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
            inputs[1] = new INPUT();
            inputs[1].type = INPUT_MOUSE;
            inputs[1].U.mi.dwFlags = MOUSEEVENTF_LEFTUP;
            uint sent = SendInput((uint)inputs.Length, inputs, sz);
            if (sent == 0)
            {
                lastError = Marshal.GetLastWin32Error();
                return false;
            }
            return true;
        }

        private static bool SendUnicodeText(string text, out int lastError)
        {
            lastError = 0;
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }
            int sz = Marshal.SizeOf(typeof(INPUT));
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r')
                {
                    continue;
                }
                if (ch == '\n')
                {
                    if (!SendKeyCombo(VK_SHIFT, VK_RETURN, out lastError))
                    {
                        return false;
                    }
                    continue;
                }
                INPUT[] pair = new INPUT[2];
                pair[0] = new INPUT();
                pair[0].type = INPUT_KEYBOARD;
                pair[0].U.ki.wVk = 0;
                pair[0].U.ki.wScan = ch;
                pair[0].U.ki.dwFlags = KEYEVENTF_UNICODE;

                pair[1] = new INPUT();
                pair[1].type = INPUT_KEYBOARD;
                pair[1].U.ki.wVk = 0;
                pair[1].U.ki.wScan = ch;
                pair[1].U.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;

                if (SendInput(2, pair, sz) == 0)
                {
                    lastError = Marshal.GetLastWin32Error();
                    return false;
                }
                Thread.Sleep(5);
            }
            return true;
        }

        private static INPUT CreateKeyInput(ushort vk, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.U.ki.wVk = vk;
            inp.U.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            inp.U.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
            return inp;
        }

        private static void TryGetClipboardText(out string text, out bool hasText)
        {
            string captured = "";
            bool found = false;
            RunOnStaThread(delegate()
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        captured = Clipboard.GetText();
                        found = true;
                    }
                }
                catch
                {
                }
            });
            text = captured;
            hasText = found;
        }

        private static string SetClipboardTextSafe(string text, int retries, int delayMs)
        {
            if (retries < 1) retries = 1;
            string lastErr = "";
            for (int attempt = 1; attempt <= retries; attempt++)
            {
                string err = "";
                RunOnStaThread(delegate()
                {
                    try
                    {
                        Clipboard.SetDataObject(text ?? "", true);
                    }
                    catch (Exception ex)
                    {
                        err = ex.Message;
                    }
                });
                if (string.IsNullOrEmpty(err))
                {
                    return "";
                }
                lastErr = err;
                if (attempt < retries)
                {
                    Thread.Sleep(delayMs);
                }
            }
            return lastErr;
        }

        private static void RunOnStaThread(ThreadStart action)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                action();
                return;
            }
            Exception capturedEx = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    capturedEx = ex;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(2000);
            if (capturedEx != null)
            {
                throw capturedEx;
            }
        }
    }
}
