using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace AgentController
{
    public static class GuiProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            DesktopController.EnsureDpiAwareness();

            bool selfTestUi = false;
            bool headlessApi = false;
            int portOverride = 0;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--self-test-ui", StringComparison.OrdinalIgnoreCase))
                    {
                        selfTestUi = true;
                    }
                    else if (string.Equals(a, "--headless-api", StringComparison.OrdinalIgnoreCase))
                    {
                        headlessApi = true;
                    }
                    else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        int p;
                        if (int.TryParse(args[i + 1], out p))
                        {
                            portOverride = p;
                        }
                        i++;
                    }
                }
            }

            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                WriteCrashLog("AppDomain.UnhandledException", ex != null ? ex : new Exception(Convert.ToString(e.ExceptionObject)));
            };

            AppConfig config = AppConfig.Load();
            JobManager jobs = new JobManager(config);
            LocalApiServer api = new LocalApiServer(config, jobs, portOverride);

            if (headlessApi)
            {
                return RunHeadlessApi(api, jobs);
            }

            if (selfTestUi)
            {
                return RunSelfTestUi(config, jobs, api);
            }

            try
            {
                Application app = new Application();
                app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                {
                    string logPath = WriteCrashLog("DispatcherUnhandledException", e.Exception);
                    MessageBox.Show(
                        "Agent Controller encountered an unexpected error:\n\n" + e.Exception.Message + "\n\nDetails written to:\n" + logPath,
                        "Agent Controller Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    e.Handled = true;
                };

                if (config.ApiEnabled)
                {
                    api.Start();
                }

                Window window = LoadMainWindow();
                MainWindowController controller = new MainWindowController(window, config, jobs, api);

                app.Exit += delegate
                {
                    controller.DetachEvents();
                    api.Stop();
                    jobs.StopAllRunning();
                };

                app.Run(window);
                return 0;
            }
            catch (Exception ex)
            {
                string logPath = WriteCrashLog("Startup", ex);
                MessageBox.Show(
                    "Agent Controller failed to start:\n\n" + ex.Message + "\n\nDetails written to:\n" + logPath,
                    "Agent Controller Startup Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return 1;
            }
        }

        private static string WriteCrashLog(string context, Exception ex)
        {
            string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log");
            try
            {
                string entry = string.Format(
                    "[{0}] {1}\r\n{2}\r\n----------------------------------------\r\n",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    context,
                    ex != null ? ex.ToString() : "(null exception)");
                File.AppendAllText(logPath, entry, new UTF8Encoding(false));
            }
            catch
            {
            }
            return logPath;
        }

        private static int RunHeadlessApi(LocalApiServer api, JobManager jobs)
        {
            if (!api.Start())
            {
                Console.Error.WriteLine("API_START_FAILED: " + api.LastError);
                return 2;
            }
            ManualResetEvent done = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                done.Set();
            };
            Console.WriteLine("API_READY " + api.BaseUrl);
            done.WaitOne();
            api.Stop();
            jobs.StopAllRunning();
            return 0;
        }

        private static int RunSelfTestUi(AppConfig config, JobManager jobs, LocalApiServer api)
        {
            try
            {
                if (Application.Current == null)
                {
                    new Application();
                }
                Window window = LoadMainWindow();
                MainWindowController controller = new MainWindowController(window, config, jobs, api);
                TabControl tabs = window.FindName("MainTabs") as TabControl;
                if (tabs != null)
                {
                    for (int i = 0; i < tabs.Items.Count; i++)
                    {
                        tabs.SelectedIndex = i;
                    }
                    tabs.SelectedIndex = 0;
                }
                TextBox examples = window.FindName("ApiUsageExamplesBox") as TextBox;
                TextBlock mask = window.FindName("SettingsApiTokenMask") as TextBlock;
                if (mask == null || mask.Text != "••••••••" || examples == null ||
                    !examples.Text.Contains("X-AgentController-Token: <your-api-token>") ||
                    examples.Text.Contains(AppConfig.EnsureApiToken()))
                {
                    throw new InvalidOperationException("API token masking check failed.");
                }
                controller.RefreshStatus();
                controller.DetachEvents();
                window.Close();
                Console.WriteLine("UI_SELF_TEST_OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("UI_SELF_TEST_FAILED: " + ex.ToString());
                return 1;
            }
        }

        public static Window LoadMainWindow()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream("AgentController.MainWindow.xaml"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("Embedded resource 'AgentController.MainWindow.xaml' was not found.");
                }
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string xaml = reader.ReadToEnd();
                    Window win = XamlReader.Parse(xaml) as Window;
                    if (win == null)
                    {
                        throw new InvalidOperationException("Parsed MainWindow.xaml did not yield a Window.");
                    }
                    return win;
                }
            }
        }
    }
}
