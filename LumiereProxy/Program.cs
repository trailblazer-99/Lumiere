using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication()
    .ConfigureServices(services =>
    {
        services.AddHttpClient(Microsoft.Extensions.Options.Options.DefaultName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });
        services.AddSingleton<Lumiere.Proxy.IRateLimiter, Lumiere.Proxy.InMemoryRateLimiter>();
        services.AddSingleton<Lumiere.Proxy.IOAuthTokenStore, Lumiere.Proxy.InMemoryOAuthTokenStore>();
    })
    .Build();

host.Run();
