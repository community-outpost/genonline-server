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

using GenOnlineService.Names;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests
{
	public class NameResetNoticeTests
	{
		[Fact]
		public void ANameResetNoticeCarriesTheReasonOnTheWire()
		{
			string json = JsonSerializer.Serialize(PlayerNames.ResetNotice("Offensive name"), RealtimeJson.Create());
			Assert.Equal("{\"action\":\"name_reset\",\"reason\":\"Offensive name\"}", json);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		public void ANameResetNoticeWithoutAReasonLeavesTheReasonOut(string? reason)
		{
			string json = JsonSerializer.Serialize(PlayerNames.ResetNotice(reason), RealtimeJson.Create());
			Assert.Equal("{\"action\":\"name_reset\"}", json);
		}
	}
}
