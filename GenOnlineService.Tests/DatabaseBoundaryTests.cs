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
	public class DatabaseBoundaryTests
	{
		// The Database files are outside those namespaces, so they reach a type of them only by writing the namespace
		// shortcut: reads the sources, so a global using of a transport namespace would pass unseen; check the compiled references once one is added
		private static readonly Regex s_transport = new(@"\bGenOnlineService\.(Rest|Realtime)\b", RegexOptions.Compiled);

		// The live state owners: the database code gets what it stores passed in and never reaches for them
		private static readonly Regex s_liveOwners = new(@"\b(LobbyManager|MatchmakingQueue|SessionRegistry|RealtimeOut|RealtimeHub|ServiceLocator)\b", RegexOptions.Compiled);

		[Fact]
		public void TheDatabaseCodeNamesNeitherRestNorRealtime() => AssertNoMatch(s_transport, "a transport namespace");

		[Fact]
		public void TheDatabaseCodeReachesForNoLiveStateOwner() => AssertNoMatch(s_liveOwners, "a live state owner");

		private static void AssertNoMatch(Regex pattern, string what)
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			string folder = Path.Combine(dir!.FullName, "GenOnlineService", "Database");
			string[] files = Directory.GetFiles(folder, "*.cs");
			Assert.NotEmpty(files);

			List<string> found = new();
			foreach (string file in files)
			{
				string[] lines = File.ReadAllLines(file);
				for (int i = 0; i < lines.Length; i++)
				{
					if (pattern.IsMatch(lines[i]))
					{
						found.Add($"{Path.GetFileName(file)}:{i + 1}");
					}
				}
			}
			Assert.True(found.Count == 0, $"Database names {what} at " + String.Join(", ", found));
		}
	}
}
