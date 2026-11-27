namespace StockMind.Application.Common;

public sealed record HistoryFilter(
    string? ProductId = null, DateOnly? From = null, DateOnly? To = null,
    string? State = null, string? Search = null)
{
    // Dates entered by the user are whole business days in Peru (UTC-5).
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? FromUtc => From is { } day ? PeruMidnight(day) : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? UntilUtc => To is { } day ? PeruMidnight(day.AddDays(1)) : null;

    public void Validate(params string[] allowedStates)
    {
        if (From.HasValue && To.HasValue && From > To)
            throw new ArgumentException("La fecha Desde no puede ser posterior a Hasta.");
        if (To == DateOnly.MaxValue)
            throw new ArgumentException("La fecha Hasta está fuera del intervalo permitido.");
        if (Search?.Length > 100 || ProductId?.Length > 100)
            throw new ArgumentException("La búsqueda no puede superar 100 caracteres.");
        if (!string.IsNullOrWhiteSpace(State) && !allowedStates.Contains(State, StringComparer.Ordinal))
            throw new ArgumentException("El estado o tipo seleccionado no es válido.");
    }

    private static DateTime PeruMidnight(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-5)).UtcDateTime;
}
