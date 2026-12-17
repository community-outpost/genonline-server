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

using System.Reflection;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace GenOnlineService.Tests;

public class ApiPermissionAuthorizeTests
{
	// The docs read the callers of a route from its authorization metadata, so a route that checks permissions in code still needs Authorize
	[Fact]
	public void EveryActionThatChecksAPermissionInCodeRequiresSignIn()
	{
		List<string> open = typeof(ApiPermissionAttribute).Assembly.GetTypes()
			.Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
			.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(method => (type, method)))
			.Where(pair => pair.method.GetCustomAttribute<RequirePermissionAttribute>() != null)
			.Where(pair => pair.method.GetCustomAttribute<AllowAnonymousAttribute>() != null
				|| (pair.method.GetCustomAttributes<AuthorizeAttribute>().Count() == 0 && pair.type.GetCustomAttributes<AuthorizeAttribute>(true).Count() == 0))
			.Select(pair => $"{pair.type.Name}.{pair.method.Name}")
			.ToList();

		Assert.Empty(open);
	}
}
