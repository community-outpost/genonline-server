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

using System.Text.RegularExpressions;
using Xunit;

namespace GenOnlineService.Tests
{
	public class QueryBoundaryTests
	{
		// A measured count, not a target: the reads of a table through a context outside the Database folder, the module
		// stores and the repositories. A query of a table one module owns goes into that module's <Module>Repository.cs (or its
		// older <Module>Store.cs), a query of a shared table into a Database method; lower the number as queries move.
		private const int TableReadsLeft = 53;

		// The columns already split into repository, service and API: their controllers reach the database only through the service
		private static readonly string[] s_layeredColumns = ["Flags", "Playlists", "Integrations", "Social", "TextRules", "Rooms", "Chat", "Clans", "Matches", "Stats", "Rules"];

		private static (string Service, string[] Sources) ServiceSources()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			string service = Path.Combine(dir!.FullName, "GenOnlineService");
			char slash = Path.DirectorySeparatorChar;
			string[] sources = Directory.GetFiles(service, "*.cs", SearchOption.AllDirectories)
				.Where(file => !file.Contains($"{slash}obj{slash}") && !file.Contains($"{slash}bin{slash}") && !file.Contains($"{slash}Migrations{slash}"))
				.ToArray();
			return (service, sources);
		}

		[Fact]
		public void LayeredColumnsKeepTheirControllersOffTheDatabase()
		{
			(string service, string[] sources) = ServiceSources();
			Regex context = new(@"\b(AppDbContext|IDbContextFactory|Database\.\w+\.)");
			foreach (string column in s_layeredColumns)
			{
				string folder = Path.Combine(service, column) + Path.DirectorySeparatorChar;
				string[] controllers = sources.Where(file => file.StartsWith(folder) && (file.EndsWith("Controller.cs") || file.EndsWith("ControllerBase.cs"))).ToArray();
				Assert.NotEmpty(controllers);
				foreach (string file in controllers)
				{
					Assert.False(context.IsMatch(File.ReadAllText(file)), $"{Path.GetFileName(file)} reaches the database itself: call the {column} service");
				}
			}
		}

		[Fact]
		public void NoNewQueryRunsOutsideDatabase()
		{
			(string service, string[] sources) = ServiceSources();
			char slash = Path.DirectorySeparatorChar;
			// the tables are the DbSet properties of the context, wherever its partial parts declare them
			string[] tables = sources.SelectMany(file => Regex.Matches(File.ReadAllText(file), @"DbSet<[\w.]+>\s+(\w+)").Select(m => m.Groups[1].Value)).Distinct().ToArray();
			Assert.NotEmpty(tables);
			Regex read = new(@"(?<![\w.])(db|m_db)\.(" + String.Join("|", tables) + @")\b");

			int reads = sources.Where(file => !file.StartsWith(Path.Combine(service, "Database") + slash) && !file.EndsWith("Store.cs") && !file.EndsWith("Repository.cs"))
				.Sum(file => read.Matches(File.ReadAllText(file)).Count);

			Assert.True(reads <= TableReadsLeft, $"{reads} table reads outside Database, {TableReadsLeft} allowed: put the query in a Database method or the module's repository");
			Assert.True(reads == TableReadsLeft, $"{reads} table reads outside Database are left: lower TableReadsLeft to {reads}");
		}
	}
}
