using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace UdpNicTester.Green
{
    /// <summary>
    /// 绿色版启动器（net48，不依赖 .NET 8）。
    /// 首次运行检测 Microsoft.WindowsDesktop.App 是否达到最低版本，缺少则从内嵌资源静默安装，
    /// 随后把 framework-dependent 主程序释放到本地目录并启动。
    /// </summary>
    internal static class Program
    {
        private const string RuntimeResource = "UdpNicTester.Green.Res.runtime-installer.exe";
        private const string AppResourcePrefix = "UdpNicTester.Green.Res.app.";

        private static readonly string[] AppResourceFiles = new string[]
        {
            "UdpNicTester.exe",
            "UdpNicTester.dll",
            "UdpNicTester.Core.dll",
            "UdpNicTester.deps.json",
            "UdpNicTester.runtimeconfig.json"
        };

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string mode = (args != null && args.Length > 0) ? args[0] : string.Empty;
            Application.Run(new LaunchForm(mode));
        }

        /// <summary>最低要求的 Desktop Runtime 版本；环境变量仅用于诊断覆盖，正常固定 8.0.34。</summary>
        internal static Version MinimumRuntimeVersion()
        {
            string overrideValue = Environment.GetEnvironmentVariable("UDPGREEN_MIN_RUNTIME");
            Version parsed;
            if (!string.IsNullOrEmpty(overrideValue) && Version.TryParse(overrideValue, out parsed))
                return parsed;
            return new Version(8, 0, 34);
        }

        internal static string LogDirectory
        {
            get
            {
                string dir = Path.Combine(Path.GetTempPath(), "UdpNicTesterGreen");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        internal static void Log(string message)
        {
            try
            {
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}", DateTime.Now, message);
                File.AppendAllText(Path.Combine(LogDirectory, "bootstrapper.log"), line + Environment.NewLine);
            }
            catch
            {
                // 日志失败不影响启动流程
            }
        }

        /// <summary>检测系统是否已安装满足最低版本的 .NET Desktop Runtime（目录 + 注册表双通道）。</summary>
        internal static bool IsDesktopRuntimeInstalled()
        {
            Version minimum = MinimumRuntimeVersion();

            foreach (string root in DotnetRoots())
            {
                string shared = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
                if (!Directory.Exists(shared)) continue;
                foreach (string sub in Directory.GetDirectories(shared))
                {
                    Version installed;
                    if (Version.TryParse(Path.GetFileName(sub), out installed) &&
                        installed.Major == minimum.Major && installed >= minimum)
                        return true;
                }
            }

            string[] registryKeys = new string[]
            {
                @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App",
                @"SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App",
                @"SOFTWARE\dotnet\Setup\InstalledVersions\x86\sharedfx\Microsoft.WindowsDesktop.App"
            };
            foreach (string keyPath in registryKeys)
            {
                try
                {
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(keyPath))
                    {
                        if (key == null) continue;
                        string value = key.GetValue("Version") as string;
                        Version installed;
                        if (Version.TryParse(value, out installed) &&
                            installed.Major == minimum.Major && installed >= minimum)
                            return true;
                    }
                }
                catch
                {
                    // 注册表不可读时仍以目录检测为准
                }
            }
            return false;
        }

        private static string[] DotnetRoots()
        {
            System.Collections.Generic.List<string> roots = new System.Collections.Generic.List<string>();
            // 32 位启动器在 64 位系统上会被文件系统重定向，ProgramW6432 始终指向真实的 64 位 Program Files
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramW6432"));
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"));
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
            AddRoot(roots, Environment.GetEnvironmentVariable("DOTNET_ROOT"));
            AddRoot(roots, @"C:\Program Files\dotnet");
            return roots.ToArray();
        }

        private static void AddRoot(System.Collections.Generic.List<string> roots, string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path) && !roots.Contains(path))
                roots.Add(path);
        }

        /// <summary>把内嵌资源释放到目标文件，已存在则覆盖。</summary>
        internal static void Extract(string resourceName, string targetPath)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    throw new FileNotFoundException("内嵌资源缺失: " + resourceName);
                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (FileStream file = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.CopyTo(file);
                }
            }
        }

        /// <summary>静默安装内嵌的 .NET 8 Desktop Runtime；非管理员时通过 runas 提权。</summary>
        internal static void InstallRuntime(Action<string> progress)
        {
            string temp = LogDirectory;
            string installer = Path.Combine(temp, "windowsdesktop-runtime-8.0.34-win-x64.exe");
            progress("正在释放 .NET 8 运行时安装包…");
            Extract(RuntimeResource, installer);

            bool admin = IsAdministrator();
            progress(admin ? "正在静默安装 .NET 8 桌面运行时（8.0.34）…" : "正在请求管理员权限以安装 .NET 8 桌面运行时…");

            SHELLEXECUTEINFO sei = new SHELLEXECUTEINFO();
            sei.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
            sei.fMask = 0x00000040; // SEE_MASK_NOCLOSEPROCESS
            sei.lpVerb = admin ? "open" : "runas";
            sei.lpFile = installer;
            sei.lpParameters = "/install /quiet /norestart";
            sei.nShow = 0; // SW_HIDE

            if (!ShellExecuteEx(ref sei))
            {
                int error = Marshal.GetLastWin32Error();
                string hint = admin
                    ? "安装程序启动失败。请以管理员身份运行本程序后重试。"
                    : "管理员权限请求被拒绝或被安全策略拦截（错误码 " + error + "）。请在 UAC 提示中点击“是”，或右键选择“以管理员身份运行”后重试。";
                throw new Win32Exception(error, hint);
            }

            if (sei.hProcess != IntPtr.Zero)
            {
                try
                {
                    uint wait = WaitForSingleObject(sei.hProcess, 15 * 60 * 1000);
                    if (wait == 0x00000080)
                        throw new TimeoutException(".NET 8 运行时安装超时（15 分钟）");
                    if (wait == 0xFFFFFFFF)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "等待运行时安装失败");
                }
                finally
                {
                    CloseHandle(sei.hProcess);
                }
            }
        }

        private static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        /// <summary>释放主程序到 exe 同目录 .app 子目录；无写权限时回退到 %LOCALAPPDATA%。</summary>
        internal static string ExtractApplication()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string target = Path.Combine(baseDir, ".app");
            try
            {
                Directory.CreateDirectory(target);
                string probe = Path.Combine(target, ".write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch
            {
                target = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "UdpNicTesterGreen", "app");
                Directory.CreateDirectory(target);
            }

            foreach (string file in AppResourceFiles)
                Extract(AppResourcePrefix + file, Path.Combine(target, file));
            return target;
        }

        internal static void StartApplication(string appDir)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(appDir, "UdpNicTester.exe"));
            psi.WorkingDirectory = appDir;
            psi.UseShellExecute = false;
            Process.Start(psi);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hKeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }

    internal sealed class LaunchForm : Form
    {
        private readonly string _mode;
        private readonly Label _status;
        private readonly Label _detail;

        internal LaunchForm(string mode)
        {
            _mode = mode;
            Text = "网络TCP/UDP丢包测试程序 · 绿色版";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new System.Drawing.Size(460, 150);

            _status = new Label
            {
                Left = 24,
                Top = 22,
                Width = 412,
                Height = 24,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 11f, System.Drawing.FontStyle.Bold)
            };
            _detail = new Label
            {
                Left = 24,
                Top = 56,
                Width = 412,
                Height = 54,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9f)
            };
            Controls.Add(_status);
            Controls.Add(_detail);

            Shown += LaunchForm_Shown;
        }

        private void LaunchForm_Shown(object sender, EventArgs e)
        {
            Thread worker = new Thread(DoWork);
            worker.IsBackground = true;
            worker.Start();
        }

        private void SetStatus(string text)
        {
            try
            {
                BeginInvoke(new Action(() => _status.Text = text));
            }
            catch
            {
                // 窗口关闭中
            }
        }

        private void SetDetail(string text)
        {
            try
            {
                BeginInvoke(new Action(() => _detail.Text = text));
            }
            catch
            {
                // 窗口关闭中
            }
        }

        private void CloseForm()
        {
            try
            {
                BeginInvoke(new Action(Close));
            }
            catch
            {
                // 窗口关闭中
            }
        }

        private void DoWork()
        {
            Program.Log("启动器开始运行，模式=" + (_mode == string.Empty ? "normal" : _mode));
            try
            {
                SetStatus("正在检查运行环境…");
                bool installed = Program.IsDesktopRuntimeInstalled();
                Program.Log("Desktop Runtime 检测：" + (installed ? "已满足" : "缺失") +
                            "，最低版本=" + Program.MinimumRuntimeVersion());

                if (string.Equals(_mode, "check", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus(installed ? "检测完成：运行时已就绪" : "检测完成：缺少 .NET 8 桌面运行时");
                    SetDetail("最低要求：Microsoft.WindowsDesktop.App " + Program.MinimumRuntimeVersion() +
                              Environment.NewLine + "日志：" + Path.Combine(Program.LogDirectory, "bootstrapper.log"));
                    CloseForm();
                    return;
                }

                if (!installed)
                {
                    if (string.Equals(_mode, "dry-run", StringComparison.OrdinalIgnoreCase))
                    {
                        SetStatus("诊断模式：跳过安装");
                        SetDetail("检测到缺少 .NET 8 桌面运行时，dry-run 模式不执行安装。");
                        CloseForm();
                        return;
                    }

                    Program.InstallRuntime(msg =>
                    {
                        SetStatus("首次运行：正在准备运行环境");
                        SetDetail(msg);
                    });

                    installed = Program.IsDesktopRuntimeInstalled();
                    Program.Log("安装后复检：" + (installed ? "已满足" : "仍缺失"));
                    if (!installed)
                        throw new InvalidOperationException(".NET 8 桌面运行时安装后仍未检测到，请查看安装日志。");
                }

                SetStatus("正在启动程序…");
                SetDetail("解压内置程序文件到运行目录。");
                string appDir = Program.ExtractApplication();
                Program.Log("主程序已释放到：" + appDir);
                Program.StartApplication(appDir);
                Program.Log("主程序已启动，启动器即将退出。");
                CloseForm();
            }
            catch (Exception ex)
            {
                Program.Log("启动失败：" + ex);
                SetStatus("启动失败");
                SetDetail(ex.Message);
                try
                {
                    BeginInvoke(new Action(() =>
                        MessageBox.Show(this, ex.Message, "绿色版启动器", MessageBoxButtons.OK, MessageBoxIcon.Error)));
                }
                catch
                {
                    // 忽略 UI 异常
                }
                CloseForm();
            }
        }
    }
}
