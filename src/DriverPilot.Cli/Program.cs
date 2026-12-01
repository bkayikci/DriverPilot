using System.Text;
using DriverPilot.Cli;
using DriverPilot.Core.Util;

Console.OutputEncoding = Encoding.UTF8;
var cli = new CliArgs(args);
Log.EchoToConsole = cli.Has("--verbose");
Log.MinimumLevel = cli.Has("--verbose") ? LogLevel.Debug : LogLevel.Warning;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    return await Commands.RunAsync(cli, cts.Token);
}
catch (UnauthorizedAccessException ex)
{
    Out.Error(ex.Message);
    return ExitCodes.NotElevated;
}
catch (ArgumentException ex)
{
    Out.Error(ex.Message);
    return ExitCodes.InvalidArguments;
}
catch (OperationCanceledException)
{
    Out.Error("İşlem iptal edildi.");
    return ExitCodes.Cancelled;
}
catch (Exception ex)
{
    Out.Error($"Beklenmeyen hata: {ex.Message}");
    Log.Error("CLI hatası", ex);
    return ExitCodes.Error;
}
