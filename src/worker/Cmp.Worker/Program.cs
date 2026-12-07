var builder = Host.CreateApplicationBuilder(args);

// W0-T1: host de composición sin lógica. El Outbox Poller y los jobs
// programados se registran en waves posteriores (W2-T3, W3-T3).
builder.Services.AddHostedService<Cmp.Worker.Worker>();

var app = builder.Build();
app.Run();

namespace Cmp.Worker
{
    public partial class Worker : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }
}
