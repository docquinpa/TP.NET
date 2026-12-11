using EFCore.BulkExtensions;
using FTELMarket.Infrastructure;
using FTELMarket.Infrastructure.Entities;
using FTELMarket.Performance;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FTELMarket.Controllers;

[ApiController]
[Route("api/lab")]
public class LabController(FtelMarketDbContext context, LabBench bench) : ControllerBase
{
    // -------------------------------------------------------------------------
    // Section 4.2 — Exemple LabBench
    // -------------------------------------------------------------------------
    [HttpGet("example")]
    public async Task<IActionResult> Example(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var example = await bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Section 4.2 - Example")
                .ToListAsync(cancellationToken);

            var productIds = products.Select(p => p.Id);
            return productIds.Count();
        });

        return Ok(example);
    }

    // -------------------------------------------------------------------------
    // Section 5 — Insertions SQL (4 stratégies)
    // -------------------------------------------------------------------------
    [HttpPost("inserts")]
    public async Task<IActionResult> CompareInserts(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        const int smallCount = 1_000;
        const int fullCount = 20_000;

        static List<InsertBenchItem> CreateItems(int count)
        {
            var now = DateTime.UtcNow;
            var list = new List<InsertBenchItem>(count);
            for (var i = 1; i <= count; i++)
            {
                list.Add(new InsertBenchItem
                {
                    Label = $"Item-{i:D6}",
                    Value = (i % 1000) + 0.99m,
                    CreatedAt = now
                });
            }
            return list;
        }

        async Task TruncateBenchTableAsync()
        {
            await context.Database.ExecuteSqlRawAsync(
                "TRUNCATE TABLE \"InsertBenchItems\" RESTART IDENTITY;",
                cancellationToken
            );
            bench.Isolate();
        }

        // (a) AddAsync + SaveChangesAsync dans une boucle (limité à 1 000 lignes)
        await TruncateBenchTableAsync();
        var itemsA = CreateItems(smallCount);
        var strategyA = await bench.RunAsync(async () =>
        {
            foreach (var item in itemsA)
            {
                await context.InsertBenchItems.AddAsync(item, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
            }
            return itemsA.Count;
        });

        // (b) AddAsync dans une boucle + un seul SaveChangesAsync (20 000 lignes)
        await TruncateBenchTableAsync();
        var itemsB = CreateItems(fullCount);
        var strategyB = await bench.RunAsync(async () =>
        {
            foreach (var item in itemsB)
            {
                await context.InsertBenchItems.AddAsync(item, cancellationToken);
            }
            await context.SaveChangesAsync(cancellationToken);
            return itemsB.Count;
        });

        // (c) AddRangeAsync + un seul SaveChangesAsync (20 000 lignes)
        await TruncateBenchTableAsync();
        var itemsC = CreateItems(fullCount);
        var strategyC = await bench.RunAsync(async () =>
        {
            await context.InsertBenchItems.AddRangeAsync(itemsC, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            return itemsC.Count;
        });

        // (d) BulkInsertAsync + SaveChangesAsync (20 000 lignes)
        await TruncateBenchTableAsync();
        var itemsD = CreateItems(fullCount);
        var strategyD = await bench.RunAsync(async () =>
        {
            await context.BulkInsertAsync(itemsD, cancellationToken: cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            return itemsD.Count;
        });

        await TruncateBenchTableAsync();

        return Ok(new
        {
            StrategyA_AddAndSaveInLoop_1000 = strategyA,
            StrategyB_AddInLoopThenSave_20000 = strategyB,
            StrategyC_AddRangeThenSave_20000 = strategyC,
            StrategyD_BulkInsert_20000 = strategyD
        });
    }

    // -------------------------------------------------------------------------
    // Section 6.1 — Liste vs Queryable
    // -------------------------------------------------------------------------
    [HttpGet("section6-1")]
    public async Task<IActionResult> Section6_1(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var runA = await bench.RunAsync(async () =>
        {
            IEnumerable<Product> productsA = await context.Products
                .TagWith("Section 6.1 - IEnumerable (ToListAsync puis Where en mémoire)")
                .ToListAsync(cancellationToken);
            var expensiveA = productsA.Where(p => p.Price > 1500).ToList();
            return expensiveA.Count;
        });

        var runB = await bench.RunAsync(async () =>
        {
            IQueryable<Product> productsB = context.Products
                .TagWith("Section 6.1 - IQueryable (Where en SQL puis ToListAsync)");
            var expensiveB = await productsB.Where(p => p.Price > 1500).ToListAsync(cancellationToken);
            return expensiveB.Count;
        });

        return Ok(new
        {
            EnumerableInMemory = runA,
            QueryableInSql = runB
        });
    }

    // -------------------------------------------------------------------------
    // Section 6.2 — Enumerable vs Queryable
    // -------------------------------------------------------------------------
    [HttpGet("section6-2")]
    public async Task<IActionResult> Section6_2(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var mixed = await bench.RunAsync(() =>
        {
            var count = context.Products
                .TagWith("Section 6.2 - Where SQL puis AsEnumerable().Count() en C#")
                .Where(p => p.Price > 1500)
                .AsEnumerable()
                .Count(p => p.Stock > 0);
            return Task.FromResult(count);
        });

        var fullSql = await bench.RunAsync(async () =>
        {
            var count = await context.Products
                .TagWith("Section 6.2 - Deux filtres et COUNT exécutés côté SQL")
                .Where(p => p.Price > 1500 && p.Stock > 0)
                .CountAsync(cancellationToken);
            return count;
        });

        return Ok(new
        {
            MixedWithAsEnumerable = mixed,
            FullSqlQueryable = fullSql
        });
    }

    // -------------------------------------------------------------------------
    // Section 6.3 — ToList vs Enumerable
    // -------------------------------------------------------------------------
    private IEnumerable<Product> GetAllWithStock()
    {
        return context.Products
            .TagWith("Section 6.3 - GetAllWithStock")
            .Where(p => p.Stock > 0);
    }

    [HttpGet("section6-3")]
    public async Task<IActionResult> Section6_3(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var runTest1 = await bench.RunAsync(() =>
        {
            var test1 = GetAllWithStock();
            return Task.FromResult(test1.GetType().Name);
        });

        var runTest2 = await bench.RunAsync(() =>
        {
            var test2 = GetAllWithStock().ToList();
            return Task.FromResult(test2.Count);
        });

        var runTest3 = await bench.RunAsync(() =>
        {
            var test3 = context.Products
                .TagWith("Section 6.3 - test3 AsEnumerable().Where().ToList()")
                .AsEnumerable()
                .Where(p => p.Stock > 0)
                .ToList();
            return Task.FromResult(test3.Count);
        });

        var runTest4 = await bench.RunAsync(() =>
        {
            var test4 = context.Products
                .TagWith("Section 6.3 - test4 ToList().Where().ToList()")
                .ToList()
                .Where(p => p.Stock > 0)
                .ToList();
            return Task.FromResult(test4.Count);
        });

        return Ok(new
        {
            Test1_DeferredNotEnumerated = runTest1,
            Test2_MaterializedWithToList = runTest2,
            Test3_AsEnumerableThenWhere = runTest3,
            Test4_ToListThenWhere = runTest4
        });
    }

    // -------------------------------------------------------------------------
    // Section 6.4 — Opérations possibles en Queryable (Q9 & Q10)
    // -------------------------------------------------------------------------
    private static bool EstEnPromo(Product p) => p.Stock < 10;

    [HttpGet("section6-4")]
    public async Task<IActionResult> Section6_4(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        string q9Error;
        try
        {
            _ = await context.Products
                .Where(p => EstEnPromo(p))
                .ToListAsync(cancellationToken);
            q9Error = "Aucune erreur";
        }
        catch (Exception ex)
        {
            q9Error = $"{ex.GetType().Name}: {ex.Message}";
        }

        string q10Error;
        try
        {
            _ = await context.Products
                .Where(p => p.EstEnPromo)
                .ToListAsync(cancellationToken);
            q10Error = "Aucune erreur";
        }
        catch (Exception ex)
        {
            q10Error = $"{ex.GetType().Name}: {ex.Message}";
        }

        return Ok(new
        {
            Q9_MethodCallInQueryable = q9Error,
            Q10_ComputedPropertyInQueryable = q10Error
        });
    }

    // -------------------------------------------------------------------------
    // Section 7 — Charger les relations : Lazy, Eager, Explicit, Projection
    // -------------------------------------------------------------------------
    [HttpGet("section7")]
    public async Task<IActionResult> Section7(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        // 7.1 Lazy loading (200 produits)
        var lazyRun = await bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Section 7.1 - Lazy loading (200 produits)")
                .OrderBy(p => p.Id)
                .Take(200)
                .ToListAsync(cancellationToken);

            var lines = new List<string>(products.Count);
            foreach (var p in products)
            {
                lines.Add($"{p.Name} - {p.Category?.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
            }
            return lines.Count;
        });

        // 7.2 Eager loading avec Include (200 produits)
        var eagerRun = await bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Section 7.2 - Eager Include (200 produits)")
                .Include(p => p.Category)
                .Include(p => p.Seller)
                .Include(p => p.Reviews)
                .OrderBy(p => p.Id)
                .Take(200)
                .ToListAsync(cancellationToken);

            var lines = new List<string>(products.Count);
            foreach (var p in products)
            {
                lines.Add($"{p.Name} - {p.Category?.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
            }
            return lines.Count;
        });

        // 7.3 Explicit loading (1 produit, conformément à l'énoncé Q13)
        var explicitSingleRun = await bench.RunAsync(() =>
        {
            var product = context.Products
                .TagWith("Section 7.3 - Explicit loading (1 produit)")
                .OrderBy(p => p.Id)
                .First();

            context.Entry(product).Reference(p => p.Category).Load();
            context.Entry(product).Reference(p => p.Seller).Load();
            context.Entry(product).Collection(p => p.Reviews).Load();

            return Task.FromResult($"{product.Name} - {product.Category?.Name} - {product.Seller?.CompanyName} - {product.Reviews.Count} avis");
        });

        // 7.3bis Explicit loading sur 200 produits (pour comparaison équitable dans le tableau Q15)
        var explicit200Run = await bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Section 7.3 - Explicit loading (200 produits)")
                .OrderBy(p => p.Id)
                .Take(200)
                .ToListAsync(cancellationToken);

            var lines = new List<string>(products.Count);
            foreach (var p in products)
            {
                await context.Entry(p).Reference(x => x.Category).LoadAsync(cancellationToken);
                await context.Entry(p).Reference(x => x.Seller).LoadAsync(cancellationToken);
                await context.Entry(p).Collection(x => x.Reviews).LoadAsync(cancellationToken);
                lines.Add($"{p.Name} - {p.Category?.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
            }
            return lines.Count;
        });

        // 7.4 Projection Select (200 produits)
        var projectionRun = await bench.RunAsync(async () =>
        {
            var dtos = await context.Products
                .TagWith("Section 7.4 - Projection Select (200 produits)")
                .OrderBy(p => p.Id)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    SellerName = p.Seller != null ? p.Seller.CompanyName : null,
                    CategoryName = p.Category != null ? p.Category.Name : null,
                    ReviewCount = p.Reviews.Count,
                    AverageRating = p.Reviews.Average(r => (double?)r.Rating)
                })
                .Take(200)
                .ToListAsync(cancellationToken);

            var lines = new List<string>(dtos.Count);
            foreach (var p in dtos)
            {
                lines.Add($"{p.Name} - {p.CategoryName} - {p.SellerName} - {p.ReviewCount} avis - {p.AverageRating:F2}");
            }
            return lines.Count;
        });

        return Ok(new
        {
            LazyLoading_200 = lazyRun,
            EagerInclude_200 = eagerRun,
            ExplicitLoading_1 = explicitSingleRun,
            ExplicitLoading_200 = explicit200Run,
            ProjectionSelect_200 = projectionRun
        });
    }

    // -------------------------------------------------------------------------
    // Section 8 — Explosion cartésienne & AsSplitQuery
    // -------------------------------------------------------------------------
    [HttpGet("section8")]
    public async Task<IActionResult> Section8(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var singleQueryRun = await bench.RunAsync(async () =>
        {
            var orders = await context.Orders
                .TagWith("Section 8.1 - Single Query (explosion cartésienne)")
                .OrderBy(o => o.Id)
                .Take(10_000)
                .Include(o => o.Lines)
                    .ThenInclude(l => l.Product)
                        .ThenInclude(p => p!.Reviews)
                .ToListAsync(cancellationToken);

            var orderCount = orders.Count;
            var lineCount = orders.Sum(o => o.Lines.Count);
            var reviewRefs = orders.Sum(o => o.Lines.Sum(l => l.Product?.Reviews.Count ?? 0));
            return new { orderCount, lineCount, reviewRefs };
        });

        var splitQueryRun = await bench.RunAsync(async () =>
        {
            var orders = await context.Orders
                .TagWith("Section 8.2 - AsSplitQuery")
                .OrderBy(o => o.Id)
                .Take(10_000)
                .Include(o => o.Lines)
                    .ThenInclude(l => l.Product)
                        .ThenInclude(p => p!.Reviews)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);

            var orderCount = orders.Count;
            var lineCount = orders.Sum(o => o.Lines.Count);
            var reviewRefs = orders.Sum(o => o.Lines.Sum(l => l.Product?.Reviews.Count ?? 0));
            return new { orderCount, lineCount, reviewRefs };
        });

        // Calcul exact du nombre de lignes SQL transférées dans la version Single Query
        var cartesianRowCount = await context.Database
            .SqlQueryRaw<long>(
                """
                SELECT COUNT(*) AS "Value"
                FROM (SELECT "Id" FROM "Orders" ORDER BY "Id" LIMIT 10000) o
                LEFT JOIN "OrderLines" ol ON ol."OrderId" = o."Id"
                LEFT JOIN "Products" p ON p."Id" = ol."ProductId"
                LEFT JOIN "Reviews" r ON r."ProductId" = p."Id"
                """
            )
            .SingleAsync(cancellationToken);

        var splitOrdersRows = 10_000L;
        var splitLinesRows = await context.Database
            .SqlQueryRaw<long>(
                """
                SELECT COUNT(*) AS "Value"
                FROM (SELECT "Id" FROM "Orders" ORDER BY "Id" LIMIT 10000) o
                INNER JOIN "OrderLines" ol ON ol."OrderId" = o."Id"
                """
            )
            .SingleAsync(cancellationToken);

        return Ok(new
        {
            SingleQuery = singleQueryRun,
            SplitQuery = splitQueryRun,
            EstimatedSqlRows = new
            {
                SingleQueryRowsTransferred = cartesianRowCount,
                SplitQueryOrdersPlusLines = splitOrdersRows + splitLinesRows,
                SplitQueryTotalApprox = splitOrdersRows + splitLinesRows + singleQueryRun.Result.reviewRefs
            }
        });
    }

    // -------------------------------------------------------------------------
    // Section 9 — Suivi des entités : AsNoTracking (Q18, Q19, Q20)
    // -------------------------------------------------------------------------
    [HttpGet("section9")]
    public async Task<IActionResult> Section9(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var trackedRun = await bench.RunAsync(async () =>
        {
            var tracked = await context.Products
                .TagWith("Section 9 - Tracked (50 000 produits)")
                .OrderBy(p => p.Id)
                .Take(50_000)
                .ToListAsync(cancellationToken);
            return tracked.Count;
        });

        var noTrackingRun = await bench.RunAsync(async () =>
        {
            var noTracking = await context.Products
                .TagWith("Section 9 - AsNoTracking (50 000 produits)")
                .AsNoTracking()
                .OrderBy(p => p.Id)
                .Take(50_000)
                .ToListAsync(cancellationToken);
            return noTracking.Count;
        });

        // Q19 : AsNoTracking + modification + SaveChanges
        var q19Run = await bench.RunAsync(async () =>
        {
            var product = await context.Products
                .AsNoTracking()
                .OrderBy(p => p.Id)
                .FirstAsync(cancellationToken);
            product.Name = "NOM_MODIFIE_NON_SUIVI";
            var rowsAffected = await context.SaveChangesAsync(cancellationToken);
            return new { rowsAffected, entityState = context.Entry(product).State.ToString() };
        });

        // Q20 : AsNoTracking + accès Lazy Loading
        var q20Run = await bench.RunAsync(async () =>
        {
            var product = await context.Products
                .AsNoTracking()
                .OrderBy(p => p.Id)
                .FirstAsync(cancellationToken);

            var categoryName = product.Category?.Name;
            var sellerName = product.Seller?.CompanyName;
            var reviewsCount = product.Reviews.Count;

            return new
            {
                proxyType = product.GetType().Name,
                categoryIsNull = product.Category is null,
                categoryName,
                sellerIsNull = product.Seller is null,
                sellerName,
                reviewsCount
            };
        });

        return Ok(new
        {
            Tracked_50000 = trackedRun,
            NoTracking_50000 = noTrackingRun,
            Q19_NoTrackingSaveChanges = q19Run,
            Q20_NoTrackingLazyLoading = q20Run
        });
    }

    // -------------------------------------------------------------------------
    // Section 10 — Pagination correcte vs pagination en mémoire (Q21)
    // -------------------------------------------------------------------------
    [HttpGet("section10")]
    public async Task<IActionResult> Section10([FromQuery] int page = 0, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        var badRun = await bench.RunAsync(async () =>
        {
            var pageBad = (await context.Products
                    .TagWith("Section 10 - Pagination EN MÉMOIRE (mauvaise)")
                    .ToListAsync(cancellationToken))
                .Skip(20 * page)
                .Take(20)
                .ToList();
            return pageBad.Count;
        });

        var goodRun = await bench.RunAsync(async () =>
        {
            var pageGood = await context.Products
                .TagWith("Section 10 - Pagination EN BASE (LIMIT/OFFSET)")
                .OrderBy(p => p.Id)
                .Skip(20 * page)
                .Take(20)
                .ToListAsync(cancellationToken);
            return pageGood.Count;
        });

        return Ok(new
        {
            PageBad_InMemory = badRun,
            PageGood_SqlOffsetLimit = goodRun
        });
    }

    // -------------------------------------------------------------------------
    // Section 12 (Bonus) — ExecuteUpdateAsync vs boucle SaveChangesAsync + TagWith
    // -------------------------------------------------------------------------
    [HttpPost("section12-execute-update")]
    public async Task<IActionResult> Section12ExecuteUpdate(
        [FromQuery] int categoryId = 3,
        CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        // Approche 1 : charger -> modifier en boucle -> SaveChangesAsync
        var classicRun = await bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Section 12 - Remise 10% classique (load + loop + SaveChanges)")
                .Where(p => p.CategoryId == categoryId)
                .ToListAsync(cancellationToken);

            foreach (var p in products)
            {
                p.Price = Math.Round(p.Price * 0.9m, 2);
            }

            return await context.SaveChangesAsync(cancellationToken);
        });

        // Approche 2 : ExecuteUpdateAsync (mise à jour directe en base sans chargement en mémoire)
        var executeUpdateRun = await bench.RunAsync(async () =>
        {
            return await context.Products
                .TagWith("Section 12 - Remise 10% ExecuteUpdateAsync")
                .Where(p => p.CategoryId == categoryId)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(p => p.Price, p => Math.Round(p.Price * 0.9m, 2)),
                    cancellationToken
                );
        });

        return Ok(new
        {
            ClassicLoadLoopSave = classicRun,
            ExecuteUpdateDirectSql = executeUpdateRun
        });
    }
}
