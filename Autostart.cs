using System;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace XrayManager
{
    internal static class Autostart
    {
        public const string SuiteValueName = "XraySuite";
        public const string LegacyXray = "Xray";
        public const string LegacySub = "XrayClashSub";
        public const string LegacyManager = "XrayManager";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static string SuiteVbsPath
        {
            get { return Path.Combine(XrayService.InstallDir, "start-on-login.vbs"); }
        }

        public static string RunCommand
        {
            get { return "wscript.exe \"" + SuiteVbsPath + "\""; }
        }

        public static bool IsEnabled()
        {
            string val = GetRunValue(SuiteValueName);
            if (string.IsNullOrEmpty(val))
                return false;
            if (val.IndexOf("start-on-login.vbs", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (IsApprovedDisabled(SuiteValueName))
                return false;
            return File.Exists(SuiteVbsPath);
        }

        public static string StatusHint()
        {
            if (IsEnabled())
                return "已开启：" + Environment.UserName + " 登录后自动启动。计算机开机但尚未登录时不会运行。";
            if (HasLegacyKeys())
                return "目前只有 Xray 或订阅在登录后自启，管理窗口不会自动打开。勾选后改为整套一起启动。";
            return "未开启。勾选后，" + Environment.UserName + " 登录会自动启动 Xray、局域网订阅和管理窗口。";
        }

        public static bool Enable(out string error)
        {
            error = null;
            try
            {
                WriteSuiteVbs();
                using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (run == null)
                    {
                        error = "无法写入当前用户的启动注册表。";
                        return false;
                    }
                    run.SetValue(SuiteValueName, RunCommand);
                    try
                    {
                        if (run.GetValue(LegacyXray) != null)
                            run.DeleteValue(LegacyXray, false);
                        if (run.GetValue(LegacySub) != null)
                            run.DeleteValue(LegacySub, false);
                        if (run.GetValue(LegacyManager) != null)
                            run.DeleteValue(LegacyManager, false);
                    }
                    catch
                    {
                    }
                }
                SetApprovedEnabled(SuiteValueName);
                DeleteApproved(LegacyXray);
                DeleteApproved(LegacySub);
                DeleteApproved(LegacyManager);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static void Disable()
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (run != null)
                {
                    TryDeleteValue(run, SuiteValueName);
                    TryDeleteValue(run, LegacyXray);
                    TryDeleteValue(run, LegacySub);
                    TryDeleteValue(run, LegacyManager);
                }
            }
            DeleteApproved(SuiteValueName);
            DeleteApproved(LegacyXray);
            DeleteApproved(LegacySub);
            DeleteApproved(LegacyManager);
        }

        private static void TryDeleteValue(RegistryKey key, string name)
        {
            try
            {
                key.DeleteValue(name, false);
            }
            catch
            {
            }
        }

        private static bool HasLegacyKeys()
        {
            return !string.IsNullOrEmpty(GetRunValue(LegacyXray))
                || !string.IsNullOrEmpty(GetRunValue(LegacySub))
                || !string.IsNullOrEmpty(GetRunValue(LegacyManager));
        }

        private static string GetRunValue(string name)
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
            {
                if (run == null)
                    return null;
                object v = run.GetValue(name);
                return v == null ? null : v.ToString();
            }
        }

        private static bool IsApprovedDisabled(string name)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, false))
            {
                if (key == null)
                    return false;
                byte[] data = key.GetValue(name) as byte[];
                if (data == null || data.Length == 0)
                    return false;
                return data[0] == 3;
            }
        }

        private static void SetApprovedEnabled(string name)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ApprovedKeyPath))
            {
                if (key == null)
                    return;
                byte[] data = new byte[12];
                data[0] = 2;
                key.SetValue(name, data, RegistryValueKind.Binary);
            }
        }

        private static void DeleteApproved(string name)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, true))
                {
                    if (key != null)
                        key.DeleteValue(name, false);
                }
            }
            catch
            {
            }
        }

        public static void WriteSuiteVbs()
        {
            string dir = XrayService.InstallDir;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("' Auto-generated by V2Ray Manager. Starts Xray, LAN subscription, and the manager window after login.");
            sb.AppendLine("On Error Resume Next");
            sb.AppendLine("Set sh = CreateObject(\"WScript.Shell\")");
            sb.AppendLine("Set fso = CreateObject(\"Scripting.FileSystemObject\")");
            sb.AppendLine("dir = \"" + dir + "\"");
            sb.AppendLine("xray = dir & \"\\xray.exe\"");
            sb.AppendLine("cfg = dir & \"\\config.json\"");
            sb.AppendLine("exe = dir & \"\\V2RayManager.exe\"");
            sb.AppendLine("If fso.FileExists(xray) And fso.FileExists(cfg) Then");
            sb.AppendLine("  If Not IsProcRunning(\"xray.exe\") Then");
            sb.AppendLine("    sh.Run \"\"\"\" & xray & \"\"\" run -c \"\"\" & cfg & \"\"\"\", 0, False");
            sb.AppendLine("  End If");
            sb.AppendLine("End If");
            sb.AppendLine("If fso.FileExists(exe) Then");
            sb.AppendLine("  sh.Run \"\"\"\" & exe & \"\"\" --sub-server\", 0, False");
            sb.AppendLine("  sh.Run \"\"\"\" & exe & \"\"\"\", 1, False");
            sb.AppendLine("End If");
            sb.AppendLine();
            sb.AppendLine("Function IsProcRunning(name)");
            sb.AppendLine("  IsProcRunning = False");
            sb.AppendLine("  Set wmi = GetObject(\"winmgmts:\\\\.\\root\\cimv2\")");
            sb.AppendLine("  If Err.Number <> 0 Then");
            sb.AppendLine("    Err.Clear");
            sb.AppendLine("    Exit Function");
            sb.AppendLine("  End If");
            sb.AppendLine("  Set procs = wmi.ExecQuery(\"Select ProcessId from Win32_Process Where Name='\" & name & \"'\")");
            sb.AppendLine("  For Each p In procs");
            sb.AppendLine("    IsProcRunning = True");
            sb.AppendLine("    Exit For");
            sb.AppendLine("  Next");
            sb.AppendLine("End Function");
            File.WriteAllText(SuiteVbsPath, sb.ToString(), Encoding.ASCII);
        }
    }
}
