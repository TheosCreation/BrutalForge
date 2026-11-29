using BrutalForge.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var projectIndex = Array.IndexOf(args, "--project");
if (projectIndex < 0 || projectIndex + 1 >= args.Length)
{
    Console.Error.WriteLine("Usage: BrutalForge.Mcp --project <game.project.json> [--allow-writes]");
    return 1;
}
// The SDK uses the standard output stream directly. Keep engine Console diagnostics on stderr.
Console.SetOut(Console.Error);
var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
var tools = new ProjectTools(args[projectIndex + 1], args.Contains("--allow-writes"));
builder.Services.AddSingleton(tools);
builder.Services.AddMcpServer().WithStdioServerTransport()
    .WithTools(tools);
await builder.Build().RunAsync();
return 0;
