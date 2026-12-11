namespace FTELMarket.Infrastructure.Entities;

/// <summary>
/// Entité simple dédiée à l'expérience d'insertion en masse (Section 5 du TP 3).
/// </summary>
public class InsertBenchItem
{
    public int Id { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public DateTime CreatedAt { get; set; }
}
