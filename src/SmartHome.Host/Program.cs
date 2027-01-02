using NLog;
using NLog.Web;
using SmartHome.Clients.Telegram;
using SmartHome.Core;
using SmartHome.Core.Home;
using SmartHome.Host;
using SmartHome.Integrations.Keenetic;
using SmartHome.Integrations.MegaD;
using SmartHome.Persistence;

if (args.Contains(ConfigCheck.Argument))
    return await ConfigCheck.RunAsync(() => Build(args.Where(x => x != ConfigCheck.Argument).ToArray(), log: false), Console.Out);

var logger = LogManager.Setup().LoadConfigurationFromFile(ConfigFiles.NLog).GetCurrentClassLogger();

try
{
    logger.Info("Application started");

    var app = Build(args, log: true);

    // Reading the model validates the whole config: a broken one stops the server here, with every error listed.
    logger.Info(app.Services.GetRequiredService<HomeModel>().Describe());

    app.UseMiddleware<RequestLoggingMiddleware>();
    app.MapMegaD();
    app.MapDebugMenu();

    app.Run();
    return 0;
}
catch (Exception e)
{
    logger.Fatal(e, "Application crashed");
    throw;
}
finally
{
    logger.Info("Application stopped");
    LogManager.Shutdown();
}

static WebApplication Build(string[] args, bool log)
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Configuration.AddConfigFiles();
    ConfigFiles.UseTexts(builder.Configuration);
    builder.UseDefaultListenAddress();
    builder.Host.UseSystemd();
    // A service that cannot be created stops the server at the start, not at the first press that needs it.
    builder.Host.UseDefaultServiceProvider(x => x.ValidateOnBuild = x.ValidateScopes = true);

    if (log)
        builder.Host.UseNLog();
    else
        builder.Logging.ClearProviders();

    builder.Services
           .AddSmartHomeCore()
           .AddPersistence()
           .AddMegaD()
           .AddKeenetic()
           .AddTelegramBot();

    return builder.Build();
}

public partial class Program;
