using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("任务栏歌词安装程序")]
[assembly: AssemblyProduct("任务栏歌词")]
[assembly: AssemblyVersion("0.1.4.0")]
[assembly: AssemblyFileVersion("0.1.4.0")]

static class Setup
{
    const string Name = "任务栏歌词";
    const string Executable = "TaskbarLyrics.exe";

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        if (MessageBox.Show("将为当前 Windows 用户安装任务栏歌词 0.1.4，并添加桌面和开始菜单快捷方式。",
            Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            return;

        try
        {
            var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "TaskbarLyrics");
            var app = Path.Combine(install, Executable);
            Directory.CreateDirectory(install);
            InstallApp(app);
            CreateShortcut(app, Environment.SpecialFolder.Programs);
            CreateShortcut(app, Environment.SpecialFolder.DesktopDirectory);
            if (MessageBox.Show("安装完成。若旧版仍在运行，请先从托盘退出旧版。现在启动任务栏歌词？",
                Name, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(app);
        }
        catch (IOException error) { ShowError(error); }
        catch (UnauthorizedAccessException error) { ShowError(error); }
        catch (System.Runtime.InteropServices.COMException error) { ShowError(error); }
        catch (System.ComponentModel.Win32Exception error) { ShowError(error); }
    }

    static void InstallApp(string destination)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(Executable))
            using (var output = File.Open(temporary, FileMode.CreateNew))
                payload.CopyTo(output);
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    static void CreateShortcut(string app, Environment.SpecialFolder location)
    {
        var directory = Environment.GetFolderPath(location);
        Directory.CreateDirectory(directory);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic shortcut = shell.CreateShortcut(Path.Combine(directory, Name + ".lnk"));
        shortcut.TargetPath = app;
        shortcut.WorkingDirectory = Path.GetDirectoryName(app);
        shortcut.IconLocation = app + ",0";
        shortcut.Description = "在 Windows 任务栏显示 Spotify 同步歌词";
        shortcut.Save();
    }

    static void ShowError(Exception error)
    {
        MessageBox.Show("安装未能完成。如果任务栏歌词正在运行，请从托盘退出后重试。\n\n" + error.Message,
            Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
