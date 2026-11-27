using System.Text.Json;
using StockMind.Application.Common;
using StockMind.Reporting.Domain;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Reporting.Application;

public sealed record MeasurementRequest(
    string Study, string Scope, string Phase, string Evidence, bool Synthetic,
    DateTime PeriodStartUtc, DateTime PeriodEndUtc,
    long? DemandOpportunities, long? UnservedDemand,
    decimal? InventoryValue, decimal? ExcessValue, long? CountedSkus, long? MatchingSkus,
    DateTime? PlanningStartedUtc, DateTime? PlanningEndedUtc);

public sealed record MeasurementResponse(
    string Id, string Study, string Scope, string Phase, string Evidence, bool Synthetic,
    DateTime PeriodStartUtc, DateTime PeriodEndUtc,
    long? DemandOpportunities, long? UnservedDemand, decimal? InventoryValue, decimal? ExcessValue,
    long? CountedSkus, long? MatchingSkus, DateTime? PlanningStartedUtc, DateTime? PlanningEndedUtc,
    double? StockoutRate, double? ExcessRate, double? InventoryAccuracy, double? PlanningMinutes,
    string CreatedBy, DateTime CreatedAtUtc);

public interface IOperationalMeasurementStore
{
    Task<OperationalMeasurement?> FindAsync(string id, CancellationToken ct = default);
    Task<bool> TryInsertAsync(OperationalMeasurement value, CancellationToken ct = default);
    Task<PageData<OperationalMeasurement>> ListAsync(string? study, string? scope, bool? synthetic, int skip, int take, CancellationToken ct = default);
}

public sealed class OperationalMeasurementUseCases(IOperationalMeasurementStore store, TimeProvider? clock = null)
{
    public async Task<MeasurementResponse> CreateAsync(MeasurementRequest request, string actor, string? key, CancellationToken ct = default)
    {
        var id = OperationIdentity.Create("operational-measurement", actor, key);
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Validate(request, now);
        var normalized = request with
        {
            Study = request.Study.Trim(), Scope = request.Scope.Trim(), Evidence = request.Evidence.Trim(),
            PeriodStartUtc = Milliseconds(request.PeriodStartUtc), PeriodEndUtc = Milliseconds(request.PeriodEndUtc),
            PlanningStartedUtc = request.PlanningStartedUtc is { } start ? Milliseconds(start) : null,
            PlanningEndedUtc = request.PlanningEndedUtc is { } end ? Milliseconds(end) : null
        };
        Validate(normalized, now);
        var fingerprint = OperationIdentity.Hash(JsonSerializer.Serialize(normalized));
        var existing = await store.FindAsync(id, ct);
        if (existing is not null) return Replay(existing, fingerprint);
        var value = new OperationalMeasurement
        {
            Id = id, Fingerprint = fingerprint, Study = normalized.Study, Scope = normalized.Scope,
            Phase = normalized.Phase, Evidence = normalized.Evidence, Synthetic = normalized.Synthetic,
            PeriodStartUtc = normalized.PeriodStartUtc, PeriodEndUtc = normalized.PeriodEndUtc,
            DemandOpportunities = normalized.DemandOpportunities, UnservedDemand = normalized.UnservedDemand,
            InventoryValue = normalized.InventoryValue, ExcessValue = normalized.ExcessValue,
            CountedSkus = normalized.CountedSkus, MatchingSkus = normalized.MatchingSkus,
            PlanningStartedUtc = normalized.PlanningStartedUtc, PlanningEndedUtc = normalized.PlanningEndedUtc,
            CreatedBy = actor, CreatedAtUtc = DateTime.UnixEpoch.AddMilliseconds(
                (now.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond)
        };
        if (!await store.TryInsertAsync(value, ct))
            return Replay(await store.FindAsync(id, ct) ?? throw new ConflictException("No se pudo recuperar la medición; conserve la clave y reintente."), fingerprint);
        return ToResponse(value);
    }

    public async Task<PagedResponse<MeasurementResponse>> ListAsync(string? study, string? scope, bool? synthetic, int page, int pageSize, CancellationToken ct = default)
    {
        if (study?.Length > 120 || scope?.Length > 300) throw new ArgumentException("Filtro demasiado largo.");
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await store.ListAsync(study?.Trim(), scope?.Trim(), synthetic, normalized.Skip, normalized.PageSize, ct);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems);
    }

    private static MeasurementResponse Replay(OperationalMeasurement value, string fingerprint)
    {
        if (value.Fingerprint != fingerprint) throw new ConflictException("La clave ya identifica otra medición. No cambie el contenido de un reintento.");
        return ToResponse(value);
    }

    private static DateTime Milliseconds(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    private static void Validate(MeasurementRequest r, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(r.Study) || r.Study.Length > 120 ||
            string.IsNullOrWhiteSpace(r.Scope) || r.Scope.Length > 300 ||
            string.IsNullOrWhiteSpace(r.Evidence) || r.Evidence.Length > 500)
            throw new ArgumentException("Indique estudio, alcance/SKU y referencia de evidencia dentro de sus límites.");
        if (r.Phase is not ("Before" or "After")) throw new ArgumentException("La fase debe ser Before o After.");
        if (r.PeriodStartUtc.Kind != DateTimeKind.Utc || r.PeriodEndUtc.Kind != DateTimeKind.Utc ||
            r.PeriodEndUtc <= r.PeriodStartUtc || r.PeriodEndUtc > now)
            throw new ArgumentException("El periodo debe ser UTC, cerrado y anterior al momento del registro.");
        Pair(r.DemandOpportunities, r.UnservedDemand, "demanda");
        Pair(r.InventoryValue, r.ExcessValue, "valorización");
        Pair(r.CountedSkus, r.MatchingSkus, "conteo físico");
        if (r.PlanningStartedUtc.HasValue != r.PlanningEndedUtc.HasValue ||
            r.PlanningStartedUtc is { } start && (start.Kind != DateTimeKind.Utc ||
                r.PlanningEndedUtc!.Value.Kind != DateTimeKind.Utc ||
                start < r.PeriodStartUtc || r.PlanningEndedUtc > r.PeriodEndUtc || r.PlanningEndedUtc < start))
            throw new ArgumentException("El cronometraje debe tener inicio y fin UTC ordenados dentro del periodo.");
        if (r.DemandOpportunities is null && r.InventoryValue is null && r.CountedSkus is null && r.PlanningStartedUtc is null)
            throw new ArgumentException("Registre al menos una medición; no convierta ausencias en cero.");
    }

    private static void Pair<T>(T? denominator, T? numerator, string label) where T : struct, IComparable<T>
    {
        if (denominator.HasValue != numerator.HasValue || denominator is { } d &&
            (d.CompareTo(default) < 0 || numerator!.Value.CompareTo(default) < 0 || numerator.Value.CompareTo(d) > 0))
            throw new ArgumentException($"Los datos de {label} requieren ambos valores no negativos, con numerador no mayor al denominador.");
    }

    private static MeasurementResponse ToResponse(OperationalMeasurement v) => new(
        v.Id, v.Study, v.Scope, v.Phase, v.Evidence, v.Synthetic, v.PeriodStartUtc, v.PeriodEndUtc,
        v.DemandOpportunities, v.UnservedDemand, v.InventoryValue, v.ExcessValue, v.CountedSkus, v.MatchingSkus,
        v.PlanningStartedUtc, v.PlanningEndedUtc,
        v.DemandOpportunities > 0 ? Math.Round(100d * v.UnservedDemand!.Value / v.DemandOpportunities.Value, 4) : null,
        v.InventoryValue > 0 ? (double)Math.Round(v.ExcessValue!.Value / v.InventoryValue.Value * 100m, 4) : null,
        v.CountedSkus > 0 ? Math.Round(100d * v.MatchingSkus!.Value / v.CountedSkus.Value, 4) : null,
        v.PlanningStartedUtc.HasValue ? (v.PlanningEndedUtc!.Value - v.PlanningStartedUtc.Value).TotalMinutes : null,
        v.CreatedBy, v.CreatedAtUtc);
}
