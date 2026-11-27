using StockMind.Alerts.Application;
using StockMind.Catalog.Application;
using StockMind.Forecasting.Application;
using StockMind.Identity.Application;
using StockMind.Inventory.Application;
using StockMind.Reporting.Application;
using StockMind.Sales.Application;
using StockMind.Purchasing.Application;

namespace StockMind.Api.Configuration;

public static class ApplicationServices
{
    public static IServiceCollection AddApplicationUseCases(this IServiceCollection services)
    {
        services.AddScoped<ILoginUseCase, LoginUseCase>();
        services.AddScoped<ILogoutUseCase, LogoutUseCase>();
        services.AddScoped<IRenewSessionUseCase, RenewSessionUseCase>();
        services.AddScoped<IUserAdministrationUseCase, UserAdministrationUseCase>();
        services.AddScoped<IUserAccountAdministrationUseCase, UserAccountAdministrationUseCase>();
        services.AddScoped<IRoleAdministrationUseCase, RoleAdministrationUseCase>();
        services.AddScoped<IAccessCatalogUseCase, AccessCatalogUseCase>();
        services.AddScoped<INavigationUseCase, NavigationUseCase>();
        services.AddScoped<IProductUseCases, ProductUseCases>();
        services.AddScoped<IInventoryUseCases, InventoryUseCases>();
        services.AddScoped<ISaleUseCases, SaleUseCases>();
        services.AddScoped<IPurchaseUseCases, PurchaseUseCases>();
        services.AddScoped<IForecastUseCases, ForecastUseCases>();
        services.AddScoped<IEvaluationUseCases, EvaluationUseCases>();
        services.AddScoped<IAlertUseCases, AlertUseCases>();
        services.AddScoped<IReportUseCases, ReportUseCases>();
        services.AddScoped<OperationalMeasurementUseCases>();
        return services;
    }
}
