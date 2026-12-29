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
	public class MatchmakingQueueTests
	{
		[Fact]
		public void EachQueueHoldsItsOwnState()
		{
			MatchmakingQueue first = new MatchmakingQueue(new GenOnlineService.Realtime.RealtimeLobbyClients(SessionRegistry.Shared));
			MatchmakingQueue second = new MatchmakingQueue(new GenOnlineService.Realtime.RealtimeLobbyClients(SessionRegistry.Shared));

			first.HoldFormation = true;

			Assert.True(first.HoldFormation);
			Assert.False(second.HoldFormation);
		}

		// The reads of MatchmakingQueue.Shared in the service: the container registration and the playlist reload, which is
		// static. New code takes a MatchmakingQueue by its constructor; lower the number as callers move.
		private const int SharedReadsLeft = 2;

		[Fact]
		public void NoNewCodeReadsTheQueueStatically()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			char slash = Path.DirectorySeparatorChar;
			int reads = Directory.GetFiles(Path.Combine(dir!.FullName, "GenOnlineService"), "*.cs", SearchOption.AllDirectories)
				.Where(file => !file.Contains($"{slash}obj{slash}") && !file.Contains($"{slash}bin{slash}") && !file.EndsWith("MatchmakingQueue.cs"))
				.Sum(file => Regex.Matches(File.ReadAllText(file), @"\bMatchmakingQueue\.Shared\b").Count);

			Assert.True(reads <= SharedReadsLeft, $"{reads} reads of MatchmakingQueue.Shared, {SharedReadsLeft} allowed: take a MatchmakingQueue by the constructor");
			Assert.True(reads == SharedReadsLeft, $"{reads} reads of MatchmakingQueue.Shared are left: lower SharedReadsLeft to {reads}");
		}
	}
}
