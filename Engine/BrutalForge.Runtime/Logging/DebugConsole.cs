using Brutal.Logging;
using Microsoft.Extensions.Logging;

namespace BrutalForge.Runtime.Logging;

internal static class DebugConsole
{
    public static readonly LogCategory Runtime = LogCategory.Make("BrutalForge");
    public static readonly LogCategory Assets = LogCategory.Make("Assets");
    public static readonly LogCategory Renderer = LogCategory.Make("Renderer");

    public static void Initialize()
    {
        LogSystem.Initialize(builder => builder.SetMinimumLevel(LogLevel.Information).AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "HH:mm:ss ";
        }));
    }
}
