using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace UNAFinal.Core.Data;

/// <summary>
/// Design-time factory enabling EF Core SQL Server migrations and idempotent SSMS script generation
/// cleanly without launching the MAUI desktop host or storing sensitive credentials.
/// </summary>
public sealed class UnaDbContextFactory : IDesignTimeDbContextFactory<UnaDbContext>
{
    public UnaDbContext CreateDbContext(string[] args)
    {
        var conn = Environment.GetEnvironmentVariable("UNA_DB_CONNECTION");
        if (string.IsNullOrWhiteSpace(conn))
            conn = UnaConnectionResolver.DefaultLocalSqlServerTemplate;

        var builder = new DbContextOptionsBuilder<UnaDbContext>()
            .UseSqlServer(conn, sql =>
                sql.MigrationsAssembly(typeof(UnaDbContext).Assembly.FullName));

        return new UnaDbContext(builder.Options);
    }
}
