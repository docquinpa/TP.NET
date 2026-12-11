using System.Diagnostics;
using FTELMarket.DTOs;
using FTELMarket.Infrastructure;
using FTELMarket.Infrastructure.Entities;
using FTELMarket.Performance;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FTELMarket.Controllers;

[ApiController]
[Route("api/catalog")]
public class CatalogController(FtelMarketDbContext context, SqlQueryCounter counter) : ControllerBase
{
    private const int MaxPageSize = 100;

    /// <summary>
    /// Section 11 (Bonus) — Écran « Catalogue haute volumétrie » sur 100 000 produits.
    /// Optimisation : AsNoTracking, filtres/tri/pagination LIMIT+OFFSET côté SQL,
    /// projection DTO directe (zéro Include), agrégations ciblées uniquement sur la page demandée
    /// lorsque le tri/filtre ne dépend pas de la note ou du nombre d'avis.
    /// </summary>
    [HttpGet("products")]
    public async Task<ActionResult<CatalogPageResponseDto>> GetProducts(
        [FromQuery] CatalogQueryParameters query,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize <= 0 ? 20 : query.PageSize, 1, MaxPageSize);
        var offset = (page - 1) * pageSize;

        context.ChangeTracker.Clear();
        counter.Reset();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();

        IQueryable<Product> baseQuery = context.Products
            .AsNoTracking()
            .TagWith("GET /api/catalog/products");

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            baseQuery = baseQuery.Where(p =>
                EF.Functions.ILike(p.Name, pattern)
                || (p.Description != null && EF.Functions.ILike(p.Description, pattern))
            );
        }

        if (query.CategoryId.HasValue)
        {
            baseQuery = baseQuery.Where(p => p.CategoryId == query.CategoryId.Value);
        }

        if (query.SellerId.HasValue)
        {
            baseQuery = baseQuery.Where(p => p.SellerId == query.SellerId.Value);
        }

        if (query.MinPrice.HasValue)
        {
            baseQuery = baseQuery.Where(p => p.Price >= query.MinPrice.Value);
        }

        if (query.MaxPrice.HasValue)
        {
            baseQuery = baseQuery.Where(p => p.Price <= query.MaxPrice.Value);
        }

        if (query.InStockOnly)
        {
            baseQuery = baseQuery.Where(p => p.Stock > 0);
        }

        if (query.MinRating.HasValue)
        {
            var minRating = query.MinRating.Value;
            baseQuery = baseQuery.Where(p =>
                p.Reviews.Average(r => (double?)r.Rating) >= minRating
            );
        }

        var totalCount = await baseQuery
            .TagWith("GET /api/catalog/products - Count")
            .CountAsync(cancellationToken);

        var normalizedSort = (query.SortBy ?? "id").Trim().ToLowerInvariant();
        var desc = query.SortDescending;

        IQueryable<Product> orderedQuery = normalizedSort switch
        {
            "name" or "nom" => desc
                ? baseQuery.OrderByDescending(p => p.Name).ThenBy(p => p.Id)
                : baseQuery.OrderBy(p => p.Name).ThenBy(p => p.Id),

            "price" or "prix" => desc
                ? baseQuery.OrderByDescending(p => p.Price).ThenBy(p => p.Id)
                : baseQuery.OrderBy(p => p.Price).ThenBy(p => p.Id),

            "stock" => desc
                ? baseQuery.OrderByDescending(p => p.Stock).ThenBy(p => p.Id)
                : baseQuery.OrderBy(p => p.Stock).ThenBy(p => p.Id),

            "date" or "createdat" => desc
                ? baseQuery.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)
                : baseQuery.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id),

            "rating" or "note" => desc
                ? baseQuery
                    .OrderByDescending(p => p.Reviews.Average(r => (double?)r.Rating) ?? 0.0)
                    .ThenBy(p => p.Id)
                : baseQuery
                    .OrderBy(p => p.Reviews.Average(r => (double?)r.Rating) ?? 0.0)
                    .ThenBy(p => p.Id),

            "reviewcount" or "reviews" or "avis" => desc
                ? baseQuery.OrderByDescending(p => p.Reviews.Count).ThenBy(p => p.Id)
                : baseQuery.OrderBy(p => p.Reviews.Count).ThenBy(p => p.Id),

            _ => desc
                ? baseQuery.OrderByDescending(p => p.Id)
                : baseQuery.OrderBy(p => p.Id)
        };

        // Pagination en base AVANT la projection des agrégats (Reviews + OrderLines)
        // pour ne calculer Average/Count/Sum que sur les <= 100 lignes de la page.
        var items = await orderedQuery
            .Skip(offset)
            .Take(pageSize)
            .Select(p => new CatalogProductItemDto(
                p.Id,
                p.Reference,
                p.Name,
                p.Description,
                p.Price,
                p.Stock,
                p.CreatedAt,
                p.CategoryId,
                p.Category != null ? p.Category.Name : string.Empty,
                p.SellerId,
                p.Seller != null ? p.Seller.CompanyName : null,
                p.Seller != null ? p.Seller.Country : null,
                p.Reviews.Average(r => (double?)r.Rating),
                p.Reviews.Count,
                p.OrderLines.Sum(ol => (int?)ol.Quantity) ?? 0
            ))
            .TagWith("GET /api/catalog/products - Page")
            .ToListAsync(cancellationToken);

        stopwatch.Stop();

        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        var allocatedMo = Math.Round(allocatedBytes / (1024.0 * 1024.0), 3);
        var trackedEntities = context.ChangeTracker.Entries().Count();
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        var response = new CatalogPageResponseDto(
            Page: page,
            PageSize: pageSize,
            TotalCount: totalCount,
            TotalPages: totalPages,
            Items: items,
            Metrics: new CatalogMetricsDto(
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                SqlQueryCount: counter.Count,
                RowsFetched: items.Count,
                TrackedEntities: trackedEntities,
                AllocatedMo: allocatedMo,
                SqlStatements: counter.Statements
            )
        );

        return Ok(response);
    }
}
