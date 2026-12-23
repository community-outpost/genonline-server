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
	public class ServiceLocatorTests
	{
		// A measured count, not a target: the mentions of ServiceLocator.Services left in the service, in static classes and
		// in lobbies, which the container does not build. New code takes what it needs by its constructor; lower the number
		// as callers move.
		private const int LocatorUsesLeft = 29;

		[Fact]
		public void NoNewCodeReadsTheServiceLocator()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			char slash = Path.DirectorySeparatorChar;
			int uses = Directory.GetFiles(Path.Combine(dir!.FullName, "GenOnlineService"), "*.cs", SearchOption.AllDirectories)
				.Where(file => !file.Contains($"{slash}obj{slash}") && !file.Contains($"{slash}bin{slash}"))
				.Sum(file => Regex.Matches(File.ReadAllText(file), @"\bServiceLocator\.Services\b").Count);

			Assert.True(uses <= LocatorUsesLeft, $"{uses} uses of ServiceLocator.Services, {LocatorUsesLeft} allowed: take the service by the constructor");
			Assert.True(uses == LocatorUsesLeft, $"{uses} uses of ServiceLocator.Services are left: lower LocatorUsesLeft to {uses}");
		}

		[Fact]
		public void TheAccountPagesTakeTheirServicesByTheConstructor()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			string[] files = Directory.GetFiles(Path.Combine(dir!.FullName, "GenOnlineService", "Identity"), "AccountsController*.cs");
			Assert.NotEmpty(files);
			string[] lookups = files.Where(file => File.ReadAllText(file).Contains("RequestServices", StringComparison.Ordinal)).Select(Path.GetFileName).ToArray()!;
			Assert.True(lookups.Length == 0, "A service is looked up per request in " + String.Join(", ", lookups));
		}
	}
}
