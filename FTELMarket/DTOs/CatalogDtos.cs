namespace FTELMarket.DTOs;

public sealed record CatalogQueryParameters(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    int? CategoryId = null,
    int? SellerId = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    bool InStockOnly = false,
    double? MinRating = null,
    string? SortBy = "id",
    bool SortDescending = false
);

public sealed record CatalogProductItemDto(
    int Id,
    string? Reference,
    string Name,
    string? Description,
    decimal Price,
    int Stock,
    DateTime CreatedAt,
    int CategoryId,
    string CategoryName,
    int? SellerId,
    string? SellerCompanyName,
    string? SellerCountry,
    double? AverageRating,
    int ReviewCount,
    int TotalQuantitySold
);

public sealed record CatalogMetricsDto(
    long ElapsedMs,
    int SqlQueryCount,
    int RowsFetched,
    int TrackedEntities,
    double AllocatedMo,
    IReadOnlyList<string> SqlStatements
);

public sealed record CatalogPageResponseDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<CatalogProductItemDto> Items,
    CatalogMetricsDto Metrics
);
