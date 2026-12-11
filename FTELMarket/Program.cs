using FTELMarket.Infrastructure;
using FTELMarket.Performance;
using Microsoft.EntityFrameworkCore;

namespace FTELMarket;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var frontCorsPolicy = "AllowFrontend";

        builder.Services.AddCors(options =>
        {
            options.AddPolicy(frontCorsPolicy, policy =>
            {
                policy.WithOrigins("http://localhost:3000")
                    .AllowAnyHeader()
                    .AllowAnyMethod();
            });
        });

        builder.Services.AddControllers();
        builder.Services.AddOpenApi();

        builder.Services.AddScoped<SqlQueryCounter>();
        builder.Services.AddScoped<QueryCounterInterceptor>();

        builder.Services.AddDbContext<FtelMarketDbContext>(
            (serviceProvider, options) =>
            {
                options
                    .UseLazyLoadingProxies()
                    .UseNpgsql(builder.Configuration.GetConnectionString("FtelMarket"))
                    .AddInterceptors(serviceProvider.GetRequiredService<QueryCounterInterceptor>());

                if (builder.Environment.IsDevelopment())
                {
                    options
                        .LogTo(
                            Console.WriteLine,
                            [DbLoggerCategory.Database.Command.Name],
                            LogLevel.Information
                        )
                        // Affiche la valeur des paramètres SQL : indispensable en TP,
                        // interdit en production (fuite de données personnelles).
                        .EnableSensitiveDataLogging();
                }
            }
        );

        builder.Services.AddScoped<DataSeeder>();
        builder.Services.AddScoped<LabBench>();

        var app = builder.Build();

        if (!EF.IsDesignTime)
        {
            using var scope = app.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>();
            await context.Database.MigrateAsync();
            await new DataSeeder(context).SeedAsync();
        }

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.UseCors(frontCorsPolicy);
        app.UseHttpsRedirection();
        app.UseAuthorization();

        app.MapControllers();

        await app.RunAsync();
    }
}
