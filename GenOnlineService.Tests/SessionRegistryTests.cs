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
	public class SessionRegistryTests
	{
		[Fact]
		public void EachRegistryHoldsItsOwnSessions()
		{
			SessionRegistry first = new SessionRegistry();
			SessionRegistry second = new SessionRegistry();

			Assert.NotSame(first.GetUserDataCache(), second.GetUserDataCache());
			Assert.NotSame(first.GetUserDataCache()[EUserSessionType.GameClient], second.GetUserDataCache()[EUserSessionType.GameClient]);
		}

		[Fact]
		public void TheStaticCallersReadTheSharedRegistry()
		{
			Assert.Same(SessionRegistry.Shared, GenOnlineService.Realtime.RealtimeOut.Sessions);
		}

		// The reads of RealtimeOut.Sessions in the service: static code that has no constructor. New code takes a
		// SessionRegistry by its constructor; lower the number as callers move.
		private const int StaticUsesLeft = 41;

		[Fact]
		public void NoNewCodeReadsTheSessionsStatically()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			string service = Path.Combine(dir!.FullName, "GenOnlineService");
			char slash = Path.DirectorySeparatorChar;
			int uses = Directory.GetFiles(service, "*.cs", SearchOption.AllDirectories)
				.Where(file => !file.Contains($"{slash}obj{slash}") && !file.Contains($"{slash}bin{slash}"))
				.Sum(file => Regex.Matches(File.ReadAllText(file), @"\bRealtimeOut\.Sessions\b").Count);

			Assert.True(uses <= StaticUsesLeft, $"{uses} reads of RealtimeOut.Sessions, {StaticUsesLeft} allowed: take a SessionRegistry by the constructor");
			Assert.True(uses == StaticUsesLeft, $"{uses} reads of RealtimeOut.Sessions are left: lower StaticUsesLeft to {uses}");
		}
	}
}
