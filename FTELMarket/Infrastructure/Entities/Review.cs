namespace FTELMarket.Infrastructure.Entities;

public class Review
{
    public int Id { get; set; }
    public int Rating { get; set; } // 1 à 5
    public string Comment { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public int ProductId { get; set; }
    public virtual Product? Product { get; set; }
}
