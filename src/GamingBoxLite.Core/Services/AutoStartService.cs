using System.Diagnostics;
using System.Security;
using System.Text;

namespace GamingBoxLite.Core.Services;

/// <summary>
/// Registers or removes a Windows Task Scheduler logon task running at highest privileges
/// so GamingBoxLite launches silently at Windows startup without UAC prompts.
/// </summary>
public static class AutoStartService
{
    public const string TaskName = "GamingBoxLite_AutoStart";

    public static bool IsEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null) return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enable, string exePath)
    {
        if (!enable)
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F", ignoreMissing: true);
            return;
        }

        string xml = BuildTaskXml(exePath, "--tray");
        string xmlPath = Path.Combine(Path.GetTempPath(), $"GamingBoxLite_Task_{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F", ignoreMissing: false);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    public static string BuildTaskXml(string exePath, string arguments)
    {
        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        string escapedArgs = SecurityElement.Escape(arguments) ?? arguments;
        string workDir = SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? string.Empty) ?? string.Empty;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>GamingBoxLite Hardware Control Center</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{escapedExe}"</Command>
                  <Arguments>{escapedArgs}</Arguments>
                  <WorkingDirectory>{workDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static void RunSchtasks(string arguments, bool ignoreMissing)
    {
        var psi = new ProcessStartInfo("schtasks.exe", arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 schtasks.exe。");

        string stderr = proc.StandardError.ReadToEnd();
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(5000);

        if (proc.ExitCode != 0 && !ignoreMissing)
        {
            throw new InvalidOperationException($"设置计划任务失败 (ExitCode={proc.ExitCode}): {stderr} {stdout}".Trim());
        }
    }
}
