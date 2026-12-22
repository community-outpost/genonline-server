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
			Assert.Same(SessionRegistry.Shared.GetUserDataCache(), WebSocketManager.GetUserDataCache());
		}
	}
}
