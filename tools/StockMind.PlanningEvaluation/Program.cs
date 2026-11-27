using System.Security.Cryptography;
using System.Text.Json;
using StockMind.Alerts.Application;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Forecasting.Application;

if (args.Length != 2) throw new ArgumentException("Uso: input.json output.json");
var inputBytes = await File.ReadAllBytesAsync(args[0]);
using var document = JsonDocument.Parse(inputBytes);
var root = document.RootElement;
var start = root.GetProperty("start").GetDateTime();
var results = new List<object>();
string[] policies = ["MINMAX", "LEGACY_EOQ", "COVERAGE_V2", "ADAPTIVE_V3"];
foreach (var item in root.GetProperty("cases").EnumerateArray())
foreach (var lead in root.GetProperty("leadTimesDays").EnumerateArray().Select(x => x.GetInt32()))
{
    var runs = new List<Result>();
    foreach (var policy in policies)
        runs.Add(await Run(item, lead, policy));
    if (runs.Select(x => x.Demand).Distinct().Count() != 1) throw new InvalidOperationException("Demanda no comparable.");
    results.Add(new { sku = item.GetProperty("sku").GetString(), leadTimeDays = lead, runs });
}
var totals = new Dictionary<string, object>();
foreach (var policy in policies)
{
    var records = allRuns.Where(r => r.Policy == policy).ToArray();
    totals[policy] = new { scenarios = records.Length, demand = records.Sum(r => r.Demand),
        unserved = records.Sum(r => r.Unserved), beforeFirstPossibleReceipt = records.Sum(r => r.BeforeFirstPossibleReceipt),
        afterFirstPossibleReceipt = records.Sum(r => r.AfterFirstPossibleReceipt), orders = records.Sum(r => r.Orders),
        totalCost = records.Sum(r => r.TotalCost), orderingCost = records.Sum(r => r.OrderingCost),
        holdingCost = records.Sum(r => r.HoldingCost), shortageCost = records.Sum(r => r.ShortageCost),
        meanInventoryValue = records.Average(r => r.AverageInventoryValue),
        meanExcessUnits = records.Average(r => r.AverageExcessUnits) };
}
var report = new { protocol = "planning-v3-synthetic-1", synthetic = true,
    inputSha256 = Convert.ToHexString(SHA256.HashData(inputBytes)).ToLowerInvariant(), results, totals,
    definitions = new {
        totalCost = "Ordering cost + daily holding cost + unserved units times declared unit margin. Excludes acquisition, cloud and human time.",
        excess = "Units above a fixed pre-test coverage threshold from training demand and delivery time, equal for all policies.",
        approval = "Orders are assumed approved immediately and arrive after fixed lead days. Pending-review protection is tested separately.",
        forecast = "Forecasts are produced by the production Python selector from past history, refreshed every two weeks; all policies share the same demand and initial stock.",
        legacy = "Forced EOQ and coverage V2 retain their original reorder point and safety stock. ADAPTIVE_V3 invokes the production planner.",
        startShortage = "Demand unserved before the first possible receipt, given shared initial stock, no initial incoming orders, and the declared lead days. Included in total cost and unserved; reported separately.",
        observation = "The simulator knows all synthetic demand, including unmet units. Operational sales alone can understate demand when stock is unavailable." } };
await File.WriteAllTextAsync(args[1], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(totals));

async Task<Result> Run(JsonElement item, int lead, string policy)
{
    var history = item.GetProperty("history").EnumerateArray().Select(x => x.GetDouble()).ToList();
    var actual = item.GetProperty("actual").EnumerateArray().Select(x => x.GetInt32()).ToArray();
    // Operational catalog SKUs are canonical uppercase, as returned by Python.
    var sku = item.GetProperty("sku").GetString()!.ToUpperInvariant();
    var unitCost = item.GetProperty("unitCost").GetDecimal();
    var margin = item.GetProperty("unitMargin").GetDecimal();
    var orderingCost = item.GetProperty("orderingCost").GetDecimal();
    var holding = item.GetProperty("annualHoldingCost").GetDecimal();
    var minimum = (int)Math.Ceiling(history.Average());
    var initial = minimum * 2;
    var stock = initial; var received = 0; var filled = 0;
    var incoming = new List<(int Day, int Quantity)>();
    var result = new Result { Policy = policy };
    var clock = new Clock(start);
    var reader = new Reader();
    var planner = new AlertUseCases(reader, clock);
    Forecast? forecast = null;
    var frozenExcessThreshold = minimum * (lead / 7d + 1) +
        1.645 * Math.Sqrt(history.Sum(v => Math.Pow(v - history.Average(), 2)) / (history.Count - 1)) * Math.Sqrt(lead / 7d);
    for (var day = 0; day < 84; day++)
    {
        clock.Now = start.AddDays(day);
        foreach (var receipt in incoming.Where(o => o.Day == day).ToArray())
        { stock += receipt.Quantity; received += receipt.Quantity; incoming.Remove(receipt); }
        if (day % 7 == 0 && day > 0) history.Add(actual[day / 7 - 1]);
        history = history.TakeLast(52).ToList();
        if (day % 14 == 0)
        {
            var source = item.GetProperty("forecasts").EnumerateArray().Single(x => x.GetProperty("atWeek").GetInt32() == day / 7).GetProperty("response");
            var response = JsonSerializer.Deserialize<AnalyticsForecast>(source.GetRawText(),
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })
                ?? throw new InvalidOperationException("Respuesta analítica vacía.");
            if (response.Selection is null || response.Selection.HistoryWeeks < 4)
                throw new InvalidOperationException("Contrato de selección no conservado.");
            if (response.Sku != sku)
                throw new InvalidOperationException("SKU analítico distinto del catálogo simulado.");
            forecast = new Forecast {
                Sku = response.Sku, Status = response.Status, Method = response.Method,
                Unit = response.Unit, CutoffDate = response.CutoffDate,
                HorizonWeeks = 4, FechaUtc = clock.Now,
                ModelVersion = response.ModelVersion, DatasetVersion = response.DatasetVersion, Selection = response.Selection,
                Forecasts = response.Forecasts.Select(w => new WeeklyForecast {
                    WeekStart = w.WeekStart, PredictedDemand = w.PredictedDemand }).ToList() };
        }
        var weekly = actual[day / 7];
        var demand = weekly / 7 + (day % 7 < weekly % 7 ? 1 : 0);
        var served = Math.Min(stock, demand); stock -= served; filled += served;
        result.Demand += demand; result.Unserved += demand - served;
        if (day < lead) result.BeforeFirstPossibleReceipt += demand - served;
        result.HoldingCost += stock * holding / 365m;
        result.InventorySum += stock * unitCost;
        result.ExcessSum += (decimal)Math.Max(0, stock - frozenExcessThreshold);
        reader.Value = new(sku, sku, sku, stock, minimum, lead, orderingCost, holding, 0.95,
            (int)history.Sum(), (decimal)history.Sum() * unitCost, history, forecast, incoming.Sum(x => x.Quantity));
        var quantity = 0;
        if (policy == "ADAPTIVE_V3")
            quantity = (await planner.ListAsync()).Items.SingleOrDefault()?.SuggestedQuantity ?? 0;
        else if (policy == "MINMAX")
            quantity = incoming.Count == 0 && stock <= minimum ? minimum * 2 - stock : 0;
        else
        {
            quantity = PreviousPolicyQuantity(policy, history, forecast!, clock.Now, lead, minimum, stock,
                reader.Value.ApprovedIncoming, orderingCost, holding);
        }
        if (quantity > 0) { incoming.Add((day + lead, quantity)); result.Orders++; result.OrderingCost += orderingCost; }
    }
    if (initial + received - filled != stock) throw new InvalidOperationException("Stock no conciliado.");
    result.ShortageCost = result.Unserved * margin;
    result.AverageInventoryValue = result.InventorySum / 84;
    result.AverageExcessUnits = result.ExcessSum / 84;
    result.EndingStock = stock; result.IncomingAtEnd = incoming.Sum(x => x.Quantity);
    allRuns.Add(result);
    return result;
}

static int PreviousPolicyQuantity(string policy, List<double> history, Forecast forecast, DateTime date,
    int lead, int minimum, int stock, int incoming, decimal ordering, decimal holding)
{
    var mean = history.Average();
    var safety = Math.Ceiling(1.645 * Math.Sqrt(history.Sum(x => Math.Pow(x - mean, 2)) /
        (history.Count - 1)) * Math.Sqrt(lead / 7d));
    var today = DateOnly.FromDateTime(date);
    var end = today.AddDays(lead);
    var weeks = forecast.Forecasts;
    var leadDemand = weeks[0].WeekStart <= today && weeks[^1].WeekStart.AddDays(7) >= end
        ? weeks.Sum(week =>
        {
            var from = Math.Max(today.DayNumber, week.WeekStart.DayNumber);
            var to = Math.Min(end.DayNumber, week.WeekStart.AddDays(7).DayNumber);
            return Math.Max(0, to - from) / 7d * week.PredictedDemand;
        })
        : mean * (lead / 7d);
    var reorder = (int)Math.Ceiling(leadDemand + safety);
    var trigger = Math.Max(minimum, reorder);
    var lot = (int)Math.Ceiling(Math.Sqrt(2d * history.Sum() * (double)ordering / (double)holding));
    if (policy == "LEGACY_EOQ")
        return incoming == 0 && stock <= trigger ? Math.Max(Math.Max(reorder - stock, 1), lot) : 0;
    var position = stock + incoming;
    var target = Math.Max(minimum, (int)Math.Ceiling(leadDemand + safety + mean * 28 / 7d));
    return position <= trigger ? Math.Min(Math.Max(0, target - position), Math.Max(trigger - position, lot)) : 0;
}

partial class Program { private static readonly List<Result> allRuns = []; }
sealed class Clock(DateTime initial) : TimeProvider { public DateTime Now = initial; public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc)); }
sealed class Reader : IProductStockReader {
    public ProductPlanningData Value = null!;
    public Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyCollection<ProductPlanningData>>([Value]);
}
sealed class Result {
    public string Policy { get; set; } = "";
    public int Demand { get; set; } public int Unserved { get; set; } public int Orders { get; set; }
    public int BeforeFirstPossibleReceipt { get; set; }
    public int AfterFirstPossibleReceipt => Unserved - BeforeFirstPossibleReceipt;
    public decimal OrderingCost { get; set; } public decimal HoldingCost { get; set; } public decimal ShortageCost { get; set; }
    public decimal TotalCost => OrderingCost + HoldingCost + ShortageCost;
    [System.Text.Json.Serialization.JsonIgnore] public decimal InventorySum { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public decimal ExcessSum { get; set; }
    public decimal AverageInventoryValue { get; set; } public decimal AverageExcessUnits { get; set; }
    public int EndingStock { get; set; } public int IncomingAtEnd { get; set; }
}
