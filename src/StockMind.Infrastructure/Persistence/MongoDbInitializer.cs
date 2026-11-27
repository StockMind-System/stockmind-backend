using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;
using StockMind.Inventory.Domain.Entities;
using StockMind.Sales.Domain.Entities;
using StockMind.Purchasing.Domain.Entities;
using StockMind.Reporting.Domain;

namespace StockMind.Infrastructure.Persistence;

public sealed class SeedDataSettings
{
    public const string SectionName = "SeedData";
    public bool Enabled { get; set; }
    public int RandomSeed { get; set; } = 202610;
    public string Version { get; set; } = "2026.10";
    public string DefaultPassword { get; set; } = "StockMind-123";
}

public interface IMongoDbInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
}

internal sealed class MongoDbInitializer(
    IMongoDatabase database,
    IPasswordHasher passwordHasher,
    IOptions<SeedDataSettings> seedOptions,
    ILogger<MongoDbInitializer> logger) : IMongoDbInitializer
{
    private readonly SeedDataSettings _seed = seedOptions.Value;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await CreateIndexesAsync(ct);
        await SeedNavigationCatalogAsync(ct);
        if (!_seed.Enabled)
        {
            logger.LogInformation("La carga de datos sinteticos esta deshabilitada.");
            return;
        }

        var categories = CreateCategories();
        var products = CreateProducts();
        var sales = CreateSales(products);
        await SeedWhenEmptyAsync("categorias", categories, ct);
        await SeedWhenEmptyAsync("productos", products, ct);
        await SeedWhenEmptyAsync("usuarios", CreateUsers(), ct);
        await SeedWhenEmptyAsync("movimientos_inventario", CreateMovements(products, sales), ct);
        await SeedWhenEmptyAsync("ventas", sales, ct);
        await SeedWhenEmptyAsync("predicciones", CreateForecasts(products), ct);
        await RepairSyntheticReplenishmentAsync(products, ct);
        await RepairSyntheticMovementStatusesAsync(CreateMovements(products, sales), ct);

        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        var document = new BsonDocument
        {
            ["_id"] = "synthetic-seed",
            ["version"] = _seed.Version,
            ["randomSeed"] = _seed.RandomSeed,
            ["isSynthetic"] = true,
            ["businessTimeZone"] = "America/Lima",
            ["generatedAtUtc"] = new DateTime(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc)
        };
        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", "synthetic-seed"),
            document,
            new ReplaceOptions { IsUpsert = true },
            ct);

        logger.LogInformation(
            "Datos sinteticos StockMind disponibles. Version {Version}, semilla {RandomSeed}.",
            _seed.Version,
            _seed.RandomSeed);
    }

    private async Task CreateIndexesAsync(CancellationToken ct)
    {
        await database.GetCollection<Product>("productos").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<Product>(
                Builders<Product>.IndexKeys.Ascending(x => x.Sku),
                new CreateIndexOptions { Name = "ux_productos_sku", Unique = true }),
            new CreateIndexModel<Product>(
                Builders<Product>.IndexKeys.Ascending(x => x.CategoriaId).Ascending(x => x.Activo),
                new CreateIndexOptions { Name = "ix_productos_categoria_activo" })
        ], ct);

        await database.GetCollection<Category>("categorias").Indexes.CreateOneAsync(
            new CreateIndexModel<Category>(
                Builders<Category>.IndexKeys.Ascending(x => x.Nombre),
                new CreateIndexOptions { Name = "ux_categorias_nombre", Unique = true }),
            cancellationToken: ct);

        await database.GetCollection<User>("usuarios").Indexes.CreateOneAsync(
            new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(x => x.Email),
                new CreateIndexOptions { Name = "ux_usuarios_email", Unique = true }),
            cancellationToken: ct);

        await database.GetCollection<Role>("roles").Indexes.CreateOneAsync(
            new CreateIndexModel<Role>(
                Builders<Role>.IndexKeys.Ascending(role => role.Code),
                new CreateIndexOptions { Name = "ux_roles_codigo", Unique = true }),
            cancellationToken: ct);

        await database.GetCollection<NavigationModule>("modulos").Indexes.CreateOneAsync(
            new CreateIndexModel<NavigationModule>(
                Builders<NavigationModule>.IndexKeys
                    .Ascending(x => x.Active)
                    .Ascending(x => x.Order),
                new CreateIndexOptions { Name = "ix_modulos_activo_orden" }),
            cancellationToken: ct);

        await database.GetCollection<NavigationSubmodule>("submodulos").Indexes.CreateOneAsync(
            new CreateIndexModel<NavigationSubmodule>(
                Builders<NavigationSubmodule>.IndexKeys
                    .Ascending(x => x.ModuleId)
                    .Ascending(x => x.Active)
                    .Ascending(x => x.Order),
                new CreateIndexOptions { Name = "ix_submodulos_modulo_activo_orden" }),
            cancellationToken: ct);

        await database.GetCollection<NavigationView>("vistas").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<NavigationView>(
                Builders<NavigationView>.IndexKeys.Ascending(x => x.Route),
                new CreateIndexOptions { Name = "ux_vistas_ruta", Unique = true }),
            new CreateIndexModel<NavigationView>(
                Builders<NavigationView>.IndexKeys
                    .Ascending(x => x.SubmoduleId)
                    .Ascending(x => x.Active)
                    .Ascending(x => x.Order),
                new CreateIndexOptions { Name = "ix_vistas_submodulo_activo_orden" })
        ], ct);

        await database.GetCollection<NavigationAction>("acciones").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<NavigationAction>(
                Builders<NavigationAction>.IndexKeys
                    .Ascending(x => x.ViewId)
                    .Ascending(x => x.Code),
                new CreateIndexOptions { Name = "ux_acciones_vista_codigo", Unique = true }),
            new CreateIndexModel<NavigationAction>(
                Builders<NavigationAction>.IndexKeys
                    .Ascending(x => x.ViewId)
                    .Ascending(x => x.Active)
                    .Ascending(x => x.Order),
                new CreateIndexOptions { Name = "ix_acciones_vista_activo_orden" })
        ], ct);

        await database.GetCollection<AuthenticationSession>("sesiones_autenticacion").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<AuthenticationSession>(
                Builders<AuthenticationSession>.IndexKeys.Ascending(x => x.TokenId),
                new CreateIndexOptions { Name = "ux_sesiones_token_id", Unique = true }),
            new CreateIndexModel<AuthenticationSession>(
                Builders<AuthenticationSession>.IndexKeys
                    .Ascending(x => x.ClosedAtUtc)
                    .Ascending(x => x.IdleExpiresAtUtc)
                    .Ascending(x => x.TokenExpiresAtUtc)
                    .Ascending(x => x.AbsoluteExpiresAtUtc),
                new CreateIndexOptions { Name = "ix_sesiones_estado_expiracion" })
        ], ct);

        await database.GetCollection<AuthenticationAuditEntry>("auditoria_autenticacion").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<AuthenticationAuditEntry>(
                Builders<AuthenticationAuditEntry>.IndexKeys
                    .Ascending(x => x.SessionId)
                    .Descending(x => x.OccurredAtUtc),
                new CreateIndexOptions { Name = "ix_auditoria_sesion_fecha" }),
            new CreateIndexModel<AuthenticationAuditEntry>(
                Builders<AuthenticationAuditEntry>.IndexKeys
                    .Ascending(x => x.Email)
                    .Descending(x => x.OccurredAtUtc),
                new CreateIndexOptions { Name = "ix_auditoria_email_fecha" })
        ], ct);

        await database.GetCollection<Sale>("ventas").Indexes.CreateOneAsync(
            new CreateIndexModel<Sale>(
                Builders<Sale>.IndexKeys.Descending(x => x.FechaUtc),
                new CreateIndexOptions { Name = "ix_ventas_fecha" }),
            cancellationToken: ct);

        await database.GetCollection<Purchase>("compras").Indexes.CreateManyAsync(
        [
            new CreateIndexModel<Purchase>(
                Builders<Purchase>.IndexKeys.Ascending(x => x.DocumentNumber),
                new CreateIndexOptions { Name = "ux_compras_documento", Unique = true }),
            new CreateIndexModel<Purchase>(
                Builders<Purchase>.IndexKeys.Descending(x => x.CreatedAtUtc),
                new CreateIndexOptions { Name = "ix_compras_fecha" })
        ], ct);

        await database.GetCollection<InventoryMovement>("movimientos_inventario").Indexes.CreateOneAsync(
            new CreateIndexModel<InventoryMovement>(
                Builders<InventoryMovement>.IndexKeys
                    .Ascending(x => x.ProductoId)
                    .Descending(x => x.FechaUtc),
                new CreateIndexOptions { Name = "ix_movimientos_producto_fecha" }),
            cancellationToken: ct);

        await database.GetCollection<Forecast>("predicciones").Indexes.CreateOneAsync(
            new CreateIndexModel<Forecast>(
                Builders<Forecast>.IndexKeys
                    .Ascending(x => x.Sku)
                    .Descending(x => x.CutoffDate),
                new CreateIndexOptions { Name = "ix_predicciones_sku_corte" }),
            cancellationToken: ct);

        await database.GetCollection<OperationalMeasurement>("mediciones_operativas").Indexes.CreateOneAsync(
            new CreateIndexModel<OperationalMeasurement>(
                Builders<OperationalMeasurement>.IndexKeys.Ascending(x => x.Study).Ascending(x => x.Scope)
                    .Ascending(x => x.Synthetic).Descending(x => x.PeriodEndUtc),
                new CreateIndexOptions { Name = "ix_mediciones_estudio_alcance_origen_periodo" }),
            cancellationToken: ct);
    }

    private async Task RepairSyntheticMovementStatusesAsync(IReadOnlyCollection<InventoryMovement> defaults, CancellationToken ct)
    {
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        var marker = await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", "synthetic-seed") &
            Builders<BsonDocument>.Filter.Eq("isSynthetic", true) &
            Builders<BsonDocument>.Filter.Eq("randomSeed", _seed.RandomSeed) &
            Builders<BsonDocument>.Filter.Eq("version", _seed.Version)).AnyAsync(ct);
        if (!marker) return;
        var movements = database.GetCollection<InventoryMovement>("movimientos_inventario");
        var raw = database.GetCollection<BsonDocument>("movimientos_inventario");
        var filter = Builders<InventoryMovement>.Filter;
        foreach (var expected in defaults)
        {
            // Confirm only an exact original demo record, never arbitrary legacy
            // entries, processing operations, or records modified after seeding.
            var candidate = filter.Eq(x => x.Id, expected.Id) &
                filter.Eq(x => x.ProductoId, expected.ProductoId) & filter.Eq(x => x.Tipo, expected.Tipo) &
                filter.Eq(x => x.Cantidad, expected.Cantidad) & filter.Eq(x => x.Motivo, expected.Motivo) &
                filter.Eq(x => x.FechaUtc, expected.FechaUtc) & filter.Exists(x => x.Status, false);
            var existing = await movements.Find(candidate).FirstOrDefaultAsync(ct);
            if (existing is null) continue;
            var before = await raw.Find(Builders<BsonDocument>.Filter.Eq("_id", expected.Id)).SingleAsync(ct);
            var auditId = "synthetic-movement-status-v1:" + expected.Id;
            // Retain the original document before updating it. Intent and result
            // are separate on standalone MongoDB; they do not claim a transaction.
            await metadata.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", auditId),
                Builders<BsonDocument>.Update.SetOnInsert("isSynthetic", true)
                    .SetOnInsert("before", before).SetOnInsert("plannedStatus", "Completed")
                    .SetOnInsert("plannedAtUtc", DateTime.UtcNow).SetOnInsert("applied", false),
                new UpdateOptions { IsUpsert = true }, ct);
            var result = await movements.UpdateOneAsync(candidate,
                Builders<InventoryMovement>.Update.Set(x => x.Status, "Completed"), cancellationToken: ct);
            if (result.ModifiedCount == 1)
                await metadata.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", auditId),
                    Builders<BsonDocument>.Update.Set("applied", true).Set("appliedAtUtc", DateTime.UtcNow), cancellationToken: ct);
        }
    }

    private async Task RepairSyntheticReplenishmentAsync(IReadOnlyCollection<Product> defaults, CancellationToken ct)
    {
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        var syntheticMarker = Builders<BsonDocument>.Filter.Eq("_id", "synthetic-seed") &
            Builders<BsonDocument>.Filter.Eq("isSynthetic", true);
        // Existing records are repaired only when their database already identifies this dataset as synthetic.
        // A new database receives complete products from CreateProducts and needs no repair.
        if (!await metadata.Find(syntheticMarker).AnyAsync(ct)) return;

        var products = database.GetCollection<Product>("productos");
        var filter = Builders<Product>.Filter;
        foreach (var expected in defaults)
        {
            var identity = filter.Eq(product => product.Id, expected.Id) & filter.Eq(product => product.Sku, expected.Sku);
            var fields = new[]
            {
                (Name: nameof(Product.OrderingCost), Value: expected.OrderingCost!.Value),
                (Name: nameof(Product.AnnualHoldingCost), Value: expected.AnnualHoldingCost!.Value)
            };
            foreach (var field in fields)
            {
                var missing = filter.Eq<decimal?>(field.Name, null) | filter.Lte<decimal?>(field.Name, 0m);
                var previous = await products.FindOneAndUpdateAsync<Product>(identity & missing,
                    Builders<Product>.Update.Set(field.Name, field.Value),
                    new FindOneAndUpdateOptions<Product, Product> { ReturnDocument = ReturnDocument.Before }, ct);
                if (previous is null) continue;
                var oldValue = field.Name == nameof(Product.OrderingCost) ? previous.OrderingCost : previous.AnnualHoldingCost;
                var entry = new BsonDocument
                {
                    ["productId"] = previous.Id, ["sku"] = previous.Sku, ["field"] = field.Name,
                    ["before"] = oldValue.HasValue ? (BsonValue)new BsonDecimal128(oldValue.Value) : BsonNull.Value,
                    ["after"] = new BsonDecimal128(field.Value), ["appliedAtUtc"] = DateTime.UtcNow
                };
                await metadata.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", "synthetic-replenishment-repair-v1"),
                    Builders<BsonDocument>.Update
                        .SetOnInsert("isSynthetic", true)
                        .SetOnInsert("assumptions", "Valores del catálogo de demostración: S/ 25 por pedido; mantenimiento anual = máximo de 20 % del precio inicial y S/ 0,50. No son costos empresariales observados.")
                        .Push("changes", entry), new UpdateOptions { IsUpsert = true }, ct);
                logger.LogInformation("Costo de reposición sintético completado: {Sku}, {Field}, {Value}.", previous.Sku, field.Name, field.Value);
            }
        }
    }

    private async Task SeedWhenEmptyAsync<T>(
        string collectionName,
        IReadOnlyCollection<T> items,
        CancellationToken ct)
    {
        var collection = database.GetCollection<T>(collectionName);
        if (await collection.CountDocumentsAsync(FilterDefinition<T>.Empty, cancellationToken: ct) > 0)
            return;

        await collection.InsertManyAsync(items, cancellationToken: ct);
        logger.LogInformation(
            "Coleccion {CollectionName} inicializada con {ItemCount} registros sinteticos.",
            collectionName,
            items.Count);
    }

    private async Task SeedNavigationCatalogAsync(CancellationToken ct)
    {
        await SeedReferenceWhenEmptyAsync("modulos", CreateNavigationModules(), ct);
        await SeedReferenceWhenEmptyAsync("submodulos", CreateNavigationSubmodules(), ct);
        await SeedReferenceWhenEmptyAsync("vistas", CreateNavigationViews(), ct);
        await SeedReferenceWhenEmptyAsync("acciones", CreateNavigationActions(), ct);
        await SeedReferenceWhenEmptyAsync("roles", CreateRoles(), ct);
        await MigratePlanningNavigationAsync(ct);
        await MigrateInventoryNavigationAsync(ct);
        await MigrateAccessManagementAsync(ct);
        await MigrateUserPasswordResetAsync(ct);
        await MigrateBuiltInRolePermissionsAsync(ct);
        await MigratePurchasingNavigationAsync(ct);
    }

    private async Task MigratePurchasingNavigationAsync(CancellationToken ct)
    {
        const string migrationId = "navigation-purchasing-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId)).AnyAsync(ct))
            return;

        var views = database.GetCollection<NavigationView>("vistas");
        var purchaseView = CreateNavigationView(
            "view-purchases", "sub-operation-commercial", "Compras", "/compras", 2);
        await views.ReplaceOneAsync(
            view => view.Id == purchaseView.Id,
            purchaseView,
            new ReplaceOptions { IsUpsert = true }, ct);

        var actions = database.GetCollection<NavigationAction>("acciones");
        foreach (var action in CreateNavigationActions().Where(item => item.ViewId == purchaseView.Id))
            await actions.ReplaceOneAsync(
                item => item.Id == action.Id, action,
                new ReplaceOptions { IsUpsert = true }, ct);

        var roles = database.GetCollection<Role>("roles");
        await roles.UpdateOneAsync(
            role => role.Code == "ADMIN",
            Builders<Role>.Update.AddToSetEach(role => role.ActionIds, new[]
            {
                StockMindPermissions.PurchasesView, StockMindPermissions.PurchasesCreate,
                StockMindPermissions.PurchasesReview, StockMindPermissions.PurchasesReceive
            }), cancellationToken: ct);
        await roles.UpdateOneAsync(
            role => role.Code == "USER",
            Builders<Role>.Update.AddToSetEach(role => role.ActionIds, new[]
            {
                StockMindPermissions.PurchasesView, StockMindPermissions.PurchasesCreate,
                StockMindPermissions.PurchasesReceive
            }), cancellationToken: ct);

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument { ["_id"] = migrationId, ["appliedAtUtc"] = DateTime.UtcNow },
            new ReplaceOptions { IsUpsert = true }, ct);
    }

    private async Task MigratePlanningNavigationAsync(CancellationToken ct)
    {
        const string migrationId = "navigation-planning-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId))
            .AnyAsync(ct))
            return;

        var modules = database.GetCollection<NavigationModule>("modulos");
        await modules.UpdateOneAsync(
            module => module.Id == "module-control",
            Builders<NavigationModule>.Update
                .Set(module => module.Name, "Planificación")
                .Set(module => module.Icon, "bars")
                .Set(module => module.Order, 3),
            cancellationToken: ct);
        await modules.UpdateOneAsync(
            module => module.Id == "module-intelligence",
            Builders<NavigationModule>.Update.Set(module => module.Active, false),
            cancellationToken: ct);
        await modules.UpdateOneAsync(
            module => module.Id == "module-admin",
            Builders<NavigationModule>.Update.Set(module => module.Order, 4),
            cancellationToken: ct);

        var submodules = database.GetCollection<NavigationSubmodule>("submodulos");
        await UpdateSubmoduleAsync(submodules, "sub-control-supply", "Reposición", 1, ct);
        await UpdateSubmoduleAsync(submodules, "sub-control-management", "Indicadores", 2, ct);
        await UpdateSubmoduleAsync(submodules, "sub-intelligence-forecast", "Demanda futura", 3, ct);
        await UpdateSubmoduleAsync(submodules, "sub-intelligence-analysis", "Precisión", 4, ct);

        var views = database.GetCollection<NavigationView>("vistas");
        await UpdateViewNameAsync(views, "view-alerts", "Alertas de stock", ct);
        await UpdateViewNameAsync(views, "view-reports", "Reportes operativos", ct);
        await UpdateViewNameAsync(views, "view-forecast", "Pronóstico de demanda", ct);
        await UpdateViewNameAsync(views, "view-analytics", "Evaluación del modelo", ct);

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument
            {
                ["_id"] = migrationId,
                ["appliedAtUtc"] = DateTime.UtcNow
            },
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    private static Task UpdateSubmoduleAsync(
        IMongoCollection<NavigationSubmodule> collection,
        string id,
        string name,
        int order,
        CancellationToken ct) =>
        collection.UpdateOneAsync(
            submodule => submodule.Id == id,
            Builders<NavigationSubmodule>.Update
                .Set(submodule => submodule.ModuleId, "module-control")
                .Set(submodule => submodule.Name, name)
                .Set(submodule => submodule.Order, order),
            cancellationToken: ct);

    private static Task UpdateViewNameAsync(
        IMongoCollection<NavigationView> collection,
        string id,
        string name,
        CancellationToken ct) =>
        collection.UpdateOneAsync(
            view => view.Id == id,
            Builders<NavigationView>.Update.Set(view => view.Name, name),
            cancellationToken: ct);

    private async Task MigrateInventoryNavigationAsync(CancellationToken ct)
    {
        const string migrationId = "navigation-inventory-clarity-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId))
            .AnyAsync(ct))
            return;

        var submodules = database.GetCollection<NavigationSubmodule>("submodulos");
        await submodules.UpdateOneAsync(
            submodule => submodule.Id == "sub-operation-inventory",
            Builders<NavigationSubmodule>.Update.Set(submodule => submodule.Name, "Control de stock"),
            cancellationToken: ct);

        var views = database.GetCollection<NavigationView>("vistas");
        await UpdateViewNameAsync(views, "view-inventory", "Movimientos de stock", ct);

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument
            {
                ["_id"] = migrationId,
                ["appliedAtUtc"] = DateTime.UtcNow
            },
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    private async Task MigrateAccessManagementAsync(CancellationToken ct)
    {
        const string migrationId = "navigation-access-management-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId))
            .AnyAsync(ct))
            return;

        var views = database.GetCollection<NavigationView>("vistas");
        var rolesView = CreateNavigationView(
            "view-roles", "sub-admin-security", "Roles y permisos", "/roles", 2, "ADMIN");
        await views.ReplaceOneAsync(
            view => view.Id == rolesView.Id,
            rolesView,
            new ReplaceOptions { IsUpsert = true },
            ct);

        var actions = database.GetCollection<NavigationAction>("acciones");
        var addedActions = new[]
        {
            CreateNavigationAction("action-analytics-create", "view-analytics", "CREATE", "Evaluar modelo", 2),
            CreateNavigationAction("action-roles-view", "view-roles", "VIEW", "Ver roles", 1, "ADMIN"),
            CreateNavigationAction("action-roles-create", "view-roles", "CREATE", "Crear rol", 2, "ADMIN"),
            CreateNavigationAction("action-roles-update", "view-roles", "UPDATE", "Editar rol", 3, "ADMIN"),
            CreateNavigationAction("action-roles-status", "view-roles", "STATUS", "Cambiar estado", 4, "ADMIN")
        };
        foreach (var action in addedActions)
            await actions.ReplaceOneAsync(
                item => item.Id == action.Id,
                action,
                new ReplaceOptions { IsUpsert = true },
                ct);

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument
            {
                ["_id"] = migrationId,
                ["appliedAtUtc"] = DateTime.UtcNow
            },
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    private async Task MigrateUserPasswordResetAsync(CancellationToken ct)
    {
        const string migrationId = "users-dni-password-reset-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId)).AnyAsync(ct))
            return;

        var action = CreateNavigationAction(
            StockMindPermissions.UsersPasswordReset,
            "view-users",
            "RESET_PASSWORD",
            "Restablecer contraseña",
            5,
            "ADMIN");
        await database.GetCollection<NavigationAction>("acciones").ReplaceOneAsync(
            item => item.Id == action.Id,
            action,
            new ReplaceOptions { IsUpsert = true },
            ct);

        await database.GetCollection<Role>("roles").UpdateOneAsync(
            role => role.Code == "ADMIN",
            Builders<Role>.Update.AddToSet(role => role.ActionIds, StockMindPermissions.UsersPasswordReset),
            cancellationToken: ct);

        var users = database.GetCollection<User>("usuarios");
        var demoDnis = new Dictionary<string, string>
        {
            ["user-admin"] = "70000001",
            ["user-sales"] = "70000002",
            ["user-inventory"] = "70000003",
            ["user-analyst"] = "70000004"
        };
        foreach (var item in demoDnis)
        {
            var missingDni = Builders<User>.Filter.Or(
                Builders<User>.Filter.Eq(user => user.Dni, string.Empty),
                Builders<User>.Filter.Exists(user => user.Dni, false));
            await users.UpdateOneAsync(
                Builders<User>.Filter.And(
                    Builders<User>.Filter.Eq(user => user.Id, item.Key),
                    missingDni),
                Builders<User>.Update.Set(user => user.Dni, item.Value),
                cancellationToken: ct);
        }

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument { ["_id"] = migrationId, ["appliedAtUtc"] = DateTime.UtcNow },
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    private async Task MigrateBuiltInRolePermissionsAsync(CancellationToken ct)
    {
        const string migrationId = "roles-built-in-permissions-v1";
        var metadata = database.GetCollection<BsonDocument>("metadata_sistema");
        if (await metadata.Find(Builders<BsonDocument>.Filter.Eq("_id", migrationId)).AnyAsync(ct))
            return;

        var roles = database.GetCollection<Role>("roles");
        foreach (var defaultRole in CreateRoles())
        {
            var update = Builders<Role>.Update
                .SetOnInsert(role => role.Id, defaultRole.Id)
                .SetOnInsert(role => role.Name, defaultRole.Name)
                .SetOnInsert(role => role.Description, defaultRole.Description)
                .SetOnInsert(role => role.Active, true)
                .AddToSetEach(role => role.ActionIds, defaultRole.ActionIds);
            await roles.UpdateOneAsync(
                role => role.Code == defaultRole.Code,
                update,
                new UpdateOptions { IsUpsert = true },
                ct);
        }

        await metadata.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", migrationId),
            new BsonDocument { ["_id"] = migrationId, ["appliedAtUtc"] = DateTime.UtcNow },
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    private async Task SeedReferenceWhenEmptyAsync<T>(
        string collectionName,
        IReadOnlyCollection<T> items,
        CancellationToken ct)
    {
        var collection = database.GetCollection<T>(collectionName);
        if (await collection.CountDocumentsAsync(FilterDefinition<T>.Empty, cancellationToken: ct) > 0)
            return;

        await collection.InsertManyAsync(items, cancellationToken: ct);
        logger.LogInformation(
            "Catalogo {CollectionName} inicializado con {ItemCount} registros.",
            collectionName,
            items.Count);
    }

    private static IReadOnlyCollection<NavigationModule> CreateNavigationModules() =>
    [
        new() { Id = "module-home", Name = "Inicio", Icon = "grid", Order = 1 },
        new() { Id = "module-operation", Name = "Operación", Icon = "box", Order = 2 },
        new() { Id = "module-control", Name = "Planificación", Icon = "bars", Order = 3 },
        new() { Id = "module-admin", Name = "Administración", Icon = "user", Order = 4 }
    ];

    private static IReadOnlyCollection<NavigationSubmodule> CreateNavigationSubmodules() =>
    [
        new() { Id = "sub-home-general", ModuleId = "module-home", Name = "General", Order = 1 },
        new() { Id = "sub-operation-commercial", ModuleId = "module-operation", Name = "Comercial", Order = 1 },
        new() { Id = "sub-operation-catalog", ModuleId = "module-operation", Name = "Catálogo", Order = 2 },
        new() { Id = "sub-operation-inventory", ModuleId = "module-operation", Name = "Control de stock", Order = 3 },
        new() { Id = "sub-control-supply", ModuleId = "module-control", Name = "Reposición", Order = 1 },
        new() { Id = "sub-control-management", ModuleId = "module-control", Name = "Indicadores", Order = 2 },
        new() { Id = "sub-intelligence-forecast", ModuleId = "module-control", Name = "Demanda futura", Order = 3 },
        new() { Id = "sub-intelligence-analysis", ModuleId = "module-control", Name = "Precisión", Order = 4 },
        new() { Id = "sub-admin-security", ModuleId = "module-admin", Name = "Seguridad", Order = 1 }
    ];

    private static IReadOnlyCollection<NavigationView> CreateNavigationViews() =>
    [
        CreateNavigationView("view-dashboard", "sub-home-general", "Resumen", "/dashboard", 1),
        CreateNavigationView("view-sales", "sub-operation-commercial", "Ventas", "/ventas", 1),
        CreateNavigationView("view-purchases", "sub-operation-commercial", "Compras", "/compras", 2),
        CreateNavigationView("view-products", "sub-operation-catalog", "Productos", "/productos", 1),
        CreateNavigationView("view-inventory", "sub-operation-inventory", "Movimientos de stock", "/inventario", 1),
        CreateNavigationView("view-alerts", "sub-control-supply", "Alertas de stock", "/alertas", 1),
        CreateNavigationView("view-reports", "sub-control-management", "Reportes operativos", "/reportes", 1),
        CreateNavigationView("view-forecast", "sub-intelligence-forecast", "Pronóstico de demanda", "/predicciones", 1),
        CreateNavigationView("view-analytics", "sub-intelligence-analysis", "Evaluación del modelo", "/analitica", 1),
        CreateNavigationView("view-users", "sub-admin-security", "Usuarios", "/usuarios", 1, "ADMIN"),
        CreateNavigationView("view-roles", "sub-admin-security", "Roles y permisos", "/roles", 2, "ADMIN")
    ];

    private static NavigationView CreateNavigationView(
        string id,
        string submoduleId,
        string name,
        string route,
        int order,
        params string[] requiredRoles) => new()
    {
        Id = id,
        SubmoduleId = submoduleId,
        Name = name,
        Route = route,
        Order = order,
        RequiredRoles = [.. requiredRoles]
    };

    private static IReadOnlyCollection<NavigationAction> CreateNavigationActions() =>
    [
        CreateNavigationAction("action-dashboard-view", "view-dashboard", "VIEW", "Ver resumen", 1),
        CreateNavigationAction("action-sales-view", "view-sales", "VIEW", "Ver ventas", 1),
        CreateNavigationAction("action-sales-create", "view-sales", "CREATE", "Registrar venta", 2),
        CreateNavigationAction("action-purchases-view", "view-purchases", "VIEW", "Ver compras", 1),
        CreateNavigationAction("action-purchases-create", "view-purchases", "CREATE", "Registrar compra", 2),
        CreateNavigationAction("action-purchases-review", "view-purchases", "REVIEW", "Aprobar o rechazar compra", 3),
        CreateNavigationAction("action-purchases-receive", "view-purchases", "RECEIVE", "Recibir mercaderia", 4),
        CreateNavigationAction("action-products-view", "view-products", "VIEW", "Ver productos", 1),
        CreateNavigationAction("action-products-create", "view-products", "CREATE", "Crear producto", 2),
        CreateNavigationAction("action-products-deactivate", "view-products", "DEACTIVATE", "Desactivar producto", 3),
        CreateNavigationAction("action-inventory-view", "view-inventory", "VIEW", "Ver inventario", 1),
        CreateNavigationAction("action-inventory-create", "view-inventory", "CREATE", "Registrar movimiento", 2),
        CreateNavigationAction("action-alerts-view", "view-alerts", "VIEW", "Ver alertas", 1),
        CreateNavigationAction("action-reports-view", "view-reports", "VIEW", "Ver reportes", 1),
        CreateNavigationAction("action-forecast-view", "view-forecast", "VIEW", "Ver predicciones", 1),
        CreateNavigationAction("action-forecast-create", "view-forecast", "CREATE", "Generar predicción", 2),
        CreateNavigationAction("action-analytics-view", "view-analytics", "VIEW", "Ver analítica", 1),
        CreateNavigationAction("action-analytics-create", "view-analytics", "CREATE", "Evaluar modelo", 2),
        CreateNavigationAction("action-users-view", "view-users", "VIEW", "Ver usuarios", 1, "ADMIN"),
        CreateNavigationAction("action-users-create", "view-users", "CREATE", "Crear usuario", 2, "ADMIN"),
        CreateNavigationAction("action-users-update", "view-users", "UPDATE", "Editar usuario", 3, "ADMIN"),
        CreateNavigationAction("action-users-status", "view-users", "STATUS", "Cambiar estado", 4, "ADMIN"),
        CreateNavigationAction("action-users-password-reset", "view-users", "RESET_PASSWORD", "Restablecer contraseña", 5, "ADMIN"),
        CreateNavigationAction("action-roles-view", "view-roles", "VIEW", "Ver roles", 1, "ADMIN"),
        CreateNavigationAction("action-roles-create", "view-roles", "CREATE", "Crear rol", 2, "ADMIN"),
        CreateNavigationAction("action-roles-update", "view-roles", "UPDATE", "Editar rol", 3, "ADMIN"),
        CreateNavigationAction("action-roles-status", "view-roles", "STATUS", "Cambiar estado", 4, "ADMIN")
    ];

    private static NavigationAction CreateNavigationAction(
        string id,
        string viewId,
        string code,
        string name,
        int order,
        params string[] requiredRoles) => new()
    {
        Id = id,
        ViewId = viewId,
        Code = code,
        Name = name,
        Order = order,
        RequiredRoles = [.. requiredRoles]
    };

    private static IReadOnlyCollection<Category> CreateCategories() =>
    [
        new() { Id = "cat-herramientas", Nombre = "Herramientas", Descripcion = "Herramientas manuales y electricas" },
        new() { Id = "cat-fijaciones", Nombre = "Fijaciones", Descripcion = "Tornillos, clavos y accesorios" },
        new() { Id = "cat-plomeria", Nombre = "Plomeria", Descripcion = "Conexiones, tuberias y griferia" },
        new() { Id = "cat-electricidad", Nombre = "Electricidad", Descripcion = "Cables y accesorios electricos" },
        new() { Id = "cat-seguridad", Nombre = "Seguridad", Descripcion = "Equipos de proteccion personal" }
    ];

    private static IReadOnlyCollection<Product> CreateProducts() =>
    [
        CreateProduct("prod-broca-6", "BR-HSS-006", "Broca HSS 6 mm", "cat-herramientas", 12.90m, 24, 40),
        CreateProduct("prod-martillo-16", "HE-MAR-016", "Martillo de una 16 oz", "cat-herramientas", 38.50m, 36, 12),
        CreateProduct("prod-alicate-8", "HE-ALI-008", "Alicate universal 8 pulg.", "cat-herramientas", 29.90m, 28, 10),
        CreateProduct("prod-tornillo-1", "FI-TOR-001", "Tornillo drywall 1 pulg. · ciento", "cat-fijaciones", 16.50m, 68, 25),
        CreateProduct("prod-clavo-2", "FI-CLA-002", "Clavo para madera 2 pulg. · kg", "cat-fijaciones", 8.90m, 54, 20),
        CreateProduct("prod-codo-pvc", "PL-COD-050", "Codo PVC 1/2 pulg.", "cat-plomeria", 2.80m, 18, 30),
        CreateProduct("prod-tubo-pvc", "PL-TUB-100", "Tubo PVC 1 pulg. · 3 m", "cat-plomeria", 18.90m, 31, 15),
        CreateProduct("prod-grifo", "PL-GRI-001", "Grifo lavadero cromado", "cat-plomeria", 45.00m, 16, 8),
        CreateProduct("prod-cable-12", "EL-CAB-012", "Cable THW N.° 12 · metro", "cat-electricidad", 3.50m, 140, 60),
        CreateProduct("prod-tomacorriente", "EL-TOM-001", "Tomacorriente doble", "cat-electricidad", 14.90m, 42, 18),
        CreateProduct("prod-guante", "SE-GUA-001", "Guante de trabajo · par", "cat-seguridad", 11.50m, 0, 20),
        CreateProduct("prod-lentes", "SE-LEN-001", "Lentes de seguridad", "cat-seguridad", 9.90m, 33, 12)
    ];

    private static Product CreateProduct(
        string id,
        string sku,
        string name,
        string categoryId,
        decimal price,
        int currentStock,
        int minimumStock)
    {
        var product = Product.Create(
            sku, name, categoryId, price, currentStock, minimumStock,
            leadTimeDays: 7, orderingCost: 25m,
            annualHoldingCost: Math.Max(price * 0.20m, 0.50m), serviceLevel: 0.95);
        product.Id = id;
        return product;
    }

    private IReadOnlyCollection<User> CreateUsers() =>
    [
        CreateUser("user-admin", "Dayana Armas", "dayana@stockmind.demo", "70000001", "ADMIN"),
        CreateUser("user-sales", "Milton Aquino", "milton@stockmind.demo", "70000002", "USER"),
        CreateUser("user-inventory", "Oscar Alvarado", "oscar@stockmind.demo", "70000003", "USER"),
        CreateUser("user-analyst", "Isamar Jacobo", "isamar@stockmind.demo", "70000004", "ANALYST")
    ];

    private static IReadOnlyCollection<Role> CreateRoles() =>
    [
        new()
        {
            Id = "role-admin",
            Code = "ADMIN",
            Name = "Administrador",
            Description = "Acceso completo a la operación, usuarios, roles y configuración de permisos.",
            ActionIds = [.. StockMindPermissions.All]
        },
        new()
        {
            Id = "role-user",
            Code = "USER",
            Name = "Operador",
            Description = "Registra ventas y movimientos, consulta productos, alertas e indicadores.",
            ActionIds =
            [
                StockMindPermissions.DashboardView,
                StockMindPermissions.SalesView,
                StockMindPermissions.SalesCreate,
                StockMindPermissions.PurchasesView,
                StockMindPermissions.PurchasesCreate,
                StockMindPermissions.PurchasesReceive,
                StockMindPermissions.ProductsView,
                StockMindPermissions.InventoryView,
                StockMindPermissions.InventoryCreate,
                StockMindPermissions.AlertsView,
                StockMindPermissions.ReportsView
            ]
        },
        new()
        {
            Id = "role-analyst",
            Code = "ANALYST",
            Name = "Analista",
            Description = "Consulta información operativa y gestiona pronósticos y evaluación del modelo.",
            ActionIds =
            [
                StockMindPermissions.DashboardView,
                StockMindPermissions.ProductsView,
                StockMindPermissions.AlertsView,
                StockMindPermissions.ReportsView,
                StockMindPermissions.ForecastView,
                StockMindPermissions.ForecastCreate,
                StockMindPermissions.AnalyticsView,
                StockMindPermissions.AnalyticsCreate
            ]
        }
    ];

    private User CreateUser(string id, string name, string email, string dni, string role) => new()
    {
        Id = id,
        Nombre = name,
        Email = email,
        Dni = dni,
        Rol = role,
        Activo = true,
        PasswordHash = passwordHasher.Hash(_seed.DefaultPassword)
    };

    private static IReadOnlyCollection<InventoryMovement> CreateMovements(
        IReadOnlyCollection<Product> products,
        IReadOnlyCollection<Sale> sales)
    {
        var anchor = new DateTime(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
        var soldByProduct = sales
            .SelectMany(sale => sale.Detalles)
            .GroupBy(detail => detail.ProductoId)
            .ToDictionary(group => group.Key, group => group.Sum(detail => detail.Cantidad));

        var movements = products.Select((product, index) => new InventoryMovement
        {
            Id = $"seed-movement-{index + 1:D3}",
            ProductoId = product.Id,
            Tipo = MovementType.Entrada,
            Cantidad = product.StockActual + soldByProduct.GetValueOrDefault(product.Id),
            Motivo = "Saldo inicial sintetico",
            Status = "Completed",
            FechaUtc = anchor.AddDays(-120).AddMinutes(index)
        }).ToList();

        movements.AddRange(sales
            .SelectMany(sale => sale.Detalles.Select((detail, detailIndex) => new InventoryMovement
            {
                Id = $"seed-movement-{sale.Id}-{detailIndex + 1:D2}",
                ProductoId = detail.ProductoId,
                Tipo = MovementType.Salida,
                Cantidad = detail.Cantidad,
                Motivo = $"Venta sintetica {sale.Id}",
                Status = "Completed",
                FechaUtc = sale.FechaUtc
            })));

        return movements;
    }

    private IReadOnlyCollection<Sale> CreateSales(IReadOnlyCollection<Product> products)
    {
        var random = new Random(_seed.RandomSeed);
        var anchor = new DateTime(2026, 10, 10, 18, 0, 0, DateTimeKind.Utc);
        var sales = new List<Sale>();

        for (var day = 0; day < 120; day++)
        {
            var salesForDay = 1 + random.Next(3);
            for (var number = 0; number < salesForDay; number++)
            {
                var selected = products.ElementAt(random.Next(products.Count));
                var quantity = 1 + random.Next(4);
                var sale = Sale.Create([SaleDetail.Create(selected.Id, quantity, selected.Precio)]);
                sale.Id = $"seed-sale-{day:D3}-{number:D2}";
                sale.FechaUtc = anchor.AddDays(-day).AddMinutes(-(number * 17 + random.Next(60)));
                sales.Add(sale);
            }
        }

        return sales;
    }

    private static IReadOnlyCollection<Forecast> CreateForecasts(
        IReadOnlyCollection<Product> products)
    {
        var cutoff = new DateOnly(2026, 10, 5);
        return products.Take(8).Select((product, index) => new Forecast
        {
            Id = $"seed-forecast-{index + 1:D2}",
            Sku = product.Sku,
            CutoffDate = cutoff,
            HorizonWeeks = 4,
            Unit = "units",
            Method = "moving_average_4",
            ModelVersion = "baseline-synthetic-1",
            DatasetVersion = "synthetic-2026.10",
            Status = "synthetic_demo",
            FechaUtc = new DateTime(2026, 10, 10, 12, index, 0, DateTimeKind.Utc),
            Forecasts = Enumerable.Range(1, 4).Select(week => new WeeklyForecast
            {
                WeekStart = cutoff.AddDays(week * 7),
                PredictedDemand = 8 + index + week
            }).ToList()
        }).ToArray();
    }
}
