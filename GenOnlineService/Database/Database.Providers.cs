/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

public sealed class AppDbContextFactoryAdapter<TContext> : IDbContextFactory<AppDbContext> where TContext : AppDbContext
{
	private readonly IDbContextFactory<TContext> _inner;

	public AppDbContextFactoryAdapter(IDbContextFactory<TContext> inner)
	{
		_inner = inner;
	}

	public AppDbContext CreateDbContext()
	{
		return _inner.CreateDbContext();
	}

	public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
	{
		return await _inner.CreateDbContextAsync(cancellationToken);
	}
}

public class PostgresAppDbContext : AppDbContext
{
	public PostgresAppDbContext(DbContextOptions<PostgresAppDbContext> options)
		: base(options)
	{
	}

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		base.OnModelCreating(modelBuilder);

		ConfigureJsonColumns(modelBuilder, p => p.HasColumnType("jsonb"));
	}
}

// For "dotnet ef". Creating a migration doesn't connect, so the connection string only needs to be well-formed.
public class PostgresAppDbContextFactory : IDesignTimeDbContextFactory<PostgresAppDbContext>
{
	public PostgresAppDbContext CreateDbContext(string[] args)
	{
		var options = new DbContextOptionsBuilder<PostgresAppDbContext>()
			.UseNpgsql("Host=localhost;Database=genonline_design_time;Username=postgres;Password=design_time_placeholder")
			.Options;

		return new PostgresAppDbContext(options);
	}
}
