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

using System.Security.Claims;
using System.Text.Json;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GenOnlineService.Tests;

// The shared setup of the match list tests
public class MatchesLegacyHttpTests
{
	internal sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	internal sealed class Grants(params string[] permissions) : IAuthorizationService
	{
		public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) => Task.FromResult(AuthorizationResult.Failed());

		public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
			Task.FromResult(permissions.Select(PermissionPolicies.For).Contains(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
	}

	internal static MatchesController Controller(ProbeDatabase probe, string path, string query, params string[] permissions)
	{
		DefaultHttpContext http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider(), User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "test")) };
		http.Request.Path = path;
		http.Request.QueryString = new QueryString(query);
		return new MatchesController(ProbeServices.MatchReads(new OneContextFactory(probe)), new Grants(permissions.Length == 0 ? [Permissions.MatchHistoryRead] : permissions)) { ControllerContext = new ControllerContext { HttpContext = http } };
	}

	internal static (int Status, JsonElement Body) Read(IActionResult result) => result switch
	{
		JsonResult json => (json.StatusCode ?? 200, JsonSerializer.SerializeToElement(json.Value, GenOnlineService.Api.ApiResults.Json)),
		_ => throw new InvalidOperationException(result.GetType().Name)
	};

	internal static long[] IdsOf(JsonElement body) => body.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("id").GetInt64()).ToArray();
}
