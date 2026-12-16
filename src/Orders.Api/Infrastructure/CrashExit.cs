namespace Orders.Api.Infrastructure;

/// <summary>Makes the process exit with code 1 after an unhandled exception.</summary>
/// <remarks>
/// In a container the API is process 1. Without this handler the process stays alive after an
/// unhandled exception, for example a bad setting at start, and the container never restarts.
/// </remarks>
internal static class CrashExit
{
    public static void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, arguments) =>
        {
            Console.Error.WriteLine(arguments.ExceptionObject);
            Environment.Exit(1);
        };
    }
}
