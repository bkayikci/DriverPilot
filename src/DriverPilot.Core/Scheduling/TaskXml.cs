using System.Globalization;
using System.Security;
using System.Text;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Scheduling;

/// <summary>
/// Registers Task Scheduler jobs from an XML definition. Unlike "schtasks /TR" this has no 261-character limit on the
/// command line and lets us set StartWhenAvailable (run at next boot if the PC was off at the scheduled time).
/// </summary>
public static class TaskXml
{
    private static readonly Dictionary<string, string> Days = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MON"] = "Monday", ["TUE"] = "Tuesday", ["WED"] = "Wednesday", ["THU"] = "Thursday",
        ["FRI"] = "Friday", ["SAT"] = "Saturday", ["SUN"] = "Sunday",
    };

    public static bool IsValidDay(string day) => Days.ContainsKey(day);

    /// <param name="timeLimit">ISO-8601 duration; "PT0S" = no limit (maintenance can run several long installers).</param>
    public static string Build(string description, string command, string arguments, string day, string time, bool runAsSystem, string timeLimit = "PT2H")
    {
        if (!Days.TryGetValue(day, out var dayName)) throw new ArgumentException($"Geçersiz gün: {day}");
        var t = TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture);
        var start = DateTime.Today.AddHours(t.Hour).AddMinutes(t.Minute).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var principal = runAsSystem
            ? "<UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel>"
            : "<LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel>";
        string E(string s) => SecurityElement.Escape(s) ?? "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>DriverPilot</Author><Description>{E(description)}</Description></RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>{start}</StartBoundary>
                  <Enabled>true</Enabled>
                  <ScheduleByWeek><DaysOfWeek><{dayName} /></DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek>
                </CalendarTrigger>
              </Triggers>
              <Principals><Principal id="Author">{principal}</Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
                <ExecutionTimeLimit>{timeLimit}</ExecutionTimeLimit>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{E(command)}</Command><Arguments>{E(arguments)}</Arguments></Exec>
              </Actions>
            </Task>
            """;
    }

    public static async Task<ProcessResult> RegisterAsync(string taskName, string xml, CancellationToken ct = default)
    {
        var file = Path.Combine(Path.GetTempPath(), $"driverpilot-task-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(file, xml, Encoding.Unicode, ct);
            return await ProcessRunner.RunAsync(ProcessRunner.SystemTool("schtasks.exe"),
                $"/Create /F /TN \"{taskName}\" /XML \"{file}\"", TimeSpan.FromMinutes(1), ct);
        }
        finally
        {
            try { File.Delete(file); } catch { /* ignore */ }
        }
    }
}
