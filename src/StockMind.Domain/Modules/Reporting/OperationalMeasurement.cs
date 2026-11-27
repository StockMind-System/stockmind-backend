namespace StockMind.Reporting.Domain;

public sealed class OperationalMeasurement
{
    public string Id { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string Study { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public bool Synthetic { get; set; }
    public DateTime PeriodStartUtc { get; set; }
    public DateTime PeriodEndUtc { get; set; }
    public long? DemandOpportunities { get; set; }
    public long? UnservedDemand { get; set; }
    public decimal? InventoryValue { get; set; }
    public decimal? ExcessValue { get; set; }
    public long? CountedSkus { get; set; }
    public long? MatchingSkus { get; set; }
    public DateTime? PlanningStartedUtc { get; set; }
    public DateTime? PlanningEndedUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}
