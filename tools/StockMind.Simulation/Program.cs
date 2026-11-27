using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using StockMind.Alerts.Application;
using StockMind.Application.Common;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Inventory.Application;
using StockMind.Inventory.Domain.Entities;
using StockMind.Reporting.Application;
using StockMind.Reporting.Domain;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var output = Path.GetFullPath(args.Last());
var annex = Directory.GetParent(output)!.FullName;
var protocolPath = Path.Combine(output,"protocolo.json");
var protocol = JsonDocument.Parse(await File.ReadAllTextAsync(protocolPath));
var sources = protocol.RootElement.GetProperty("fuentes");
foreach (var item in sources.EnumerateObject())
    Check(Hash(Path.Combine(annex,item.Name)) == item.Value.GetString(), "La fuente cambió después del protocolo.");
var demand = File.ReadAllLines(Path.Combine(annex,"dataset_sintetico.csv")).Skip(1).Select(line=>line.Split(',')).ToArray();
var predictions = File.ReadAllLines(Path.Combine(annex,"predicciones_evaluacion.csv")).Skip(1).Select(line=>line.Split(',')).ToArray();
var start = DateTime.SpecifyKind(DateTime.Parse(predictions.Min(row=>row[1]) ?? throw new InvalidOperationException("Faltan predicciones.")),DateTimeKind.Utc);
var skus = demand.Select(row=>row[0]).Distinct().Order().ToArray();
var costs = new[]{10m,15m,5m};var prices = new[]{20m,30m,10m};var ordering = new[]{5m,7m,3m};var holding = new[]{2m,3m,1m};
var definitions = skus.Select((sku,index)=>
{
    var history = demand.Where(row=>row[0]==sku && row[3]=="entrenamiento").Select(row=>double.Parse(row[2])).ToArray();
    var future = predictions.Where(row=>row[0]==sku).OrderBy(row=>row[1]).ToArray();
    var canonical = string.Join('|',demand.Where(row=>row[0]==sku && row[3]=="entrenamiento").Select(row=>$"{row[1]}:{double.Parse(row[2]):F6}"));
    var forecast = new Forecast
    {
        Id=$"SIM-FC-{sku}",Sku=sku,CutoffDate=DateOnly.FromDateTime(start.AddDays(-7)),HorizonWeeks=4,
        Unit="units",Method=future[0][5],ModelVersion="demand_model-weekly-demand-v1",
        DatasetVersion="sha256-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant()[..12],
        Status="valid",FechaUtc=start,
        Forecasts=future.Select(row=>new WeeklyForecast{WeekStart=DateOnly.Parse(row[1]),PredictedDemand=double.Parse(row[6])}).ToList()
    };
    return new Item(sku,history,future.Select(row=>int.Parse(row[2])).ToArray(),forecast,
        (int)Math.Ceiling(history.Average()),costs[index],prices[index],ordering[index],holding[index]);
}).ToArray();
Check(definitions.Length==3 && definitions.All(v=>v.History.Length==36 && v.WeeklyActual.Length==4),"Partición inesperada.");
if (args.Contains("--benchmark"))
{
    const int count=100,workers=4;
    var durations=new ConcurrentBag<double>();var wall=Stopwatch.StartNew();
    await Parallel.ForEachAsync(Enumerable.Range(0,count),new ParallelOptions{MaxDegreeOfParallelism=workers},async (i,ct)=>
    {
        var result=await Run($"LOAD-{i}",true);
        Check(result.Demand==definitions.Sum(v=>v.WeeklyActual.Sum()),"Demanda distinta bajo carga.");
        durations.Add(result.CpuMilliseconds);
    });
    wall.Stop();var sorted=durations.Order().ToArray();
    var benchmark=new{executedAtUtc=DateTime.UtcNow,scope="Carga de lógica en proceso; no prueba HTTP, UI o Azure",scenarios=count,maximumWorkers=workers,events=count*84,failures=0,elapsedMilliseconds=wall.Elapsed.TotalMilliseconds,p50Milliseconds=sorted[(int)Math.Ceiling(count*0.50)-1],p95Milliseconds=sorted[(int)Math.Ceiling(count*0.95)-1],processorCount=Environment.ProcessorCount,runtime=Environment.Version.ToString(),seed=20261111,protocolSha256=Hash(protocolPath)};
    await File.WriteAllTextAsync(Path.Combine(output,"carga_logica.json"),JsonSerializer.Serialize(benchmark,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine(JsonSerializer.Serialize(benchmark));
    return;
}
var baseline = await Run("BASE_MINMAX",false);
var stockmind = await Run("STOCKMIND",true);
var reference = stockmind.States.ToDictionary(v=>v.Item.Sku,v=>v.Stock);
var corrupted = reference.ToDictionary(k=>k.Key,v=>v.Value);
corrupted[skus[0]]+=2;corrupted[skus[1]]+=1;
var before = corrupted.ToDictionary(k=>k.Key,v=>v.Value);
var inventory = new InventoryAdapter(corrupted);
var inventoryCases = new InventoryUseCases(inventory);
foreach (var sku in skus.Where(sku=>corrupted[sku]!=reference[sku]))
    await inventoryCases.RegisterAsync(new(sku,MovementType.Ajuste,reference[sku],"Conciliación de conteo VIRTUAL SIM-1.0"),"operador-virtual-inventario","SIM-COUNT-"+sku);
var audit = (await inventoryCases.ListAsync()).Items;
Check(corrupted.All(v=>v.Value==reference[v.Key]),"Conciliación incompleta.");
Check(audit.Count==2 && audit.All(v=>v.PreviousStock is not null && v.NewStock==reference[v.ProductId] && v.CreatedBy=="operador-virtual-inventario" && v.Status=="Completed"),"Falta auditoría.");
var countRows=skus.Select(sku=>new {sku,referencia_virtual=reference[sku],saldo_antes=before[sku],diferencia=before[sku]-reference[sku],saldo_despues=corrupted[sku],actor="operador-virtual-inventario",origen="simulacion"}).ToArray();
var measurementStore = new MeasurementAdapter();
var measurements = new OperationalMeasurementUseCases(measurementStore);
var initialMatching=skus.Count(sku=>before[sku]==reference[sku]);
var baselineObservation=await Measure(baseline,"Before",initialMatching,"simulacion_documentada/eventos.csv:BASE_MINMAX");
var stockmindObservation=await Measure(stockmind,"After",skus.Length,"simulacion_documentada/eventos.csv:STOCKMIND y conteo.csv");
var again=await Measure(stockmind,"After",skus.Length,"simulacion_documentada/eventos.csv:STOCKMIND y conteo.csv");
Check(again==stockmindObservation && measurementStore.Values.Count==2,"Se duplicó la observación.");
Check(baseline.Opportunities==stockmind.Opportunities && baseline.Demand==stockmind.Demand,"Escenarios no comparables.");
Check(baselineObservation.StockoutRate is not null && stockmindObservation.StockoutRate is not null &&
    baselineObservation.ExcessRate is not null && stockmindObservation.ExcessRate is not null &&
    stockmindObservation.InventoryAccuracy==100 && stockmindObservation.PlanningMinutes is not null,"Indicadores incompletos.");
var timeBenefit=(baseline.PlanningSeconds-stockmind.PlanningSeconds)/3600m*15m;
var marginBenefit=stockmind.Margin-baseline.Margin;
var orderingBenefit=baseline.OrderingCost-stockmind.OrderingCost;
var holdingBenefit=baseline.HoldingCost-stockmind.HoldingCost;
var cloudPeriod=200m*28/30;
var netPeriod=timeBenefit+marginBenefit+orderingBenefit+holdingBenefit-cloudPeriod;
var netMonth=netPeriod*30/28;
var final = new
{
    protocol="SIM-1.0",executedAtUtc=DateTime.UtcNow,protocolSha256=Hash(protocolPath),synthetic=true,
    source="Aplicación real AlertUseCases, InventoryUseCases y OperationalMeasurementUseCases; adaptadores de laboratorio sin MongoDB. La integración MongoDB se acredita por los TRX previos de 61 casos.",
    virtualPeriodStartUtc=start,virtualPeriodEndUtc=start.AddDays(28),skus,
    baseline=Summary(baseline),stockmind=Summary(stockmind),observations=new[]{baselineObservation,stockmindObservation},
    count=new{beforeMatching=initialMatching,afterMatching=skus.Length,total=skus.Length,rows=countRows,audit},
    economics=new{currency="PEN",nature="Escenario condicionado; no ahorro ni ROI empresarial observados",timeAssumptionBenefit=timeBenefit,marginDifference=marginBenefit,orderingDifference=orderingBenefit,holdingDifference=holdingBenefit,cloudCostAssumption=cloudPeriod,net28Days=netPeriod,netMonthly=netMonth,roi12Months=(netMonth*12-17276)/17276,paybackMonths=netMonth>0?17276/netMonth:(decimal?)null,investmentAssumption=17276,cashLimitAssumption=660},
    acceptance=new{AC04=true,AC09=true,scope="Versión simulada; no trabajo de campo físico ni certificación del producto completo"},
    limits=new[]{"Demanda de tres SKU sintéticos y un solo horizonte de 28 días.","Los tiempos de planificación son parámetros de un modelo de actividades, no observaciones humanas. CPU real se registra aparte.","La conciliación corrige errores inyectados deliberadamente; no demuestra mejora real de exactitud empresarial.","Comparación paralela de políticas, no experimento causal antes/después.","No se generan firmas, participantes, satisfacción, videos ni despliegues ficticios."}
};
await File.WriteAllTextAsync(Path.Combine(output,"resultados.json"),JsonSerializer.Serialize(final,new JsonSerializerOptions{WriteIndented=true}));
var eventLines=new List<string>{"escenario,fecha_virtual,sku,demanda,atendida,no_atendida,stock_inicial,recepcion,stock_final,valor_inventario,valor_excedente,pedido,fuente_demanda,origen"};
eventLines.AddRange(baseline.Events.Concat(stockmind.Events).Select(e=>string.Join(',',e.Select(Csv))));
await File.WriteAllLinesAsync(Path.Combine(output,"eventos.csv"),eventLines);
await File.WriteAllLinesAsync(Path.Combine(output,"conteo.csv"),new[]{"sku,referencia_virtual,saldo_antes,diferencia,saldo_despues,actor,origen"}.Concat(countRows.Select(r=>$"{r.sku},{r.referencia_virtual},{r.saldo_antes},{r.diferencia},{r.saldo_despues},{r.actor},{r.origen}")));
Console.WriteLine(JsonSerializer.Serialize(new{baseline=baselineObservation,stockmind=stockmindObservation,economicNet28Days=netPeriod,AC04=true,AC09=true},new JsonSerializerOptions{WriteIndented=true}));

async Task<RunResult> Run(string name,bool useForecast)
{
    var clock=new SimulationClock(start);var states=definitions.Select(i=>new State(i,i.Minimum*2)).ToArray();
    var reader=new PlanningReader(states);var alerts=new AlertUseCases(reader,clock);var result=new RunResult(name,states);
    var watch=Stopwatch.StartNew();
    for(var day=0;day<28;day++)
    {
        var date=start.AddDays(day);clock.Now=date.AddHours(12);
        foreach(var state in states)
        {
            var opening=state.Stock;var arrived=state.Orders.Where(o=>o.Day==day).Sum(o=>o.Quantity);
            state.Stock+=arrived;state.Received+=arrived;state.Orders.RemoveAll(o=>o.Day==day);
            var weekly=state.Item.WeeklyActual[day/7];var requested=weekly/7+(day%7<weekly%7?1:0);
            var fulfilled=Math.Min(requested,state.Stock);state.Stock-=fulfilled;state.Filled+=fulfilled;
            result.Demand+=requested;result.Filled+=fulfilled;result.Margin+=fulfilled*(state.Item.Price-state.Item.Cost);
            if(requested>0){result.Opportunities++;if(fulfilled<requested)result.StockoutEvents++;}
            result.InventorySum+=state.Stock*state.Item.Cost;
            result.ExcessSum+=Math.Max(0,state.Stock-state.Item.Minimum*2)*state.Item.Cost;
            result.HoldingCost+=state.Stock*state.Item.HoldingCost/365m;
            result.Events.Add([name,date.ToString("yyyy-MM-dd"),state.Item.Sku,requested,fulfilled,requested-fulfilled,opening,arrived,state.Stock,state.Stock*state.Item.Cost,Math.Max(0,state.Stock-state.Item.Minimum*2)*state.Item.Cost,0,"historical","sintetico"]);
        }
        var suggestions=useForecast?(await alerts.ListAsync(pageSize:100)).Items.ToDictionary(a=>a.ProductId):[];
        foreach(var state in states)
        {
            var row=result.Events.Last(e=>Equals(e[2],state.Item.Sku));
            result.PlanningSeconds+=useForecast?30:135;
            if(state.Orders.Count>0)continue;
            int quantity;
            if(useForecast)
            {
                if(!suggestions.TryGetValue(state.Item.Sku,out var alert))continue;
                quantity=alert.SuggestedQuantity;row[12]=alert.DemandSource;
                if(alert.DemandSource=="Forecast")result.ForecastDecisions++;else result.HistoricalFallbacks++;
            }
            else quantity=state.Stock<=state.Item.Minimum?state.Item.Minimum*2-state.Stock:0;
            if(quantity<=0)continue;
            state.Orders.Add(new(day+7,quantity));row[11]=quantity;
            result.OrderCount++;result.OrderingCost+=state.Item.OrderingCost;result.PlanningSeconds+=60;
        }
    }
    watch.Stop();result.CpuMilliseconds=watch.Elapsed.TotalMilliseconds;
    foreach(var state in states)Check(state.Item.Minimum*2+state.Received-state.Filled==state.Stock,"Conservación de stock incumplida.");
    return result;
}
Task<MeasurementResponse> Measure(RunResult result,string phase,int matching,string evidence) => measurements.CreateAsync(
    new("TC-SIM-20261111","SIM-001,SIM-002,SIM-003 / protocolo SIM-1.0",phase,evidence,true,start,start.AddDays(28),result.Opportunities,result.StockoutEvents,
        result.InventorySum/28,result.ExcessSum/28,skus.Length,matching,start.AddHours(1),start.AddHours(1).AddSeconds((double)result.PlanningSeconds)),
    "operador-virtual-mediciones","SIM-OBS-"+result.Name);
object Summary(RunResult r)=>new{r.Name,r.Opportunities,r.StockoutEvents,r.Demand,r.Filled,UnservedUnits=r.Demand-r.Filled,AverageInventoryValue=r.InventorySum/28,AverageExcessValue=r.ExcessSum/28,r.OrderCount,r.OrderingCost,r.HoldingCost,r.Margin,ModeledPlanningMinutes=r.PlanningSeconds/60,r.CpuMilliseconds,r.ForecastDecisions,r.HistoricalFallbacks,FinalStock=r.States.ToDictionary(s=>s.Item.Sku,s=>s.Stock),OutstandingUnits=r.States.Sum(s=>s.Orders.Sum(o=>o.Quantity))};
static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
static string Csv(object? value){var s=Convert.ToString(value,CultureInfo.InvariantCulture)??"";return s.Contains(',')||s.Contains('"')?'"'+s.Replace("\"","\"\"")+'"':s;}

record Item(string Sku,double[] History,int[] WeeklyActual,Forecast Forecast,int Minimum,decimal Cost,decimal Price,decimal OrderingCost,decimal HoldingCost);
record Receipt(int Day,int Quantity);
sealed class State(Item item,int stock){public Item Item=item;public int Stock=stock;public int Received;public int Filled;public List<Receipt> Orders=[];}
sealed class RunResult(string name,State[] states)
{
    public string Name=name;public State[] States=states;public long Opportunities;public long StockoutEvents;public int Demand;public int Filled;public int OrderCount;public int ForecastDecisions;public int HistoricalFallbacks;
    public decimal InventorySum;public decimal ExcessSum;public decimal HoldingCost;public decimal OrderingCost;public decimal Margin;public decimal PlanningSeconds;public double CpuMilliseconds;public List<object[]> Events=[];
}
sealed class SimulationClock(DateTime value):TimeProvider{public DateTime Now=value;public override DateTimeOffset GetUtcNow()=>new(Now);}
sealed class PlanningReader(State[] states):IProductStockReader
{
    public Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken cancellationToken=default)=>Task.FromResult<IReadOnlyCollection<ProductPlanningData>>(states.Select(s=>new ProductPlanningData(s.Item.Sku,s.Item.Sku,s.Item.Sku,s.Stock,s.Item.Minimum,7,s.Item.OrderingCost,s.Item.HoldingCost,0.95,(int)s.Item.History.Sum(),(decimal)s.Item.History.Sum()*s.Item.Price,s.Item.History,s.Item.Forecast)).ToArray());
}
sealed class InventoryAdapter(Dictionary<string,int> balances):IInventoryRepository
{
    private readonly List<InventoryMovement> values=[];private readonly HashSet<string> operations=[];
    public Task<PageData<InventoryMovement>> ListAsync(int skip,int take,CancellationToken cancellationToken=default, HistoryFilter? filters = null)=>Task.FromResult(new PageData<InventoryMovement>(values.Skip(skip).Take(take).ToArray(),values.Count));
    public Task CreateAsync(InventoryMovement movement,string operationId,string fingerprint,CancellationToken cancellationToken=default)
    {
        if(!operations.Add(operationId))return Task.CompletedTask;
        movement.PreviousStock=balances[movement.ProductoId];movement.NewStock=movement.Cantidad;movement.Status="Completed";
        balances[movement.ProductoId]=movement.Cantidad;values.Add(movement);return Task.CompletedTask;
    }
}
sealed class MeasurementAdapter:IOperationalMeasurementStore
{
    public List<OperationalMeasurement> Values=[];
    public Task<OperationalMeasurement?> FindAsync(string id,CancellationToken ct=default)=>Task.FromResult(Values.SingleOrDefault(v=>v.Id==id));
    public Task<bool> TryInsertAsync(OperationalMeasurement value,CancellationToken ct=default){if(Values.Any(v=>v.Id==value.Id))return Task.FromResult(false);Values.Add(value);return Task.FromResult(true);}
    public Task<PageData<OperationalMeasurement>> ListAsync(string? study,string? scope,bool? synthetic,int skip,int take,CancellationToken ct=default)=>Task.FromResult(new PageData<OperationalMeasurement>(Values.Skip(skip).Take(take).ToArray(),Values.Count));
}
