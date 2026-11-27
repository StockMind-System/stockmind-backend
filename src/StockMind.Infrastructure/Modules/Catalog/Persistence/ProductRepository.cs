using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Catalog.Application;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Application.Common;
using MongoDB.Bson;
using System.Text.RegularExpressions;

namespace StockMind.Catalog.Infrastructure.Persistence;

internal sealed class ProductRepository(IMongoDatabase database) : IProductRepository
{
    private IMongoCollection<Product> Products => database.GetCollection<Product>("productos");

    public async Task<IReadOnlyList<Category>> ListCategoriesAsync(CancellationToken ct = default) =>
        await database.GetCollection<Category>("categorias").Find(Builders<Category>.Filter.Empty)
            .SortBy(value => value.Nombre).ToListAsync(ct);

    public async Task<PageData<Product>> ListAsync(int skip, int take, string? search, CancellationToken ct = default)
    {
        var filter = Builders<Product>.Filter.Eq(x => x.Activo, true);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var regex = new BsonRegularExpression(Regex.Escape(search), "i");
            filter &= Builders<Product>.Filter.Or(
                Builders<Product>.Filter.Regex(x => x.Sku, regex),
                Builders<Product>.Filter.Regex(x => x.Nombre, regex));
        }
        var itemsTask = Products.Find(filter)
            .SortByDescending(x => x.CreatedAtUtc)
            .ThenBy(x => x.Nombre)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(ct);
        var totalTask = Products.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<Product>(itemsTask.Result, totalTask.Result);
    }
    public async Task<Product?> GetAsync(string id, CancellationToken ct = default) =>
        await Products.Find(x => x.Id == id && x.Activo).FirstOrDefaultAsync(ct);
    public async Task<bool> TryCreateAsync(Product product, CancellationToken ct = default)
    {
        try
        {
            await Products.InsertOneAsync(product, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException exception)
            when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
    public async Task<Product?> UpdateReplenishmentAsync(string id, UpdateReplenishmentRequest request, CancellationToken ct = default) =>
        await Products.FindOneAndUpdateAsync<Product>(
            Builders<Product>.Filter.Where(product => product.Id == id && product.Activo),
            Builders<Product>.Update
                .Set(product => product.LeadTimeDays, request.LeadTimeDays)
                .Set(product => product.OrderingCost, request.OrderingCost)
                .Set(product => product.AnnualHoldingCost, request.AnnualHoldingCost)
                .Set(product => product.ServiceLevel, request.ServiceLevel),
            new FindOneAndUpdateOptions<Product, Product> { ReturnDocument = ReturnDocument.After }, ct);

    public Task DeleteAsync(string id, CancellationToken ct = default) =>
        Products.UpdateOneAsync(
            x => x.Id == id && x.Activo,
            Builders<Product>.Update.Set(x => x.Activo, false),
            cancellationToken: ct);
}

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IProductRepository, ProductRepository>();
}

