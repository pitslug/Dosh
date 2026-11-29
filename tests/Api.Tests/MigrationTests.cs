using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Budgeting.Api.Tests;

public class MigrationTests
{
    /// <summary>
    /// Fails when an entity changes without a new migration. To fix it, run from the repo root:
    /// dotnet ef migrations add NameOfChange --project src/Api --output-dir Data/Migrations
    /// </summary>
    [Fact]
    public void The_Postgres_migrations_match_the_current_model()
    {
#pragma warning disable EF1001 // Internal EF Core API: the supported way to do this arrives in EF Core 9.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options;
        using var db = new AppDbContext(options);

        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot?.Model;
        Assert.NotNull(snapshot);
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);

        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(),
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
#pragma warning restore EF1001

        Assert.True(differences.Count == 0,
            "The model has changed since the last migration: " + string.Join(", ", differences.Select(d => d.GetType().Name)));
    }
}
