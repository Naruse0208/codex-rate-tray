using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CodexRateTray
{
    internal static class Program
    {
        private const string MutexName = "Local\\CodexRateTray.SingleInstance";

        [STAThread]
        private static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext());
                GC.KeepAlive(mutex);
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private const string AppName = "CodexRateTray";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string SettingsKeyPath = @"Software\CodexRateTray";
        private const string NotificationsValueName = "NotifyOnTenPointDrop";
        private const int RefreshSeconds = 10;

        private readonly NotifyIcon _fiveHourTray;
        private readonly NotifyIcon _weeklyTray;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly string _exePath;
        private bool _refreshing;
        private bool _notificationsEnabled;
        private RateSnapshot _snapshot;
        private int? _fiveHourNotificationReferenceRemainingPercent;
        private int? _weeklyNotificationReferenceRemainingPercent;
        private Icon _fiveHourIcon;
        private Icon _weeklyIcon;
        private ContextMenuStrip _fiveHourMenu;
        private ContextMenuStrip _weeklyMenu;

        public TrayContext()
        {
            _exePath = Process.GetCurrentProcess().MainModule.FileName;
            _notificationsEnabled = LoadNotificationsEnabled();
            Log.Info("起動しました。");

            _fiveHourTray = new NotifyIcon();
            _fiveHourTray.Text = "Codex 5時間枠: 取得中";
            _fiveHourTray.MouseClick += OnTrayMouseClick;

            _weeklyTray = new NotifyIcon();
            _weeklyTray.Text = "Codex 週枠: 取得中";
            _weeklyTray.MouseClick += OnTrayMouseClick;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = RefreshSeconds * 1000;
            _timer.Tick += delegate { RefreshAsync(false); };
            _timer.Start();

            ApplyIcons(null);
            RebuildMenus();
            _fiveHourTray.Visible = true;
            _weeklyTray.Visible = true;
            RefreshAsync(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                _fiveHourTray.Visible = false;
                _weeklyTray.Visible = false;
                _fiveHourTray.Dispose();
                _weeklyTray.Dispose();
                if (_fiveHourMenu != null) _fiveHourMenu.Dispose();
                if (_weeklyMenu != null) _weeklyMenu.Dispose();
                if (_fiveHourIcon != null) _fiveHourIcon.Dispose();
                if (_weeklyIcon != null) _weeklyIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var tray = sender as NotifyIcon;
                if (tray != null && tray.ContextMenuStrip != null)
                {
                    tray.ContextMenuStrip.Show(Cursor.Position);
                }
            }
        }

        private async void RefreshAsync(bool firstRun)
        {
            if (_refreshing)
            {
                return;
            }

            _refreshing = true;
            if (!firstRun)
            {
                SetTooltips("更新中");
            }

            try
            {
                var snapshot = await Task.Run(() => CodexClient.ReadRateLimits());
                _snapshot = snapshot;
                Log.Info("更新成功: " + snapshot.ToLogText());
                ApplyIcons(snapshot);
                SetTooltips(null);
                RebuildMenus();
                MaybeWarn(snapshot);
            }
            catch (Exception ex)
            {
                Log.Error("更新失敗", ex);
                var message = ShortMessage(ex.Message, 90);
                if (_snapshot == null)
                {
                    ApplyIcons(null);
                    SetTooltips("取得失敗");
                }
                else
                {
                    _snapshot.Error = message;
                    SetTooltips("更新失敗");
                }
                RebuildMenus();

                // A failed refresh is deliberately silent.  The previous value
                // remains visible and the right-click menu and log show details.
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void MaybeWarn(RateSnapshot snapshot)
        {
            if (snapshot.FiveHourWindow == null)
            {
                _fiveHourNotificationReferenceRemainingPercent = null;
            }
            else
            {
                MaybeWarnWindow(
                    snapshot.FiveHourWindow,
                    ref _fiveHourNotificationReferenceRemainingPercent,
                    _fiveHourTray);
            }

            if (snapshot.WeeklyWindow == null)
            {
                _weeklyNotificationReferenceRemainingPercent = null;
            }
            else
            {
                MaybeWarnWindow(
                    snapshot.WeeklyWindow,
                    ref _weeklyNotificationReferenceRemainingPercent,
                    _weeklyTray);
            }
        }

        private void MaybeWarnWindow(RateWindow window, ref int? reference, NotifyIcon tray)
        {
            var remaining = window.RemainingPercent;
            if (!reference.HasValue || remaining > reference.Value || !_notificationsEnabled)
            {
                // While notifications are off, keep tracking the latest value
                // so turning them back on never reports an old decrease.
                reference = remaining;
                return;
            }

            if (remaining <= reference.Value - 10)
            {
                reference = remaining;
                Log.Info(window.Label + "の残量が10ポイント以上低下したため通知: " + remaining + "%");
                tray.ShowBalloonTip(
                    7000,
                    "Codex " + window.Label + "の残量が低下しました",
                    _snapshot.ToBalloonText(window),
                    ToolTipIcon.Warning);
            }
        }

        private void RebuildMenus()
        {
            // Do not make an open menu disappear during the 10-second refresh.
            // It will receive fresh values on the first refresh after closing.
            if ((_fiveHourMenu != null && _fiveHourMenu.Visible) ||
                (_weeklyMenu != null && _weeklyMenu.Visible))
            {
                return;
            }

            var oldFiveHourMenu = _fiveHourMenu;
            var oldWeeklyMenu = _weeklyMenu;
            _fiveHourMenu = BuildMenu();
            _weeklyMenu = BuildMenu();
            _fiveHourTray.ContextMenuStrip = _fiveHourMenu;
            _weeklyTray.ContextMenuStrip = _weeklyMenu;
            if (oldFiveHourMenu != null) oldFiveHourMenu.Dispose();
            if (oldWeeklyMenu != null) oldWeeklyMenu.Dispose();
        }

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();

            var title = new ToolStripMenuItem("Codex レート残量");
            title.Enabled = false;
            title.Font = new Font(title.Font, FontStyle.Bold);
            menu.Items.Add(title);

            if (_snapshot == null)
            {
                var loading = new ToolStripMenuItem(_refreshing ? "取得中…" : "未取得");
                loading.Enabled = false;
                menu.Items.Add(loading);
            }
            else
            {
                if (!string.IsNullOrEmpty(_snapshot.PlanType))
                {
                    var plan = new ToolStripMenuItem("プラン: " + _snapshot.PlanType);
                    plan.Enabled = false;
                    menu.Items.Add(plan);
                }

                AddWindowToMenu(menu, _snapshot.FiveHourWindow, "5時間枠");
                AddWindowToMenu(menu, _snapshot.WeeklyWindow, "週枠");
                if (_snapshot.FiveHourWindow == null && _snapshot.WeeklyWindow == null)
                {
                    var none = new ToolStripMenuItem("利用枠の情報がありません");
                    none.Enabled = false;
                    menu.Items.Add(none);
                }

                var updated = new ToolStripMenuItem("更新: " + _snapshot.UpdatedLocal.ToString("M/d HH:mm:ss"));
                updated.Enabled = false;
                menu.Items.Add(updated);

                if (!string.IsNullOrEmpty(_snapshot.Error))
                {
                    var error = new ToolStripMenuItem("前回更新失敗: " + ShortMessage(_snapshot.Error, 55));
                    error.Enabled = false;
                    menu.Items.Add(error);
                }
            }

            menu.Items.Add(new ToolStripSeparator());

            var refresh = new ToolStripMenuItem("今すぐ更新");
            refresh.Enabled = !_refreshing;
            refresh.Click += delegate { RefreshAsync(false); };
            menu.Items.Add(refresh);

            var openUsage = new ToolStripMenuItem("Codex の使用状況をブラウザーで開く");
            openUsage.Click += delegate
            {
                OpenTarget("https://chatgpt.com/codex/settings/usage");
            };
            menu.Items.Add(openUsage);

            var notifications = new ToolStripMenuItem("10ポイント低下時に通知");
            notifications.Name = "notifications";
            notifications.Checked = _notificationsEnabled;
            notifications.CheckOnClick = true;
            notifications.Click += delegate
            {
                try
                {
                    SetNotificationsEnabled(notifications.Checked);
                    SyncNotificationMenuChecks();
                }
                catch (Exception ex)
                {
                    Log.Error("通知設定の変更に失敗", ex);
                    notifications.Checked = _notificationsEnabled;
                    MessageBox.Show(
                        "通知設定を変更できませんでした。\n\n" + ex.Message,
                        AppName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            };
            menu.Items.Add(notifications);

            var openTiboX = new ToolStripMenuItem("TiboのXを開く");
            openTiboX.Click += delegate { OpenTarget("https://x.com/thsottiaux"); };
            menu.Items.Add(openTiboX);

            var openLog = new ToolStripMenuItem("ログを開く");
            openLog.Click += delegate
            {
                Log.EnsureDirectory();
                OpenTarget(Log.LogPath);
            };
            menu.Items.Add(openLog);

            var startup = new ToolStripMenuItem("Windows 起動時に自動起動");
            startup.Checked = IsStartupEnabled();
            startup.CheckOnClick = true;
            startup.Click += delegate
            {
                try
                {
                    SetStartupEnabled(startup.Checked);
                    Log.Info("自動起動を " + (startup.Checked ? "有効" : "無効") + " にしました。");
                }
                catch (Exception ex)
                {
                    Log.Error("自動起動の変更に失敗", ex);
                    startup.Checked = IsStartupEnabled();
                    MessageBox.Show(
                        "自動起動の設定を変更できませんでした。\n\n" + ex.Message,
                        AppName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            };
            menu.Items.Add(startup);

            menu.Items.Add(new ToolStripSeparator());
            var exit = new ToolStripMenuItem("終了");
            exit.Click += delegate
            {
                Log.Info("終了しました。");
                ExitThread();
            };
            menu.Items.Add(exit);
            return menu;
        }

        private static void AddWindowToMenu(ContextMenuStrip menu, RateWindow window, string missingLabel)
        {
            if (window == null)
            {
                var unavailable = new ToolStripMenuItem(missingLabel + ": 情報なし");
                unavailable.Enabled = false;
                menu.Items.Add(unavailable);
                return;
            }

            var item = new ToolStripMenuItem(
                window.Label + ": 残り " + window.RemainingPercent + "%（使用 " + window.UsedPercent + "%）");
            item.Enabled = false;
            menu.Items.Add(item);

            var reset = new ToolStripMenuItem(
                "    リセット: " + window.ResetLocal.ToString("M/d HH:mm") +
                "（" + FormatRemaining(window.ResetLocal - DateTime.Now) + "）");
            reset.Enabled = false;
            menu.Items.Add(reset);
        }

        private void ApplyIcons(RateSnapshot snapshot)
        {
            ApplyIcon(
                _fiveHourTray,
                ref _fiveHourIcon,
                snapshot == null ? null : snapshot.FiveHourWindow,
                Color.FromArgb(255, 176, 0));
            ApplyIcon(
                _weeklyTray,
                ref _weeklyIcon,
                snapshot == null ? null : snapshot.WeeklyWindow,
                Color.FromArgb(32, 200, 120));
        }

        private static void ApplyIcon(NotifyIcon tray, ref Icon currentIcon, RateWindow window, Color color)
        {
            var next = TrayIconFactory.Create(
                window == null ? (int?)null : window.RemainingPercent,
                window == null ? Color.FromArgb(95, 105, 120) : color);
            tray.Icon = next;
            var old = currentIcon;
            currentIcon = next;
            if (old != null) old.Dispose();
        }

        private void SetTooltips(string status)
        {
            _fiveHourTray.Text = BuildTooltip("5時間枠", _snapshot == null ? null : _snapshot.FiveHourWindow, status);
            _weeklyTray.Text = BuildTooltip("週枠", _snapshot == null ? null : _snapshot.WeeklyWindow, status);
        }

        private static string BuildTooltip(string label, RateWindow window, string status)
        {
            var text = window == null
                ? "Codex " + label + ": " + (status ?? "情報なし")
                : "Codex " + label + ": 残" + window.RemainingPercent + "% / " +
                  window.ResetLocal.ToString("M/d HH:mm") + "リセット";
            if (!string.IsNullOrEmpty(status) && window != null) text += " / " + status;
            return ShortMessage(text, 63);
        }

        private static string ShortMessage(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "不明なエラー";
            }

            value = value.Replace("\r", " ").Replace("\n", " ").Trim();
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }

        private static string FormatRemaining(TimeSpan span)
        {
            if (span <= TimeSpan.Zero)
            {
                return "まもなく";
            }
            if (span.TotalDays >= 1)
            {
                return ((int)span.TotalDays) + "日" + span.Hours + "時間後";
            }
            if (span.TotalHours >= 1)
            {
                return ((int)span.TotalHours) + "時間" + span.Minutes + "分後";
            }
            return Math.Max(1, (int)span.TotalMinutes) + "分後";
        }

        private static bool LoadNotificationsEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(SettingsKeyPath, false))
            {
                if (key == null) return true;
                var value = key.GetValue(NotificationsValueName);
                return value == null || Convert.ToInt32(value) != 0;
            }
        }

        private void SetNotificationsEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(SettingsKeyPath))
            {
                key.SetValue(NotificationsValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
            }
            _notificationsEnabled = enabled;
            if (_snapshot != null)
            {
                _fiveHourNotificationReferenceRemainingPercent = _snapshot.FiveHourWindow == null
                    ? (int?)null
                    : _snapshot.FiveHourWindow.RemainingPercent;
                _weeklyNotificationReferenceRemainingPercent = _snapshot.WeeklyWindow == null
                    ? (int?)null
                    : _snapshot.WeeklyWindow.RemainingPercent;
            }
            Log.Info("10ポイント低下時の通知を " + (enabled ? "有効" : "無効") + " にしました。");
        }

        private void SyncNotificationMenuChecks()
        {
            foreach (var menu in new[] { _fiveHourMenu, _weeklyMenu })
            {
                if (menu == null) continue;
                var matches = menu.Items.Find("notifications", false);
                if (matches.Length > 0)
                {
                    ((ToolStripMenuItem)matches[0]).Checked = _notificationsEnabled;
                }
            }
        }

        private bool IsStartupEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
            {
                var value = key == null ? null : key.GetValue(AppName) as string;
                return !string.IsNullOrEmpty(value);
            }
        }

        private void SetStartupEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (enabled)
                {
                    key.SetValue(AppName, "\"" + _exePath + "\" --startup", RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
        }

        private static void OpenTarget(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error("開けませんでした: " + target, ex);
                MessageBox.Show(
                    "開けませんでした。\n\n" + target + "\n\n" + ex.Message,
                    AppName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
    }

    internal static class CodexClient
    {
        private const int TimeoutSeconds = 18;

        public static RateSnapshot ReadRateLimits()
        {
            var candidates = FindCodexCandidates();
            if (candidates.Count == 0)
            {
                throw new InvalidOperationException(
                    "Codex CLI が見つかりません。導入手順書に従って再インストールしてください。");
            }

            var errors = new List<string>();
            foreach (var candidate in candidates)
            {
                try
                {
                    return ReadFrom(candidate);
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(candidate) + ": " + ex.Message);
                    Log.Error("Codex CLI 候補での取得に失敗: " + candidate, ex);
                }
            }

            throw new InvalidOperationException(
                "Codex CLI から取得できませんでした。 " +
                string.Join(" / ", errors.Select(e => Short(e, 120)).ToArray()));
        }

        private static RateSnapshot ReadFrom(string codexPath)
        {
            using (var process = new Process())
            using (var completed = new ManualResetEventSlim(false))
            {
                var stderr = new StringBuilder();
                Dictionary<string, object> response = null;
                Exception callbackError = null;
                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 4 * 1024 * 1024;

                process.StartInfo = new ProcessStartInfo
                {
                    FileName = codexPath,
                    Arguments = "app-server",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args)
                {
                    if (string.IsNullOrWhiteSpace(args.Data))
                    {
                        return;
                    }

                    try
                    {
                        var message = serializer.DeserializeObject(args.Data) as Dictionary<string, object>;
                        if (message == null || !message.ContainsKey("id"))
                        {
                            return;
                        }

                        var id = Convert.ToInt32(message["id"]);
                        if (id == 1)
                        {
                            if (message.ContainsKey("error"))
                            {
                                callbackError = new InvalidOperationException(
                                    "初期化エラー: " + SerializeSafe(serializer, message["error"]));
                                completed.Set();
                                return;
                            }

                            process.StandardInput.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
                            process.StandardInput.WriteLine(
                                "{\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}");
                            process.StandardInput.Flush();
                        }
                        else if (id == 2)
                        {
                            if (message.ContainsKey("error"))
                            {
                                callbackError = new InvalidOperationException(
                                    "rateLimits/read エラー: " + SerializeSafe(serializer, message["error"]));
                            }
                            else
                            {
                                response = message;
                            }
                            completed.Set();
                        }
                    }
                    catch (Exception ex)
                    {
                        callbackError = ex;
                        completed.Set();
                    }
                };

                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args)
                {
                    if (!string.IsNullOrWhiteSpace(args.Data) && stderr.Length < 4000)
                    {
                        stderr.AppendLine(args.Data);
                    }
                };

                try
                {
                    process.Start();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("起動できません: " + codexPath, ex);
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.StandardInput.WriteLine(
                    "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex_rate_tray\",\"title\":\"Codex Rate Tray\",\"version\":\"1.0.0\"},\"capabilities\":{\"experimentalApi\":true}}}");
                process.StandardInput.Flush();

                var signaled = completed.Wait(TimeSpan.FromSeconds(TimeoutSeconds));
                TryStop(process);

                if (!signaled)
                {
                    throw new TimeoutException(
                        "応答が " + TimeoutSeconds + " 秒以内に返りませんでした。" +
                        StderrSuffix(stderr));
                }
                if (callbackError != null)
                {
                    throw new InvalidOperationException(
                        callbackError.Message + StderrSuffix(stderr), callbackError);
                }
                if (response == null)
                {
                    throw new InvalidOperationException(
                        "有効なレスポンスがありません。" + StderrSuffix(stderr));
                }

                return RateSnapshot.FromResponse(response);
            }
        }

        private static List<string> FindCodexCandidates()
        {
            var result = new List<string>();
            var configured = Environment.GetEnvironmentVariable("CODEX_RATE_TRAY_CODEX_PATH");
            AddCandidate(result, configured);

            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var archPackage = Environment.Is64BitOperatingSystem
                ? "codex-win32-x64"
                : "codex-win32-arm64";
            var archVendor = Environment.Is64BitOperatingSystem
                ? "x86_64-pc-windows-msvc"
                : "aarch64-pc-windows-msvc";

            AddCandidate(result, Path.Combine(
                baseDirectory, "cli", "node_modules", "@openai", archPackage,
                "vendor", archVendor, "bin", "codex.exe"));
            AddCandidate(result, Path.Combine(
                localApp, "CodexRateTray", "cli", "node_modules", "@openai", archPackage,
                "vendor", archVendor, "bin", "codex.exe"));
            AddCandidate(result, Path.Combine(
                roaming, "npm", "node_modules", "@openai", archPackage,
                "vendor", archVendor, "bin", "codex.exe"));

            foreach (var name in new[] { "codex.exe", "codex.cmd" })
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "where.exe",
                        Arguments = name,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (var where = Process.Start(psi))
                    {
                        var output = where.StandardOutput.ReadToEnd();
                        where.WaitForExit(3000);
                        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            AddCandidate(result, line.Trim());
                        }
                    }
                }
                catch
                {
                    // The installer supplies a local CLI, so PATH lookup is only a fallback.
                }
            }

            return result;
        }

        private static void AddCandidate(List<string> result, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (!File.Exists(path))
                {
                    return;
                }

                // An MSIX app resource can be visible but not executable outside the
                // package identity. A locally installed CLI is used instead.
                if (path.IndexOf(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return;
                }

                if (!result.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(path);
                }
            }
            catch
            {
                // Ignore malformed candidates.
            }
        }

        private static void TryStop(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(700))
                    {
                        process.Kill();
                        process.WaitForExit(2000);
                    }
                }
            }
            catch
            {
                // Process cleanup is best-effort.
            }
        }

        private static string SerializeSafe(JavaScriptSerializer serializer, object value)
        {
            try
            {
                return serializer.Serialize(value);
            }
            catch
            {
                return Convert.ToString(value);
            }
        }

        private static string StderrSuffix(StringBuilder stderr)
        {
            var text = stderr.ToString().Trim();
            return text.Length == 0 ? string.Empty : " 詳細: " + Short(text, 500);
        }

        private static string Short(string value, int max)
        {
            value = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }
    }

    internal sealed class RateSnapshot
    {
        public DateTime UpdatedLocal { get; private set; }
        public string PlanType { get; private set; }
        public List<RateWindow> Windows { get; private set; }
        public string Error { get; set; }

        public RateWindow FiveHourWindow
        {
            get
            {
                return Windows.FirstOrDefault(w => w.WindowDurationMinutes == 300);
            }
        }

        public RateWindow WeeklyWindow
        {
            get
            {
                return Windows.FirstOrDefault(w => w.WindowDurationMinutes == 10080);
            }
        }

        private RateSnapshot()
        {
            Windows = new List<RateWindow>();
            UpdatedLocal = DateTime.Now;
        }

        public static RateSnapshot FromResponse(Dictionary<string, object> message)
        {
            var snapshot = new RateSnapshot();
            var result = GetDictionary(message, "result");
            var limits = GetDictionary(result, "rateLimits");

            if (limits == null)
            {
                throw new InvalidOperationException("レスポンスに rateLimits がありません。");
            }

            snapshot.PlanType = GetString(limits, "planType");
            AddWindow(snapshot.Windows, GetDictionary(limits, "primary"), "primary");
            AddWindow(snapshot.Windows, GetDictionary(limits, "secondary"), "secondary");

            snapshot.Windows = snapshot.Windows
                .GroupBy(w => w.WindowDurationMinutes + ":" + w.ResetEpoch)
                .Select(group => group.First())
                .OrderBy(w => w.WindowDurationMinutes)
                .ToList();

            return snapshot;
        }

        public string ToBalloonText(RateWindow window)
        {
            if (window == null)
            {
                return "利用枠の情報が返されませんでした。";
            }

            var lines = new List<string>
            {
                window.Label + ": 残り " + window.RemainingPercent + "%（" +
                window.ResetLocal.ToString("M/d HH:mm") + " リセット）"
            };
            lines.Add("更新: " + UpdatedLocal.ToString("HH:mm:ss"));
            if (!string.IsNullOrEmpty(Error))
            {
                lines.Add("※ 最新の更新は失敗しました");
            }
            return string.Join("\n", lines.ToArray());
        }

        public string ToLogText()
        {
            var values = new List<string>();
            if (FiveHourWindow != null) values.Add("5h=" + FiveHourWindow.RemainingPercent + "%");
            if (WeeklyWindow != null) values.Add("7d=" + WeeklyWindow.RemainingPercent + "%");
            return values.Count == 0 ? "利用枠情報なし" : string.Join(", ", values.ToArray());
        }

        private static void AddWindow(List<RateWindow> windows, Dictionary<string, object> value, string source)
        {
            if (value == null)
            {
                return;
            }

            var used = GetInt(value, "usedPercent");
            var minutes = GetInt(value, "windowDurationMins");
            var reset = GetLong(value, "resetsAt");
            if (!used.HasValue || !minutes.HasValue || !reset.HasValue)
            {
                return;
            }

            windows.Add(new RateWindow(used.Value, minutes.Value, reset.Value, source));
        }

        private static Dictionary<string, object> GetDictionary(Dictionary<string, object> source, string key)
        {
            if (source == null || !source.ContainsKey(key) || source[key] == null)
            {
                return null;
            }
            return source[key] as Dictionary<string, object>;
        }

        private static string GetString(Dictionary<string, object> source, string key)
        {
            if (source == null || !source.ContainsKey(key) || source[key] == null)
            {
                return null;
            }
            return Convert.ToString(source[key]);
        }

        private static int? GetInt(Dictionary<string, object> source, string key)
        {
            if (source == null || !source.ContainsKey(key) || source[key] == null)
            {
                return null;
            }
            return Convert.ToInt32(source[key]);
        }

        private static long? GetLong(Dictionary<string, object> source, string key)
        {
            if (source == null || !source.ContainsKey(key) || source[key] == null)
            {
                return null;
            }
            return Convert.ToInt64(source[key]);
        }
    }

    internal sealed class RateWindow
    {
        public int UsedPercent { get; private set; }
        public int RemainingPercent { get; private set; }
        public int WindowDurationMinutes { get; private set; }
        public long ResetEpoch { get; private set; }
        public DateTime ResetLocal { get; private set; }
        public string Label { get; private set; }
        public string ShortLabel { get; private set; }
        public string Source { get; private set; }

        public RateWindow(int used, int minutes, long resetEpoch, string source)
        {
            UsedPercent = Math.Max(0, Math.Min(100, used));
            RemainingPercent = 100 - UsedPercent;
            WindowDurationMinutes = minutes;
            ResetEpoch = resetEpoch;
            ResetLocal = EpochToLocal(resetEpoch);
            Source = source;
            Label = MakeLabel(minutes, false);
            ShortLabel = MakeLabel(minutes, true);
        }

        private static DateTime EpochToLocal(long epoch)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddSeconds(epoch)
                .ToLocalTime();
        }

        private static string MakeLabel(int minutes, bool shortForm)
        {
            if (minutes == 300)
            {
                return shortForm ? "5h" : "5時間枠";
            }
            if (minutes == 10080)
            {
                return shortForm ? "7d" : "週枠";
            }
            if (minutes == 1440)
            {
                return shortForm ? "1d" : "1日枠";
            }
            if (minutes > 0 && minutes % 1440 == 0)
            {
                var days = minutes / 1440;
                return shortForm ? days + "d" : days + "日枠";
            }
            if (minutes > 0 && minutes % 60 == 0)
            {
                var hours = minutes / 60;
                return shortForm ? hours + "h" : hours + "時間枠";
            }
            return minutes + "分枠";
        }
    }

    internal static class TrayIconFactory
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon Create(int? remaining, Color foreground)
        {
            // The Windows notification area is effectively 16x16 logical
            // pixels.  Draw at that final size so Shell never has to shrink a
            // regular TrueType font into an unreadable blur.
            using (var bitmap = new Bitmap(16, 16))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.None;
                graphics.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                graphics.Clear(Color.Transparent);

                // Keep the display to two digits.  100% becomes 99 so the
                // pixel glyphs can use the full width of the tray icon.
                var displayValue = remaining.HasValue
                    ? Math.Min(99, Math.Max(0, remaining.Value))
                    : -1;
                var text = displayValue >= 0 ? displayValue.ToString() : "?";
                using (var brush = new SolidBrush(foreground))
                {
                    if (text.Length == 1)
                    {
                        DrawGlyph(graphics, text[0], 4, 1, brush);
                    }
                    else
                    {
                        DrawGlyph(graphics, text[0], 0, 1, brush);
                        DrawGlyph(graphics, text[1], 8, 1, brush);
                    }
                }

                var handle = bitmap.GetHicon();
                try
                {
                    using (var temporary = Icon.FromHandle(handle))
                    {
                        return (Icon)temporary.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        private static void DrawGlyph(Graphics graphics, char digit, int x, int y, Brush brush)
        {
            // Seven segments, 7x13 pixels per digit.  Two digits plus one
            // pixel of space occupy 15 of the 16 available pixels.
            var segments = SegmentsFor(digit);
            if (segments.IndexOf('a') >= 0) graphics.FillRectangle(brush, x + 1, y, 5, 2);
            if (segments.IndexOf('b') >= 0) graphics.FillRectangle(brush, x + 5, y + 1, 2, 5);
            if (segments.IndexOf('c') >= 0) graphics.FillRectangle(brush, x + 5, y + 7, 2, 5);
            if (segments.IndexOf('d') >= 0) graphics.FillRectangle(brush, x + 1, y + 11, 5, 2);
            if (segments.IndexOf('e') >= 0) graphics.FillRectangle(brush, x, y + 7, 2, 5);
            if (segments.IndexOf('f') >= 0) graphics.FillRectangle(brush, x, y + 1, 2, 5);
            if (segments.IndexOf('g') >= 0) graphics.FillRectangle(brush, x + 1, y + 5, 5, 3);
        }

        private static string SegmentsFor(char digit)
        {
            switch (digit)
            {
                case '0': return "abcdef";
                case '1': return "bc";
                case '2': return "abdeg";
                case '3': return "abcdg";
                case '4': return "bcfg";
                case '5': return "acdfg";
                case '6': return "acdefg";
                case '7': return "abc";
                case '8': return "abcdefg";
                case '9': return "abcdfg";
                default: return "abg";
            }
        }
    }

    internal static class Log
    {
        private static readonly object Sync = new object();
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexRateTray",
            "logs");

        public static readonly string LogPath = Path.Combine(DirectoryPath, "app.log");

        public static void EnsureDirectory()
        {
            Directory.CreateDirectory(DirectoryPath);
            if (!File.Exists(LogPath))
            {
                File.WriteAllText(LogPath, string.Empty, new UTF8Encoding(true));
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Error(string message, Exception ex)
        {
            Write("ERROR", message + ": " + ex);
        }

        private static void Write(string level, string message)
        {
            lock (Sync)
            {
                try
                {
                    EnsureDirectory();
                    RotateIfNeeded();
                    File.AppendAllText(
                        LogPath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] " +
                        message.Replace("\r", " ").Replace("\n", " ") +
                        Environment.NewLine,
                        new UTF8Encoding(true));
                }
                catch
                {
                    // Logging must never terminate the tray app.
                }
            }
        }

        private static void RotateIfNeeded()
        {
            var info = new FileInfo(LogPath);
            if (!info.Exists || info.Length < 1024 * 1024)
            {
                return;
            }

            var oldPath = LogPath + ".old";
            if (File.Exists(oldPath))
            {
                File.Delete(oldPath);
            }
            File.Move(LogPath, oldPath);
        }
    }
}
