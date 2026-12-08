using Microsoft.EntityFrameworkCore;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Catalog;

public enum BillingType { OneTime, Recurring }
public sealed class ServiceCategory
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public sealed class ServiceProduct
{
    public Guid Id { get; set; }
    public Guid CategoryId { get; set; }
    public ServiceCategory Category { get; set; } = null!;
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ProvisioningCode { get; set; } = "";
    public BillingType BillingType { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "LKR";
    public int? ValidityDays { get; set; }
    public bool IsActive { get; set; } = true;
    public bool Repeatable { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record CategoryInput(string Name, string Description, bool IsActive = true);
public sealed record ProductInput(Guid CategoryId, string Name, string Description, string ProvisioningCode,
    BillingType BillingType, decimal Price, int? ValidityDays, bool Repeatable = false);
public sealed record ProductView(Guid Id, Guid CategoryId, string Name, string Description, BillingType BillingType,
    decimal Price, string Currency, int? ValidityDays, bool IsActive, bool Repeatable);
public sealed record ProductStatus(bool IsActive);

public sealed class CatalogService(CoreDbContext db)
{
    private IQueryable<ServiceProduct> Available => db.Products.Where(x => x.IsActive && x.Category.IsActive);

    public async Task<Page<ServiceCategory>> CategoriesAsync(int? offset, int? limit, CancellationToken ct, bool includeInactive = false)
    {
        var p = ServiceHosting.Pagination(offset, limit);
        return new(await db.Categories.AsNoTracking().Where(x => includeInactive || x.IsActive).OrderBy(x => x.Name)
            .Skip(p.Offset).Take(p.Limit).ToListAsync(ct), p.Offset, p.Limit);
    }

    public async Task<Page<ProductView>> ProductsAsync(Guid? category, int? offset, int? limit, CancellationToken ct)
    {
        var p = ServiceHosting.Pagination(offset, limit);
        var rows = await Available.Where(x => category == null || x.CategoryId == category)
            .OrderBy(x => x.Name).ThenBy(x => x.Id).Skip(p.Offset).Take(p.Limit).ToListAsync(ct);
        return new(rows.Select(View).ToArray(), p.Offset, p.Limit);
    }

    public async Task<ProductView> ProductAsync(Guid id, CancellationToken ct) =>
        View(await Available.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.Missing());

    public async Task<Page<AdminProductView>> AdminProductsAsync(int? offset, int? limit, CancellationToken ct)
    {
        var p = ServiceHosting.Pagination(offset, limit);
        var rows = await db.Products.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(p.Offset).Take(p.Limit).ToListAsync(ct);
        return new(rows.Select(x => new AdminProductView(x.Id, x.CategoryId, x.Name, x.Description, x.ProvisioningCode,
            x.BillingType, x.Price, x.ValidityDays, x.IsActive, x.Repeatable)).ToArray(), p.Offset, p.Limit);
    }

    public async Task<ServiceCategory> SaveCategoryAsync(Guid? id, CategoryInput input, CancellationToken ct)
    {
        ValidateText(input.Name, input.Description);
        var category = id is Guid existing
            ? await db.Categories.FindAsync([existing], ct) ?? throw ApiException.Missing()
            : new ServiceCategory { Id = Guid.NewGuid() };
        (category.Name, category.Description, category.IsActive) = (input.Name.Trim(), input.Description.Trim(), input.IsActive);
        if (id is null) db.Categories.Add(category);
        await db.SaveChangesAsync(ct);
        return category;
    }

    public async Task<ProductView> SaveProductAsync(Guid? id, ProductInput input, CancellationToken ct)
    {
        ValidateText(input.Name, input.Description);
        if (string.IsNullOrWhiteSpace(input.ProvisioningCode) || input.ProvisioningCode.Length > 64 ||
            !Enum.IsDefined(input.BillingType) || input.Price <= 0 || input.Price > 1_000_000 ||
            decimal.Round(input.Price, 2) != input.Price || input.ValidityDays is < 1 or > 366 ||
            input.Repeatable && input.BillingType != BillingType.OneTime ||
            !await db.Categories.AnyAsync(x => x.Id == input.CategoryId, ct))
            throw ApiException.Invalid("Supply a valid category, provisioning code, billing type, price and validity.");
        var item = id is Guid existing ? await FindAsync(existing, ct) : new ServiceProduct { Id = Guid.NewGuid() };
        item.CategoryId = input.CategoryId;
        item.Name = input.Name.Trim();
        item.Description = input.Description.Trim();
        item.ProvisioningCode = input.ProvisioningCode.Trim();
        item.BillingType = input.BillingType;
        item.Price = input.Price;
        item.ValidityDays = input.ValidityDays;
        item.Repeatable = input.Repeatable;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        if (id is null) db.Products.Add(item);
        await db.SaveChangesAsync(ct);
        return View(item);
    }

    public async Task<ProductView> SetStatusAsync(Guid id, bool active, CancellationToken ct)
    {
        var product = await FindAsync(id, ct);
        product.IsActive = active;
        product.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return View(product);
    }

    private async Task<ServiceProduct> FindAsync(Guid id, CancellationToken ct) =>
        await db.Products.FindAsync([id], ct) ?? throw ApiException.Missing();

    private static void ValidateText(string? name, string? description)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || description is null || description.Length > 1000)
            throw ApiException.Invalid("Supply a name and description within their length limits.");
    }

    private static ProductView View(ServiceProduct row) => new(row.Id, row.CategoryId, row.Name, row.Description, row.BillingType,
        row.Price, row.Currency, row.ValidityDays, row.IsActive, row.Repeatable);
}

public static class CatalogEndpoints
{
    public static void MapCatalog(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/catalog");
        api.MapGet("/categories", (int? offset, int? limit, CatalogService catalog, CancellationToken ct) => catalog.CategoriesAsync(offset, limit, ct));
        api.MapGet("/services", (Guid? categoryId, int? offset, int? limit, CatalogService catalog, CancellationToken ct) => catalog.ProductsAsync(categoryId, offset, limit, ct));
        api.MapGet("/services/{id:guid}", (Guid id, CatalogService catalog, CancellationToken ct) => catalog.ProductAsync(id, ct));
        var admin = app.MapGroup("/api/v1/admin/catalog").RequireAuthorization(p => p.RequireRole("Administrator"));
        admin.MapGet("/categories", (int? offset, int? limit, CatalogService catalog, CancellationToken ct) =>
            catalog.CategoriesAsync(offset, limit, ct, includeInactive: true));
        admin.MapGet("/services", (int? offset, int? limit, CatalogService catalog, CancellationToken ct) =>
            catalog.AdminProductsAsync(offset, limit, ct));
        admin.MapPost("/categories", async (CategoryInput input, CatalogService catalog, CancellationToken ct) =>
        {
            var category = await catalog.SaveCategoryAsync(null, input, ct);
            return Results.Created($"/api/v1/catalog/categories/{category.Id}", category);
        });
        admin.MapPut("/categories/{id:guid}", (Guid id, CategoryInput input, CatalogService catalog, CancellationToken ct) => catalog.SaveCategoryAsync(id, input, ct));
        admin.MapPost("/services", async (ProductInput input, CatalogService catalog, CancellationToken ct) =>
        {
            var product = await catalog.SaveProductAsync(null, input, ct);
            return Results.Created($"/api/v1/catalog/services/{product.Id}", product);
        });
        admin.MapPut("/services/{id:guid}", (Guid id, ProductInput input, CatalogService catalog, CancellationToken ct) => catalog.SaveProductAsync(id, input, ct));
        admin.MapPatch("/services/{id:guid}/status", (Guid id, ProductStatus input, CatalogService catalog, CancellationToken ct) => catalog.SetStatusAsync(id, input.IsActive, ct));
    }
}

public sealed record AdminProductView(Guid Id, Guid CategoryId, string Name, string Description, string ProvisioningCode,
    BillingType BillingType, decimal Price, int? ValidityDays, bool IsActive, bool Repeatable);

