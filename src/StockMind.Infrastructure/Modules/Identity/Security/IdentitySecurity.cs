using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;

namespace StockMind.Identity.Infrastructure.Security;

public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = "StockMind";
    public string Audience { get; set; } = "StockMind.Client";
    public int TokenExpirationMinutes { get; set; } = 30;
    public int InactivityMinutes { get; set; } = 30;
    public int InactivityWarningMinutes { get; set; } = 2;
    public int AbsoluteExpirationHours { get; set; } = 12;
    public int ExpirationSweepMinutes { get; set; } = 1;
    public int TokenCleanupHours { get; set; } = 24;
}

public sealed class PasswordHasher : IPasswordHasher
{
    private const int Iterations = 100_000;
    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }
    public bool Verify(string password, string encodedHash)
    {
        var parts = encodedHash.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[1]);
        var expected = Convert.FromBase64String(parts[2]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

internal sealed class JwtTokenService(IOptions<JwtSettings> options) : IJwtTokenService
{
    public IssuedToken CreateToken(
        AuthUser user,
        string sessionId,
        DateTime issuedAtUtc,
        DateTime expiresAtUtc)
    {
        var settings = options.Value;
        var role = user.Roles.Single();
        var tokenId = Guid.NewGuid().ToString("N");
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(JwtRegisteredClaimNames.Jti, tokenId),
            new Claim("sid", sessionId),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Role, role)
        };
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            settings.Issuer, settings.Audience, claims,
            notBefore: issuedAtUtc,
            expires: expiresAtUtc,
            signingCredentials: credentials);
        var accessToken = new JwtSecurityTokenHandler().WriteToken(token);
        var fingerprint = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(accessToken)));
        return new IssuedToken(
            accessToken,
            expiresAtUtc,
            tokenId,
            fingerprint);
    }
}

internal sealed class MongoUserRepository(IMongoDatabase database) :
    IUserRepository,
    IUserAdministrationRepository,
    IUserAccountRepository
{
    private IMongoCollection<User> Users => database.GetCollection<User>("usuarios");

    public async Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default) =>
        await Users.Find(x => x.Email == email).FirstOrDefaultAsync(cancellationToken);

    public async Task<UserPageData> ListAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<User>.Filter.Empty;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var regex = new MongoDB.Bson.BsonRegularExpression(Regex.Escape(search), "i");
            filter = Builders<User>.Filter.Or(
                Builders<User>.Filter.Regex(user => user.Nombre, regex),
                Builders<User>.Filter.Regex(user => user.Email, regex),
                Builders<User>.Filter.Regex(user => user.Dni, regex),
                Builders<User>.Filter.Regex(user => user.Rol, regex));
        }

        var itemsTask = Users.Find(filter)
            .SortBy(user => user.Nombre)
            .ThenBy(user => user.Email)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(cancellationToken);
        var totalTask = Users.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        await Task.WhenAll(itemsTask, totalTask);
        return new UserPageData(itemsTask.Result, totalTask.Result);
    }

    public async Task<User?> FindByIdAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await Users.Find(user => user.Id == id).FirstOrDefaultAsync(cancellationToken);

    public Task<bool> EmailExistsAsync(
        string email,
        string exceptUserId,
        CancellationToken cancellationToken = default) =>
        Users.Find(user => user.Email == email && user.Id != exceptUserId)
            .AnyAsync(cancellationToken);

    public Task<bool> DniExistsAsync(
        string dni,
        string exceptUserId,
        CancellationToken cancellationToken = default) =>
        Users.Find(user => user.Dni == dni && user.Id != exceptUserId)
            .AnyAsync(cancellationToken);

    public Task UpdateAsync(User user, CancellationToken cancellationToken = default) =>
        Users.ReplaceOneAsync(
            item => item.Id == user.Id,
            user,
            new ReplaceOptions { IsUpsert = false },
            cancellationToken);

    public Task<long> CountByRoleAsync(
        string roleCode,
        CancellationToken cancellationToken = default) =>
        Users.CountDocumentsAsync(
            user => user.Rol == roleCode,
            cancellationToken: cancellationToken);
}

internal sealed class MongoRoleRepository(IMongoDatabase database) :
    IRoleRepository,
    IAccessControlRepository
{
    private IMongoCollection<Role> Roles => database.GetCollection<Role>("roles");
    private IMongoCollection<User> Users => database.GetCollection<User>("usuarios");

    public async Task<IReadOnlyCollection<Role>> ListAsync(
        CancellationToken cancellationToken = default) =>
        await Roles.Find(FilterDefinition<Role>.Empty)
            .SortBy(role => role.Name)
            .ToListAsync(cancellationToken);

    public async Task<Role?> FindByIdAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await Roles.Find(role => role.Id == id).FirstOrDefaultAsync(cancellationToken);

    public async Task<Role?> FindByCodeAsync(
        string code,
        CancellationToken cancellationToken = default) =>
        await Roles.Find(role => role.Code == code.Trim().ToUpperInvariant())
            .FirstOrDefaultAsync(cancellationToken);

    public Task CreateAsync(Role role, CancellationToken cancellationToken = default) =>
        Roles.InsertOneAsync(role, cancellationToken: cancellationToken);

    public Task UpdateAsync(Role role, CancellationToken cancellationToken = default) =>
        Roles.ReplaceOneAsync(
            item => item.Id == role.Id,
            role,
            new ReplaceOptions { IsUpsert = false },
            cancellationToken);

    public async Task<IReadOnlySet<string>> GetEffectiveActionIdsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var user = await Users.Find(item => item.Id == userId)
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null || !user.Activo)
            return new HashSet<string>();
        var role = await Roles.Find(item => item.Code == user.Rol && item.Active)
            .FirstOrDefaultAsync(cancellationToken);
        if (role is null)
            return new HashSet<string>();
        return role.ActionIds
            .Concat(user.GrantedActionIds)
            .Except(user.DeniedActionIds)
            .ToHashSet();
    }
}

internal sealed class MongoNavigationRepository(IMongoDatabase database) : INavigationRepository
{
    public async Task<NavigationCatalog> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        var modulesTask = database.GetCollection<NavigationModule>("modulos")
            .Find(module => module.Active)
            .SortBy(module => module.Order)
            .ToListAsync(cancellationToken);
        var submodulesTask = database.GetCollection<NavigationSubmodule>("submodulos")
            .Find(submodule => submodule.Active)
            .SortBy(submodule => submodule.Order)
            .ToListAsync(cancellationToken);
        var viewsTask = database.GetCollection<NavigationView>("vistas")
            .Find(view => view.Active)
            .SortBy(view => view.Order)
            .ToListAsync(cancellationToken);
        var actionsTask = database.GetCollection<NavigationAction>("acciones")
            .Find(action => action.Active)
            .SortBy(action => action.Order)
            .ToListAsync(cancellationToken);

        await Task.WhenAll(modulesTask, submodulesTask, viewsTask, actionsTask);
        return new NavigationCatalog(
            modulesTask.Result,
            submodulesTask.Result,
            viewsTask.Result,
            actionsTask.Result);
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddIdentityInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(JwtSettings.SectionName);
        var settings = section.Get<JwtSettings>() ?? new JwtSettings();
        if (settings.TokenExpirationMinutes <= 0 ||
            settings.InactivityMinutes <= 0 ||
            settings.InactivityWarningMinutes <= 0 ||
            settings.InactivityWarningMinutes >= settings.InactivityMinutes ||
            settings.AbsoluteExpirationHours <= 0)
            throw new InvalidOperationException("La configuracion de sesiones JWT debe ser mayor que cero.");

        services.Configure<JwtSettings>(section);
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton(new SessionPolicy
        {
            InactivityTimeout = TimeSpan.FromMinutes(settings.InactivityMinutes),
            TokenLifetime = TimeSpan.FromMinutes(settings.TokenExpirationMinutes),
            WarningLeadTime = TimeSpan.FromMinutes(settings.InactivityWarningMinutes),
            AbsoluteLifetime = TimeSpan.FromHours(settings.AbsoluteExpirationHours)
        });
        services.AddScoped<MongoUserRepository>();
        services.AddScoped<IUserRepository>(provider => provider.GetRequiredService<MongoUserRepository>());
        services.AddScoped<IUserAdministrationRepository>(provider =>
            provider.GetRequiredService<MongoUserRepository>());
        services.AddScoped<IUserAccountRepository>(provider =>
            provider.GetRequiredService<MongoUserRepository>());
        services.AddScoped<MongoRoleRepository>();
        services.AddScoped<IRoleRepository>(provider =>
            provider.GetRequiredService<MongoRoleRepository>());
        services.AddScoped<IAccessControlRepository>(provider =>
            provider.GetRequiredService<MongoRoleRepository>());
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddScoped<INavigationRepository, MongoNavigationRepository>();
        services.AddScoped<MongoAuthenticationSessionStore>();
        services.AddScoped<IAuthenticationSessionStore>(provider =>
            provider.GetRequiredService<MongoAuthenticationSessionStore>());
        services.AddScoped<IAuthenticationSessionMaintenance>(provider =>
            provider.GetRequiredService<MongoAuthenticationSessionStore>());
        services.AddHostedService<SessionMaintenanceService>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = settings.Issuer,
                    ValidAudience = settings.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var sessionId = context.Principal?.FindFirstValue("sid");
                        if (string.IsNullOrWhiteSpace(sessionId))
                        {
                            context.Fail("El token no contiene una sesion valida.");
                            return;
                        }

                        var store = context.HttpContext.RequestServices
                            .GetRequiredService<IAuthenticationSessionStore>();
                        var isActive = await store.ValidateAndTouchAsync(
                            sessionId,
                            DateTime.UtcNow,
                            TimeSpan.FromMinutes(settings.InactivityMinutes),
                            context.HttpContext.RequestAborted);
                        if (!isActive)
                            context.Fail("La sesion esta cerrada o vencida.");
                    }
                };
            });
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
            foreach (var permission in StockMindPermissions.All)
                options.AddPolicy(permission, policy =>
                    policy.RequireAuthenticatedUser()
                        .AddRequirements(new PermissionRequirement(permission)));
        });
        return services;
    }
}

