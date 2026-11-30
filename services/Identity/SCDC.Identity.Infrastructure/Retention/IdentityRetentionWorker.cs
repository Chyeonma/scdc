using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SCDC.Modules.Identity.Infrastructure.Services;

namespace SCDC.Modules.Identity.Infrastructure.Retention;

internal sealed class IdentityRetentionOptions
{
    public bool Enabled { get; init; } = true;
    public int PollSeconds { get; init; } = 60;
    public int BatchSize { get; init; } = 25;
    public int MaxBatches { get; init; } = 5;
}

internal sealed class IdentityRetentionWorker(IConfiguration configuration,IOptions<IdentityRetentionOptions> settings,
    TimeProvider clock,ILogger<IdentityRetentionWorker> logger) : BackgroundService
{
    private long lastSuccess;
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options=settings.Value;
        if(!options.Enabled)return;
        using(var meter=new Meter("SCDC.Identity.Retention"))
        {
            var rows=meter.CreateCounter<long>("identity.retention.rows");
            meter.CreateObservableGauge("identity.retention.last_success_age_seconds",()=>
                Interlocked.Read(ref lastSuccess) is var last && last>0 ? clock.GetUtcNow().ToUnixTimeSeconds()-last : -1L);
            while(!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var connection=new NpgsqlConnection(ModuleDatabaseConnection.Get(configuration,"Identity"));
                    await connection.OpenAsync(stoppingToken);
                    for(var batch=0;batch<options.MaxBatches;batch++)
                    {
                        await using var command=new NpgsqlCommand("SELECT identity.purge_technical_data(clock_timestamp(),@batch)::text",connection){CommandTimeout=10};
                        command.Parameters.AddWithValue("batch",options.BatchSize);
                        using var result=JsonDocument.Parse((string)(await command.ExecuteScalarAsync(stoppingToken))!);
                        if(!result.RootElement.GetProperty("acquired").GetBoolean())break;
                        Interlocked.Exchange(ref lastSuccess,clock.GetUtcNow().ToUnixTimeSeconds());
                        long count=0;
                        foreach(var field in result.RootElement.EnumerateObject())
                        {
                            if(field.Name=="acquired")continue;
                            var value=field.Value.GetInt64();count+=value;
                            rows.Add(value,new KeyValuePair<string,object?>("kind",field.Name));
                        }
                        if(count==0)break;
                        logger.LogInformation("Identity retention batch completed; affected {Rows} rows.",count);
                    }
                }
                catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
                catch(Exception error){logger.LogWarning("Identity retention deferred ({FailureType}).",error.GetType().Name);}
                try{await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds),clock,stoppingToken);}
                catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            }
        }
    }
}
