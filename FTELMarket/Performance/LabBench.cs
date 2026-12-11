using System.Diagnostics;
using FTELMarket.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace FTELMarket.Performance;

public sealed class LabBench(FtelMarketDbContext context, SqlQueryCounter counter)
{
    /// <summary>
    /// Première requête « à vide ». Elle absorbe la compilation du modèle EF,
    /// l'ouverture de la connexion et le premier plan d'exécution. Sans elle,
    /// la première mesure d'une comparaison est systématiquement pénalisée et
    /// le verdict devient faux.
    /// </summary>
    public async Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        await context
            .Products.AsNoTracking()
            .Select(p => p.Id)
            .FirstOrDefaultAsync(cancellationToken);
        Isolate();
    }

    /// <summary>
    /// Vide le change tracker entre deux mesures : sans cela, les entités déjà
    /// suivies servent de cache à la mesure suivante, qui paraît magiquement
    /// plus rapide.
    /// </summary>
    public void Isolate() => context.ChangeTracker.Clear();

    public Task<LabRun> RunAsync(Func<Task> action) => MeasureAsync(action);

    public async Task<LabRun<T>> RunAsync<T>(Func<Task<T>> action)
    {
        counter.Reset();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();

        var result = await action();

        stopwatch.Stop();

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        double allocatedMo = Math.Round(allocated / (1024.0 * 1024.0), 3);
        var trackedCount = context.ChangeTracker.Entries().Count();
        var statements = counter.Statements;
        Isolate();

        return new LabRun<T>(
            result,
            stopwatch.ElapsedMilliseconds,
            counter.Count,
            statements.Count == 0 ? null : EstimateSelectedColumns(statements[0]),
            allocatedMo,
            trackedCount,
            statements
        );
    }

    private async Task<LabRun> MeasureAsync(Func<Task> action)
    {
        counter.Reset();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();

        await action();

        stopwatch.Stop();

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        double allocatedMo = Math.Round(allocated / (1024.0 * 1024.0), 3);
        var statements = counter.Statements;
        Isolate();

        return new LabRun(
            stopwatch.ElapsedMilliseconds,
            counter.Count,
            statements.Count == 0 ? null : EstimateSelectedColumns(statements[0]),
            allocatedMo,
            statements
        );
    }

    /// <summary>
    /// Compte de façon approximative les colonnes du SELECT principal.
    /// </summary>
    public static int? EstimateSelectedColumns(string sql)
    {
        var selectIndex = sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);

        if (selectIndex < 0)
        {
            return null;
        }

        var start = selectIndex + "SELECT".Length;
        var depth = 0;
        var columns = 1;

        for (var index = start; index < sql.Length; index++)
        {
            var character = sql[index];

            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                columns++;
            }
            else if (
                depth == 0
                && char.IsWhiteSpace(character)
                && sql.AsSpan(index)
                    .TrimStart()
                    .StartsWith("FROM", StringComparison.OrdinalIgnoreCase)
            )
            {
                return columns;
            }
        }

        return null;
    }
}

public sealed record LabRun(
    long ElapsedMs,
    int SqlQueryCount,
    int? ColumnsFetched,
    double AllocatedMo,
    IReadOnlyList<string> SqlStatements
);

public sealed record LabRun<T>(
    T Result,
    long ElapsedMs,
    int SqlQueryCount,
    int? ColumnsFetched,
    double AllocatedMo,
    int TrackedEntities,
    IReadOnlyList<string> SqlStatements
);
