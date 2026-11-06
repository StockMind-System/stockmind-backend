namespace StockMind.Identity.Domain.Entities;

public sealed class NavigationModule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Icon { get; set; } = "grid";
    public int Order { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class NavigationSubmodule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ModuleId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class NavigationView
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SubmoduleId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Route { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public List<string> RequiredRoles { get; set; } = [];
}

public sealed class NavigationAction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ViewId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public List<string> RequiredRoles { get; set; } = [];
}

public sealed class Role
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public List<string> ActionIds { get; set; } = [];
}
