using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace TaskbarLyrics
{
    static class LoginStartup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "TaskbarLyrics";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && !String.IsNullOrEmpty(key.GetValue(ValueName) as string);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }

        public static void SetEnabled(bool enabled, string executable)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue(ValueName, "\"" + executable + "\" --startup", RegistryValueKind.String);
                else
                    key.DeleteValue(ValueName, false);
            }
        }
    }
}
