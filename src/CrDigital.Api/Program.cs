using CrDigital.Api.Endpoints;
using CrDigital.Api.Data;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var connectionString = builder.Configuration.GetConnectionString("Pgr")
    ?? builder.Configuration["PGR_DB_CONNECTION"]
    ?? throw new InvalidOperationException("Configure ConnectionStrings:Pgr or PGR_DB_CONNECTION.");
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapGet("/health", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
    {
        try
        {
            await SqlQuery.IsAvailableAsync(dataSource, cancellationToken);
            return Results.Ok(new { status = "ok", component = "cr-digital-api" });
        }
        catch (NpgsqlException)
        {
            return Results.Json(new { status = "unhealthy", component = "cr-digital-api" }, statusCode: 503);
        }
    })
    .WithName("HealthCheck");

app.MapCollectionRoutes();

app.Run();
