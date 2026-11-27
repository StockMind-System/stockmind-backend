using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockMind.Forecasting.Application;

namespace StockMind.Forecasting.Infrastructure.Adapters;

public sealed class AutomaticEvaluationOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 300;
}

internal sealed class AutomaticEvaluationStatusState : IAutomaticEvaluationStatusReader
{
    private AutomaticEvaluationStatus _state = new("starting", Message: "El sistema está preparando la evaluación automática.");
    public AutomaticEvaluationStatus Read() => Volatile.Read(ref _state);
    public void Set(AutomaticEvaluationStatus value) => Volatile.Write(ref _state, value);
}

internal sealed class AutomaticEvaluationWorker(IServiceScopeFactory scopes, IOptions<AutomaticEvaluationOptions> options,
    AutomaticEvaluationStatusState status, ILogger<AutomaticEvaluationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        if (!options.Value.Enabled)
        {
            status.Set(new("disabled", Message: "La evaluación automática está desactivada en la configuración del sistema."));
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            status.Set(new("processing", started, Message: "Comparando estimaciones con semanas cerradas de ventas registradas."));
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<AutomaticEvaluationUseCase>().RunAsync(stoppingToken);
                status.Set(new("completed", started, DateTime.UtcNow, result,
                    result.InsufficientHistory > 0
                        ? "Revisión terminada. Algunos productos aún no reúnen ocho semanas completas de historial."
                        : "Revisión automática terminada. Los resultados nuevos ya están disponibles."));
                logger.LogInformation("Evaluaciones automáticas: {Created} nuevas, {Unchanged} sin cambios, {Insufficient} sin historial suficiente.",
                    result.Created, result.Unchanged, result.InsufficientHistory);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                status.Set(new("error", started, DateTime.UtcNow, Message:
                    "No se pudo completar la evaluación automática. Los resultados guardados se conservan y el sistema volverá a intentar."));
                logger.LogError(error, "No se pudo completar la evaluación automática; se reintentará en el siguiente ciclo.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.Value.IntervalSeconds, 30, 86400)), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
